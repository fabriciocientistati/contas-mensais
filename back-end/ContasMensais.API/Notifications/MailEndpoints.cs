using System.Globalization;
using System.Security.Cryptography;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Services;
using Microsoft.EntityFrameworkCore;
using static ContasMensais.API.Authorization.AccessEndpoints;
using static ContasMensais.API.Authorization.SessionHandler;

namespace ContasMensais.API.Notifications;

internal static class MailEndpoints
{
    internal const int MaxFailures = 5;
    internal const string InvalidCode = "Código inválido ou expirado. Confira o e-mail ou solicite um novo código.";
    private sealed record Confirmation(string? Codigo);
    private sealed record Settings(bool? Enabled, int? Hour, int? DaysBefore, bool? IncludeLegacy, int? Version);

    public static void Map(RouteGroupBuilder group)
    {
        var mail = group.MapGroup("/avisos-email");
        mail.MapGet("", Read);
        mail.MapGet("/previa", Preview);
        mail.MapPut("", Update);
        mail.MapPost("/verificar", RequestCode).RequireRateLimiting("credentials");
        mail.MapPost("/confirmar", Confirm).RequireRateLimiting("credentials");
        mail.MapPost("/diagnostico", Diagnose).RequireAuthorization(AccessPolicies.ManageUsers)
            .RequireRateLimiting("credentials");
        MailRecipientEndpoints.Map(mail);
        MailOnDemand.Map(group);
    }

    // Um editor do espaço familiar não pode consultar nem alterar a entrega do titular.
    private static bool Own(HttpContext ctx) => FinanceAccess.Owner(ctx) == Current(ctx).Id;
    internal static bool Ready(IGmailSender sender) => sender.Enabled && sender.Configured;
    internal static IResult Unavailable() => Results.Problem(statusCode: 503,
        detail: "O envio por e-mail está indisponível. Peça ao administrador que confira a configuração.");
    private static bool Pending(MailPreference? item, SessionUser user, DateTime now) =>
        item is { CodeHash: not null, CodeSalt: not null, Failures: < MaxFailures } &&
        item.PendingEmail == user.Email && item.PendingUntilUtc > now;

    private static async Task<IResult> Read(HttpContext ctx, AppDbContext db, IGmailSender sender,
        TimeProvider clock, CancellationToken ct)
    {
        if (!Own(ctx)) return Results.Ok(new { own = false });
        var me = Current(ctx);
        var item = await db.Set<MailPreference>().AsNoTracking().SingleOrDefaultAsync(p => p.OwnerId == me.Id, ct);
        var schedule = await db.Set<DueSchedule>().AsNoTracking().SingleOrDefaultAsync(p => p.UserId == me.Id, ct);
        var verified = item?.VerifiedEmail == me.Email;
        var last = await db.Set<MailDelivery>().AsNoTracking().Where(d => d.OwnerId == me.Id && d.ChannelKey == "")
            .OrderByDescending(d => d.LocalDay)
            .Select(d => new { d.Status, d.Code, d.UpdatedAtUtc }).FirstOrDefaultAsync(ct);

        return Results.Ok(new
        {
            own = true, available = Ready(sender),
            serverStatus = !sender.Enabled ? "disabled" : sender.Configured ? "ready" : "incomplete",
            admin = me.PodeGerenciarUsuarios, me.Email, me.TimeZone, verified,
            pendingUntil = Pending(item, me, clock.GetUtcNow().UtcDateTime)
                ? DateTime.SpecifyKind(item!.PendingUntilUtc!.Value, DateTimeKind.Utc) : (DateTime?)null,
            enabled = verified && item!.Enabled,
            hour = item?.Hour ?? 8, daysBefore = item?.DaysBefore ?? 1,
            scheduledOffsets = schedule?.Selected,
            includeLegacy = me.PodeAcessarLegado && item?.IncludeLegacy == true,
            canIncludeLegacy = me.PodeAcessarLegado, version = item?.Version ?? 0,
            last = last is null ? null : new
            {
                last.Status, last.Code, at = DateTime.SpecifyKind(last.UpdatedAtUtc, DateTimeKind.Utc)
            }
        });
    }

