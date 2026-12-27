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
        public required Guid SpaceId { get; init; }
        public Guid? RecipientId { get; init; }
        public string Key => RecipientId == null ? "" : MailRecipient.DeliveryKey(SpaceId, Email);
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
            OwnerId = p.OwnerId, SpaceId = p.OwnerId, Email = user.Email, Zone = profile.TimeZone, Hour = p.Hour,
            Days = p.DaysBefore, IncludeLegacy = p.IncludeLegacy, Version = p.Version
        };

    private IQueryable<Destination> AdditionalDestinations =>
        from r in db.Set<MailRecipient>()
        join profile in db.Profiles on r.UserId equals profile.UserId
        join user in db.Usuarios on r.UserId equals user.Id
        where r.Enabled && r.Verified && profile.Active && profile.DeletionRequestedUtc == null
            && (r.SpaceId != r.UserId || r.Email != user.Email)
        select new Destination
        {
            OwnerId = r.UserId, SpaceId = r.SpaceId, RecipientId = r.Id,
            Email = r.Email, Zone = profile.TimeZone, Hour = r.Hour, Version = r.Version,
            Days = db.Set<MailPreference>().Where(p => p.OwnerId == r.UserId)
                .Select(p => (int?)p.DaysBefore).FirstOrDefault() ?? 1
        };

    private Task<Destination?> Current(Destination target, CancellationToken ct) =>
        target.RecipientId is Guid id
            ? AdditionalDestinations.SingleOrDefaultAsync(p => p.RecipientId == id, ct)
            : Destinations.SingleOrDefaultAsync(p => p.OwnerId == target.OwnerId, ct);

    private Task<Family.Access?> SharedSpace(Destination target, CancellationToken ct) =>
        Family.Accessible(db, target.OwnerId).SingleOrDefaultAsync(s => s.Id == target.SpaceId, ct);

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

        await RunDestinations(Destinations.OrderBy(d => d.OwnerId), ct);
        await RunDestinations(AdditionalDestinations.OrderBy(d => d.OwnerId).ThenBy(d => d.RecipientId), ct);
    }

    private async Task RunDestinations(IOrderedQueryable<Destination> combinations, CancellationToken ct)
    {
        const int size = 100;
        for (var offset = 0; ; offset += size)
        {
            var list = await combinations.Skip(offset).Take(size).ToListAsync(ct);
            if (list.Count == 0) break;
            var ids = list.Select(d => d.OwnerId).ToArray();
            var keys = list.Select(d => d.Key).Distinct().ToArray();
            var since = DateOnly.FromDateTime(UtcNow).AddDays(-1);
            var deliveries = await Deliveries.AsNoTracking()
                .Where(m => ids.Contains(m.OwnerId) && keys.Contains(m.ChannelKey) && m.LocalDay >= since)
                .ToDictionaryAsync(m => (m.OwnerId, m.LocalDay, m.ChannelKey), ct);
            foreach (var target in list)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(target.Zone);
                    var local = TimeZoneInfo.ConvertTimeFromUtc(UtcNow, zone);
                    if (local.Hour < target.Hour) continue;
                    var day = DateOnly.FromDateTime(local);
                    var existing = deliveries.GetValueOrDefault((target.OwnerId, day, target.Key));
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
        var isShared = target.OwnerId != target.SpaceId;
        var shared = isShared ? await SharedSpace(target, ct) : null;
        if (isShared && shared == null) return;
        var key = target.Key;
        if (delivery is null)
        {
            delivery = new MailDelivery { OwnerId = target.OwnerId, LocalDay = day,
                ChannelKey = key, UpdatedAtUtc = now, NextAttemptUtc = now };
            db.Add(delivery);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // Duas réplicas podem tentar criar a mesma janela diária.
                if (await Deliveries.AsNoTracking().AnyAsync(d => d.OwnerId == target.OwnerId &&
                    d.LocalDay == day && d.ChannelKey == key, ct)) return;
                throw;
            }
            finally { db.Entry(delivery).State = EntityState.Detached; }
        }

        var id = delivery.Id;
        var attempt = delivery.Attempts + 1;
        var eligible = Deliveries.Where(m => m.Id == id && m.Attempts == delivery.Attempts &&
            (m.Status == "pending" || m.Status == "retry") && m.NextAttemptUtc <= now);
        var includeLegacy = target.IncludeLegacy && AccessPolicies.Permitted(target.OwnerId, settings.LegacyOwnerId);
        if (await Current(target, ct) != target)
            return;
        DueDigest? message;
        DueSchedule? schedule;
        try
        {
            schedule = await db.Set<DueSchedule>().AsNoTracking()
                .SingleOrDefaultAsync(p => p.UserId == target.OwnerId, ct);
            if (isShared) schedule ??= new DueSchedule();
            message = await DueDigest.Build(db, target.SpaceId, day,
                day.AddDays(schedule == null ? target.Days : 7), includeLegacy, ct, schedule?.Dates(day),
                shared?.Name ?? "Meu espaço");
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
        var fresh = await Current(target, ct);
        if (fresh != target || isShared && await SharedSpace(target, ct) == null ||
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(UtcNow, zone)) != day)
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
