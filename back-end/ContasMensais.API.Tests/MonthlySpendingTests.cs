using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class MonthlySpendingTests
{
    [Fact]
    public async Task CompraNoCartaoContaNoMesDaCompraECadaParcelaEmUmMes()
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
        var walletId = Id(await Post("/carteiras",
            new { name = "Banco", kind = "banco", openingCents = 0, openingDate = "2024-01-01" }));
        var categoryId = Id(await Post("/categorias", new { name = "Comida teste", color = "#006644" }));
        var card = Id(await Post("/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Azul", limitCents = 9_000_000, closingDay = 23, dueDay = 3, walletId
        }));
        Task<JsonElement> Buy(string description, string purchaseDate, long amountCents, int count = 1,
            string? invoiceDue = null, int firstInstallment = 1) => Post($"/cartoes/{card}/compras", new
            {
                requestId = Guid.NewGuid(), description, categoryId, purchaseDate, amountCents, count, invoiceDue, firstInstallment
            });
        await Buy("Mercado antes do fechamento", "2024-12-10", 1_000); // vence em 03/01
        await Buy("Mercado depois do fechamento", "2024-12-27", 2_000); // vence em 03/02
        await Buy("Panela em 3 vezes", "2024-12-28", 30_000, 3);
        // Importada no meio: em janeiro vence a 5ª parcela, que corresponde a dezembro.
        await Buy("Curso", "2024-08-15", 100_000, 10, "2025-01-03", 5);
        await Post("/lancamentos", new
        {
            requestId = Guid.NewGuid(), kind = "despesa", description = "Feira", amountCents = 500, dueDate = "2025-01-08", categoryId
        });
        foreach (var month in new[] { (2024, 12), (2025, 1), (2025, 2) })
            (await client.PutAsJsonAsync("/orcamentos", new
            {
                requestId = Guid.NewGuid(), year = month.Item1, month = month.Item2, categoryId, limitCents = 150_000, version = 0
            })).EnsureSuccessStatusCode();

        async Task<long> Spent(int year, int month)
        {
            var budget = Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/orcamentos?ano={year}&mes={month}")).EnumerateArray());
            var items = (await client.GetFromJsonAsync<JsonElement>($"/financeiro/gastos?ano={year}&mes={month}")).EnumerateArray().ToArray();
            var chart = Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/financeiro/resumo?ano={year}&mes={month}"))
                .GetProperty("byCategory").EnumerateArray());
            var spent = budget.GetProperty("spentCents").GetInt64();
            // Orçamento, gráfico e detalhe precisam contar a mesma história.
            Assert.Equal(spent, items.Sum(x => x.GetProperty("amountCents").GetInt64()));
            Assert.Equal(spent, chart.GetProperty("amountCents").GetInt64());
            return spent;
        }
        Assert.Equal(1_000 + 2_000 + 10_000 + 10_000, await Spent(2024, 12));
        Assert.Equal(10_000 + 10_000 + 500, await Spent(2025, 1));
        Assert.Equal(20_000, await Spent(2025, 2));

        async Task<(int Months, long Cents)> Average(int month)
        {
            var average = (await client.GetFromJsonAsync<JsonElement>($"/financeiro/resumo?ano=2025&mes={month}"))
                .GetProperty("spendingAverage");
            return (average.GetProperty("months").GetInt32(),
                Assert.Single(average.GetProperty("categories").EnumerateArray()).GetProperty("averageCents").GetInt64());
        }
        // Dezembro, primeiro mês de uso, fica fora. Janeiro conta, embora as primeiras faturas vençam nele.
        Assert.Equal((2, (20_500 + 20_000) / 2), await Average(3));
        Assert.Equal((3, (20_500 + 20_000 + 10_000) / 3), await Average(4));

        // O que sai da conta em janeiro continua pelo vencimento: 1.000 + 10.000 do curso + 500.
        var january = await client.GetFromJsonAsync<JsonElement>("/lancamentos?ano=2025&mes=1");
        Assert.Equal(11_500, january.GetProperty("expenseCents").GetInt64());
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/financeiro/gastos?ano=2024&mes=12")).EnumerateArray());
    }
}
