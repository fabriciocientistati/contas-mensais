using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

internal sealed class DueSchedule
{
    internal const string Table = "DueSchedules";
    internal static readonly int[] Offsets = [7, 3, 0, -1];
    public Guid UserId { get; set; }
    // Os quatro primeiros bits são os prazos. Os seguintes silenciam os avisos de SmartAlerts,
    // de modo que as preferências gravadas antes deles continuem com todos ligados.
    public int Mask { get; set; } = 15;
    public bool InApp { get; set; } = true;
    public int Version { get; set; } = 1;

    internal int[] Selected => Offsets.Where((_, index) => (Mask & (1 << index)) != 0).ToArray();
    internal string[] Alerts => SmartAlerts.Kinds.Where((_, index) => (Mask & MuteBit(index)) == 0).ToArray();
    private static int MuteBit(int index) => 1 << (Offsets.Length + index);
    internal DateOnly[] Dates(DateOnly today) => Selected.Select(today.AddDays).ToArray();

    internal static void Configure(ModelBuilder model)
    {
        var entity = model.Entity<DueSchedule>().ToTable(Table);
        entity.HasKey(x => x.UserId);
        entity.HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.Property(x => x.Version).IsConcurrencyToken();
        entity.Ignore(x => x.Selected);
        entity.Ignore(x => x.Alerts);
        PushDevice.Configure(model);
        AlertDelivery.Configure(model);
    }

    private sealed record Settings(int[]? Offsets, bool? InApp, int Version, string[]? Alerts = null);

    internal static void Map(WebApplication app)
    {
        var group = app.MapGroup("/avisos-vencimento").RequireAuthorization();
        group.MapGet("", Read);
        group.MapPut("", Save);
        PushDevice.Map(group);
    }

    private static async Task<IResult> Read(HttpContext ctx, AppDbContext db, IConfiguration config, CancellationToken ct)
    {
        var user = AccessPolicies.UserId(ctx.User);
        var schedule = await db.Set<DueSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.UserId == user, ct);
        return Results.Ok(new
        {
            offsets = schedule?.Selected ?? Offsets, inApp = schedule?.InApp ?? true, version = schedule?.Version ?? 0,
            alerts = schedule?.Alerts ?? SmartAlerts.Kinds,
            pushPublicKey = PushDevice.Configured(config) ? config["WebPush:PublicKey"] : null
        });
    }

    private static async Task<IResult> Save(Settings data, HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        if (data.Offsets is null || data.Offsets.Length > Offsets.Length ||
            data.Offsets.Distinct().Count() != data.Offsets.Length ||
            data.Offsets.Any(x => !Offsets.Contains(x)) || !data.InApp.HasValue ||
            data.Alerts?.Any(x => !SmartAlerts.Kinds.Contains(x)) == true)
            return Results.BadRequest(new { detail = "Confira os prazos e a preferência de alertas no aplicativo." });
        var user = AccessPolicies.UserId(ctx.User);
        var current = await db.Set<DueSchedule>().SingleOrDefaultAsync(x => x.UserId == user, ct);
        if ((current?.Version ?? 0) != data.Version)
            return Results.Conflict(new { detail = "Os prazos mudaram em outro dispositivo. Reabra a configuração." });
        if (current == null)
        {
            current = new DueSchedule { UserId = user };
            db.Add(current);
        }
        else current.Version++;
        // Um aplicativo ainda não atualizado não envia os avisos. A escolha anterior permanece.
        var alerts = data.Alerts ?? current.Alerts;
        current.Mask = 0;
        for (var index = 0; index < SmartAlerts.Kinds.Length; index++)
            if (!alerts.Contains(SmartAlerts.Kinds[index])) current.Mask |= MuteBit(index);
        foreach (var offset in data.Offsets) current.Mask |= 1 << Array.IndexOf(Offsets, offset);
        current.InApp = data.InApp.Value;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { version = current.Version });
    }
}
