using System.Net.Mail;
using System.Text.RegularExpressions;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

internal sealed class PushDevice
{
    internal const string Table = "PushDevices";
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";

    private sealed record Keys(string? P256dh, string? Auth);
    private sealed record Subscription(string? Endpoint, Keys? Keys);
    private sealed record DeviceLookup(string? Endpoint);

    internal static bool Configured(IConfiguration config) =>
        Key(config["WebPush:PublicKey"], 87) && Key(config["WebPush:PrivateKey"], 43) &&
        config["WebPush:Subject"] is { } subject && subject.StartsWith("mailto:", StringComparison.Ordinal) &&
        MailAddress.TryCreate(subject[7..], out var contact) && contact.Address == subject[7..];

    private static bool Key(string? key, int size) =>
        key?.Length == size && Regex.IsMatch(key, "^[A-Za-z0-9_-]+$");

    internal static bool AllowedEndpoint(string? endpoint)
    {
        if (endpoint is not { Length: > 0 and <= 1024 } ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var url) ||
            url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
            url.Fragment.Length != 0 || url.AbsolutePath == "/") return false;
        var host = url.IdnHost;
        return (host == "fcm.googleapis.com" && url.AbsolutePath.StartsWith("/fcm/send/", StringComparison.Ordinal))
            || host is "updates.push.services.mozilla.com" or "push.services.mozilla.com" or "web.push.apple.com"
            || host.EndsWith(".notify.windows.com", StringComparison.Ordinal);
    }

    internal static void Configure(ModelBuilder model)
    {
        var entity = model.Entity<PushDevice>().ToTable(Table);
        entity.HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.Property(x => x.Endpoint).HasMaxLength(1024);
        entity.HasIndex(x => x.Endpoint).IsUnique();
        entity.Property(x => x.P256dh).HasMaxLength(87);
        entity.Property(x => x.Auth).HasMaxLength(22);
        var delivery = model.Entity<PushDelivery>().ToTable(PushDelivery.Table);
        delivery.HasKey(x => new { x.DeviceId, x.LocalDay });
        delivery.HasOne<PushDevice>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        delivery.HasIndex(x => x.LocalDay);
    }

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/dispositivo", Subscribe);
        group.MapPost("/dispositivo/status", Status);
        group.MapPost("/dispositivo/remover", Remove);
    }

    private static async Task<IResult> Subscribe(Subscription data, HttpContext ctx, AppDbContext db,
        IConfiguration config, CancellationToken ct)
    {
        if (!Configured(config))
            return Results.Problem(detail: "Web Push ainda não está configurado neste ambiente.", statusCode: 503);
        if (!AllowedEndpoint(data.Endpoint) || !Key(data.Keys?.P256dh, 87) || !Key(data.Keys?.Auth, 22))
            return Results.BadRequest(new { detail = "Inscrição de notificações inválida ou provedor não reconhecido." });
        var user = AccessPolicies.UserId(ctx.User);
        var devices = db.Set<PushDevice>();
        var item = await devices.SingleOrDefaultAsync(x => x.Endpoint == data.Endpoint, ct);
        if (item != null && item.UserId != user)
            return Results.Conflict(new { detail = "Esta inscrição pertence a outra conta. Desative-a neste aparelho e tente novamente." });
        if (item == null)
        {
            if (await devices.CountAsync(x => x.UserId == user, ct) >= 12)
                return Results.Conflict(new { detail = "Limite de aparelhos cadastrados atingido." });
            item = new PushDevice { UserId = user, Endpoint = data.Endpoint! };
            db.Add(item);
        }
        item.P256dh = data.Keys!.P256dh!;
        item.Auth = data.Keys.Auth!;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Status(DeviceLookup data, HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        Results.Ok(new
        {
            enabled = AllowedEndpoint(data.Endpoint) && await db.Set<PushDevice>().AnyAsync(x =>
                x.UserId == AccessPolicies.UserId(ctx.User) && x.Endpoint == data.Endpoint, ct)
        });

    private static async Task<IResult> Remove(DeviceLookup data, HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        if (AllowedEndpoint(data.Endpoint))
            await db.Set<PushDevice>().Where(x => x.UserId == AccessPolicies.UserId(ctx.User) &&
                x.Endpoint == data.Endpoint).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }
}

internal sealed class PushDelivery
{
    internal const string Table = "PushDeliveries";
    public Guid DeviceId { get; set; }
    public DateOnly LocalDay { get; set; }
}
