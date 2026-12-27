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
            var user = group.Key;
            var devices = group.Select(x => x.Device).Where(x => PushDevice.AllowedEndpoint(x.Endpoint)).ToArray();
            var ids = devices.Select(x => x.Id).ToArray();
            var sent = await deliveries.Where(x => ids.Contains(x.DeviceId) && x.LocalDay == today)
                .Select(x => x.DeviceId).ToListAsync(ct);
            if (sent.Count == devices.Length) continue;
            var schedule = await db.Set<DueSchedule>().AsNoTracking()
                .SingleOrDefaultAsync(x => x.UserId == user, ct) ?? new DueSchedule();
            var dates = schedule.Dates(today);
            if (dates.Length == 0) continue;
            var spaces = Family.Accessible(db, user).Select(x => x.Id);
            if (!await db.Set<Entry>().AnyAsync(e => spaces.Contains(e.OwnerId) &&
                e.Kind == "despesa" && e.PaidDate == null && !e.Cancelled && dates.Contains(e.DueDate), ct)) continue;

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
                try
                {
                    await push.SendNotificationAsync(new PushSubscription(device.Endpoint, device.P256dh, device.Auth),
                        null, vapid, ct);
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
            }
        }
    }
}
