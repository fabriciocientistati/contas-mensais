using System.Security.Cryptography;
using System.Text;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

public sealed class MailPreference
{
    public Guid OwnerId { get; set; }
    public bool Enabled { get; set; }
    public int Hour { get; set; } = 8;
    public int DaysBefore { get; set; } = 1;
    public bool IncludeLegacy { get; set; }
    public string? VerifiedEmail { get; set; }
    public string? PendingEmail { get; set; }
    public string? CodeHash { get; set; }
    public string? CodeSalt { get; set; }
    public DateTime? PendingUntilUtc { get; set; }
    public DateTime? RequestedAtUtc { get; set; }
    public int Failures { get; set; }
    public int Version { get; set; } = 1;
}

// O registro de entrega contém somente metadados. Cada tentativa consulta as despesas atuais.
public sealed class MailDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string ChannelKey { get; set; } = "";
    public DateOnly LocalDay { get; set; }
    public string Status { get; set; } = "pending";
    public string Code { get; set; } = "pending";
    public int Attempts { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime NextAttemptUtc { get; set; }
}

internal sealed class MailRecipient
{
    internal const string Table = "MailRecipients";
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid SpaceId { get; set; }
    public string Email { get; set; } = "";
    public int Slot { get; set; }
    public bool Verified { get; set; }
    public bool Enabled { get; set; }
    public int Hour { get; set; } = 8;
    public string? CodeHash { get; set; }
    public string? CodeSalt { get; set; }
    public DateTime? PendingUntilUtc { get; set; }
    public DateTime? RequestedAtUtc { get; set; }
    public int Failures { get; set; }
    public int Version { get; set; } = 1;

    internal static string DeliveryKey(Guid space, string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{space:N}/{email}")));
}

internal static class MailModel
{
    internal const string Preferences = "MailPreferences";
    internal const string Deliveries = "MailDeliveries";

    internal static void Configure(ModelBuilder model)
    {
        var pref = model.Entity<MailPreference>().ToTable(Preferences);
        pref.HasKey(x => x.OwnerId);
        pref.HasOne<Usuario>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        pref.HasIndex(x => new { x.Enabled, x.OwnerId });
        pref.Property(x => x.Version).IsConcurrencyToken();

        var delivery = model.Entity<MailDelivery>().ToTable(Deliveries);
        delivery.HasOne<Usuario>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        delivery.Property(x => x.ChannelKey).HasMaxLength(64).HasDefaultValue("");
        delivery.HasIndex(x => new { x.OwnerId, x.LocalDay, x.ChannelKey }).IsUnique();
        delivery.HasIndex(x => new { x.Status, x.UpdatedAtUtc });

        var recipient = model.Entity<MailRecipient>().ToTable(MailRecipient.Table);
        recipient.HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        recipient.HasOne<FinancialSpace>().WithMany().HasForeignKey(x => x.SpaceId).OnDelete(DeleteBehavior.Cascade);
        recipient.Property(x => x.Email).HasMaxLength(254);
        recipient.Property(x => x.Version).IsConcurrencyToken();
        recipient.HasIndex(x => new { x.SpaceId, x.Email }).IsUnique();
        recipient.HasIndex(x => new { x.UserId, x.SpaceId, x.Slot }).IsUnique();
    }
}
