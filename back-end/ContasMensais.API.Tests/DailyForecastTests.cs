using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.Finance;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;

namespace ContasMensais.API.Tests;

public sealed class DailyForecastTests
{
    private static readonly DateOnly Today = new(2027, 1, 5);
    private static readonly DateOnly Month = new(2027, 1, 1);
    private static DateOnly Jan(int day) => new(2027, 1, day);

    [Fact]
    public void ApontaOBuracoAntesDoSalarioMesmoComFechamentoPositivo()
    {
        var result = DailyForecast.Build(100_000, Today, Month,
        [
            new(Jan(20), 500_000, 0), new(Jan(10), 0, 130_000), new(Jan(12), 0, 20_000)
        ]);
        Assert.Equal(-50_000, result.LowestCents);
        Assert.Equal(Jan(12), result.LowestDate);
        Assert.Equal(Jan(10), result.NegativeDate);
        Assert.Equal(new long[] { -30_000, -50_000, 450_000 }, result.Days.Select(d => d.BalanceCents));
    }

    [Fact]
    public void AtrasosEntramHojeEEntradaESaidaDoMesmoDiaSaoSomadas()
    {
        var result = DailyForecast.Build(10_000, Today, Month,
        [
            new(new(2026, 11, 3), 0, 4_000), new(Jan(4), 1_000, 0),
            new(Today, 0, 2_000), new(Jan(8), 9_000, 9_000)
        ]);
        Assert.Equal(new ForecastDay(Today, 1_000, 6_000, 5_000), result.Days[0]);
        Assert.Equal((1_000, 4_000), (result.LateIncomeCents, result.LateExpenseCents));
        Assert.Equal(5_000, result.LowestCents);
        Assert.Equal(Today, result.LowestDate);
        Assert.Null(result.NegativeDate);
    }

    [Fact]
    public void MesFuturoComecaComOSaldoAcumuladoESemMovimentosMantemOSaldo()
    {
        var february = new DateOnly(2027, 2, 1);
        var result = DailyForecast.Build(10_000, Today, february,
            [new(Jan(2), 0, 1_000), new(Jan(20), 0, 3_000), new(new(2027, 2, 10), 5_000, 0)]);
        Assert.Equal(february, result.From);
        Assert.Equal(6_000, result.OpeningCents);
        Assert.Equal((6_000, february), (result.LowestCents, result.LowestDate));
        Assert.Equal(11_000, Assert.Single(result.Days).BalanceCents);

        var empty = DailyForecast.Build(-300, Today, Month, []);
        Assert.Empty(empty.Days);
        Assert.Equal((-300, Today), (empty.LowestCents, empty.NegativeDate));
    }

    [Fact]
    public async Task ResumoFechaComOSaldoPrevistoEIgnoraPagasCanceladasEMesesEncerrados()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(Comum);
        async Task<JsonElement> Send(string route, object body)
        {
            using var response = await client.PostAsJsonAsync(route, body);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Task<JsonElement> Summary(DateOnly date) =>
            client.GetFromJsonAsync<JsonElement>($"/financeiro/resumo?ano={date.Year}&mes={date.Month}");
        var wallet = (await Send("/carteiras",
            new { name = "Banco", kind = "banco", openingCents = 100_000, openingDate = "2023-01-01" }))
            .GetProperty("id").GetGuid();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Cuiaba")));
        // O mês seguinte evita que o resultado dependa do dia em que o teste roda.
        var next = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        Task<JsonElement> Entry(string kind, long amountCents, DateOnly dueDate, DateOnly? paidDate = null) =>
            Send("/lancamentos", new
            {
                requestId = Guid.NewGuid(), kind, description = "Previsão", amountCents, dueDate, paidDate,
                walletId = wallet
            });
        await Entry("despesa", 10_000, today, today);
        await Entry("despesa", 5_000, today.AddDays(-40));
        await Entry("despesa", 120_000, next.AddDays(9));
        await Entry("receita", 200_000, next.AddDays(19));
        await Entry("despesa", 999, next.AddMonths(1));
        var cancelled = await Entry("despesa", 77_000, next.AddDays(4));
        await Send($"/lancamentos/{cancelled.GetProperty("id").GetGuid()}/cancelar",
            new { requestId = Guid.NewGuid(), version = cancelled.GetProperty("version").GetInt32(), scope = "one" });

        var summary = await Summary(next);
        var forecast = summary.GetProperty("forecast");
        Assert.Equal(85_000, forecast.GetProperty("openingCents").GetInt64());
        Assert.Equal(-35_000, forecast.GetProperty("lowestCents").GetInt64());
        Assert.Equal(next.AddDays(9).ToString("yyyy-MM-dd"), forecast.GetProperty("negativeDate").GetString());
        var days = forecast.GetProperty("days").EnumerateArray().ToArray();
        Assert.Equal(2, days.Length);
        Assert.Equal(summary.GetProperty("projectedCents").GetInt64(), days[^1].GetProperty("balanceCents").GetInt64());

        var current = await Summary(today);
        Assert.Equal(current.GetProperty("projectedCents").GetInt64(),
            current.GetProperty("forecast").GetProperty("days").EnumerateArray().Last()
                .GetProperty("balanceCents").GetInt64());
        Assert.Equal(JsonValueKind.Null, (await Summary(next.AddMonths(-2))).GetProperty("forecast").ValueKind);
    }
}
