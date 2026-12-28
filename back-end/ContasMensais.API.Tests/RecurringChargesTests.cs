using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.Finance;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;

namespace ContasMensais.API.Tests;

public sealed class RecurringChargesTests
{
    private static readonly DateOnly Today = new(2027, 5, 10);

    private static IEnumerable<Charge> Monthly(string name, int firstMonth, params long[] cents) =>
        cents.Select((value, i) => new Charge(name, value, new DateOnly(2027, firstMonth, 5).AddMonths(i), null, true, false));

    [Fact]
    public void ReconheceAssinaturaComNumerosVariaveisEAvisaOAumento()
    {
        var charges = Monthly("NETFLIX.COM 1", 1, 4490, 4490, 4490, 4490, 5590)
            .Select((c, i) => c with { Description = $"Netflix.com {1000 + i}" });
        var found = Assert.Single(RecurringCharges.Detect(charges, Today));
        Assert.Equal(5590, found.AmountCents);
        Assert.Equal(5, found.Months);
        Assert.False(found.Variable);
        Assert.Equal(new ChargeIncrease(4490, 5590, new(2027, 5, 5), false), found.Increase);
    }

    [Fact]
    public void OAumentoContinuaVisivelComOProximoMesJaLancado()
    {
        var found = Assert.Single(RecurringCharges.Detect(Monthly("Academia", 2, 9000, 9000, 9000, 9900, 9900), Today));
        Assert.Equal(new ChargeIncrease(9000, 9900, new(2027, 5, 5), false), found.Increase);
        Assert.Equal(new DateOnly(2027, 6, 5), found.NextDate);
        // Meses depois, o valor novo já é o habitual.
        Assert.Null(Assert.Single(RecurringCharges.Detect(Monthly("Academia", 2, 9000, 9900, 9900, 9900, 9900), Today)).Increase);
    }

    [Fact]
    public void ContaDeConsumoSoAvisaQuandoFogeDaMedia()
    {
        var usual = Assert.Single(RecurringCharges.Detect(Monthly("Energia", 1, 20000, 23000, 19000, 22000, 23500), Today));
        Assert.True(usual.Variable);
        Assert.Null(usual.Increase);
        var high = Assert.Single(RecurringCharges.Detect(Monthly("Energia", 1, 20000, 23000, 19000, 21000, 31500), Today));
        Assert.Equal(new ChargeIncrease(21000, 31500, new(2027, 5, 5), true), high.Increase);
    }

    [Fact]
    public void IgnoraComprasAvulsasAssinaturasEncerradasEHistoricoCurto()
    {
        var market = Monthly("Mercado", 1, 9000, 9100, 9200, 9300, 9400);
        Assert.Empty(RecurringCharges.Detect(market.Concat(market.Select(c => c with { DueDate = c.DueDate.AddDays(9) })), Today));
        Assert.Empty(RecurringCharges.Detect(Monthly("Revista", 1, 2000, 2000, 2000), Today));
        Assert.Empty(RecurringCharges.Detect(Monthly("Novo app", 4, 1500, 1500), Today));
        Assert.Empty(RecurringCharges.Detect(Monthly("12345", 1, 1500, 1500, 1500, 1500, 1500), Today));
        Assert.Single(RecurringCharges.Detect(Monthly("Aluguel", 5, 150000, 150000).Select(c => c with { Recurring = true }), Today));
    }

    [Fact]
    public async Task ConsultaIgnoraParcelasECanceladasEResumoTrazAMediaDosMesesAnteriores()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(Comum);
        async Task<Guid> Send(string route, object body)
        {
            using var response = await client.PostAsJsonAsync(route, body);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Cuiaba")));
        var month = new DateOnly(today.Year, today.Month, 1);
        var food = await Send("/categorias", new { name = "Comida teste", color = "#106040" });
        Task<Guid> Entry(string description, long amountCents, DateOnly dueDate, string? seriesKind = null) =>
            Send("/lancamentos", new
            {
                requestId = Guid.NewGuid(), kind = "despesa", description, amountCents, dueDate, categoryId = food,
                seriesKind, count = seriesKind is null ? (int?)null : 5
            });
        await Entry("Streaming", 3000, month.AddMonths(-2));
        await Entry("Streaming", 3000, month.AddMonths(-1));
        await Entry("Streaming", 6000, month);
        await Entry("Sofá", 50000, month.AddMonths(-2), "parcelada");

        using var other = await api.EntrarAsync(Dono);
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/financeiro/assinaturas")).EnumerateArray());
        var charge = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/financeiro/assinaturas")).EnumerateArray());
        Assert.Equal("Streaming", charge.GetProperty("description").GetString());
        Assert.Equal(3000, charge.GetProperty("increase").GetProperty("previousCents").GetInt64());

        var average = (await client.GetFromJsonAsync<JsonElement>(
            $"/financeiro/resumo?ano={month.Year}&mes={month.Month}")).GetProperty("spendingAverage");
        // Só dois dos três meses anteriores têm registros: 2 x (30 + 100) / 2.
        Assert.Equal(2, average.GetProperty("months").GetInt32());
        Assert.Equal(13000, Assert.Single(average.GetProperty("categories").EnumerateArray())
            .GetProperty("averageCents").GetInt64());
    }
}
