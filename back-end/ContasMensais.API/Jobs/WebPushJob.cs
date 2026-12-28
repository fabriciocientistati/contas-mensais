using System.Net;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Notifications;
using Microsoft.EntityFrameworkCore;
using WebPush;

namespace ContasMensais.API.Jobs;

internal sealed class WebPushJob(IServiceScopeFactory scopes, TimeProvider clock, IHttpClientFactory clients,
    IConfiguration config, ILogger<WebPushJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await Check(scope.ServiceProvider.GetRequiredService<AppDbContext>(), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning("Falha na verificação Web Push ({Tipo}).", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    internal async Task Check(AppDbContext db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var utcDay = DateOnly.FromDateTime(now.UtcDateTime);
        var deliveries = db.Set<PushDelivery>();
        await deliveries.Where(x => x.LocalDay < utcDay.AddDays(-35)).ExecuteDeleteAsync(ct);
        await db.Set<AlertDelivery>().Where(x => x.LocalDay < utcDay.AddDays(-100)).ExecuteDeleteAsync(ct);
        var pending = from device in db.Set<PushDevice>().AsNoTracking()
                      join profile in db.Profiles on device.UserId equals profile.UserId
                      where profile.Active && profile.DeletionRequestedUtc == null
                      select new { Device = device, profile.TimeZone };
        var candidates = await pending.ToListAsync(ct);
        using var http = clients.CreateClient("due-push");
        using var push = new WebPushClient(http);
        var vapid = new VapidDetails(config["WebPush:Subject"], config["WebPush:PublicKey"], config["WebPush:PrivateKey"]);
        foreach (var group in candidates.GroupBy(x => x.Device.UserId))
        {
            var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(group.First().TimeZone));
            if (local.Hour < 8) continue;
            var today = DateOnly.FromDateTime(local.DateTime);
            var devices = group.Select(x => x.Device).Where(x => PushDevice.AllowedEndpoint(x.Endpoint)).ToArray();
            if (devices.Length == 0) continue;
            var schedule = await db.Set<DueSchedule>().AsNoTracking()
                .SingleOrDefaultAsync(x => x.UserId == group.Key, ct) ?? new DueSchedule();
            await SendDue(db, push, vapid, group.Key, today, devices, schedule, ct);
            try
            {
                await SendAlerts(db, push, vapid, group.Key, today, devices, schedule.Alerts, ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                // Um aviso que não pôde ser calculado não atrapalha os lembretes das outras pessoas.
                logger.LogWarning("Avisos do orçamento não verificados ({Tipo}).", error.GetType().Name);
            }
        }
    }

    private async Task SendDue(AppDbContext db, WebPushClient push, VapidDetails vapid, Guid user, DateOnly today,
        PushDevice[] devices, DueSchedule schedule, CancellationToken ct)
    {
        var deliveries = db.Set<PushDelivery>();
        var ids = devices.Select(x => x.Id).ToArray();
        var sent = await deliveries.Where(x => ids.Contains(x.DeviceId) && x.LocalDay == today)
            .Select(x => x.DeviceId).ToListAsync(ct);
        if (sent.Count == devices.Length) return;
        var dates = schedule.Dates(today);
        if (dates.Length == 0) return;
        var spaces = Family.Accessible(db, user).Select(x => x.Id);
        if (!await db.Set<Entry>().AnyAsync(e => spaces.Contains(e.OwnerId) &&
            e.Kind == "despesa" && e.PaidDate == null && !e.Cancelled && dates.Contains(e.DueDate), ct)) return;

        foreach (var device in devices.Where(x => !sent.Contains(x.Id)))
        {
            var reserved = new PushDelivery { DeviceId = device.Id, LocalDay = today };
            db.Add(reserved);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.Entry(reserved).State = EntityState.Detached;
                if (await deliveries.AnyAsync(x => x.DeviceId == device.Id && x.LocalDay == today, ct) ||
                    !await db.Set<PushDevice>().AnyAsync(x => x.Id == device.Id, ct)) continue;
                throw;
            }
            db.Entry(reserved).State = EntityState.Detached;
            await Send(db, push, vapid, device, null, ct);
        }
    }

    private async Task SendAlerts(AppDbContext db, WebPushClient push, VapidDetails vapid, Guid user, DateOnly today,
        PushDevice[] devices, string[] kinds, CancellationToken ct)
    {
        if (kinds.Length == 0 || !await SmartAlerts.Reserve(db, user, today, ct)) return;
        var message = await SmartAlerts.Build(db, user, today, kinds, ct);
        if (message == null) return;
        var delivered = false;
        foreach (var device in devices) delivered |= await Send(db, push, vapid, device, message.Payload, ct);
        // Sem nenhuma entrega confirmada, o aviso volta a ser tentado no dia seguinte.
        if (!delivered) return;
        db.AddRange(message.Deliveries);
        await db.SaveChangesAsync(ct);
        foreach (var delivery in message.Deliveries) db.Entry(delivery).State = EntityState.Detached;
    }

    private async Task<bool> Send(AppDbContext db, WebPushClient push, VapidDetails vapid, PushDevice device,
        string? payload, CancellationToken ct)
    {
        try
        {
            await push.SendNotificationAsync(new PushSubscription(device.Endpoint, device.P256dh, device.Auth),
                payload, vapid, ct);
            return true;
        }
        catch (WebPushException error) when (error.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            await db.Set<PushDevice>().Where(x => x.Id == device.Id && x.Endpoint == device.Endpoint)
                .ExecuteDeleteAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Preserva a reserva quando a confirmação do provedor é incerta.
            logger.LogWarning("Envio Web Push não confirmado ({Tipo}).", error.GetType().Name);
        }
        return false;
    }
}
