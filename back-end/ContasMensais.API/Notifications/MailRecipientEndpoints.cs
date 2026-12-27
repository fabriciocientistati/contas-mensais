using System.Globalization;
using System.Security.Cryptography;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Services;
using Microsoft.EntityFrameworkCore;
using static ContasMensais.API.Authorization.AccessEndpoints;
using static ContasMensais.API.Authorization.SessionHandler;
using static ContasMensais.API.Notifications.MailEndpoints;

namespace ContasMensais.API.Notifications;

internal static class MailRecipientEndpoints
{
    private const int Limit = 5;
    private sealed record Address(string? Email);
    private sealed record Confirmation(string? Codigo);
    private sealed record Settings(bool? Enabled, int? Hour, int? Version);

    internal static void Map(RouteGroupBuilder mail)
    {
        var group = mail.MapGroup("/destinatarios");
        group.MapGet("", Read);
        group.MapPost("", Add).RequireRateLimiting("credentials");
        group.MapPost("/{id:guid}/verificar", RequestCode).RequireRateLimiting("credentials");
        group.MapPost("/{id:guid}/confirmar", Confirm).RequireRateLimiting("credentials");
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Remove);
    }

    private static IQueryable<MailRecipient> Mine(HttpContext ctx, AppDbContext db)
    {
        var user = Current(ctx).Id;
        var space = FinanceAccess.Owner(ctx);
        return db.Set<MailRecipient>().Where(r => r.UserId == user && r.SpaceId == space);
    }

    private static bool Pending(MailRecipient item, DateTime now) =>
        !item.Verified && item.CodeHash != null && item.CodeSalt != null && item.Failures < MaxFailures &&
        item.PendingUntilUtc > now;

    private static async Task<IResult> Read(HttpContext ctx, AppDbContext db, IGmailSender sender,
        TimeProvider clock, CancellationToken ct)
    {
        var me = Current(ctx);
        var space = FinanceAccess.Owner(ctx);
        var personal = space == me.Id;
        var now = clock.GetUtcNow().UtcDateTime;
        var entries = await Mine(ctx, db).AsNoTracking().OrderBy(r => r.Slot).ToListAsync(ct);
        var keys = entries.Select(r => MailRecipient.DeliveryKey(space, r.Email)).ToArray();
        var recent = DateOnly.FromDateTime(now).AddDays(-30);
        var activity = await db.Set<MailDelivery>().AsNoTracking()
            .Where(d => d.OwnerId == me.Id && d.LocalDay >= recent && keys.Contains(d.ChannelKey))
            .OrderByDescending(d => d.LocalDay).ToListAsync(ct);
        var latest = activity.GroupBy(d => d.ChannelKey).ToDictionary(days => days.Key, days => days.First());
        var schedule = await db.Set<DueSchedule>().AsNoTracking().SingleOrDefaultAsync(p => p.UserId == me.Id, ct);

        return Results.Ok(new
        {
            available = Ready(sender), timeZone = me.TimeZone, personal, limit = Limit,
            accountEmail = me.Email, offsets = schedule?.Selected ?? (personal ? null : DueSchedule.Offsets),
            recipients = entries.Select(r =>
            {
                var tracking = latest.GetValueOrDefault(MailRecipient.DeliveryKey(space, r.Email));
                return new
                {
                    r.Id, r.Email, r.Verified, r.Enabled, r.Hour, r.Version,
                    pendingUntil = Pending(r, now) ? DateTime.SpecifyKind(r.PendingUntilUtc!.Value, DateTimeKind.Utc) : (DateTime?)null,
                    last = tracking == null ? null : new
                    {
                        tracking.Status, tracking.Code, at = DateTime.SpecifyKind(tracking.UpdatedAtUtc, DateTimeKind.Utc)
                    }
                };
            })
        });
    }

    private static async Task<IResult> Add(Address input, HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        var email = ValidEmail(input.Email);
        if (email == null) return Invalid("Informe um endereço de e-mail válido.");
        var me = Current(ctx);
        var space = FinanceAccess.Owner(ctx);
        if (space == me.Id && email == me.Email) return Conflict("O e-mail da conta já está nesta página.");
        if (await db.Set<MailRecipient>().AnyAsync(r => r.SpaceId == space && r.Email == email, ct))
            return Conflict("Este endereço já está cadastrado neste espaço.");
        var slots = await Mine(ctx, db).Select(r => r.Slot).ToListAsync(ct);
        var slot = Enumerable.Range(1, Limit).FirstOrDefault(n => !slots.Contains(n));
        if (slot == 0) return Conflict("Você atingiu o limite de destinatários deste espaço.");
        var item = new MailRecipient { UserId = me.Id, SpaceId = space, Email = email, Slot = slot };
        db.Add(item);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { item.Id });
    }

    private static async Task<IResult> RequestCode(Guid id, HttpContext ctx, AppDbContext db, IGmailSender sender,
        TimeProvider clock, CancellationToken ct)
    {
        var item = await Mine(ctx, db).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (item == null) return Results.NotFound();
        if (item.Verified) return Conflict("O endereço já está confirmado.");
        if (!Ready(sender)) return Unavailable();
        var now = clock.GetUtcNow().UtcDateTime;
        if (item.RequestedAtUtc is DateTime requested && requested.AddMinutes(1) > now)
        {
            ctx.Response.Headers.RetryAfter = Math.Ceiling((requested.AddMinutes(1) - now).TotalSeconds)
                .ToString(CultureInfo.InvariantCulture);
            return Results.Problem(statusCode: 429, detail: "Aguarde um minuto para solicitar outro código.");
        }
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        item.RequestedAtUtc = now;
        item.PendingUntilUtc = now.AddMinutes(10);
        item.Failures = 0;
        item.CodeSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        item.CodeHash = Convert.ToBase64String(Derive(item.UserId, item.Email, code, item.CodeSalt, item.Id));
        item.Version++;
        await db.SaveChangesAsync(ct);
        var result = await SendCode(sender, item.Email, code, ct);
        if (result.Success) return Results.NoContent();
        if (result.Uncertain)
            return Results.Problem(statusCode: 503, detail:
                "O envio ficou sem confirmação. Se o código chegar, use-o em até 10 minutos.");
        await Mine(ctx, db).Where(r => r.Id == id && r.Version == item.Version)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CodeHash, (string?)null)
                .SetProperty(r => r.CodeSalt, (string?)null).SetProperty(r => r.PendingUntilUtc, (DateTime?)null)
                .SetProperty(r => r.Version, r => r.Version + 1), ct);
        return Results.Problem(statusCode: 503, detail: "O código não pôde ser enviado. Verifique a conexão de e-mail.");
    }

    private static async Task<IResult> Confirm(Guid id, Confirmation input, HttpContext ctx, AppDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var item = await Mine(ctx, db).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (item == null) return Results.NotFound();
        if (!Pending(item, clock.GetUtcNow().UtcDateTime)) return Invalid(InvalidCode);
        var code = input.Codigo?.Trim();
        var valid = code is { Length: 6 } && code.All(char.IsAsciiDigit) &&
            CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(item.CodeHash!),
                Derive(item.UserId, item.Email, code, item.CodeSalt!, item.Id));
        if (valid) item.Verified = true;
        else item.Failures++;
        if (valid || item.Failures >= MaxFailures)
        {
            item.CodeSalt = item.CodeHash = null;
            item.PendingUntilUtc = null;
        }
        item.Version++;
        await db.SaveChangesAsync(ct);
        return valid ? Results.NoContent() : Invalid(InvalidCode);
    }

    private static async Task<IResult> Update(Guid id, Settings input, HttpContext ctx, AppDbContext db,
        IGmailSender sender, CancellationToken ct)
    {
        var item = await Mine(ctx, db).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (item == null) return Results.NotFound();
        if (input.Enabled is not bool enabled || input.Hour is not int hour || hour is < 0 or > 23)
            return Invalid("Escolha um horário válido para o resumo.");
        if (input.Version != item.Version) return Conflict("Este destinatário foi atualizado. Reabra a configuração.");
        if (enabled && !item.Verified) return Invalid("Confirme o endereço antes de ativar o resumo.");
        if (enabled && !Ready(sender)) return Unavailable();
        item.Enabled = enabled;
        item.Hour = hour;
        item.Version++;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Remove(Guid id, HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        var removed = await Mine(ctx, db).Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        return removed == 0 ? Results.NotFound() : Results.NoContent();
    }
}
