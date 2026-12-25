using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContasMensais.API.Planning;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class PlanningTests
{
    private const string Month = "?ano=2025&mes=1";
    private const string Summary = "/financeiro/resumo" + Month;
    private const string Header = "data;tipo;descricao;valor;categoria;conta;liquidacao\n";
    private static async Task<JsonElement> Post(HttpClient client, string route, object data)
    {
        using var response = await client.PostAsJsonAsync(route, data);
        Assert.True(response.IsSuccessStatusCode, $"{route} retornou {response.StatusCode}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(Guid Wallet, Guid Category)> Setup(HttpClient client)
    {
        var account = await Post(client, "/carteiras", new
        {
            name = "Principal", kind = "banco", openingCents = 50000, openingDate = "2024-01-01"
        });
        var category = await Post(client, "/categorias", new { name = "Categoria teste", color = "#006644" });
        return (account.GetProperty("id").GetGuid(), category.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("2024-02-28", 31, 10, 0, "2024-03-10")]
    [InlineData("2024-02-29", 31, 10, 0, "2024-04-10")]
    [InlineData("2024-01-10", 15, 31, 1, "2024-02-29")]
    [InlineData("2024-01-10", 15, 31, 2, "2024-03-31")]
    [InlineData("2024-12-20", 20, 27, 0, "2025-01-27")]
    public void FechamentoNoProprioDiaJaPertenceAoProximoCiclo(string date, int close, int due, int offset, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), PlanningModule.InvoiceDate(DateOnly.Parse(date), close, due, offset));

    [Fact]
    public async Task CompraFaturaEEstornoPreservamCentavosCaixaELimite()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(a);
        object Card() => new { requestId = Guid.NewGuid(), name = "Uso diário", limitCents = 15000, closingDay = 10, dueDay = 15, walletId };
        var cardId = (await Post(a, "/cartoes", Card())).GetProperty("id").GetGuid();
        var purchasePath = $"/cartoes/{cardId}/compras";
        object Purchase() => new
        {
            requestId = Guid.NewGuid(), description = "Notebook", categoryId, purchaseDate = "2025-01-05", amountCents = 10000, count = 3
        };
        var purchase = Purchase();
        var bought = await Post(a, purchasePath, purchase);
        var purchaseId = bought.GetProperty("id").GetGuid();
        Assert.Equal(purchaseId, (await Post(a, purchasePath, purchase)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync(purchasePath, Purchase())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/cartoes", Card())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(purchasePath, Purchase())).StatusCode);
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/cartoes" + Month)).EnumerateArray());

        var january = (await a.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0];
        Assert.Equal(10000, january.GetProperty("openCents").GetInt64());
        Assert.Equal(3334, january.GetProperty("items")[0].GetProperty("amountCents").GetInt64());
        Assert.Equal(50000, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        var payPath = $"/cartoes/{cardId}/faturas/2025-01-15/pagar";
        var pay = new { requestId = Guid.NewGuid(), date = "2025-01-15", version = 2, walletId };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(payPath, pay)).StatusCode);
        await Post(a, payPath, pay);
        await Post(a, payPath, pay);
        var paid = await a.GetFromJsonAsync<JsonElement>(Summary);
        Assert.Equal(46666, paid.GetProperty("balanceCents").GetInt64());
        Assert.Equal(3334, paid.GetProperty("paidCents").GetInt64());
        Assert.Equal(3334, paid.GetProperty("byCategory")[0].GetProperty("amountCents").GetInt64());
        Assert.Equal(6666, (await a.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0].GetProperty("openCents").GetInt64());

        var refundPath = $"{purchasePath}/{purchaseId}/estornar";
        var refund = new { requestId = Guid.NewGuid(), date = "2025-01-16", version = 3 };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(refundPath, refund)).StatusCode);
        await Post(a, refundPath, refund);
        await Post(a, refundPath, refund);
        var restored = await a.GetFromJsonAsync<JsonElement>(Summary);
        Assert.Equal(50000, restored.GetProperty("balanceCents").GetInt64());
        Assert.Equal(0, restored.GetProperty("receivedCents").GetInt64());
        Assert.Equal(0, restored.GetProperty("paidCents").GetInt64());
        Assert.Equal(0, (await a.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0].GetProperty("openCents").GetInt64());
    }

    [Fact]
    public async Task PlanejamentoNaoAlteraPatrimonioERespeitaVersaoEUsuario()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(a);
        object Limit() => new { requestId = Guid.NewGuid(), year = 2025, month = 1, categoryId, limitCents = 10000, version = 0 };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync("/orcamentos", Limit())).StatusCode);
        (await a.PutAsJsonAsync("/orcamentos", Limit())).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await a.PutAsJsonAsync("/orcamentos", Limit())).StatusCode);
        await Post(a, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), description = "Mensalidade", categoryId, walletId,
            dueDate = "2025-01-15", amountCents = 8000, kind = "despesa"
        });
        var budget = (await a.GetFromJsonAsync<JsonElement>("/orcamentos" + Month))[0];
        Assert.Equal(8000, budget.GetProperty("spentCents").GetInt64());
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/orcamentos" + Month)).EnumerateArray());
        var goal = await Post(a, "/metas", new
        {
            requestId = Guid.NewGuid(), name = "Reserva", kind = "reserva", currentCents = 5000, targetCents = 20000
        });
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync("/metas/" + goal.GetProperty("id").GetGuid(),
            new { requestId = Guid.NewGuid(), name = "Teste", kind = "reserva", currentCents = 0, targetCents = 1, version = 1 })).StatusCode);
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/metas")).EnumerateArray());
        Assert.Equal(50000, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        (await a.PutAsJsonAsync("/lembretes", new { requestId = Guid.NewGuid(), enabled = true, daysBefore = 3, version = 0 })).EnsureSuccessStatusCode();
        Assert.Single((await a.GetFromJsonAsync<JsonElement>("/lembretes")).GetProperty("items").EnumerateArray());
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/lembretes")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task CsvSomenteGravaAposPreviaConfereDuplicatasEIsolaRelatorios()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(a);
        var row = "02/01/2025;receita;\"Trabalho; extra\";1.000,50;;;02/01/2025\n";
        var content = Header + row + row + "05/01/2025;despesa;=SOMA(1);10,51;;;\n";
        var request = new { content, walletId, categoryId };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/importacao/previa", request)).StatusCode);
        var preview = await Post(a, "/importacao/previa", request);
        Assert.Equal("duplicado", preview.GetProperty("rows")[1].GetProperty("status").GetString());
        Assert.Equal(50000, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        var previewId = preview.GetProperty("previewId").GetString();
        var confirm = new { content, walletId, categoryId, previewId, requestId = Guid.NewGuid() };
        var changed = new { content = Header + row, walletId, categoryId, previewId, requestId = Guid.NewGuid() };
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync("/importacao/confirmar", changed)).StatusCode);
        Assert.Equal(2, (await Post(a, "/importacao/confirmar", confirm)).GetProperty("imported").GetInt32());
        await Post(a, "/importacao/confirmar", confirm);
        Assert.Equal(150050, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        var again = await Post(a, "/importacao/previa", request);
        Assert.All(again.GetProperty("rows").EnumerateArray(), x => Assert.Equal("duplicado", x.GetProperty("status").GetString()));
        var bad = await Post(a, "/importacao/previa", new { content = Header + "31/02/2025;despesa;Teste;1,234;;;" });
        Assert.Equal("erro", bad.GetProperty("rows")[0].GetProperty("status").GetString());

        const string csv = "/lancamentos/exportar/csv" + Month;
        var exported = await a.GetStringAsync(csv);
        Assert.Contains("\"Trabalho; extra\"", exported);
        Assert.Contains("\"'=SOMA(1)\"", exported);
        Assert.DoesNotContain("Trabalho", await a.GetStringAsync(csv + "&kind=despesa"));
        Assert.DoesNotContain("Trabalho", await b.GetStringAsync(csv));
        var pdf = await a.GetByteArrayAsync("/lancamentos/exportar/pdf" + Month);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }
}
