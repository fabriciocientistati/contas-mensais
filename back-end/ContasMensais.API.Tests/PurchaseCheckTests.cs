using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class PurchaseCheckTests
{
    [Fact]
    public void FaltaNovaAparecePorDiaMesmoComOMesJaNegativo()
    {
        static DateOnly Day(int day) => new(2027, 1, day);
        List<PendingDay> known = [new(Day(2), 200_000, 0), new(Day(10), 100_000, 0)];
        var before = DailyForecast.Build(-10_000, Day(1), Day(1), known);
        PlanningModule.PurchaseEffect? Effect(int day, long cents) => PlanningModule.EffectOf(before,
            DailyForecast.Build(-10_000, Day(1), Day(1), [.. known, new(Day(day), 0, cents)]), Day(day), new(2027, 2, 1));
        // O menor saldo do mês é -100,00 nos dois casos, mas a compra deixa o dia 5 negativo.
        Assert.Equal(new(Day(5), -5_000, 190_000, Day(5), false), Effect(5, 195_000));
        Assert.Equal(new(Day(5), 90_000, 190_000, null, false), Effect(5, 100_000));
        Assert.True(Effect(1, 1_000)!.Worsens);
        Assert.Null(PlanningModule.EffectOf(before, before, new(2027, 2, 1), new(2027, 2, 1)));
    }

    [Fact]
    public async Task SimulaParcelasNoSaldoNoOrcamentoENoCartaoSemGravar()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        async Task<JsonElement> Post(string route, object data)
        {
            using var response = await client.PostAsJsonAsync(route, data);
            Assert.True(response.IsSuccessStatusCode, $"{route}: {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();
        var current = await client.GetFromJsonAsync<JsonElement>("/financeiro/resumo?ano=2026&mes=1");
        var today = DateOnly.Parse(current.GetProperty("today").GetString()!);
        var first = new DateOnly(today.Year, today.Month, 1);
        var walletId = Id(await Post("/carteiras",
            new { name = "Banco", kind = "banco", openingCents = 100_000, openingDate = "2024-01-01" }));
        var categoryId = Id(await Post("/categorias", new { name = "Casa teste", color = "#006644" }));
        var card = Id(await Post("/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Azul", limitCents = 50_000, closingDay = 20, dueDay = 28, walletId
        }));
        await Post("/lancamentos", new
        {
            requestId = Guid.NewGuid(), kind = "despesa", description = "Seguro", amountCents = 60_000,
            dueDate = first.AddMonths(2).AddDays(9), categoryId
        });
        (await client.PutAsJsonAsync("/orcamentos", new
        {
            requestId = Guid.NewGuid(), year = first.Year, month = first.Month, categoryId, limitCents = 10_000, version = 0
        })).EnsureSuccessStatusCode();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = await db.Set<Entry>().CountAsync();

        // Pela conta: 200,01 + 200,00 + 200,00. No terceiro mês, somado ao seguro, falta dinheiro.
        var cash = await client.GetFromJsonAsync<JsonElement>(
            $"/planejamento/simular-compra?valor=60001&parcelas=3&categoria={categoryId}");
        var months = cash.GetProperty("months").EnumerateArray().ToArray();
        long Value(int index, string name) => months[index].GetProperty(name).GetInt64();
        Assert.Equal(3, months.Length);
        Assert.Equal([20_001L, 20_000L, 20_000L], months.Select(m => m.GetProperty("installmentCents").GetInt64()));
        Assert.Equal((100_000, 79_999), (Value(0, "lowestBeforeCents"), Value(0, "lowestCents")));
        Assert.Equal((40_000, -20_001), (Value(2, "lowestBeforeCents"), Value(2, "lowestCents")));
        Assert.Equal(JsonValueKind.Null, months[1].GetProperty("effect").GetProperty("shortDate").ValueKind);
        Assert.Equal(JsonValueKind.String, months[2].GetProperty("effect").GetProperty("shortDate").ValueKind);
        Assert.False(months[2].GetProperty("effect").GetProperty("worsens").GetBoolean());
        Assert.False(months[2].GetProperty("hasIncome").GetBoolean());
        var budget = Assert.Single(cash.GetProperty("budgets").EnumerateArray());
        Assert.Equal(20_001, budget.GetProperty("afterCents").GetInt64());
        Assert.Equal(JsonValueKind.Null, cash.GetProperty("availableCents").ValueKind);

        // No cartão, a primeira parcela segue o ciclo da fatura.
        var credit = await client.GetFromJsonAsync<JsonElement>($"/planejamento/simular-compra?valor=60000&parcelas=24&cartao={card}");
        Assert.Equal(50_000, credit.GetProperty("availableCents").GetInt64());
        Assert.Equal(PlanningModule.InvoiceDate(today, 20, 28).ToString("yyyy-MM-dd"), credit.GetProperty("firstDate").GetString());
        Assert.Equal(12, credit.GetProperty("months").GetArrayLength());
        Assert.Equal(entries, await db.Set<Entry>().CountAsync());

        async Task<HttpStatusCode> Status(HttpClient who, string query)
        {
            using var response = await who.GetAsync("/planejamento/simular-compra?" + query);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.BadRequest, await Status(client, "valor=0"));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(client, "valor=100&parcelas=121"));
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        Assert.Equal(HttpStatusCode.NotFound, await Status(other, "valor=100&cartao=" + card));
        Assert.Equal(HttpStatusCode.NotFound, await Status(other, "valor=100&categoria=" + categoryId));
    }
}
