using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Jobs;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using ContasMensais.API.Planning;
using ContasMensais.API.Services;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;

namespace ContasMensais.API.Tests;

public sealed class MailDispatcherTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Outbox : IGmailSender
    {
        public bool Enabled { get; set; } = true;
        public bool Configured { get; set; } = true;
        public MailResult Result { get; set; } = new(true, "accepted");
        public List<(string To, string Text, string Html, string Key)> Messages { get; } = [];
        public Func<Task>? BeforeReturn { get; set; }
        public Task<MailResult> ProbeAsync(CancellationToken ct) => throw new NotSupportedException();
        public async Task<MailResult> SendAsync(string to, string subject, string text, string html,
            string messageId, CancellationToken ct)
        {
            Messages.Add((to, text, html, messageId));
            if (BeforeReturn != null) await BeforeReturn();
            return Result;
        }
    }

    private sealed class PushOutbox : HttpMessageHandler, IHttpClientFactory
    {
        public List<Uri?> Endpoints { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Endpoints.Add(request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Created));
        }
    }

    private readonly Clock clock = new();
    private readonly Outbox sender = new();
    private static readonly DateOnly Today = new(2026, 12, 31);

    private static Entry Expense(Guid owner, string name, int days = 0) => new()
    {
        OwnerId = owner, Description = name, Kind = "despesa", AmountCents = 1267, DueDate = Today.AddDays(days)
    };

    private static MailPreference Subscribe(AppDbContext db, Guid owner, bool archive = false)
    {
        db.Profiles.Add(new AccessProfile { UserId = owner });
        db.FinancialSpaces.Add(FinancialSpace.Personal(owner));
        var pref = new MailPreference { OwnerId = owner, VerifiedEmail = Email(owner), Enabled = true,
            IncludeLegacy = archive };
        db.Add(pref);
        return pref;
    }

    private async Task Run(ApiPrivadaFactory api)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await new MailDispatcher(scope.ServiceProvider.GetRequiredService<AppDbContext>(), sender, clock,
            scope.ServiceProvider.GetRequiredService<AuthSettings>(), NullLogger<MailDispatcher>.Instance).RunAsync();
    }

    [Fact]
    public async Task MarcosConfiguradosEnviamUmResumoPorDiaSomenteComDespesasEmAberto()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        var paid = Expense(Dono, "conta paga ontem", -1);
        paid.PaidDate = Today;
        db.AddRange(Expense(Dono, "sete dias", 7), Expense(Dono, "três dias", 3),
            Expense(Dono, "vence hoje"), Expense(Dono, "venceu ontem", -1),
            Expense(Dono, "dois dias antes", 2), Expense(Dono, "atraso antigo", -2), paid);
        await db.SaveChangesAsync();
        using var owner = await api.EntrarAsync(Dono);
        var configured = await owner.PutAsJsonAsync("/avisos-vencimento", new { offsets = new[] { 7, 3, 0, -1 }, inApp = true, version = 0 });
        configured.EnsureSuccessStatusCode();
        await Run(api);
        await Run(api);
        var message = Assert.Single(sender.Messages);
        foreach (var expected in new[] { "sete dias", "três dias", "vence hoje", "venceu ontem" })
            Assert.Contains(expected, message.Text);
        foreach (var skipped in new[] { "dois dias antes", "atraso antigo", "conta paga ontem" })
            Assert.DoesNotContain(skipped, message.Text);
    }

    [Fact]
    public async Task WebPushAgrupaContasPorAparelhoEDiaSemAvisarSobreContaPaga()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        Subscribe(db, Comum);
        const string first = "https://fcm.googleapis.com/fcm/send/primeiro";
        const string second = "https://fcm.googleapis.com/fcm/send/segundo";
        const string other = "https://fcm.googleapis.com/fcm/send/terceiro";
        db.AddRange(new PushDevice { UserId = Dono, Endpoint = first },
            new PushDevice { UserId = Dono, Endpoint = second },
            new PushDevice { UserId = Comum, Endpoint = other });
        db.AddRange(new DueSchedule { UserId = Dono, Mask = 2 },
            new DueSchedule { UserId = Comum, Mask = 2 });
        var paid = Expense(Comum, "quitada", 3);
        paid.PaidDate = Today;
        db.AddRange(Expense(Dono, "primeira", 3), Expense(Dono, "segunda", 3),
            Expense(Comum, "amanhã", 1), paid);
        await db.SaveChangesAsync();
        var vapid = WebPush.VapidHelper.GenerateVapidKeys();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebPush:Subject"] = "mailto:contato@example.invalid",
            ["WebPush:PublicKey"] = vapid.PublicKey,
            ["WebPush:PrivateKey"] = vapid.PrivateKey
        }).Build();
        Assert.True(PushDevice.Configured(configuration));
        using var push = new PushOutbox();
        var job = new WebPushJob(api.Services.GetRequiredService<IServiceScopeFactory>(),
            clock, push, configuration, NullLogger<WebPushJob>.Instance);
        await job.Check(db, default);
        await job.Check(db, default);
        Assert.Equal(new[] { first, second }, push.Endpoints.Select(uri => uri!.AbsoluteUri).Order().ToArray());
        Assert.Equal(2, await db.Set<PushDelivery>().CountAsync());
    }

    [Fact]
    public async Task EnviaUmaVezParaCadaEnderecoConfirmadoESomenteComDespesasDoSeuEspaco()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        var space = new FinancialSpace { Id = Guid.NewGuid(), UserId = Dono, IsHousehold = true, Name = "Nossa casa" };
        db.FinancialSpaces.Add(space);
        db.AddRange(Expense(Dono, "Conta particular"), Expense(space.Id, "Energia da casa", 3));
        db.AddRange(
            new MailRecipient { UserId = Dono, SpaceId = space.Id, Email = "um@example.invalid", Slot = 1, Verified = true, Enabled = true },
            new MailRecipient { UserId = Dono, SpaceId = space.Id, Email = "dois@example.invalid", Slot = 2, Verified = true, Enabled = true },
            new MailRecipient { UserId = Dono, SpaceId = space.Id, Email = "pendente@example.invalid", Slot = 3 },
            new MailRecipient { UserId = Comum, SpaceId = space.Id, Email = "sem-acesso@example.invalid", Slot = 1, Verified = true, Enabled = true });
        db.Profiles.Add(new AccessProfile { UserId = Comum });
        await db.SaveChangesAsync();

        await Run(api);
        await Run(api);
        Assert.Equal(3, sender.Messages.Count);
        var personal = Assert.Single(sender.Messages, m => m.To == Email(Dono));
        Assert.Contains("Conta particular", personal.Text);
        Assert.DoesNotContain("Energia da casa", personal.Text);
        foreach (var address in new[] { "um@example.invalid", "dois@example.invalid" })
        {
            var house = Assert.Single(sender.Messages, m => m.To == address);
            Assert.Contains("Nossa casa", house.Text);
            Assert.Contains("Energia da casa", house.Text);
            Assert.DoesNotContain("Conta particular", house.Text);
        }
    }

    [Fact]
    public async Task ResumoPessoalRespeitaHoraViradaDeAnoEConsentimentoDoArquivo()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono, true);
        Subscribe(db, Comum, true); // Mesmo uma preferência adulterada não libera o arquivo.
        var paid = Expense(Dono, "já quitada");
        paid.PaidDate = Today;
        var cancelled = Expense(Dono, "cancelada");
        cancelled.Cancelled = true;
        var income = Expense(Dono, "receita oculta");
        income.Kind = "receita";
        db.AddRange(Expense(Dono, "luz <b>&"), Expense(Dono, "amanhã", 1),
            Expense(Dono, "atrasada", -1), Expense(Dono, "fora da janela", 2),
            Expense(Comum, "outro espaço"), paid, cancelled, income);
        await db.SaveChangesAsync();

        clock.Now = clock.Now.AddMinutes(-1);
        await Run(api);
        Assert.Empty(sender.Messages);
        clock.Now = clock.Now.AddMinutes(1);
        await Run(api);
        await Run(api);
        Assert.Equal(2, sender.Messages.Count);
        var mine = Assert.Single(sender.Messages, m => m.To == Email(Dono));
        Assert.Contains("luz &lt;b&gt;&amp;", mine.Html);
        Assert.Contains("12,67", mine.Text);
        Assert.Contains("01/01/2027", mine.Text);
        Assert.Contains("Vencida", mine.Text);
        Assert.Contains("Despesa sintética (arquivo antigo)", mine.Text);
        foreach (var forbidden in new[] { "Compra sintética", "outro espaço", "fora da janela", "já quitada",
                     "cancelada", "receita oculta" })
            Assert.DoesNotContain(forbidden, mine.Text);
        var other = Assert.Single(sender.Messages, m => m.To == Email(Comum));
        Assert.Contains("outro espaço", other.Text);
        Assert.DoesNotContain("arquivo antigo", other.Text);
        Assert.DoesNotContain("luz", other.Text);

        clock.Now = clock.Now.AddHours(13); // 01:00 UTC já é janeiro, mas ainda é dezembro em Cuiabá.
        await Run(api);
        Assert.Equal(2, sender.Messages.Count);
        clock.Now = clock.Now.AddHours(11);
        await Run(api);
        Assert.Equal(4, sender.Messages.Count);
    }

    [Fact]
    public async Task ResumoJuntaComprasDoCartaoEmUmaFaturaESomaTudoMesmoAlemDoLimite()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        var wallet = new Wallet { OwnerId = Dono, Name = "Banco", Kind = "banco", OpeningDate = Today };
        var card = new Card { OwnerId = Dono, WalletId = wallet.Id, Name = "Cartão <Azul>", ClosingDay = 1, DueDay = 10 };
        db.AddRange(wallet, card);
        await db.SaveChangesAsync();
        for (var i = 0; i < 35; i++)
        {
            var purchase = new CardPurchase { OwnerId = Dono, CardId = card.Id, PurchaseDate = Today, ActorId = Dono };
            var entry = Expense(Dono, $"compra avulsa {i}", i < 34 ? 1 : -3);
            entry.CardId = card.Id;
            entry.PurchaseId = purchase.Id;
            entry.Installment = 1;
            db.AddRange(purchase, entry);
        }
        var site = Expense(Dono, "loja.com");
        db.AddRange(site, new EntryPaymentCodes { OwnerId = Dono, EntryId = site.Id, Boleto = "00190500954014481606906809350314337370000000100" });
        await db.SaveChangesAsync();
        var digest = await DueDigest.Build(db, Dono, Today, Today.AddDays(1), false, default, spaceName: "Casa <1>");
        Assert.NotNull(digest);
        Assert.DoesNotContain("compra avulsa", digest.Text + digest.Html);
        Assert.Contains("(Vence amanhã, 01/01 · 34 compras)", digest.Text);
        Assert.Contains("430,78", digest.Text);
        Assert.Contains("456,12", digest.Text); // 36 lançamentos de 12,67
        Assert.Contains("1 vencida · 1 vence hoje · 1 a vencer", digest.Text);
        Assert.Contains("(Vencida há 3 dias, 28/12 · 1 compra)", digest.Text);
        var plain = digest.Text.Replace('\u00a0', ' ');
        Assert.Contains("Contas avulsas: R$ 12,67", plain);
        Assert.Contains("Faturas de cartão: R$ 443,45", plain); // 35 compras de 12,67
        Assert.True(plain.IndexOf("Contas avulsas:") < plain.IndexOf("Faturas de cartão:"));
        Assert.Contains("&lt;Azul&gt;", digest.Html);
        Assert.Contains("Casa &lt;1&gt;", digest.Html);
        Assert.DoesNotContain("loja.com", digest.Html);
        Assert.Contains("(Vence hoje · Boleto)", digest.Text);
        Assert.DoesNotContain("00190500954", digest.Text + digest.Html);

        for (var i = 0; i < 30; i++) db.Add(Expense(Dono, $"conta {i}"));
        await db.SaveChangesAsync();
        var full = await DueDigest.Build(db, Dono, Today, Today.AddDays(1), false, default);
        Assert.Contains("836,22", full!.Text); // 66 lançamentos de 12,67
        Assert.Contains("Há mais 3 pagamentos no aplicativo, somando", full.Text);
    }
    [Fact]
    public async Task ContasIdenticasContamSeparadamenteERespeitamOLimite()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        db.AddRange(Expense(Dono, "passagem"), Expense(Dono, "passagem"));
        await db.SaveChangesAsync();
        var two = await DueDigest.Build(db, Dono, Today, Today, false, default);
        Assert.Equal(2, two!.Text.Split("- passagem:").Length - 1);
        Assert.DoesNotContain("Há mais", two.Text);
        for (var i = 0; i < 30; i++) db.Add(Expense(Dono, "passagem"));
        await db.SaveChangesAsync();
        var many = await DueDigest.Build(db, Dono, Today, Today, false, default);
        Assert.Equal(30, many!.Text.Split("- passagem:").Length - 1);
        Assert.Contains("Há mais 2 pagamentos no aplicativo", many.Text);
    }

    [Fact]
    public async Task ArquivoAntigoComDataEValorTextoEPagaInteiraContinuaRestrito()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync(legacy: true);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono, true);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Contas" VALUES ('9dc7ca04-0e26-413a-b127-04490de58258','Energia antiga',
                2027,1,'2027-01-01',0,12,'150.25');
            """);
        await Run(api);
        var m = Assert.Single(sender.Messages);
        Assert.Contains("150,25", m.Text);
        Assert.Contains("Energia antiga", m.Text);
        Assert.DoesNotContain("100,00", m.Text);
    }

    [Fact]
    public async Task EnderecoAlteradoDesativacaoConsentimentoEConfiguracaoBloqueiamDisparo()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono).VerifiedEmail = Email(Comum);
        Subscribe(db, Gestor).Enabled = false;
        Subscribe(db, Comum);
        db.Profiles.Local.Single(p => p.UserId == Comum).Active = false;
        foreach (var owner in new[] { Dono, Gestor, Comum }) db.Add(Expense(owner, "restrita"));
        await db.SaveChangesAsync();
        await Run(api);
        db.Profiles.Local.Single(p => p.UserId == Comum).Active = true;
        await db.SaveChangesAsync();
        sender.Enabled = false;
        await Run(api);
        sender.Enabled = true;
        sender.Configured = false;
        await Run(api);
        Assert.Empty(sender.Messages);
        Assert.Equal(0, await db.Set<MailDelivery>().CountAsync());
    }

    [Fact]
    public async Task RetentativaConferePagamentoAntesDeReenviarENaoRepeteDepoisDoAceite()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        var paid = Expense(Dono, "internet");
        db.AddRange(paid, Expense(Dono, "seguro"));
        await db.SaveChangesAsync();

        sender.Result = new(false, "rate_limited", Retryable: true);
        await Run(api);
        paid.PaidDate = Today;
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddMinutes(4);
        await Run(api);
        Assert.Single(sender.Messages);
        clock.Now = clock.Now.AddMinutes(1);
        sender.Result = new(true, "accepted");
        await Run(api);
        await Run(api);
        Assert.Equal(2, sender.Messages.Count);
        Assert.DoesNotContain("internet", sender.Messages[1].Text);
        Assert.Contains("seguro", sender.Messages[1].Text);
        Assert.Equal(sender.Messages[0].Key, sender.Messages[1].Key);
        var record = await db.Set<MailDelivery>().SingleAsync();
        Assert.Equal("sent", record.Status);
        Assert.Equal(2, record.Attempts);
    }

    [Fact]
    public async Task DuasInstanciasNaoDuplicamNemReenviamUmResultadoIncerto()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        db.Add(Expense(Dono, "água"));
        await db.SaveChangesAsync();
        sender.BeforeReturn = async () =>
        {
            sender.BeforeReturn = null;
            await Run(api); // um segundo processo consulta a reserva enquanto o envio está em andamento
            throw new HttpRequestException();
        };
        await Run(api);
        clock.Now = clock.Now.AddHours(4);
        await Run(api);
        Assert.Single(sender.Messages);
        Assert.Equal("uncertain", (await db.Set<MailDelivery>().SingleAsync()).Status);
    }

    [Fact]
    public async Task ReinicioNaoRepeteEnvioEmAndamentoELimitaTentativasAntesDoEnvio()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Subscribe(db, Dono);
        Subscribe(db, Comum);
        Subscribe(db, Gestor);
        db.AddRange(Expense(Dono, "condomínio"), Expense(Comum, "telefone"));
        var time = clock.Now.UtcDateTime.AddMinutes(-20);
        db.Add(new MailDelivery {OwnerId = Comum, LocalDay = Today, Status = "sending",
            UpdatedAtUtc = time, NextAttemptUtc = time, Attempts = 1});
        await db.SaveChangesAsync();
        sender.Result = new(false, "oauth_unavailable", Retryable: true);
        for (var i = 0; i < 5; i++)
        {
            await Run(api);
            clock.Now = clock.Now.AddMinutes(21);
        }
        Assert.Equal(3, sender.Messages.Count);
        Assert.All(sender.Messages, m => Assert.Equal(Email(Dono), m.To));
        var rows = await db.Set<MailDelivery>().AsNoTracking().ToDictionaryAsync(m => m.OwnerId);
        Assert.Equal("failed", rows[Dono].Status);
        Assert.Equal("uncertain", rows[Comum].Status);
        Assert.Equal("no_items", rows[Gestor].Code);
    }
}
