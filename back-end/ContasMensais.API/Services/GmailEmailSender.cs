using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using ContasMensais.API.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace ContasMensais.API.Services;

public sealed record MailResult(bool Success, string Code, bool Retryable = false, bool Uncertain = false);

public interface IGmailSender
{
    bool Enabled { get; }
    bool Configured { get; }
    Task<MailResult> ProbeAsync(CancellationToken ct);
    Task<MailResult> SendAsync(string to, string subject, string text, string html, string messageId, CancellationToken ct);
}

public sealed class GmailEmailSender(HttpClient http, IConfiguration config) : IGmailSender
{
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string SendUrl = "https://gmail.googleapis.com/gmail/v1/users/me/messages/send";
    private static readonly MailResult OAuthUnavailable = new(false, "oauth_unavailable", Retryable: true);
    private static readonly MailResult Limited = new(false, "rate_limited", Retryable: true);
    private static readonly MailResult Uncertain = new(false, "delivery_unknown", Uncertain: true);

    // A lista global de destinatários da versão anterior é ignorada, inclusive se ainda existir no ambiente.
    private readonly EmailSettings _email = new()
    {
        Enabled = bool.TryParse(config["EmailSettings:Enabled"], out var enabled) && enabled,
        Remetente = config["EmailSettings:Remetente"] ?? ""
    };
    private readonly GmailSettings _gmail = config.GetSection("GmailSettings").Get<GmailSettings>() ?? new();

    public bool Enabled => _email.Enabled;
    public bool Configured => SingleAddress(_email.Remetente)
        && !string.IsNullOrWhiteSpace(_gmail.ClientId)
        && !string.IsNullOrWhiteSpace(_gmail.ClientSecret)
        && !string.IsNullOrWhiteSpace(_gmail.RefreshToken);

    public async Task<MailResult> ProbeAsync(CancellationToken ct) => (await AuthorizeAsync(ct)).Result;

