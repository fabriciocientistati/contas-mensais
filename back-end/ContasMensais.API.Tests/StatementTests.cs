using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class StatementTests
{
    private const string Route = "/importacao/extrato/";
    private static async Task<JsonElement> Post(HttpClient client, string route, object data)
    {
        using var response = await client.PostAsJsonAsync(route, data);
        Assert.True(response.IsSuccessStatusCode, $"{route}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();
    private static object Item(string id, string date, long amountCents, string description) =>
        new { id, date, amountCents, description };
    private static Task<Guid> Wallet(HttpClient client, string name) => Task.Run(async () => Id(await Post(client, "/carteiras",
        new { name, kind = "banco", openingCents = 100_000, openingDate = "2025-01-01" })));
    private static async Task<Guid> Bill(HttpClient client, string description, long amountCents, string dueDate) =>
        Id(await Post(client, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), kind = "despesa", description, amountCents, dueDate
        }));
    private static async Task<long> Balance(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/financeiro/resumo?ano=2025&mes=3")).GetProperty("balanceCents").GetInt64();

    [Fact]
    public async Task ExtratoDaBaixaEmContasEFaturasSemRepetirAoImportarDeNovo()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var walletId = await Wallet(client, "Banco");
        var savings = await Wallet(client, "Reserva");
        var categoryId = Id(await Post(client, "/categorias", new { name = "Teste", color = "#006644" }));
        var energy = await Bill(client, "Energia elétrica", 15_000, "2025-03-10");
        await Bill(client, "Outra de mesmo valor", 15_000, "2025-03-12");
        var card = Id(await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Azul", limitCents = 500_000, closingDay = 10, dueDay = 15, walletId
        }));
        foreach (var amountCents in new[] { 7_000, 3_000 })
            await Post(client, $"/cartoes/{card}/compras", new
            {
                requestId = Guid.NewGuid(), description = $"Compra {amountCents}", categoryId, purchaseDate = "2025-03-01",
                amountCents, count = 1
            });
        await Post(client, "/transferencias", new
        {
            requestId = Guid.NewGuid(), fromWalletId = walletId, toWalletId = savings, amountCents = 20_000, date = "2025-03-05"
        });

        await Post(client, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), kind = "despesa", description = "Padaria", amountCents = 900,
            dueDate = "2025-08-01", categoryId, fromDocument = true, rememberCategory = true
        });

        object[] items =
        [
            Item("1", "2025-03-11", -15_000, "PAGTO ENERGIA SA"), Item("2", "2025-03-15", -10_000, "PAGAMENTO CARTAO"),
            Item("3", "2025-03-06", -20_000, "TED RESERVA"), Item("4", "2025-03-07", 250_000, "SALARIO EMPRESA"),
            Item("5", "2025-03-08", -4_200, "PADARIA"), Item("5", "2025-03-08", -4_200, "PADARIA"),
            Item("6", "2024-12-31", -100, "ANTES DA ABERTURA")
        ];
        var preview = await Post(client, Route + "previa", new { walletId, items });
        var rows = preview.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(new[] { "novo", "novo", "registrado", "novo", "novo", "novo", "fora" },
            rows.Select(r => r.GetProperty("status").GetString()));
        // Entre duas contas de mesmo valor, o nome decide a sugestão e as duas continuam disponíveis.
        Assert.Equal($"lancamento:{energy}", rows[0].GetProperty("suggested").GetString());
        Assert.Equal(2, rows[0].GetProperty("matches").GetArrayLength());
        Assert.Equal($"fatura:{card}:2025-03-15", rows[1].GetProperty("suggested").GetString());

        var previewId = preview.GetProperty("id").GetString();
        object Choice(int index, string? target = null, Guid? category = null) =>
            new { index, action = target is null ? "novo" : "baixa", target, categoryId = category };
        var valid = new[]
        {
            Choice(0, $"lancamento:{energy}"), Choice(1, $"fatura:{card}:2025-03-15"), Choice(3), Choice(4, null, categoryId), Choice(5)
        };
        foreach (var invalid in new object[][]
        {
            [], [Choice(2)], [Choice(6)], [Choice(9)], [Choice(3), Choice(3)], [Choice(4, $"lancamento:{energy}")]
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route + "confirmar",
                new { walletId, items, previewId, choices = invalid, requestId = Guid.NewGuid() })).StatusCode);

        var command = new { walletId, items, previewId, choices = valid, requestId = Guid.NewGuid() };
        var result = await Post(client, Route + "confirmar", command);
        Assert.Equal((2, 3), (result.GetProperty("settled").GetInt32(), result.GetProperty("created").GetInt32()));
        await Post(client, Route + "confirmar", command);
        // A regra sugere a categoria, mas quem escolhe Outros na tela é respeitado.
        Assert.Equal(categoryId, rows[5].GetProperty("categoryId").GetGuid());
        var bakery = (await client.GetFromJsonAsync<JsonElement>("/lancamentos?ano=2025&mes=3&q=padaria")).GetProperty("items");
        Assert.Equal(1, bakery.EnumerateArray().Count(x => x.GetProperty("categoryId").GetGuid() == categoryId));
        // 200.000 iniciais - 15.000 - 10.000 + 250.000 - 8.400. A transferência não muda o total.
        Assert.Equal(416_600, await Balance(client));
        Assert.Equal("2025-03-11", (await client.GetFromJsonAsync<JsonElement>($"/lancamentos/{energy}")).GetProperty("paidDate").GetString());
        var card15 = await client.GetFromJsonAsync<JsonElement>("/lancamentos?ano=2025&mes=3&status=pago&cardId=" + card);
        Assert.Equal(2, card15.GetProperty("total").GetInt32());

        var again = (await Post(client, Route + "previa", new { walletId, items })).GetProperty("rows").EnumerateArray();
        Assert.All(again.Take(6), row => Assert.Equal("registrado", row.GetProperty("status").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route + "confirmar",
            command with { requestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(416_600, await Balance(client));
    }

    [Fact]
    public async Task ExtratoRespeitaOEspacoEDetectaMudancaAposAConferencia()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var walletId = await Wallet(client, "Banco");
        var bill = await Bill(client, "Água", 5_000, "2025-03-10");
        object[] items = [Item("1", "2025-03-10", -5_000, "SANEAMENTO")];
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(Route + "previa", new { walletId, items })).StatusCode);
        var foreign = await Post(other, Route + "previa", new { walletId = await Wallet(other, "Banco"), items });
        Assert.Empty(foreign.GetProperty("rows")[0].GetProperty("matches").EnumerateArray());

        var preview = await Post(client, Route + "previa", new { walletId, items });
        await Post(client, $"/lancamentos/{bill}/cancelar", new { version = 1, scope = "one", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route + "confirmar", new
        {
            walletId, items, previewId = preview.GetProperty("id").GetString(), requestId = Guid.NewGuid(),
            choices = new[] { new { index = 0, action = "baixa", target = $"lancamento:{bill}" } }
        })).StatusCode);
        foreach (var bad in new[] { Item("1", "2025-03-10", 0, "Zero"), Item("1", "2025-03-10", -1, " ") })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync(Route + "previa", new { walletId, items = new[] { bad } })).StatusCode);
    }
}
