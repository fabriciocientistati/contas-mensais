using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using ContasMensais.API.Services;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

public sealed class MailDispatcher(AppDbContext db, IGmailSender sender, TimeProvider clock, AuthSettings settings,
    ILogger<MailDispatcher> logger)
{
    private const int MaxAttempts = 3;
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    private IQueryable<MailDelivery> Deliveries => db.Set<MailDelivery>();
    private sealed record Destination
    {
        public required Guid OwnerId { get; init; }
        public required string Email { get; init; }
        public required string Zone { get; init; }
        public int Hour { get; init; }
        public int Days { get; init; }
        public bool IncludeLegacy { get; init; }
        public int Version { get; init; }
    }

    private IQueryable<Destination> Destinations =>
        from p in db.Set<MailPreference>()
        join user in db.Usuarios on p.OwnerId equals user.Id
        join profile in db.Profiles on p.OwnerId equals profile.UserId
        where p.Enabled && profile.Active && profile.DeletionRequestedUtc == null &&
              p.VerifiedEmail != null && p.VerifiedEmail == user.Email
        select new Destination
        {
            OwnerId = p.OwnerId, Email = user.Email, Zone = profile.TimeZone, Hour = p.Hour,
            Days = p.DaysBefore, IncludeLegacy = p.IncludeLegacy, Version = p.Version
        };

    public async Task RunAsync(CancellationToken ct = default)
    {
        if (!sender.Enabled || !sender.Configured) return;
        var now = UtcNow;
        // Uma interrupção após a reserva pode ter ocorrido depois da aceitação pelo Gmail.
        // Nunca reenviar às cegas uma entrega em estado incerto.
        await Deliveries.Where(m => m.Status == "sending" && m.UpdatedAtUtc < now.AddMinutes(-10))
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, "uncertain")
                .SetProperty(m => m.Code, "delivery_unknown").SetProperty(m => m.UpdatedAtUtc, now), ct);
        await Deliveries.Where(m => (m.Status == "pending" || m.Status == "retry") &&
                m.UpdatedAtUtc < now.AddDays(-2))
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, "skipped")
                .SetProperty(m => m.Code, "day_ended").SetProperty(m => m.UpdatedAtUtc, now), ct);

        const int size = 100;
        for (var offset = 0; ; offset += size)
        {
            var list = await Destinations.OrderBy(d => d.OwnerId).Skip(offset).Take(size).ToListAsync(ct);
            if (list.Count == 0) break;
            var ids = list.Select(d => d.OwnerId).ToArray();
            var since = DateOnly.FromDateTime(UtcNow).AddDays(-1);
            var deliveries = await Deliveries.AsNoTracking()
                .Where(m => ids.Contains(m.OwnerId) && m.LocalDay >= since)
                .ToDictionaryAsync(m => (m.OwnerId, m.LocalDay), ct);
            foreach (var target in list)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(target.Zone);
                    var local = TimeZoneInfo.ConvertTimeFromUtc(UtcNow, zone);
                    if (local.Hour < target.Hour) continue;
                    var day = DateOnly.FromDateTime(local);
                    var existing = deliveries.GetValueOrDefault((target.OwnerId, day));
                    if (existing is not null && (existing.Status is not ("pending" or "retry")
                        || existing.NextAttemptUtc > UtcNow)) continue;
                    await Process(target, day, existing, zone, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    logger.LogError("Processamento de vencimentos interrompido para uma conta ({Tipo}).",
                        error.GetType().Name);
                }
            }
            if (list.Count < size) break;
        }
    }

    private async Task Process(Destination target, DateOnly day, MailDelivery? delivery, TimeZoneInfo zone,
        CancellationToken ct)
    {
        var now = UtcNow;
        if (delivery is null)
        {
            delivery = new MailDelivery { OwnerId = target.OwnerId, LocalDay = day,
                UpdatedAtUtc = now, NextAttemptUtc = now };
            db.Add(delivery);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // Duas réplicas podem tentar criar a mesma janela diária.
                if (await Deliveries.AsNoTracking().AnyAsync(d => d.OwnerId == target.OwnerId &&
                    d.LocalDay == day, ct)) return;
                throw;
            }
            finally { db.Entry(delivery).State = EntityState.Detached; }
        }

        var id = delivery.Id;
        var attempt = delivery.Attempts + 1;
        var eligible = Deliveries.Where(m => m.Id == id && m.Attempts == delivery.Attempts &&
            (m.Status == "pending" || m.Status == "retry") && m.NextAttemptUtc <= now);
        var includeLegacy = target.IncludeLegacy && AccessPolicies.Permitted(target.OwnerId, settings.LegacyOwnerId);
        if (await Destinations.SingleOrDefaultAsync(p => p.OwnerId == target.OwnerId, ct) != target)
            return;
        DueDigest? message;
        DueSchedule? schedule;
        try
        {
            schedule = await db.Set<DueSchedule>().AsNoTracking()
                .SingleOrDefaultAsync(p => p.UserId == target.OwnerId, ct);
            var spaces = schedule == null ? null : await Family.Accessible(db, target.OwnerId)
                .Select(s => s.Id).ToArrayAsync(ct);
            message = await DueDigest.Build(db, target.OwnerId, day,
                day.AddDays(schedule == null ? target.Days : 7), includeLegacy, ct, schedule?.Dates(day), spaces);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException
            or System.Data.Common.DbException)
        {
            // Falha antes de chamar o Gmail. Não divulgar o conteúdo ou insistir a cada minuto.
            var retry = ex is System.Data.Common.DbException { IsTransient: true } && attempt < MaxAttempts;
            var nextTry = now.AddMinutes(attempt == 1 ? 5 : 20);
            var state = retry && DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nextTry, zone)) == day
                ? "retry" : "failed";
            await eligible.ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, state)
                .SetProperty(m => m.Code, "digest_failed").SetProperty(m => m.UpdatedAtUtc, now)
                .SetProperty(m => m.NextAttemptUtc, nextTry).SetProperty(m => m.Attempts, attempt), ct);
            logger.LogWarning("Não foi possível preparar o resumo de vencimentos ({Tipo}).", ex.GetType().Name);
            return;
        }

        if (message == null)
        {
            var nextPoll = now.AddMinutes(15);
            await eligible.ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, schedule == null ? "skipped" : "pending")
                .SetProperty(m => m.Code, "no_items").SetProperty(m => m.UpdatedAtUtc, now)
                .SetProperty(m => m.NextAttemptUtc, nextPoll), ct);
            return;
        }

        // O UPDATE condicional reserva o envio em uma operação atômica, sem transação aberta durante HTTP.
        if (await eligible.ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, "sending")
                .SetProperty(m => m.Code, "processing").SetProperty(m => m.Attempts, attempt)
                .SetProperty(m => m.UpdatedAtUtc, now), ct) != 1) return;

        var current = Deliveries.Where(m => m.Id == id && m.Status == "sending" && m.Attempts == attempt);
        var fresh = await Destinations.SingleOrDefaultAsync(p => p.OwnerId == target.OwnerId, ct);
        if (fresh != target || DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, zone)) != day)
        {
            await current.ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, "skipped")
                .SetProperty(m => m.Code, "preferences_changed").SetProperty(m => m.UpdatedAtUtc, now), ct);
            return;
        }

        MailResult result;
        try
        {
            result = await sender.SendAsync(target.Email, message.Subject, message.Text, message.Html,
                id.ToString("N"), ct);
        }
        catch (Exception)
        {
            // O provedor pode ter aceitado a mensagem antes da perda de conexão ou do encerramento.
            result = new(false, "delivery_unknown", Uncertain: true);
        }

        var finished = UtcNow;
        var next = finished.AddMinutes(attempt == 1 ? 5 : 20);
        var status = result.Success ? "sent" : result.Uncertain ? "uncertain" :
            result.Retryable && attempt < MaxAttempts &&
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(next, zone)) == day ? "retry" : "failed";
        await current.ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, status)
            .SetProperty(m => m.Code, result.Code).SetProperty(m => m.UpdatedAtUtc, finished)
            .SetProperty(m => m.NextAttemptUtc, next), CancellationToken.None);
        if (!result.Success)
            logger.LogWarning("Avisos de vencimento: {Estado}, motivo {Codigo}, tentativa {Tentativa}.",
                status, result.Code, attempt);
    }
}