    public async Task<MailResult> SendAsync(string to, string subject, string text, string html,
        string messageId, CancellationToken ct)
    {
        if (!SingleAddress(to) || string.IsNullOrWhiteSpace(subject) || subject.Length > 500 ||
            subject.Any(char.IsControl) || string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(html) ||
            messageId is not { Length: > 0 and <= 128 } ||
            messageId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            return new(false, "invalid_message");

        var (authorization, token) = await AuthorizeAsync(ct);
        if (!authorization.Success) return authorization;

        using var request = new HttpRequestMessage(HttpMethod.Post, SendUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new { raw = Mime(to, subject, text, html, messageId) });

        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await http.SendAsync(request, deadline.Token);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400) return new(false, "redirect_blocked");
            if (status == 429) return Limited;
            if (status == 401) return new(false, "gmail_unauthorized");
            if (status == 403) return await ForbiddenAsync(response, deadline.Token);
            if (status is 408 or >= 500) return Uncertain;
            if (!response.IsSuccessStatusCode) return new(false, "gmail_rejected");

            using var json = await ReadAsync(response, deadline.Token);
            return !string.IsNullOrWhiteSpace(Field(json.RootElement, "id"))
                ? new(true, "accepted") : Uncertain;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            // Após o POST, o Gmail pode ter aceitado a mensagem mesmo sem conseguirmos ler a resposta.
            return Uncertain;
        }
    }

    private async Task<(MailResult Result, string? Token)> AuthorizeAsync(CancellationToken ct)
    {
        if (!Enabled) return (new(false, "disabled"), null);
        if (!Configured) return (new(false, "not_configured"), null);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _gmail.ClientId,
            ["client_secret"] = _gmail.ClientSecret,
            ["refresh_token"] = _gmail.RefreshToken,
            ["grant_type"] = "refresh_token"
        });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await http.PostAsync(TokenUrl, form, deadline.Token);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400) return (new(false, "redirect_blocked"), null);
            if (status == 429) return (Limited, null);
            if (status is 408 or >= 500) return (OAuthUnavailable, null);

            using var json = await ReadAsync(response, deadline.Token);
            var root = json.RootElement;
            if (!response.IsSuccessStatusCode)
            {
                // Não propagar mensagens externas, corpo da resposta ou credenciais aos logs e ao cliente.
                var code = Field(root, "error") switch
                {
                    "invalid_grant" => "invalid_grant",
                    "invalid_client" => "invalid_client",
                    "invalid_scope" => "insufficient_scope",
                    _ => "oauth_rejected"
                };
                return (new(false, code), null);
            }

            var token = Field(root, "access_token");
            if (string.IsNullOrWhiteSpace(token) || token.Any(c => c is < '!' or > '~'))
                return (OAuthUnavailable, null);
            if (root.TryGetProperty("scope", out var scope) && (scope.ValueKind != JsonValueKind.String ||
                !scope.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(CanSend)))
                return (new(false, "insufficient_scope"), null);
            return (new(true, "oauth_ok"), token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            // Falhou antes de enviar qualquer mensagem. É possível reagendar sem duplicar entregas.
            return (OAuthUnavailable, null);
        }
    }

    private static bool CanSend(string scope) => scope is
        "https://www.googleapis.com/auth/gmail.send" or "https://www.googleapis.com/auth/gmail.compose" or
        "https://www.googleapis.com/auth/gmail.modify" or "https://mail.google.com/";

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));

    private static string? Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static async Task<MailResult> ForbiddenAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = await ReadAsync(response, ct);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object && error.TryGetProperty("errors", out var errors) &&
                errors.ValueKind == JsonValueKind.Array)
            {
                foreach (var issue in errors.EnumerateArray())
                {
                    switch (Field(issue, "reason"))
                    {
                        case "rateLimitExceeded" or "userRateLimitExceeded" or "dailyLimitExceeded" or "quotaExceeded":
                            return Limited;
                        case "insufficientPermissions":
                            return new(false, "insufficient_scope");
                    }
                }
            }
        }
        catch (JsonException) { /* O status confirma a recusa mesmo sem uma causa estruturada. */ }
        return new(false, "gmail_forbidden");
    }

    private static bool SingleAddress(string value) =>
        value is { Length: > 2 and <= 254 } && value.All(c => c is >= '!' and <= '~' and not (',' or ';')) &&
        MailAddress.TryCreate(value, out var address) && address.Address == value && address.DisplayName.Length == 0;

    private string Mime(string to, string subject, string text, string html, string messageId)
    {
        var boundary = $"contas-{Guid.NewGuid():N}";
        var host = new MailAddress(_email.Remetente).Host;
        var date = DateTimeOffset.UtcNow.ToString("ddd, dd MMM yyyy HH:mm:ss +0000", CultureInfo.InvariantCulture);
        var mime = string.Join("\r\n",
            $"Date: {date}",
            $"Message-ID: <{messageId}@{host}>",
            $"From: Contas Mensais <{_email.Remetente}>",
            $"To: {to}",
            $"Subject: {EncodeSubject(subject)}",
            "MIME-Version: 1.0",
            "Content-Language: pt-BR",
            $"Content-Type: multipart/alternative; boundary=\"{boundary}\"",
            "",
            $"--{boundary}",
            "Content-Type: text/plain; charset=utf-8",
            "Content-Transfer-Encoding: base64",
            "",
            EncodeBody(text),
            $"--{boundary}",
            "Content-Type: text/html; charset=utf-8",
            "Content-Transfer-Encoding: base64",
            "",
            EncodeBody(html),
            $"--{boundary}--", "");
        return WebEncoders.Base64UrlEncode(Encoding.ASCII.GetBytes(mime));
    }

    private static string EncodeBody(string body) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(body.ReplaceLineEndings("\r\n")),
            Base64FormattingOptions.InsertLineBreaks);

    // Dobra o assunto entre palavras codificadas, respeitando os limites de MIME e os caracteres UTF-8.
    private static string EncodeSubject(string subject)
    {
        var bytes = Encoding.UTF8.GetBytes(subject);
        var words = new List<string>();
        for (var start = 0; start < bytes.Length;)
        {
            var end = Math.Min(start + 42, bytes.Length);
            while (end < bytes.Length && (bytes[end] & 0xc0) == 0x80) end--;
            words.Add($"=?UTF-8?B?{Convert.ToBase64String(bytes, start, end - start)}?=");
            start = end;
        }
        return string.Join("\r\n ", words);
    }
}
