using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using ContasMensais.API.Services;
using Microsoft.EntityFrameworkCore;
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