    private static async Task<IResult> Preview(HttpContext ctx, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = Current(ctx);
        var space = FinanceAccess.Owner(ctx);
        var pref = await db.Set<MailPreference>().AsNoTracking().SingleOrDefaultAsync(p => p.OwnerId == me.Id, ct);
        var schedule = await db.Set<DueSchedule>().AsNoTracking().SingleOrDefaultAsync(p => p.UserId == me.Id, ct);
        if (space != me.Id) schedule ??= new DueSchedule();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime,
            TimeZoneInfo.FindSystemTimeZoneById(me.TimeZone)));
        var name = space == me.Id ? "Meu espaço" : await Family.Accessible(db, me.Id)
            .Where(s => s.Id == space).Select(s => s.Name).SingleOrDefaultAsync(ct);
        if (name == null) return Results.Forbid();
        var digest = await DueDigest.Build(db, space, today, today.AddDays(schedule == null ? pref?.DaysBefore ?? 1 : 7),
            space == me.Id && me.PodeAcessarLegado && pref?.IncludeLegacy == true, ct, schedule?.Dates(today), spaceName: name);
        return Results.Ok(new { html = digest?.Html });
    }

    private static async Task<IResult> Update(Settings input, HttpContext ctx, AppDbContext db,
        IGmailSender sender, CancellationToken ct)
    {
        if (!Own(ctx)) return Results.Forbid();
        var me = Current(ctx);
        if (input.Enabled is not bool enabled || input.Hour is not int hour || hour is < 0 or > 23 ||
            input.DaysBefore is not int days || days is < 0 or > 30 || input.Version is not int version ||
            input.IncludeLegacy is not bool legacy)
            return Invalid("Escolha uma hora de 0 a 23 e antecedência de 0 a 30 dias.");
        if (legacy && !me.PodeAcessarLegado) return Results.Forbid();
        var item = await db.Set<MailPreference>().SingleOrDefaultAsync(p => p.OwnerId == me.Id, ct);
        if ((item?.Version ?? 0) != version) return Conflict("As preferências mudaram. Atualize a tela.");
        if (enabled && !Ready(sender)) return Unavailable();
        if (enabled && item?.VerifiedEmail != me.Email) return Invalid("Confirme o seu e-mail antes de ativar.");
        if (item is null) db.Add(item = new MailPreference { OwnerId = me.Id });
        else item.Version++;
        item.Enabled = enabled;
        item.Hour = hour;
        item.DaysBefore = days;
        item.IncludeLegacy = legacy;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    internal static byte[] Derive(Guid user, string email, string code, string salt, Guid? scope = null) =>
        Rfc2898DeriveBytes.Pbkdf2(scope == null ? $"{user:N}\n{email}\n{code}" : $"{user:N}\n{scope:N}\n{email}\n{code}",
            Convert.FromBase64String(salt),
            600_000, HashAlgorithmName.SHA256, 32);

    private static async Task<IResult> RequestCode(HttpContext ctx, AppDbContext db, IGmailSender sender,
        TimeProvider clock, CancellationToken ct)
    {
        if (!Own(ctx)) return Results.Forbid();
        if (!Ready(sender)) return Unavailable();
        var me = Current(ctx);
        if (ValidEmail(me.Email) != me.Email) return Invalid("Confira o endereço de e-mail do cadastro.");
        var now = clock.GetUtcNow().UtcDateTime;
        var item = await db.Set<MailPreference>().SingleOrDefaultAsync(p => p.OwnerId == me.Id, ct);
        if (item?.VerifiedEmail == me.Email) return Conflict("O e-mail já está confirmado.");
        if (item?.RequestedAtUtc is DateTime requested && requested.AddMinutes(1) > now)
        {
            ctx.Response.Headers.RetryAfter = Math.Ceiling((requested.AddMinutes(1) - now).TotalSeconds)
                .ToString(CultureInfo.InvariantCulture);
            return Results.Problem(statusCode: 429, detail: "Aguarde um minuto entre solicitações de código.");
        }

        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        if (item is null) db.Add(item = new MailPreference { OwnerId = me.Id });
        else item.Version++;
        item.Enabled = false;
        item.VerifiedEmail = null;
        item.RequestedAtUtc = now;
        item.PendingEmail = me.Email;
        item.PendingUntilUtc = now.AddMinutes(10);
        item.Failures = 0;
        item.CodeSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        item.CodeHash = Convert.ToBase64String(Derive(me.Id, me.Email, code, item.CodeSalt));
        // A chave do titular e a versão reservam o desafio antes do envio, mesmo entre réplicas.
        await db.SaveChangesAsync(ct);

        var result = await SendCode(sender, me.Email, code, ct);
        if (result.Success) return Results.NoContent();
        if (result.Uncertain)
            return Results.Problem(statusCode: 503, detail:
                "Não foi possível confirmar o envio. Se o código chegar, você ainda pode usá-lo em até 10 minutos.");

        // Rejeição definitiva. Não invalide um eventual desafio mais recente.
        await db.Set<MailPreference>().Where(p => p.OwnerId == me.Id && p.CodeHash == item.CodeHash)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.PendingEmail, (string?)null)
                .SetProperty(p => p.PendingUntilUtc, (DateTime?)null)
                .SetProperty(p => p.CodeHash, (string?)null).SetProperty(p => p.CodeSalt, (string?)null)
                .SetProperty(p => p.Version, p => p.Version + 1), ct);
        return Results.Problem(statusCode: 503, detail: result.Retryable
            ? "O serviço de e-mail está temporariamente indisponível. Tente novamente em alguns minutos."
            : "O envio do código foi recusado. Peça ao administrador que verifique o serviço de e-mail.");
    }

    private static async Task<IResult> Confirm(Confirmation input, HttpContext ctx, AppDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (!Own(ctx)) return Results.Forbid();
        var me = Current(ctx);
        var code = input.Codigo?.Trim();
        var item = await db.Set<MailPreference>().SingleOrDefaultAsync(p => p.OwnerId == me.Id, ct);
        if (item is null || !Pending(item, me, clock.GetUtcNow().UtcDateTime)) return Invalid(InvalidCode);

        var valid = code is { Length: 6 } && code.All(char.IsAsciiDigit) &&
            CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(item.CodeHash!),
                Derive(me.Id, me.Email, code, item.CodeSalt!));
        if (valid) item.VerifiedEmail = me.Email;
        else item.Failures++;
        if (valid || item.Failures >= MaxFailures)
        {
            item.CodeSalt = item.CodeHash = item.PendingEmail = null;
            item.PendingUntilUtc = null;
        }
        item.Version++;
        await db.SaveChangesAsync(ct);
        return valid ? Results.NoContent() : Invalid(InvalidCode);
    }

    internal static Task<MailResult> SendCode(IGmailSender sender, string email, string code, CancellationToken ct)
    {
        const string notice = "O código vale por 10 minutos. Se não foi você, ignore esta mensagem.";
        return sender.SendAsync(email, "Confirme seu e-mail no Contas Mensais",
            $"Seu código de confirmação é {code}.\n\n{notice}",
            MailLayout.Page("Confirme seu e-mail", "Use o código para confirmar seu e-mail.", null, $"""
                <tr><td class="pad" style="padding:0 28px 26px;{MailLayout.Font};font-size:15px;line-height:22px;color:#172936">
                <div style="font-size:20px;line-height:28px;font-weight:700">Confirme seu e-mail</div>
                <div style="padding:6px 0 18px">Use este código em Configurações, Avisos, para confirmar seu e-mail.</div>
                <table {MailLayout.Table}><tr><td align="center" bgcolor="#eaf6f1" style="padding:18px;border-radius:12px;{MailLayout.Font};font-size:32px;line-height:40px;font-weight:700;letter-spacing:6px;color:#08785f">{code}</td></tr></table>
                </td></tr>
                """, notice), Guid.NewGuid().ToString("N"), ct);
    }

    private static async Task<IResult> Diagnose(HttpContext ctx, IGmailSender sender, CancellationToken ct)
    {
        if (!Own(ctx)) return Results.Forbid();
        var result = !sender.Enabled ? new MailResult(false, "disabled")
            : !sender.Configured ? new MailResult(false, "not_configured")
            : await sender.ProbeAsync(ct);
        var detail = result.Code switch
        {
            "oauth_ok" => "O Google aceitou a autorização. Este teste não envia e-mail nem confirma a entrega.",
            "disabled" => "O envio está desativado no servidor.",
            "not_configured" => "Confira o remetente e as credenciais do Gmail no servidor.",
            "invalid_grant" => "O Google recusou a autorização. Renove o acesso da conta remetente.",
            "invalid_client" => "Confira a identificação e o segredo do cliente OAuth no servidor.",
            "insufficient_scope" => "Autorize o aplicativo a enviar mensagens pelo Gmail.",
            "rate_limited" => "O Google limitou as solicitações. Aguarde antes de repetir o diagnóstico.",
            "oauth_unavailable" => "Não foi possível consultar o Google agora. Tente novamente mais tarde.",
            _ => "Não foi possível validar o acesso do Gmail. Confira a configuração do servidor."
        };
        return Results.Ok(new { result.Success, result.Code, detail });
    }
}
