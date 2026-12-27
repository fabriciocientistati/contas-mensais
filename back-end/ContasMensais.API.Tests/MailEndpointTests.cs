using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using ContasMensais.API.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;
using static System.Net.HttpStatusCode;

namespace ContasMensais.API.Tests;

public sealed class MailEndpointTests
{
    private const string Root = "/avisos-email";
    private const string Request = Root + "/verificar";
    private const string Confirm = Root + "/confirmar";
    private const string Diagnose = Root + "/diagnostico";

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Transport : IGmailSender
    {
        public Clock Clock { get; } = new();
        public bool Enabled { get; set; } = true;
        public bool Configured { get; set; } = true;
        public int Probes { get; private set; }
        public int Attempts { get; private set; }
        public string? To { get; private set; }
        public string Code { get; private set; } = "";
        public MailResult Outcome { get; set; } = new(true, "accepted");
        public MailResult Probe { get; set; } = new(true, "oauth_ok");

        public Task<MailResult> ProbeAsync(CancellationToken ct)
        {
            Probes++;
            return Task.FromResult(Probe);
        }

        public Task<MailResult> SendAsync(string to, string subject, string text, string html,
            string messageId, CancellationToken ct)
        {
            Attempts++;
            To = to;
            Code = Regex.Match(text, @"\b[0-9]{6}\b").Value;
            Assert.True(Code.Length == 6 && html.Contains(Code) && !subject.Contains(Code));
            return Task.FromResult(Outcome);
        }
    }

