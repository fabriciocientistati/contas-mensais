using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using ContasMensais.API.Planning;
using ContasMensais.API.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;
using static System.Net.HttpStatusCode;

namespace ContasMensais.API.Tests;

public sealed class MailOnDemandTests
{
    private const string Root = "/avisos-email/envios";
    private static readonly DateOnly Today = new(2026, 12, 29);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Outbox : IGmailSender
    {
        public bool Enabled { get; set; } = true;
        public bool Configured => true;
        public MailResult Result { get; set; } = new(true, "accepted");
        public List<(string To, string Subject, string Text)> Messages { get; } = [];
        public Task<MailResult> ProbeAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<MailResult> SendAsync(string to, string subject, string text, string html, string id, CancellationToken ct)
        {
            Messages.Add((to, subject, text));
            return Task.FromResult(Result);
        }
    }

    private readonly Clock clock = new();
    private readonly Outbox mail = new();

    private async Task<WebApplicationFactory<Program>> Start(ApiPrivadaFactory api)
    {
        var host = api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IGmailSender>();
            services.AddSingleton<IGmailSender>(mail);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        }));
        _ = host.Services;
        await api.InicializarAsync();
        return host;
    }

    private static async Task<HttpClient> Enter(WebApplicationFactory<Program> app, ApiPrivadaFactory api, Guid id)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-App-Request", "1");
        using var response = await client.PostAsJsonAsync("/auth/login", new { email = Email(id), password = api.Senha });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add("X-CSRF-Token", login.GetProperty("csrfToken").GetString());
        return client;
    }

    private static Entry Expense(Guid owner, string name, int days) => new()
    {
        OwnerId = owner, Description = name, Kind = "despesa", AmountCents = 1267, DueDate = Today.AddDays(days)
    };

    [Fact]
    public async Task ResumoVaiSoParaEnderecoConfirmadoComPausaESemMexerNoEnvioDiario()
    {
        await using var api = new ApiPrivadaFactory();
        await using var host = await Start(api);
        using var owner = await Enter(host, api, Dono);
        using var other = await Enter(host, api, Comum); // o primeiro acesso cria o perfil
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pending = new MailRecipient { UserId = Dono, SpaceId = Dono, Email = "pendente@example.invalid", Slot = 1 };
        var foreign = new MailRecipient { UserId = Comum, SpaceId = Comum, Email = "outro@example.invalid", Slot = 1, Verified = true };
        db.AddRange(pending, foreign);
        await db.SaveChangesAsync();
        var none = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.Empty(none.GetProperty("addresses").EnumerateArray());
        foreach (var destination in new Guid?[] { null, pending.Id, foreign.Id })
            Assert.Equal(BadRequest, (await owner.PostAsJsonAsync(Root + "/resumo", new { destination })).StatusCode);

        db.Add(new MailPreference { OwnerId = Dono, VerifiedEmail = Email(Dono) });
        await db.SaveChangesAsync();
        Assert.Equal(Conflict, (await owner.PostAsJsonAsync(Root + "/resumo", new { })).StatusCode); // nada a vencer
        db.AddRange(Expense(Dono, "atrasada", -20), Expense(Dono, "daqui a cinco dias", 5), Expense(Dono, "mês que vem", 20));
        await db.SaveChangesAsync();
        Assert.Equal(NoContent, (await owner.PostAsJsonAsync(Root + "/resumo", new { })).StatusCode);
        var message = Assert.Single(mail.Messages);
        Assert.Equal(Email(Dono), message.To);
        Assert.Contains("atrasada", message.Text);
        Assert.Contains("daqui a cinco dias", message.Text);
        Assert.DoesNotContain("mês que vem", message.Text);
        Assert.False(await db.Set<MailDelivery>().AnyAsync());

        using var repeated = await owner.PostAsJsonAsync(Root + "/resumo", new { });
        Assert.Equal(TooManyRequests, repeated.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(2), repeated.Headers.RetryAfter?.Delta);
        clock.Now = clock.Now.AddMinutes(2);
        mail.Result = new(false, "gmail_rejected");
        Assert.Equal(ServiceUnavailable, (await owner.PostAsJsonAsync(Root + "/resumo", new { })).StatusCode);
        mail.Result = new(false, "delivery_unknown", Uncertain: true); // a recusa liberou nova tentativa
        Assert.Equal(ServiceUnavailable, (await owner.PostAsJsonAsync(Root + "/resumo", new { })).StatusCode);
        Assert.Equal(TooManyRequests, (await owner.PostAsJsonAsync(Root + "/resumo", new { })).StatusCode);
        Assert.Equal(3, mail.Messages.Count);
        mail.Enabled = false;
        Assert.Equal(ServiceUnavailable, (await owner.PostAsJsonAsync(Root + "/resumo", new { })).StatusCode);
        Assert.False((await owner.GetFromJsonAsync<JsonElement>(Root)).GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task LeitorDaCasaRecebeFaturaDetalhadaSemComprasEstornadasOuDeOutroEspaco()
    {
        await using var api = new ApiPrivadaFactory();
        await using var host = await Start(api);
        using var owner = await Enter(host, api, Dono); // o primeiro acesso cria o perfil
        using var reader = await Enter(host, api, Comum);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var house = new FinancialSpace { Id = Guid.NewGuid(), UserId = Dono, IsHousehold = true, Name = "Nossa casa" };
        db.FinancialSpaces.Add(house);
        db.Memberships.Add(new Membership { OwnerId = house.Id, UserId = Comum, Role = "leitor", Email = Email(Comum) });
        var wallet = new Wallet { OwnerId = house.Id, Name = "Banco", Kind = "banco", OpeningDate = Today };
        var card = new Card { OwnerId = house.Id, WalletId = wallet.Id, Name = "Azul", ClosingDay = 1, DueDay = 10 };
        db.AddRange(wallet, card, new MailPreference { OwnerId = Comum, VerifiedEmail = Email(Comum) });
        await db.SaveChangesAsync();
        void Buy(string name, int days, int installment, int count, bool cancelled = false)
        {
            var purchase = new CardPurchase { OwnerId = house.Id, CardId = card.Id, PurchaseDate = Today.AddDays(-9), ActorId = Dono };
            var entry = Expense(house.Id, name, days);
            (entry.CardId, entry.PurchaseId, entry.Installment, entry.InstallmentCount, entry.Cancelled) =
                (card.Id, purchase.Id, installment, count, cancelled);
            db.AddRange(purchase, entry);
        }
        Buy("KelluSComercioE .VARZEA GRA BRA", 3, 1, 1);
        Buy("Panelas", 3, 2, 3);
        Buy("Estornada", 3, 1, 1, true);
        Buy("Outra fatura", 34, 3, 3);
        await db.SaveChangesAsync();

        var body = new { cardId = card.Id, due = Today.AddDays(3) };
        Assert.Equal(Conflict, (await reader.PostAsJsonAsync(Root + "/fatura", body)).StatusCode); // espaço pessoal
        reader.DefaultRequestHeaders.Add("X-Espaco", house.Id.ToString());
        Assert.Equal(NoContent, (await reader.PostAsJsonAsync(Root + "/fatura", body)).StatusCode);
        var message = Assert.Single(mail.Messages);
        Assert.Equal(Email(Comum), message.To);
        Assert.Equal("Contas Mensais · Fatura de janeiro de 2027", message.Subject);
        Assert.Contains("Nossa casa", message.Text);
        Assert.Contains("Vence em 01/01/2027 · 2 compras", message.Text);
        Assert.Contains("25,34", message.Text);
        Assert.Contains("- KelluS Comércio:", message.Text);
        Assert.Contains("20/12/2026 · Parcela 2 de 3", message.Text);
        Assert.DoesNotContain("Estornada", message.Text);
        Assert.DoesNotContain("Outra fatura", message.Text);
        Assert.Equal(TooManyRequests, (await reader.PostAsJsonAsync(Root + "/fatura", body)).StatusCode);
        Assert.Equal(NoContent, (await reader.PostAsJsonAsync(Root + "/fatura", body with { due = Today.AddDays(34) })).StatusCode);

        await db.Memberships.Where(m => m.UserId == Comum).ExecuteDeleteAsync();
        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal(Forbidden, (await reader.PostAsJsonAsync(Root + "/fatura", body)).StatusCode);
    }

    [Fact]
    public void LimiteDiarioProtegeACotaDoGmail()
    {
        var gate = new MailGate(clock);
        for (var i = 0; i < MailGate.DailyLimit; i++) Assert.Null(gate.Enter(Dono, $"{i}"));
        Assert.Equal(TimeSpan.FromDays(1), gate.Enter(Dono, "mais um"));
        Assert.Null(gate.Enter(Comum, "mais um"));
        clock.Now = clock.Now.AddDays(1);
        Assert.Null(gate.Enter(Dono, "mais um"));
    }

    [Theory]
    [InlineData("KelluSComercioE .VARZEA GRA BRA", "KelluS Comércio")]
    [InlineData("Loja.BR", "Loja.BR")]
    [InlineData("Conta de luz .jan 2027", "Conta de luz .jan 2027")]
    public void NomeDaCompraSegueATelaDoCartao(string original, string shown) =>
        Assert.Equal(shown, InvoiceMail.Merchant(original));
}