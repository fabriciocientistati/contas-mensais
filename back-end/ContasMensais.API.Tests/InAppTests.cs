using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Planning;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;
using static System.Net.HttpStatusCode;

namespace ContasMensais.API.Tests;

public sealed class InAppTests
{
    private const string Inbox = "/notificacoes";
    private const string Feed = Inbox + "?tab=activity";
    private const string Summary = Inbox + "/resumo";
    private const string Mark = Inbox + "/lidas";
    private const string Settings = Inbox + "/preferencias";

    private static Task<JsonElement> Get(HttpClient c, string path) => c.GetFromJsonAsync<JsonElement>(path);
    private static async Task<JsonElement> Post(HttpClient c, string path, object body)
    {
        using var response = await c.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();
    private static int Number(JsonElement e, string property) => e.GetProperty(property).GetInt32();
    private static JsonElement Activities(JsonElement feed) => feed.GetProperty("activities");
    private static Task<JsonElement> Expense(HttpClient c, DateOnly due, int cents = 100, string name = "Luz") =>
        Post(c, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), description = name, kind = "despesa", amountCents = cents, dueDate = due
        });
    private static async Task<Guid> Wallet(HttpClient c) =>
        Id(await Post(c, "/carteiras", new { name = "Banco", kind = "banco", openingCents = 10000, openingDate = "2000-01-01" }));
    private static async Task<DateOnly> Today(HttpClient c) =>
        DateOnly.Parse((await Get(c, Summary)).GetProperty("today").GetString()!);

    private static async Task Share(HttpClient owner, HttpClient member, Guid space, Guid user, string role)
    {
        var invitation = await Post(owner, "/familia", new { espacoId = space, email = Email(user), role });
        var codigo = invitation.GetProperty("codigo").GetString();
        Assert.Equal(NoContent, (await member.PostAsJsonAsync("/familia/aceitar", new { codigo })).StatusCode);
        member.DefaultRequestHeaders.Add("X-Espaco", space.ToString());
    }

    [Fact]
    public async Task PagamentoNaCasaEUnicoIdentificadoEProtegidoAposRevogacao()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var partner = await api.EntrarAsync(Comum);
        using var outside = await api.EntrarAsync(Gestor);
        var today = await Today(owner);
        var personal = await Expense(owner, today, name: "Pessoal");
        var personalActivity = Id(Activities(await Get(owner, Feed))[0]);
        var house = (await Post(owner, "/espacos", new { nome = "Nossa casa" })).GetProperty("ownerId").GetGuid();
        await Share(owner, partner, house, Comum, "editor");
        owner.DefaultRequestHeaders.Add("X-Espaco", house.ToString());
        outside.DefaultRequestHeaders.Add("X-Espaco", house.ToString());
        Assert.Equal(Forbidden, (await outside.GetAsync(Summary)).StatusCode);
        Assert.Equal(Forbidden, (await outside.GetAsync(Feed)).StatusCode);

        var walletId = await Wallet(owner);
        var bill = await Expense(owner, today.AddDays(-1));
        var list = await Get(partner, Inbox);
        Assert.Equal(1, Number(list, "unread"));
        Assert.Equal(1, Number(list, "overdue"));
        Assert.Equal(Id(bill), Id(Assert.Single(list.GetProperty("agenda").EnumerateArray())));
        Assert.DoesNotContain(Id(personal).ToString(), list.GetRawText());
        Assert.DoesNotContain("Pessoal", (await Get(partner, Feed)).GetRawText());
        Assert.Equal(NotFound, (await partner.PostAsJsonAsync(Mark, new { ids = new[] { personalActivity } })).StatusCode);
        var pay = new { version = 1, walletId, date = today, requestId = Guid.NewGuid() };
        var path = $"/lancamentos/{Id(bill)}/pagar";
        await Post(partner, path, pay);
        await Post(partner, path, pay);
        Assert.Equal(Conflict, (await owner.PostAsJsonAsync(path, pay with { requestId = Guid.NewGuid() })).StatusCode);
        var updated = await Get(owner, Feed);
        Assert.Equal(1, Number(updated, "unread"));
        Assert.Equal(2, Number(updated, "total"));
        Assert.Equal(0, Number(updated, "overdue"));
        Assert.Equal(0, Number(await Get(owner, Inbox), "total"));
        var paid = Activities(updated)[0];
        Assert.False(paid.GetProperty("mine").GetBoolean());
        Assert.False(paid.GetProperty("read").GetBoolean());
        Assert.Equal("Administrador", paid.GetProperty("actorName").GetString());
        Assert.Equal("pagamento", paid.GetProperty("action").GetString());
        Assert.Equal(Id(bill), paid.GetProperty("entryId").GetGuid());
        Assert.Equal(DateTimeKind.Utc, paid.GetProperty("recordedAt").GetDateTime().Kind);
        Assert.DoesNotContain(Email(Comum), updated.GetRawText());
        var mine = Activities(await Get(partner, Feed + "&filter=paid"))[0];
        Assert.True(mine.GetProperty("mine").GetBoolean());
        Assert.True(mine.GetProperty("read").GetBoolean());

        var membership = Id((await Get(owner, $"/familia?espacoId={house}"))[0]);
        Assert.Equal(NoContent, (await owner.DeleteAsync($"/familia/{membership}")).StatusCode);
        Assert.Equal(Forbidden, (await partner.GetAsync(Inbox)).StatusCode);
        Assert.Equal(Forbidden, (await partner.PostAsJsonAsync(Mark, new { ids = new[] { Id(paid) } })).StatusCode);
        Assert.Equal(Forbidden, (await partner.GetAsync(Summary)).StatusCode);
    }

    [Fact]
    public async Task LeituraIndividualInclusiveLeitorEComLimiteDoMomentoEmQueAbriuALista()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var reader = await api.EntrarAsync(Comum);
        using var editor = await api.EntrarAsync(Gestor);
        await Share(owner, reader, Dono, Comum, "leitor");
        await Share(owner, editor, Dono, Gestor, "editor");
        var today = await Today(owner);
        var first = await Expense(owner, today);
        await Expense(owner, today);
        var list = await Get(reader, Feed + "&filter=unread");
        Assert.Equal(2, Number(list, "total"));
        var id = Id(Activities(list)[0]);
        var mark = new { ids = new[] { id, id } };
        Assert.Equal(NoContent, (await reader.PostAsJsonAsync(Mark, mark)).StatusCode);
        Assert.Equal(NoContent, (await reader.PostAsJsonAsync(Mark, mark)).StatusCode);
        var after = await Get(reader, Summary);
        Assert.Equal(1, Number(after, "unread"));
        Assert.NotEqual(list.GetProperty("stamp").GetString(), after.GetProperty("stamp").GetString());
        var next = await Expense(owner, today);
        var all = new { all = true, through = list.GetProperty("asOf").GetString() };
        Assert.Equal(NoContent, (await reader.PostAsJsonAsync(Mark, all)).StatusCode);
        Assert.Equal(NoContent, (await reader.PostAsJsonAsync(Mark, all)).StatusCode);
        var unread = await Get(reader, Feed + "&filter=unread");
        Assert.Equal(1, Number(unread, "total"));
        Assert.Equal(Id(next), Activities(unread)[0].GetProperty("entryId").GetGuid());
        Assert.Equal(3, Number(await Get(editor, Summary), "unread"));
        Assert.Equal(0, Number(await Get(owner, Summary), "unread"));
        Assert.Equal(Forbidden, (await reader.PostAsJsonAsync($"/lancamentos/{Id(first)}/pagar",
            new { version = 1, requestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(BadRequest, (await reader.PostAsJsonAsync(Mark, new { all = true })).StatusCode);
        Assert.Equal(BadRequest, (await reader.PostAsJsonAsync(Mark, new { all = true, through = DateTime.UtcNow.AddDays(1) })).StatusCode);
        Assert.Equal(BadRequest, (await reader.PostAsJsonAsync(Mark, new { ids = Array.Empty<Guid>() })).StatusCode);
    }

    [Fact]
    public async Task SinoAgrupaComprasPorCartaoEVencimentoAntesDePaginar()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        var today = await Today(owner);
        var wallet = await Wallet(owner);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var card = new Card { OwnerId = Dono, WalletId = wallet, Name = "Cartão da casa", LimitCents = 10000,
            DueDay = 10, ClosingDay = 3 };
        Entry Purchase(DateOnly due, long cents) => new()
        {
            OwnerId = Dono, Description = "Compra individual", Kind = "despesa", CardId = card.Id,
            DueDate = due, AmountCents = cents
        };
        var paid = Purchase(today.AddDays(3), 20000);
        paid.PaidDate = today;
        db.Add(card);
        db.AddRange(Purchase(today.AddDays(3), 100), Purchase(today.AddDays(3), 200),
            Purchase(today.AddDays(4), 400), paid);
        await db.SaveChangesAsync();
        await Expense(owner, today.AddDays(3), 500);

        var summary = await Get(owner, Summary);
        Assert.Equal(3, Number(summary, "upcoming"));
        Assert.Equal(2, Number(summary, "scheduled"));
        var page = await Get(owner, Inbox + "?filter=soon&pageSize=2");
        Assert.Equal(3, Number(page, "total"));
        Assert.Equal(1200, Number(page, "upcomingCents"));
        var invoice = Assert.Single(page.GetProperty("agenda").EnumerateArray(), r => r.GetProperty("invoice").GetBoolean());
        Assert.Equal(card.Id, Id(invoice));
        Assert.Equal(card.Name, invoice.GetProperty("description").GetString());
        Assert.Equal(300, Number(invoice, "amountCents"));
        var next = await Get(owner, Inbox + "?filter=soon&pageSize=2&page=2");
        Assert.Equal(400, Number(Assert.Single(next.GetProperty("agenda").EnumerateArray()), "amountCents"));
        var overview = (await Get(owner, "/financeiro/agenda-pagamentos")).GetProperty("nextWeek");
        Assert.Equal(Number(page, "total"), Number(overview, "count"));
        Assert.Equal(Number(page, "upcomingCents"), Number(overview, "amountCents"));

        var date = today.AddDays(3);
        var ledger = $"/lancamentos?ano={date.Year}&mes={date.Month}&status=aberto&dueDate={date:yyyy-MM-dd}";
        var grouped = await Get(owner, ledger + "&grouped=true&pageSize=1");
        Assert.Equal(2, Number(grouped, "groupCount"));
        Assert.Equal(3, Number(grouped, "total"));
        Assert.Equal(800, Number(grouped, "expenseCents"));
        var secondPage = await Get(owner, ledger + "&grouped=true&pageSize=1&page=2");
        var header = Assert.Single(new[] { grouped, secondPage }.SelectMany(p => p.GetProperty("rows").EnumerateArray()),
            r => r.GetProperty("invoice").GetBoolean());
        Assert.Equal(2, Number(header, "count"));
        Assert.Equal(300, Number(header, "amountCents"));
        var details = await Get(owner, ledger + "&cardId=" + card.Id);
        Assert.Equal(2, details.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AgendaSemCortePorMesComSomasExatasEPrazoIndividual()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var reader = await api.EntrarAsync(Comum);
        await Share(owner, reader, Dono, Comum, "leitor");
        var today = await Today(owner);
        var original = (await Get(reader, Summary)).GetProperty("stamp").GetString();
        await Post(owner, "/lancamentos", new
        {
            kind = "receita", description = "Renda", dueDate = today, amountCents = 300000, requestId = Guid.NewGuid()
        });
        var incomeOnly = await Get(reader, Summary);
        Assert.NotEqual(original, incomeOnly.GetProperty("stamp").GetString());
        Assert.Equal(0, Number(incomeOnly, "dueToday"));
        Assert.Equal(0, Number(incomeOnly, "unread"));
        var pref = new { created = false, paid = true, changes = true, daysBefore = 1, version = 0 };
        Assert.Equal(BadRequest, (await reader.PutAsJsonAsync(Settings, pref with { daysBefore = 31 })).StatusCode);
        Assert.Equal(NoContent, (await reader.PutAsJsonAsync(Settings, pref)).StatusCode);
        Assert.Equal(Conflict, (await reader.PutAsJsonAsync(Settings, pref)).StatusCode);
        await Expense(owner, today.AddDays(-50), 123);
        await Expense(owner, today, 234);
        await Expense(owner, today.AddDays(1), 345);
        await Expense(owner, today.AddDays(7), 456);
        await Expense(owner, today.AddDays(40), 567);
        var list = await Get(reader, Inbox + "?page=2&pageSize=2");
        Assert.Equal(5, Number(list, "total"));
        Assert.Equal(2, list.GetProperty("agenda").GetArrayLength());
        Assert.Equal(123, Number(list, "overdueCents"));
        Assert.Equal(234, Number(list, "dueTodayCents"));
        Assert.Equal(345, Number(list, "upcomingCents"));
        Assert.Equal(1, Number(list, "upcoming"));
        Assert.Equal(801, Number(await Get(owner, Inbox), "upcomingCents"));
        Assert.Equal(0, Number(list, "unread"));
        Assert.Equal(5, Number(await Get(reader, Feed), "total"));
        Assert.Equal(3, Number(await Get(reader, Inbox + "?filter=upcoming"), "total"));
        foreach (var filter in new[] { "overdue", "today", "soon" })
            Assert.Equal(1, Number(await Get(reader, Inbox + "?filter=" + filter), "total"));
        Assert.Equal(NoContent, (await reader.PutAsJsonAsync(Settings,
            pref with { created = true, daysBefore = 0, version = 1 })).StatusCode);
        var newlyAdded = await Expense(owner, today);
        var active = await Get(reader, Feed + "&filter=unread");
        Assert.Equal(0, Number(active, "upcoming"));
        Assert.Equal(1, Number(active, "total"));
        Assert.Equal(Id(newlyAdded), Activities(active)[0].GetProperty("entryId").GetGuid());
        reader.DefaultRequestHeaders.Remove("X-Espaco");
        Assert.Equal(0, Number((await Get(reader, Summary)).GetProperty("preferences"), "version"));
        foreach (var query in new[] { "?filter=paid", "?tab=summary", "?tab=activity&filter=soon", "?pageSize=0", "?page=-1" })
            Assert.Equal(BadRequest, (await owner.GetAsync(Inbox + query)).StatusCode);
    }

    [Fact]
    public async Task ParcelamentoAgrupadoEHistoricoDeEdicaoEstornoECancelamento()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        var today = await Today(owner);
        var walletId = await Wallet(owner);
        var data = new { description = "Mesa", kind = "despesa", dueDate = today, amountCents = 10001,
            seriesKind = "parcelada", count = 12, requestId = Guid.NewGuid() };
        var item = await Post(owner, "/lancamentos", data);
        await Post(owner, "/lancamentos", data);
        var created = Assert.Single(Activities(await Get(owner, Feed + "&filter=created")).EnumerateArray());
        Assert.Equal(12, Number(created, "count"));
        Assert.Equal(10001, Number(created, "amountCents"));
        Assert.Equal(Id(item), created.GetProperty("entryId").GetGuid());
        Assert.Equal(12, Number(await Get(owner, Inbox), "total"));
        var path = $"/lancamentos/{Id(item)}";
        Assert.Equal(OK, (await owner.PutAsJsonAsync(path, new
        {
            description = "Mesa nova", kind = "despesa", dueDate = today, amountCents = 900,
            version = 1, scope = "future", requestId = Guid.NewGuid()
        })).StatusCode);
        await Post(owner, path + "/pagar", new { version = 2, walletId, requestId = Guid.NewGuid() });
        await Post(owner, path + "/estornar", new { version = 3, requestId = Guid.NewGuid() });
        Assert.Equal(12, Number(await Get(owner, Inbox), "total"));
        await Post(owner, path + "/cancelar", new { version = 4, scope = "future", requestId = Guid.NewGuid() });
        Assert.Equal(0, Number(await Get(owner, Inbox), "total"));
        var events = Activities(await Get(owner, Feed + "&filter=changes"));
        Assert.Equal(new[] { "cancelamento", "estorno", "edição" },
            events.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
        Assert.Equal(12, Number(events[0], "count"));
        Assert.Equal("Mesa", Activities(await Get(owner, Feed + "&filter=created"))[0].GetProperty("description").GetString());
    }

    [Fact]
    public async Task ComprasParceladasFaturaEImportacaoGeramResumosUnicos()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        var walletId = await Wallet(owner);
        var categoryId = Id(await Post(owner, "/categorias", new { name = "Casa", color = "#006633" }));
        var card = Id(await Post(owner, "/cartoes", new
        {
            name = "Principal", limitCents = 50000, closingDay = 10, dueDay = 15, walletId, requestId = Guid.NewGuid()
        }));
        foreach (var description in new[] { "Mesa", "Sofá" })
            await Post(owner, $"/cartoes/{card}/compras", new
            {
                requestId = Guid.NewGuid(), description, categoryId, purchaseDate = "2025-01-05", amountCents = 10000, count = 3
            });
        var purchases = await Get(owner, Feed);
        Assert.Equal(2, Number(purchases, "total"));
        Assert.All(Activities(purchases).EnumerateArray(), item => Assert.Equal(3, Number(item, "count")));
        var pay = new { requestId = Guid.NewGuid(), date = "2025-01-15", version = 3, walletId };
        await Post(owner, $"/cartoes/{card}/faturas/2025-01-15/pagar", pay);
        var paid = Assert.Single(Activities(await Get(owner, Feed + "&filter=paid")).EnumerateArray());
        Assert.Equal(6668, Number(paid, "amountCents"));
        Assert.Equal(2, Number(paid, "count"));
        Assert.Equal("Fatura do cartão", paid.GetProperty("description").GetString());
        Assert.Equal(2, Number(await Get(owner, Inbox), "total"));

        const string content = "data;tipo;descricao;valor;categoria;conta;liquidacao\n" +
            "05/01/2025;despesa;Água;10,51;;;\n06/01/2025;despesa;Luz;20,52;;;\n";
        var preview = await Post(owner, "/importacao/previa", new { content, walletId, categoryId });
        Assert.Equal(3, Number(await Get(owner, Feed), "total"));
        var previewId = preview.GetProperty("previewId").GetString();
        var confirm = new { content, walletId, categoryId, previewId, requestId = Guid.NewGuid() };
        await Post(owner, "/importacao/confirmar", confirm);
        await Post(owner, "/importacao/confirmar", confirm);
        var imported = await Get(owner, Feed + "&filter=created");
        Assert.Equal(3, Number(imported, "total"));
        Assert.Equal("importação", Activities(imported)[0].GetProperty("action").GetString());
        Assert.Equal(3103, Number(Activities(imported)[0], "amountCents"));
        Assert.Equal(2, Number(Activities(imported)[0], "count"));
    }
}