    private static async Task<WebApplicationFactory<Program>> Start(ApiPrivadaFactory api, Transport transport)
    {
        var host = api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IGmailSender>();
            services.AddSingleton<IGmailSender>(transport);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(transport.Clock);
        }));
        // As duas fábricas devem ler a conexão antes de o Npgsql ocultar a senha na abertura.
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

    private static object Settings(int version, bool enabled = true, bool legacy = false) =>
        new { enabled, hour = 9, daysBefore = 4, includeLegacy = legacy, version };

    [Fact]
    public async Task DestinatarioConfirmaEnderecoSalvaHorarioEPermaneceNoEspacoDoTitular()
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport();
        await using var host = await Start(api, mail);
        using var owner = await Enter(host, api, Dono);
        using var member = await Enter(host, api, Comum);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var house = new FinancialSpace { Id = Guid.NewGuid(), UserId = Dono, IsHousehold = true, Name = "Nossa casa" };
        db.FinancialSpaces.Add(house);
        db.Memberships.Add(new Membership { OwnerId = house.Id, UserId = Comum, Role = "leitor", Email = Email(Comum) });
        await db.SaveChangesAsync();
        owner.DefaultRequestHeaders.Add("X-Espaco", house.Id.ToString());
        member.DefaultRequestHeaders.Add("X-Espaco", house.Id.ToString());

        const string root = Root + "/destinatarios";
        using var added = await member.PostAsJsonAsync(root, new { email = " Outra@exemplo.invalid " });
        Assert.Equal(OK, added.StatusCode);
        var id = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"{root}/{id}";
        Assert.Equal(Conflict, (await owner.PostAsJsonAsync(root, new { email = "outra@exemplo.invalid" })).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>(root)).GetProperty("recipients").EnumerateArray());
        Assert.Equal(NotFound, (await owner.DeleteAsync(path)).StatusCode);
        Assert.Equal(BadRequest, (await member.PutAsJsonAsync(path, new { enabled = true, hour = 9, version = 1 })).StatusCode);
        Assert.Equal(NoContent, (await member.PostAsJsonAsync(path + "/verificar", new { })).StatusCode);
        Assert.Equal("outra@exemplo.invalid", mail.To);
        Assert.Equal(NoContent, (await member.PostAsJsonAsync(path + "/confirmar", new { codigo = mail.Code })).StatusCode);
        var confirmed = (await member.GetFromJsonAsync<JsonElement>(root)).GetProperty("recipients")[0];
        Assert.True(confirmed.GetProperty("verified").GetBoolean());
        Assert.False(confirmed.GetProperty("enabled").GetBoolean());
        Assert.False(confirmed.TryGetProperty("codeHash", out _));
        Assert.Equal(NoContent, (await member.PutAsJsonAsync(path,
            new { enabled = true, hour = 9, version = confirmed.GetProperty("version").GetInt32() })).StatusCode);
        var active = (await member.GetFromJsonAsync<JsonElement>(root)).GetProperty("recipients")[0];
        Assert.True(active.GetProperty("enabled").GetBoolean());
        Assert.Equal(9, active.GetProperty("hour").GetInt32());
        Assert.Equal(NoContent, (await member.DeleteAsync(path)).StatusCode);
        Assert.Empty((await member.GetFromJsonAsync<JsonElement>(root)).GetProperty("recipients").EnumerateArray());
    }

    [Fact]
    public async Task PreviaConsultaSomenteDadosPessoaisSemGravarPreferenciasOuDispararMensagens()
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport { Enabled = false };
        await using var host = await Start(api, mail);
        using var owner = await Enter(host, api, Dono);
        using var other = await Enter(host, api, Comum);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Add(new Entry { OwnerId = Dono, Kind = "despesa", Description = "Luz <teste>",
            AmountCents = 1298, DueDate = new DateOnly(2025, 1, 2) });
        await db.SaveChangesAsync();
        var preview = await owner.GetFromJsonAsync<JsonElement>(Root + "/previa");
        var body = preview.GetProperty("html").GetString();
        Assert.Contains("Luz &lt;teste&gt;", body);
        Assert.DoesNotContain("arquivo antigo", body);
        var empty = await other.GetFromJsonAsync<JsonElement>(Root + "/previa?ownerId=" + Dono);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("html").ValueKind);
        Assert.False(await db.Set<MailPreference>().AnyAsync());
        Assert.False(await db.Set<MailDelivery>().AnyAsync());
        Assert.Equal(0, mail.Attempts);
        Assert.Equal(0, mail.Probes);
    }

    [Fact]
    public async Task ConfirmacaoNaoAtivaEntregaNemAceitaDestinatarioArbitrario()
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport();
        await using var host = await Start(api, mail);
        using var owner = await Enter(host, api, Dono);
        var initial = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.True(initial.GetProperty("own").GetBoolean());
        Assert.True(initial.GetProperty("canIncludeLegacy").GetBoolean());
        Assert.False(initial.GetProperty("admin").GetBoolean());
        Assert.False(initial.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, initial.GetProperty("version").GetInt32());
        Assert.Equal(8, initial.GetProperty("hour").GetInt32());
        Assert.Equal(1, initial.GetProperty("daysBefore").GetInt32());
        Assert.Equal(BadRequest, (await owner.PutAsJsonAsync(Root, Settings(0))).StatusCode);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var prefs = db.Set<MailPreference>().AsNoTracking();
        Assert.False(await prefs.AnyAsync());
        using var request = await owner.PostAsJsonAsync(Request, new { email = Email(Comum), ownerId = Comum });
        Assert.Equal(NoContent, request.StatusCode);
        Assert.Equal(Email(Dono), mail.To);
        Assert.Equal(1, mail.Attempts);
        var item = await prefs.SingleAsync();
        Assert.Equal(Dono, item.OwnerId);
        Assert.True(!string.IsNullOrEmpty(item.CodeSalt) && item.CodeHash is { Length: > 6 });
        var pending = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.Equal(DateTimeKind.Utc, pending.GetProperty("pendingUntil").GetDateTime().Kind);
        Assert.False(pending.TryGetProperty("codeHash", out _));
        Assert.Equal(NoContent, (await owner.PostAsJsonAsync(Confirm, new { codigo = mail.Code })).StatusCode);
        Assert.Equal(BadRequest, (await owner.PostAsJsonAsync(Confirm, new { codigo = mail.Code })).StatusCode);

        var verified = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.True(verified.GetProperty("verified").GetBoolean());
        Assert.False(verified.GetProperty("enabled").GetBoolean());
        Assert.True((await prefs.SingleAsync()).CodeHash is null);
        var version = verified.GetProperty("version").GetInt32();
        Assert.Equal(BadRequest, (await owner.PutAsJsonAsync(Root, new
        {
            enabled = true, hour = 24, daysBefore = 31, includeLegacy = true, version
        })).StatusCode);
        Assert.Equal(NoContent, (await owner.PutAsJsonAsync(Root, Settings(version, legacy: true))).StatusCode);
        Assert.Equal(Conflict, (await owner.PutAsJsonAsync(Root, Settings(version, false))).StatusCode);

        mail.Enabled = false;
        var active = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.False(active.GetProperty("available").GetBoolean());
        Assert.True(active.GetProperty("enabled").GetBoolean());
        Assert.True(active.GetProperty("includeLegacy").GetBoolean());
        Assert.Equal(9, active.GetProperty("hour").GetInt32());
        version = active.GetProperty("version").GetInt32();
        Assert.Equal(ServiceUnavailable, (await owner.PutAsJsonAsync(Root, Settings(version))).StatusCode);
        Assert.Equal(NoContent, (await owner.PutAsJsonAsync(Root, Settings(version, false))).StatusCode);
        Assert.False((await prefs.SingleAsync()).Enabled);
    }

    [Fact]
    public async Task CodigoExpiraEmDezMinutosLimitaTentativasEVinculaAoEnderecoAtual()
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport();
        await using var host = await Start(api, mail);
        using var owner = await Enter(host, api, Dono);
        using var otherSession = await Enter(host, api, Dono);
        Assert.Equal(NoContent, (await owner.PostAsJsonAsync(Request, new { })).StatusCode);
        using var throttled = await otherSession.PostAsJsonAsync(Request, new { });
        Assert.Equal(TooManyRequests, throttled.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), throttled.Headers.RetryAfter?.Delta);
        Assert.Equal(1, mail.Attempts);

        var wrong = (mail.Code[0] == '0' ? '1' : '0') + mail.Code[1..];
        for (var i = 0; i < 5; i++)
            Assert.Equal(BadRequest, (await owner.PostAsJsonAsync(Confirm, new { codigo = wrong })).StatusCode);
        Assert.Equal(BadRequest, (await otherSession.PostAsJsonAsync(Confirm, new { codigo = mail.Code })).StatusCode);
        mail.Clock.Now = mail.Clock.Now.AddMinutes(1);
        Assert.Equal(NoContent, (await owner.PostAsJsonAsync(Request, new { })).StatusCode);
        mail.Clock.Now = mail.Clock.Now.AddMinutes(10);
        Assert.Equal(BadRequest, (await owner.PostAsJsonAsync(Confirm, new { codigo = mail.Code })).StatusCode);

        Assert.Equal(NoContent, (await owner.PostAsJsonAsync(Request, new { })).StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Usuarios.SingleAsync(u => u.Id == Dono);
        user.Email = Email(Guid.NewGuid());
        await db.SaveChangesAsync();
        Assert.Equal(BadRequest, (await owner.PostAsJsonAsync(Confirm, new { codigo = mail.Code })).StatusCode);
        var state = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.False(state.GetProperty("verified").GetBoolean());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("pendingUntil").ValueKind);
    }

    [Fact]
    public async Task EditorMesmoAdministradorNaoAlteraNemConsultaEntregaDoTitular()
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport();
        await using var host = await Start(api, mail);
        using var owner = await Enter(host, api, Dono);
        using var admin = await Enter(host, api, Gestor);
        Assert.Equal(Forbidden, (await admin.PutAsJsonAsync(Root, Settings(0, false, true))).StatusCode);
        Assert.Equal(Forbidden, (await owner.PostAsJsonAsync(Diagnose, new { })).StatusCode);
        using var invitation = await owner.PostAsJsonAsync("/familia", new { email = Email(Gestor), role = "editor" });
        var codigo = (await invitation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString();
        Assert.Equal(NoContent, (await admin.PostAsJsonAsync("/familia/aceitar", new { codigo })).StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = mail.Clock.GetUtcNow().UtcDateTime;
        db.Add(new MailDelivery { OwnerId = Dono, LocalDay = DateOnly.FromDateTime(now), Status = "sent",
            Code = "accepted", UpdatedAtUtc = now, NextAttemptUtc = now });
        await db.SaveChangesAsync();
        var personal = await owner.GetFromJsonAsync<JsonElement>(Root);
        Assert.Equal("sent", personal.GetProperty("last").GetProperty("status").GetString());
        Assert.Equal(DateTimeKind.Utc, personal.GetProperty("last").GetProperty("at").GetDateTime().Kind);
        Assert.Equal(JsonValueKind.Null, (await admin.GetFromJsonAsync<JsonElement>(Root)).GetProperty("last").ValueKind);

        admin.DefaultRequestHeaders.Add("X-Espaco", Dono.ToString());
        var shared = await admin.GetFromJsonAsync<JsonElement>(Root);
        Assert.False(shared.GetProperty("own").GetBoolean());
        Assert.Single(shared.EnumerateObject());
        Assert.Equal(Forbidden, (await admin.PutAsJsonAsync(Root, Settings(0))).StatusCode);
        Assert.Equal(Forbidden, (await admin.PostAsJsonAsync(Request, new { })).StatusCode);
        Assert.Equal(Forbidden, (await admin.PostAsJsonAsync(Confirm, new { codigo = "" })).StatusCode);
        Assert.Equal(Forbidden, (await admin.PostAsJsonAsync(Diagnose, new { })).StatusCode);
        Assert.Equal(0, mail.Attempts);
        Assert.Equal(0, mail.Probes);
    }

    [Fact]
    public async Task DiagnosticoNaoEnviaMensagemECanalIncompletoNuncaSolicitaCodigo()
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport { Configured = false };
        await using var host = await Start(api, mail);
        using var guest = host.CreateClient();
        Assert.Equal(Unauthorized, (await guest.GetAsync(Root)).StatusCode);
        using var admin = await Enter(host, api, Gestor);
        var incomplete = await admin.GetFromJsonAsync<JsonElement>(Root);
        Assert.Equal("incomplete", incomplete.GetProperty("serverStatus").GetString());
        Assert.Equal(ServiceUnavailable, (await admin.PostAsJsonAsync(Request, new { })).StatusCode);
        using var unavailable = await admin.PostAsJsonAsync(Diagnose, new { });
        Assert.False((await unavailable.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        Assert.Equal(0, mail.Probes);
        mail.Configured = true;
        using var ok = await admin.PostAsJsonAsync(Diagnose, new { });
        Assert.True((await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        mail.Probe = new(false, "invalid_grant");
        using var failed = await admin.PostAsJsonAsync(Diagnose, new { });
        Assert.Equal("invalid_grant", (await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(2, mail.Probes);
        admin.DefaultRequestHeaders.Remove("X-CSRF-Token");
        Assert.Equal(Forbidden, (await admin.PostAsJsonAsync(Request, new { })).StatusCode);
        Assert.Equal(0, mail.Attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FalhaDeEnvioPreservaCodigoSomenteSeResultadoForIncerto(bool uncertain)
    {
        await using var api = new ApiPrivadaFactory();
        var mail = new Transport { Outcome = new(false, uncertain ? "delivery_unknown" : "invalid_grant", false, uncertain) };
        await using var host = await Start(api, mail);
        using var user = await Enter(host, api, Comum);
        Assert.Equal(ServiceUnavailable, (await user.PostAsJsonAsync(Request, new { })).StatusCode);
        Assert.Equal(TooManyRequests, (await user.PostAsJsonAsync(Request, new { })).StatusCode);
        var state = await user.GetFromJsonAsync<JsonElement>(Root);
        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(uncertain ? JsonValueKind.String : JsonValueKind.Null, state.GetProperty("pendingUntil").ValueKind);
        var confirmation = await user.PostAsJsonAsync(Confirm, new { codigo = mail.Code });
        Assert.Equal(uncertain ? NoContent : BadRequest, confirmation.StatusCode);
        Assert.Equal(1, mail.Attempts);
    }
}
