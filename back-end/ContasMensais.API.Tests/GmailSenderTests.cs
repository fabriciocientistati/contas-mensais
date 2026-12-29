using System.Net;
using System.Text;
using System.Text.Json;
using ContasMensais.API.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class GmailSenderTests
{
    private const string From = "remetente@example.invalid";
    private const string To = "titular@example.invalid";
    private const string Scope = "https://www.googleapis.com/auth/gmail.send";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string SendUrl = "https://gmail.googleapis.com/gmail/v1/users/me/messages/send";

    // Nunca usamos o transporte da aplicação, variáveis de ambiente ou credenciais externas.
    private sealed class Stub(Func<HttpRequestMessage, string, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            Assert.Equal(HttpMethod.Post, request.Method);
            return reply(request, await request.Content!.ReadAsStringAsync(ct));
        }
    }

    private static IConfiguration Settings(string? enabled = "true", string? from = From) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EmailSettings:Enabled"] = enabled,
            ["EmailSettings:Remetente"] = from,
            ["EmailSettings:Destinatarios:0"] = "antigo@example.invalid",
            ["GmailSettings:ClientId"] = Guid.NewGuid().ToString("N"),
            ["GmailSettings:ClientSecret"] = Guid.NewGuid().ToString("N"),
            ["GmailSettings:RefreshToken"] = Guid.NewGuid().ToString("N")
        }).Build();

    private static HttpResponseMessage Reply(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Token() =>
        Reply(200, JsonSerializer.Serialize(new { access_token = Guid.NewGuid().ToString("N") }));

    private static Task<MailResult> Send(IGmailSender sender, string to = To, string subject = "Aviso",
        string id = "contas-123") => sender.SendAsync(to, subject, "Texto", "<p>Texto</p>", id, CancellationToken.None);

    [Fact]
    public async Task SomenteEnvioHabilitadoComEnderecoUnicoEConfiguracaoCompletaPodeUsarRede()
    {
        var stub = new Stub((_, _) => throw new InvalidOperationException());
        using var http = new HttpClient(stub);
        var missing = Settings();
        missing["GmailSettings:RefreshToken"] = null;
        Assert.Equal("disabled", (await Send(new GmailEmailSender(http, Settings(null)))).Code);
        Assert.Equal("disabled", (await Send(new GmailEmailSender(http, Settings("false")))).Code);
        Assert.Equal("not_configured", (await Send(new GmailEmailSender(http, missing))).Code);
        Assert.Equal("not_configured", (await Send(new GmailEmailSender(http, Settings(from: From + "\r\nBcc: " + To)))).Code);

        var sender = new GmailEmailSender(http, Settings());
        Assert.Equal("invalid_message", (await Send(sender, to: To + "," + From)).Code);
        Assert.Equal("invalid_message", (await Send(sender, to: To + "\r\nCc: " + From)).Code);
        Assert.Equal("invalid_message", (await Send(sender, subject: "Aviso\nBcc: " + From)).Code);
        Assert.Equal("invalid_message", (await Send(sender, id: "id\r\nCc: " + From)).Code);
        Assert.Equal(0, stub.Count);
    }

    [Fact]
    public async Task SondaApenasRenovaAutorizacaoEConferePermissaoDeEnvio()
    {
        var settings = Settings();
        var stub = new Stub((request, body) =>
        {
            Assert.Equal(TokenUrl, request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            var fields = QueryHelpers.ParseQuery(body);
            Assert.Equal("refresh_token", fields["grant_type"].ToString());
            Assert.True(fields["client_id"] == settings["GmailSettings:ClientId"]);
            Assert.True(fields["client_secret"] == settings["GmailSettings:ClientSecret"]);
            Assert.True(fields["refresh_token"] == settings["GmailSettings:RefreshToken"]);
            return Reply(200, JsonSerializer.Serialize(new { access_token = Guid.NewGuid(), scope = "openid " + Scope }));
        });
        using var http = new HttpClient(stub);
        var result = await new GmailEmailSender(http, settings).ProbeAsync(CancellationToken.None);
        Assert.Equal(new MailResult(true, "oauth_ok"), result);
        Assert.Equal(1, stub.Count);
    }

    [Fact]
    public async Task GmailRecebeSomenteOTitularComAssuntoEAlternativasMimeUtf8()
    {
        var subject = new string('A', 41) + "ç 🗓️ · Vencimentos de amanhã";
        var plain = "Atenção ao vencimento! " + new string('á', 100);
        var html = "<p>Há um vencimento amanhã.</p>";
        var access = Guid.NewGuid().ToString("N");
        var stub = new Stub((request, body) =>
        {
            if (request.RequestUri!.AbsoluteUri == TokenUrl)
                return Reply(200, JsonSerializer.Serialize(new { access_token = access }));

            Assert.Equal(SendUrl, request.RequestUri.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.True(request.Headers.Authorization?.Parameter == access);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using var json = JsonDocument.Parse(body);
            var raw = json.RootElement.GetProperty("raw").GetString()!;
            Assert.Matches("^[A-Za-z0-9_-]+$", raw);
            var mime = Encoding.ASCII.GetString(WebEncoders.Base64UrlDecode(raw));
            Assert.Contains($"From: Contas Mensais <{From}>\r\nTo: {To}\r\n", mime);
            Assert.DoesNotContain("antigo@example.invalid", mime);
            Assert.DoesNotContain("Bcc:", mime);
            Assert.DoesNotContain("Cc:", mime);
            Assert.Contains("Message-ID: <aviso_123@example.invalid>\r\n", mime);
            Assert.Contains("Content-Type: multipart/alternative;", mime);

            var parts = mime.Split("\r\n\r\n");
            var folded = parts[0].Split("Subject: ")[1].Split("\r\nMIME-Version")[0];
            var words = folded.Split("\r\n ");
            Assert.All(words, word => Assert.True(word.Length <= 75));
            Assert.Equal(subject, string.Concat(words.Select(word => Decode(word[10..^2]))));
            Assert.Contains("Content-Type: text/plain; charset=utf-8", parts[1]);
            Assert.Contains("Content-Type: text/html; charset=utf-8", parts[2]);
            Assert.Equal(plain, Decode(parts[2].Split("\r\n--")[0]));
            Assert.Equal(html, Decode(parts[3].Split("\r\n--")[0]));
            return Reply(200, """{"id":"exemplo"}""");
        });
        using var http = new HttpClient(stub);
        var sender = new GmailEmailSender(http, Settings());
        var result = await sender.SendAsync(To, subject, plain, html, "aviso_123", CancellationToken.None);
        Assert.Equal(new MailResult(true, "accepted"), result);
        Assert.Equal(2, stub.Count);

        static string Decode(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }

    [Theory]
    [InlineData(400, """{"error":"invalid_grant","error_description":"detalhe privado"}""", "invalid_grant", false)]
    [InlineData(401, """{"error":"invalid_client"}""", "invalid_client", false)]
    [InlineData(403, """{"error":"access_denied"}""", "oauth_rejected", false)]
    [InlineData(200, """{"access_token":"exemplo","scope":"openid"}""", "insufficient_scope", false)]
    [InlineData(200, "{}", "oauth_unavailable", true)]
    [InlineData(307, "", "redirect_blocked", false)]
    [InlineData(503, "", "oauth_unavailable", true)]
    public async Task FalhaNaAutorizacaoNaoEnviaMensagemNemExpoeResposta(int status, string body, string code, bool retryable)
    {
        var stub = new Stub((request, _) =>
        {
            Assert.Equal(TokenUrl, request.RequestUri!.AbsoluteUri);
            return Reply(status, body);
        });
        using var http = new HttpClient(stub);
        var result = await Send(new GmailEmailSender(http, Settings()));
        Assert.Equal(new MailResult(false, code, retryable), result);
        Assert.Equal(1, stub.Count);
    }

    [Theory]
    [InlineData(429, "", "rate_limited", true, false)]
    [InlineData(403, """{"error":{"errors":[{"reason":"userRateLimitExceeded"}]}}""", "rate_limited", true, false)]
    [InlineData(403, """{"error":{"errors":[{"reason":"insufficientPermissions"}]}}""", "insufficient_scope", false, false)]
    [InlineData(403, "", "gmail_forbidden", false, false)]
    [InlineData(401, "", "gmail_unauthorized", false, false)]
    [InlineData(400, "detalhe privado", "gmail_rejected", false, false)]
    [InlineData(307, "", "redirect_blocked", false, false)]
    [InlineData(200, "{}", "delivery_unknown", false, true)]
    [InlineData(200, "resposta truncada", "delivery_unknown", false, true)]
    [InlineData(503, "", "delivery_unknown", false, true)]
    public async Task RecusasECasosAmbiguosNaoReenviamNoTransporte(int status, string body, string code, bool retryable, bool uncertain)
    {
        var stub = new Stub((request, _) => request.RequestUri!.AbsoluteUri == TokenUrl ? Token() : Reply(status, body));
        using var http = new HttpClient(stub);
        var result = await Send(new GmailEmailSender(http, Settings()));
        Assert.Equal(new MailResult(false, code, retryable, uncertain), result);
        Assert.Equal(2, stub.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterrupcaoDaRedeSoPermiteReagendarSeAindaNaoEnviou(bool beforeSend)
    {
        var stub = new Stub((request, _) =>
        {
            if (!beforeSend && request.RequestUri!.AbsoluteUri == TokenUrl) return Token();
            throw new HttpRequestException("detalhe privado");
        });
        using var http = new HttpClient(stub);
        var result = await Send(new GmailEmailSender(http, Settings()));
        Assert.Equal(beforeSend ? new MailResult(false, "oauth_unavailable", Retryable: true)
            : new MailResult(false, "delivery_unknown", Uncertain: true), result);
        Assert.Equal(beforeSend ? 1 : 2, stub.Count);
    }
}
