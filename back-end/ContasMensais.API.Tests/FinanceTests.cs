using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;

namespace ContasMensais.API.Tests;

public sealed class FinanceTests
{
    private static async Task<JsonElement> Read(Task<HttpResponseMessage> operation, HttpStatusCode? expected = null)
    {
        using var result = await operation;
        if (expected is not null)
        {
            Assert.Equal(expected.Value, result.StatusCode);
            return default;
        }
        result.EnsureSuccessStatusCode();
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<JsonElement> Post(HttpClient client, string route, object body, HttpStatusCode? status = null) =>
        Read(client.PostAsJsonAsync(route, body), status);
    private static string Period(DateOnly date) => $"ano={date.Year}&mes={date.Month}";
    private static Task<JsonElement> Summary(HttpClient c, DateOnly date) =>
        Read(c.GetAsync($"/financeiro/resumo?{Period(date)}"));
    private static Task<JsonElement> Wallet(HttpClient c, long opening = 0, string name = "Banco") =>
        Post(c, "/carteiras", new { name, kind = "banco", openingCents = opening, openingDate = "2023-01-01" });
    private static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
        DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Cuiaba")));
    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();
    private static int Version(JsonElement element) => element.GetProperty("version").GetInt32();

    [Fact]
    public async Task AgendaAgrupaFaturaEExcluiContasPagasEForaDosSeteDias()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(Comum);
        var today = Today();
        var walletId = Id(await Wallet(client));
        var categoryId = Id(await Post(client, "/categorias", new { name = "Categoria da agenda", color = "#106040" }));
        var card = Id(await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão da agenda", limitCents = 100_000,
            closingDay = 20, dueDay = 5, walletId
        }));
        async Task<JsonElement> Create(string description, DateOnly dueDate, DateOnly? paidDate = null) =>
            await Post(client, "/lancamentos", new
            {
                requestId = Guid.NewGuid(), kind = "despesa", description, amountCents = 1000,
                dueDate, paidDate, walletId
            });
        await Create("Conta vencida", today.AddDays(-1));
        await Create("Conta de hoje", today);
        await Create("Conta paga", today, today);
        var later = today.AddDays(8);
        var outside = await Create("Conta fora dos sete dias", later);
        foreach (var amountCents in new[] { 2000, 3000 })
            await Post(client, $"/cartoes/{card}/compras", new
            {
                requestId = Guid.NewGuid(), description = $"Compra {amountCents}", categoryId,
                purchaseDate = today, invoiceDue = today.AddDays(7), amountCents, count = 1
            });
        var agenda = await Read(client.GetAsync("/financeiro/agenda-pagamentos"));
        Assert.Equal(1, agenda.GetProperty("overdue").GetProperty("count").GetInt32());
        Assert.Equal(1, agenda.GetProperty("dueToday").GetProperty("count").GetInt32());
        var week = agenda.GetProperty("nextWeek");
        Assert.Equal(1, week.GetProperty("count").GetInt32());
        Assert.Equal(5000, week.GetProperty("amountCents").GetInt64());
        var invoice = Assert.Single(week.GetProperty("rows").EnumerateArray());
        Assert.Equal(card, Id(invoice));
        Assert.True(invoice.GetProperty("invoice").GetBoolean());
        var filtered = await Read(client.GetAsync($"/financeiro/agenda-pagamentos?{Period(later)}&tipo=avulsas"));
        Assert.Equal(0, filtered.GetProperty("nextWeek").GetProperty("count").GetInt32());
        var month = filtered.GetProperty("selectedMonth").GetProperty("rows").EnumerateArray().ToArray();
        Assert.Contains(month, item => Id(item) == Id(outside));
        Assert.All(month, item => Assert.False(item.GetProperty("invoice").GetBoolean()));
    }

    [Fact]
    public async Task SaldoProjecaoTransferenciaEEstornoSaoConciliaveisSemDuplicarReenvios()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        var today = Today();
        var walletId = Id(await Wallet(c, 50_000));
        var reserve = Id(await Wallet(c, 0, "Reserva"));
        await Post(c, "/lancamentos", new
        {
            kind = "receita", description = "Salário", amountCents = 300_000,
            dueDate = today, paidDate = today, walletId, requestId = Guid.NewGuid()
        });
        var expense = await Post(c, "/lancamentos", new
        {
            kind = "despesa", description = "Aluguel", amountCents = 100_000,
            dueDate = today, walletId, requestId = Guid.NewGuid()
        });
        var route = $"/lancamentos/{Id(expense)}";
        var pay = new { version = Version(expense), walletId, date = today, requestId = Guid.NewGuid() };
        var paid = await Post(c, route + "/pagar", pay);
        var replay = await Post(c, route + "/pagar", pay);
        Assert.Equal(Version(paid), Version(replay));
        await Post(c, route + "/pagar", pay with { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Post(c, "/lancamentos", new
        {
            kind = "despesa", description = "A pagar", amountCents = 80_000,
            dueDate = today, requestId = Guid.NewGuid()
        });
        var transfer = new { fromWalletId = walletId, toWalletId = reserve, amountCents = 30_000,
            date = today, requestId = Guid.NewGuid() };
        await Post(c, "/transferencias", transfer);
        await Post(c, "/transferencias", transfer);
        await Post(c, "/transferencias", transfer with { amountCents = 1 }, HttpStatusCode.Conflict);

        var filtered = await Read(c.GetAsync($"/lancamentos?{Period(today)}&q=Aluguel&status=pago"));
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());
        Assert.Equal(100_000, filtered.GetProperty("expenseCents").GetInt64());
        var summary = await Summary(c, today);
        Assert.Equal(250_000, summary.GetProperty("balanceCents").GetInt64());
        Assert.Equal(170_000, summary.GetProperty("projectedCents").GetInt64());
        Assert.Equal(300_000, summary.GetProperty("receivedCents").GetInt64());
        Assert.Equal(100_000, summary.GetProperty("paidCents").GetInt64());
        Assert.Equal(80_000, summary.GetProperty("payableCents").GetInt64());
        var balances = summary.GetProperty("wallets").EnumerateArray().ToDictionary(Id, w => w.GetProperty("balanceCents").GetInt64());
        Assert.Equal(220_000, balances[walletId]);
        Assert.Equal(30_000, balances[reserve]);

        await Post(c, route + "/estornar", new { version = Version(paid), requestId = Guid.NewGuid() });
        var undone = await Summary(c, today);
        Assert.Equal(350_000, undone.GetProperty("balanceCents").GetInt64());
        Assert.Equal(170_000, undone.GetProperty("projectedCents").GetInt64());
        Assert.Equal(0, undone.GetProperty("paidCents").GetInt64());
        var history = await Read(c.GetAsync(route + "/historico"));
        Assert.Equal(new[] { "criação", "pagamento", "estorno" },
            history.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
    }

    [Fact]
    public async Task CodigosDePagamentoFicamNaOcorrenciaEPermitemRegistrarPagamentoSeparado()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        using var other = await api.EntrarAsync(Gestor);
        const string boleto = "00191234546789012345767890123457116850000017940";
        const string pix = "00020126390014BR.GOV.BCB.PIX0117teste@example.org53039865406179.405802BR5917ENERGIA DE ENSAIO6009SAO PAULO62070503***63047758";
        var today = Today();
        var walletId = Id(await Wallet(c));
        var input = new
        {
            kind = "despesa", description = "Conta de energia fictícia", amountCents = 17940,
            dueDate = today, walletId, requestId = Guid.NewGuid(),
            paymentCodes = new { boleto, pix }
        };
        var entry = await Post(c, "/lancamentos", input);
        var path = $"/lancamentos/{Id(entry)}";
        var codesPath = path + "/codigos-pagamento";
        using var response = await c.GetAsync(codesPath);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var codes = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(boleto, codes.GetProperty("boleto").GetString());
        Assert.Equal(pix, codes.GetProperty("pix").GetString());
        await Read(other.GetAsync(codesPath), HttpStatusCode.NotFound);
        Assert.DoesNotContain("paymentCodes", entry.GetRawText());
        Assert.DoesNotContain(pix, (await Read(c.GetAsync($"/lancamentos?{Period(today)}"))).GetRawText());
        Assert.DoesNotContain(boleto, (await Read(c.GetAsync(path + "/historico"))).GetRawText());

        var updated = await Read(c.PutAsJsonAsync(path, new
        {
            input.kind, input.description, input.amountCents, input.dueDate, input.walletId,
            requestId = Guid.NewGuid(), scope = "one", version = Version(entry)
        }));
        Assert.Equal(boleto, (await Read(c.GetAsync(codesPath))).GetProperty("boleto").GetString());
        var paid = await Post(c, path + "/pagar", new { version = Version(updated), walletId, date = today, requestId = Guid.NewGuid() });
        Assert.Equal(today.ToString("yyyy-MM-dd"), paid.GetProperty("paidDate").GetString());
        Assert.Equal(JsonValueKind.Null, (await Read(c.GetAsync(codesPath))).GetProperty("boleto").ValueKind);
        var undone = await Post(c, path + "/estornar", new { version = Version(paid), requestId = Guid.NewGuid() });
        Assert.Equal(pix, (await Read(c.GetAsync(codesPath))).GetProperty("pix").GetString());
        await Read(c.PutAsJsonAsync(path, new
        {
            input.kind, input.description, input.amountCents, input.dueDate, input.walletId,
            requestId = Guid.NewGuid(), scope = "one", version = Version(undone), paymentCodes = new { }
        }));
        Assert.Equal(JsonValueKind.Null, (await Read(c.GetAsync(codesPath))).GetProperty("pix").ValueKind);

        await Post(c, "/lancamentos", input with
        {
            requestId = Guid.NewGuid(), paymentCodes = new { boleto = "9" + boleto[1..], pix }
        }, HttpStatusCode.BadRequest);
        await Post(c, "/lancamentos", input with
        {
            requestId = Guid.NewGuid(), paymentCodes = new { boleto, pix = pix.Replace("179.40", "180.40") }
        }, HttpStatusCode.BadRequest);
        const string utility = "838200000010794012345671890123456785901234567894";
        var recurring = await Post(c, "/lancamentos", new
        {
            description = "Energia mensal fictícia", input.kind, input.amountCents, input.dueDate, input.walletId,
            seriesKind = "recorrente", endDate = today.AddMonths(1), requestId = Guid.NewGuid(),
            paymentCodes = new { boleto = utility }
        });
        var monthAfter = await Read(c.GetAsync($"/lancamentos?{Period(today.AddMonths(1))}&q=Energia%20mensal"));
        var next = Assert.Single(monthAfter.GetProperty("items").EnumerateArray());
        Assert.Equal(utility, (await Read(c.GetAsync($"/lancamentos/{Id(recurring)}/codigos-pagamento")))
            .GetProperty("boleto").GetString());
        Assert.Equal(JsonValueKind.Null, (await Read(c.GetAsync($"/lancamentos/{Id(next)}/codigos-pagamento")))
            .GetProperty("boleto").ValueKind);
    }

    [Fact]
    public async Task SemAssociacaoNemOAdministradorPodeVerOuUsarOsRegistrosDoOutro()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(Dono);
        using var b = await api.EntrarAsync(Gestor);
        var walletId = Id(await Wallet(a, 55_000));
        var other = Id(await Wallet(b));
        var categoryId = Id(await Post(a, "/categorias", new { name = "Exclusiva", color = "#123456" }));
        var data = new { kind = "despesa", description = "Isolada", dueDate = Today(), amountCents = 123,
            ownerId = Dono, walletId, categoryId, requestId = Guid.NewGuid() };
        var item = await Post(a, "/lancamentos", data);
        var path = $"/lancamentos/{Id(item)}";
        foreach (var suffix in new[] { "", "/historico", "/serie" })
            await Read(b.GetAsync(path + suffix), HttpStatusCode.NotFound);
        foreach (var suffix in new[] { "/pagar", "/estornar", "/cancelar" })
            await Post(b, path + suffix, new { walletId, version = 1, requestId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        await Read(b.PutAsJsonAsync(path, data), HttpStatusCode.NotFound);
        await Post(b, "/lancamentos", data with { walletId = other }, HttpStatusCode.NotFound);
        await Post(b, "/lancamentos", new { data.kind, data.description, data.dueDate,
            data.amountCents, data.walletId, data.requestId }, HttpStatusCode.NotFound);
        await Post(b, "/transferencias", new { fromWalletId = other, toWalletId = walletId,
            amountCents = 5, date = Today(), requestId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        await Read(b.PutAsJsonAsync($"/categorias/{categoryId}", new { name = "Outra", color = "#123456", version = 1 }),
            HttpStatusCode.NotFound);
        var list = await Read(b.GetAsync($"/lancamentos?{Period(Today())}&q=Isolada&ownerId={Dono}"));
        Assert.Equal(0, list.GetProperty("total").GetInt32());
        var summary = await Summary(b, Today());
        Assert.Equal(0, summary.GetProperty("balanceCents").GetInt64());
        Assert.Equal(0, summary.GetProperty("payableCents").GetInt64());
        Assert.DoesNotContain("Isolada", summary.GetRawText());
        b.DefaultRequestHeaders.Add("X-Espaco", Dono.ToString());
        await Read(b.GetAsync(path), HttpStatusCode.Forbidden);

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Set<Entry>().Add(new Entry { OwnerId = Gestor, Kind = "receita", Description = "Relacionamento inválido",
            DueDate = Today(), AmountCents = 5, WalletId = other, CategoryId = categoryId });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task ParcelasHomonimasMantemContratoCentavosEDiaAncoraSemRecriarLiquidadas()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        var walletId = Id(await Wallet(c));
        var data = new { description = "Notebook", kind = "despesa", dueDate = "2024-01-31",
            amountCents = 120_000, seriesKind = "parcelada", count = 12, requestId = Guid.NewGuid() };
        var one = await Post(c, "/lancamentos", data);
        var repeated = await Post(c, "/lancamentos", data);
        Assert.Equal(Id(one), Id(repeated));
        var two = await Post(c, "/lancamentos", data with { amountCents = 10_000, count = 3, requestId = Guid.NewGuid() });
        var series = one.GetProperty("seriesId").GetGuid();
        Assert.NotEqual(series, two.GetProperty("seriesId").GetGuid());
        var money = new List<long>();
        var contract = new List<JsonElement>();
        for (var month = 1; month <= 12; month++)
        {
            var result = await Read(c.GetAsync($"/lancamentos?ano=2024&mes={month}"));
            foreach (var item in result.GetProperty("items").EnumerateArray())
            {
                Assert.Equal(new DateOnly(2024, month, DateTime.DaysInMonth(2024, month)).ToString("yyyy-MM-dd"),
                    item.GetProperty("dueDate").GetString());
                if (item.GetProperty("seriesId").GetGuid() == series) contract.Add(item);
                else money.Add(item.GetProperty("amountCents").GetInt64());
            }
        }
        Assert.Equal(new long[] { 3334, 3333, 3333 }, money);
        Assert.Equal(120_000, contract.Sum(e => e.GetProperty("amountCents").GetInt64()));
        Assert.All(contract, e => Assert.Equal(10_000, e.GetProperty("amountCents").GetInt64()));
        await Read(c.PutAsJsonAsync($"/lancamentos/{Id(contract[1])}", new
        {
            kind = "despesa", description = "Notebook novo", amountCents = 10_000, dueDate = "2024-02-29",
            version = 1, scope = "future", requestId = Guid.NewGuid()
        }));
        var march = await Read(c.GetAsync($"/lancamentos/{Id(contract[2])}"));
        Assert.Equal("2024-03-31", march.GetProperty("dueDate").GetString());
        var paid = await Post(c, $"/lancamentos/{Id(contract[6])}/pagar",
            new { version = 2, walletId, date = "2024-07-31", requestId = Guid.NewGuid() });
        var preview = await Read(c.GetAsync($"/lancamentos/{Id(contract[4])}/serie"));
        Assert.Equal(7, preview.GetProperty("futureCount").GetInt32());
        Assert.Equal(110_000, preview.GetProperty("remainingCents").GetInt64());
        var update = new { kind = "despesa", description = "Notebook A", amountCents = 10_000, dueDate = "2024-05-31",
            version = 2, scope = "future", requestId = Guid.NewGuid() };
        await Read(c.PutAsJsonAsync($"/lancamentos/{Id(contract[4])}", update));
        await Read(c.PutAsJsonAsync($"/lancamentos/{Id(contract[4])}", update with { requestId = Guid.NewGuid() }),
            HttpStatusCode.Conflict);
        Assert.Equal(Version(paid), Version(await Read(c.GetAsync($"/lancamentos/{Id(paid)}"))));
        Assert.Equal("Notebook", (await Read(c.GetAsync($"/lancamentos/{Id(two)}"))).GetProperty("description").GetString());
        var annual = (await Summary(c, new DateOnly(2024, 1, 1))).GetProperty("annual");
        Assert.Equal(130_000, annual.EnumerateArray().Sum(x => x.GetProperty("expenseCents").GetInt64()));
    }

    [Fact]
    public async Task SaldoNegativoIndependeDaOrdemDasConsultasEPendenciasEntramUmaUnicaVez()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        await Wallet(c, -20_000);
        var today = Today();
        foreach (var month in new[] { 2, 1, 2, 3, 0 })
        {
            var summary = await Summary(c, today.AddMonths(month));
            Assert.Equal(-20_000, summary.GetProperty("projectedCents").GetInt64());
            Assert.Equal(0, summary.GetProperty("receivedCents").GetInt64());
        }
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(db.Set<Entry>());
        await Post(c, "/lancamentos", new { description = "Vencida", kind = "despesa", amountCents = 500,
            dueDate = today.AddMonths(-1), requestId = Guid.NewGuid() });
        var current = await Summary(c, today);
        Assert.Equal(-20_500, current.GetProperty("projectedCents").GetInt64());
        Assert.Equal(500, current.GetProperty("overdueCents").GetInt64());
        Assert.Equal(0, current.GetProperty("payableCents").GetInt64());
    }

    [Fact]
    public async Task ValorRecebidoPodeMudarSoNoMesOuTambemNosProximos()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        var walletId = Id(await Wallet(c));
        var today = Today();
        var start = new DateOnly(today.Year, today.Month, 1);
        Task<JsonElement> Income(string description, string? seriesKind) => Post(c, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), kind = "receita", description, amountCents = 100_000, dueDate = start, walletId, seriesKind
        });
        async Task<JsonElement> Entry(string description, int offset) => Assert.Single((await Read(c.GetAsync(
            $"/lancamentos?{Period(start.AddMonths(offset))}&q={description}"))).GetProperty("items").EnumerateArray());
        static long Cents(JsonElement item) => item.GetProperty("amountCents").GetInt64();
        object Receive(JsonElement item, long? amountCents, string scope = "one") => new
        {
            version = Version(item), walletId, date = today, requestId = Guid.NewGuid(), amountCents, scope
        };

        // Desconto por falta: só este mês.
        var first = await Income("Salario", "recorrente");
        Assert.Equal(90_000, Cents(await Post(c, $"/lancamentos/{Id(first)}/pagar", Receive(first, 90_000))));
        Assert.Equal(100_000, Cents(await Entry("Salario", 1)));
        Assert.Equal(90_000, (await Summary(c, today)).GetProperty("balanceCents").GetInt64());

        // Aumento: este, os próximos e os que ainda serão gerados. O já recebido não muda.
        var second = await Entry("Salario", 1);
        await Post(c, $"/lancamentos/{Id(second)}/pagar", Receive(second, 120_000, "future"));
        Assert.Equal(90_000, Cents(await Entry("Salario", 0)));
        Assert.Equal(120_000, Cents(await Entry("Salario", 1)));
        Assert.Equal(120_000, Cents(await Entry("Salario", 5)));
        await Post(c, "/recorrencias/gerar", new { through = start.AddMonths(20), requestId = Guid.NewGuid() });
        Assert.Equal(120_000, Cents(await Entry("Salario", 18)));
        Assert.Equal(210_000, (await Summary(c, today)).GetProperty("balanceCents").GetInt64());

        // Extra avulso, para mais. Sem série, não há próximos para atualizar.
        var extra = await Income("Extra", null);
        await Post(c, $"/lancamentos/{Id(extra)}/pagar", Receive(extra, 130_000, "future"), HttpStatusCode.BadRequest);
        foreach (var invalid in new long[] { 0, -1, 10_000_000_000 })
            await Post(c, $"/lancamentos/{Id(extra)}/pagar", Receive(extra, invalid), HttpStatusCode.BadRequest);
        var received = await Post(c, $"/lancamentos/{Id(extra)}/pagar", Receive(extra, 130_000));
        Assert.Equal(340_000, (await Summary(c, today)).GetProperty("balanceCents").GetInt64());

        // Desfazer devolve exatamente o que entrou.
        await Post(c, $"/lancamentos/{Id(extra)}/estornar", new { version = Version(received), requestId = Guid.NewGuid() });
        Assert.Equal(210_000, (await Summary(c, today)).GetProperty("balanceCents").GetInt64());
    }

    [Fact]
    public async Task ReceitaNoUltimoDiaAcompanhaCadaMesEPodeSerRecebidaAntes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        var walletId = Id(await Wallet(c, 1_000));
        object Salary(string dueDate, int anchorDay, string seriesKind = "recorrente") => new
        {
            requestId = Guid.NewGuid(), kind = "receita", description = "Salário", amountCents = 500_000,
            dueDate, walletId, seriesKind, anchorDay, count = seriesKind == "parcelada" ? 2 : (int?)null
        };
        // Começa em fevereiro, o caso em que o dia 28 não pode virar a regra.
        var first = await Post(c, "/lancamentos", Salary("2025-02-28", 31));
        async Task<string?> Due(int year, int month) =>
            Assert.Single((await Read(c.GetAsync($"/lancamentos?ano={year}&mes={month}"))).GetProperty("items").EnumerateArray())
                .GetProperty("dueDate").GetString();
        Assert.Equal("2025-02-28", await Due(2025, 2));
        Assert.Equal("2025-03-31", await Due(2025, 3));
        Assert.Equal("2025-04-30", await Due(2025, 4));
        Assert.Equal(1, first.GetProperty("installment").GetInt32());

        // Ampliar depois mantém o último dia.
        var today = Today();
        await Post(c, $"/lancamentos/{Id(first)}/pagar", new { version = 1, walletId, date = "2025-02-20", requestId = Guid.NewGuid() });
        await Post(c, "/recorrencias/gerar", new { through = today.AddMonths(30), requestId = Guid.NewGuid() });
        for (var month = new DateOnly(today.Year, today.Month, 1).AddMonths(14); month < today.AddMonths(28); month = month.AddMonths(1))
            Assert.Equal(month.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd"), await Due(month.Year, month.Month));
        // O adiantamento entra uma vez, na data em que o dinheiro caiu.
        var february = await Read(c.GetAsync("/financeiro/resumo?ano=2025&mes=2"));
        Assert.Equal(500_000, february.GetProperty("receivedCents").GetInt64());
        Assert.Equal(0, february.GetProperty("receivableCents").GetInt64());
        Assert.Equal(501_000, february.GetProperty("balanceCents").GetInt64());

        foreach (var invalid in new[] { Salary("2025-02-27", 31), Salary("2025-03-30", 31), Salary("2025-03-31", 32),
            Salary("2025-03-31", 31, "parcelada") })
            await Post(c, "/lancamentos", invalid, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RecorrenciaSemFimPodeSerAmpliadaUmaVezETerminadaPreservandoOPassado()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var c = await api.EntrarAsync(Comum);
        var start = new DateOnly(Today().Year, 12, 31);
        var first = await Post(c, "/lancamentos", new { description = "Mensal", kind = "despesa", amountCents = 500,
            dueDate = start, seriesKind = "recorrente", requestId = Guid.NewGuid() });
        var request = new { through = start.AddYears(2), requestId = Guid.NewGuid() };
        var generated = await Post(c, "/recorrencias/gerar", request);
        Assert.Equal(12, generated.GetProperty("generated").GetInt32());
        var repeated = await Post(c, "/recorrencias/gerar", request with { requestId = Guid.NewGuid() });
        Assert.Equal(0, repeated.GetProperty("generated").GetInt32());
        var february = await Read(c.GetAsync($"/lancamentos?{Period(start.AddMonths(2))}"));
        var item = Assert.Single(february.GetProperty("items").EnumerateArray());
        await Post(c, $"/lancamentos/{Id(item)}/cancelar", new { version = 1, scope = "future", requestId = Guid.NewGuid() });
        var future = await Post(c, "/recorrencias/gerar", request with { through = start.AddYears(3), requestId = Guid.NewGuid() });
        Assert.Equal(0, future.GetProperty("generated").GetInt32());
        var preview = await Read(c.GetAsync($"/lancamentos/{Id(first)}/serie"));
        Assert.Equal(2, preview.GetProperty("pendingCount").GetInt32());
    }
}
