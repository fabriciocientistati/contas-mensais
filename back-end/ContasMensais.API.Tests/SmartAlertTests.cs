using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Jobs;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;

namespace ContasMensais.API.Tests;

public sealed class SmartAlertTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 13, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Outbox : HttpMessageHandler, IHttpClientFactory
    {
        public int Sent { get; private set; }
        public bool Fails { get; set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent++;
            return Task.FromResult(new HttpResponseMessage(Fails
                ? System.Net.HttpStatusCode.InternalServerError : System.Net.HttpStatusCode.Created));
        }
    }

    private static Entry Expense(Guid owner, string name, long cents, DateOnly due, Guid? category = null) => new()
    {
        OwnerId = owner, Description = name, Kind = "despesa", AmountCents = cents, DueDate = due, CategoryId = category
    };

    private static void AddUser(AppDbContext db, Guid user)
    {
        db.Profiles.Add(new AccessProfile { UserId = user });
        db.FinancialSpaces.Add(FinancialSpace.Personal(user));
    }

    private static Wallet Account(Guid owner, long cents) => new()
    {
        OwnerId = owner, Name = "Banco", Kind = "banco", OpeningCents = cents, OpeningDate = new(2026, 1, 1)
    };

    [Fact]
    public async Task AvisaUmaVezPorLimiteAumentoESaldoNegativoSemExporDetalhes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        AddUser(db, Dono);
        AddUser(db, Comum);
        var food = new Category { OwnerId = Dono, Name = "Alimentos teste", Color = "#106040" };
        var fun = new Category { OwnerId = Dono, Name = "Passeio teste", Color = "#106040" };
        var budget = new Budget { OwnerId = Dono, CategoryId = food.Id, Month = new(2026, 12, 1), LimitCents = 10_000 };
        db.AddRange(food, fun, Account(Dono, 40_000), budget,
            new Budget { OwnerId = Dono, CategoryId = fun.Id, Month = new(2026, 12, 1), LimitCents = 10_000 });
        // Mercado em 80% exatos. Passeio fica um centavo antes.
        db.AddRange(Expense(Dono, "Feira", 8_000, new(2026, 12, 20), food.Id),
            Expense(Dono, "Cinema", 7_999, new(2026, 12, 21), fun.Id),
            Expense(Dono, "Streaming", 1_000, new(2026, 10, 5)), Expense(Dono, "Streaming", 1_000, new(2026, 11, 5)),
            Expense(Dono, "Streaming", 1_500, new(2026, 12, 5)));
        await db.SaveChangesAsync();

        var first = (await SmartAlerts.Build(db, Dono, Today, SmartAlerts.Kinds, default))!;
        var payload = JsonDocument.Parse(first.Payload).RootElement;
        Assert.Equal("alertas", payload.GetProperty("tag").GetString());
        Assert.Equal("Meu espaço: um limite do mês passou de 80% e uma conta ficou mais cara.",
            payload.GetProperty("body").GetString());
        Assert.Null(await SmartAlerts.Build(db, Comum, Today, SmartAlerts.Kinds, default));
        db.AddRange(first.Deliveries);
        await db.SaveChangesAsync();
        Assert.Null(await SmartAlerts.Build(db, Dono, Today.AddDays(1), SmartAlerts.Kinds, default));

        // Atingir o limite é outro aviso. A conta futura derruba o saldo dentro dos 30 dias.
        var bill = Expense(Dono, "Conserto", 90_000, new(2027, 1, 10));
        db.AddRange(bill, Expense(Dono, "Mercado", 2_000, new(2026, 12, 22), food.Id));
        await db.SaveChangesAsync();
        var second = (await SmartAlerts.Build(db, Dono, Today.AddDays(1), SmartAlerts.Kinds, default))!;
        Assert.Equal("Meu espaço: um limite do mês foi atingido e o saldo previsto fica negativo em 10/01.",
            JsonDocument.Parse(second.Payload).RootElement.GetProperty("body").GetString());
        db.AddRange(second.Deliveries);
        await db.SaveChangesAsync();

        // Quando o saldo melhora, o registro sai e uma nova queda volta a avisar.
        bill.Cancelled = true;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Null(await SmartAlerts.Build(db, Dono, Today.AddDays(2), SmartAlerts.Kinds, default));
        db.Add(Expense(Dono, "Pneus", 90_000, new(2027, 1, 12)));
        await db.SaveChangesAsync();
        Assert.Null(await SmartAlerts.Build(db, Dono, Today.AddDays(3), [SmartAlerts.Limit], default));
        Assert.Contains("negativo em 12/01",
            (await SmartAlerts.Build(db, Dono, Today.AddDays(3), SmartAlerts.Kinds, default))!.Payload);
    }

    [Fact]
    public async Task EnviaDepoisDasOitoUmaVezPorDiaETentaDeNovoSeNaoEntregar()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        AddUser(db, Dono);
        var keys = WebPush.VapidHelper.GenerateVapidKeys();
        db.AddRange(Account(Dono, 1_000), Expense(Dono, "Conta", 9_000, new(2026, 12, 28)), new PushDevice
        {
            UserId = Dono, Endpoint = "https://fcm.googleapis.com/fcm/send/teste", P256dh = keys.PublicKey,
            Auth = "AAAAAAAAAAAAAAAAAAAAAA"
        });
        await db.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebPush:Subject"] = "mailto:contato@example.invalid",
            ["WebPush:PublicKey"] = keys.PublicKey, ["WebPush:PrivateKey"] = keys.PrivateKey
        }).Build();
        var clock = new Clock { Now = new(2026, 12, 15, 11, 59, 0, TimeSpan.Zero) };
        using var push = new Outbox { Fails = true };
        var job = new WebPushJob(api.Services.GetRequiredService<IServiceScopeFactory>(), clock, push, configuration,
            NullLogger<WebPushJob>.Instance);
        await job.Check(db, default); // 7h59 em Cuiabá
        Assert.Equal(0, push.Sent);
        clock.Now = clock.Now.AddMinutes(1);
        await job.Check(db, default);
        await job.Check(db, default);
        Assert.Equal(1, push.Sent);
        push.Fails = false;
        clock.Now = clock.Now.AddDays(1);
        await job.Check(db, default);
        await job.Check(db, default);
        Assert.Equal(2, push.Sent);
        clock.Now = clock.Now.AddDays(1);
        await job.Check(db, default);
        Assert.Equal(2, push.Sent);
    }

    [Fact]
    public async Task PreferenciasNascemLigadasESobrevivemAoAplicativoAnterior()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(Dono);
        async Task<string[]> Alerts() => (await client.GetFromJsonAsync<JsonElement>("/avisos-vencimento"))
            .GetProperty("alerts").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(SmartAlerts.Kinds, await Alerts());
        (await client.PutAsJsonAsync("/avisos-vencimento",
            new { offsets = new[] { 7, 0 }, inApp = true, version = 0, alerts = new[] { "aumento" } })).EnsureSuccessStatusCode();
        Assert.Equal(["aumento"], await Alerts());
        (await client.PutAsJsonAsync("/avisos-vencimento",
            new { offsets = new[] { 3 }, inApp = false, version = 1 })).EnsureSuccessStatusCode();
        Assert.Equal(["aumento"], await Alerts());
        var saved = await client.GetFromJsonAsync<JsonElement>("/avisos-vencimento");
        Assert.Equal(3, Assert.Single(saved.GetProperty("offsets").EnumerateArray()).GetInt32());
        using var invalid = await client.PutAsJsonAsync("/avisos-vencimento",
            new { offsets = new[] { 3 }, inApp = false, version = 2, alerts = new[] { "outro" } });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public void IncrementoCriaSomenteATabelaDeAvisos()
    {
        var sql = Schema.Generate("postgresql", "alertas");
        Assert.Equal(1, sql.Split("CREATE TABLE").Length - 1);
        Assert.Contains("\"AlertDeliveries\"", sql);
        Assert.DoesNotContain("DROP", sql);
        Assert.DoesNotContain("ALTER", sql);
    }
}
