using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ContasMensais.API.Finance;

public sealed class Wallet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public long OpeningCents { get; set; }
    public DateOnly OpeningDate { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class Category
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public int Version { get; set; } = 1;
}

public sealed class Entry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public long AmountCents { get; set; }
    public DateOnly DueDate { get; set; }
    public DateOnly? Competence { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? WalletId { get; set; }
    public Guid? SeriesId { get; set; }
    public int? Installment { get; set; }
    public int? InstallmentCount { get; set; }
    public long? ContractCents { get; set; }
    public string? SeriesKind { get; set; }
    public bool Cancelled { get; set; }
    public DateOnly? PaidDate { get; set; }
    public Guid? PaidWalletId { get; set; }
    public Guid? CardId { get; set; }
    public Guid? PurchaseId { get; set; }
    public string? ExternalKey { get; set; }
    public int Version { get; set; } = 1;
}

// A âncora fixa preserva o dia original depois de fevereiro, inclusive ao retomar a geração.
internal sealed class EntrySeries
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string SeriesKind { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public long AmountCents { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? WalletId { get; set; }
    public DateOnly Anchor { get; set; }
    public DateOnly? AnchorCompetence { get; set; }
    public int AnchorNumber { get; set; } = 1;
    public int NextNumber { get; set; } = 1;
    public DateOnly? EndDate { get; set; }
    public int? Count { get; set; }
    public bool Ended { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class Transfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid FromWalletId { get; set; }
    public Guid ToWalletId { get; set; }
    public long AmountCents { get; set; }
    public DateOnly Date { get; set; }
    public Guid ActorId { get; set; }
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
}

// Histórico imutável. Somente liquidação e estorno movimentam o caixa.
public sealed class EntryEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public long AmountCents { get; set; }
    public DateOnly DueDate { get; set; }
    public DateOnly Date { get; set; }
    public Guid? WalletId { get; set; }
    public long DeltaCents { get; set; }
    public int Version { get; set; }
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class RequestReceipt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid RequestId { get; set; }
    public string Fingerprint { get; set; } = "";
    public int Status { get; set; }
    public string? Response { get; set; }
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
}

public static partial class FinanceModule
{
    public static void Configure(ModelBuilder model)
    {
        EntityTypeBuilder<T> Owned<T>(string table) where T : class
        {
            var entity = model.Entity<T>();
            entity.ToTable(table);
            entity.HasOne<FinancialSpace>().WithMany().HasForeignKey("OwnerId").OnDelete(DeleteBehavior.Restrict);
            return entity;
        }

        var wallets = Owned<Wallet>("Wallets");
        wallets.HasAlternateKey(w => new { w.OwnerId, w.Id });
        wallets.HasIndex(w => new { w.OwnerId, w.Name }).IsUnique();
        wallets.Property(w => w.Version).IsConcurrencyToken();

        MainWallet.Configure(model);

        var categories = Owned<Category>("Categories");
        categories.HasAlternateKey(c => new { c.OwnerId, c.Id });
        categories.HasIndex(c => new { c.OwnerId, c.Name }).IsUnique();
        categories.Property(c => c.Version).IsConcurrencyToken();

        var series = Owned<EntrySeries>("EntrySeries");
        series.HasAlternateKey(s => new { s.OwnerId, s.Id });
        series.Property(s => s.Version).IsConcurrencyToken();
        series.HasOne<Category>().WithMany().HasForeignKey(s => new { s.OwnerId, s.CategoryId })
            .HasPrincipalKey(c => new { c.OwnerId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        series.HasOne<Wallet>().WithMany().HasForeignKey(s => new { s.OwnerId, s.WalletId })
            .HasPrincipalKey(w => new { w.OwnerId, w.Id }).OnDelete(DeleteBehavior.Restrict);

        var entries = Owned<Entry>("Entries");
        entries.HasAlternateKey(e => new { e.OwnerId, e.Id });
        entries.HasIndex(e => new { e.OwnerId, e.DueDate });
        entries.HasIndex(e => new { e.OwnerId, e.SeriesId, e.Installment }).IsUnique();
        entries.HasIndex(e => new { e.OwnerId, e.ExternalKey }).IsUnique();
        entries.Property(e => e.ExternalKey).HasMaxLength(64);
        entries.Property(e => e.Version).IsConcurrencyToken();
        entries.HasOne<EntrySeries>().WithMany().HasForeignKey(e => new { e.OwnerId, e.SeriesId })
            .HasPrincipalKey(s => new { s.OwnerId, s.Id }).OnDelete(DeleteBehavior.Restrict);
        entries.HasOne<Category>().WithMany().HasForeignKey(e => new { e.OwnerId, e.CategoryId })
            .HasPrincipalKey(c => new { c.OwnerId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        entries.HasOne<Wallet>().WithMany().HasForeignKey(e => new { e.OwnerId, e.WalletId })
            .HasPrincipalKey(w => new { w.OwnerId, w.Id }).OnDelete(DeleteBehavior.Restrict);
        entries.HasOne<Wallet>().WithMany().HasForeignKey(e => new { e.OwnerId, e.PaidWalletId })
            .HasPrincipalKey(w => new { w.OwnerId, w.Id }).OnDelete(DeleteBehavior.Restrict);

        var paymentCodes = model.Entity<EntryPaymentCodes>();
        var responsibilities = model.Entity<EntryResponsibility>();
        responsibilities.ToTable(EntryResponsibility.Table);
        responsibilities.HasKey(x => new { x.OwnerId, x.EntryId });
        responsibilities.HasOne<Entry>().WithOne()
            .HasForeignKey<EntryResponsibility>(x => new { x.OwnerId, x.EntryId })
            .HasPrincipalKey<Entry>(e => new { e.OwnerId, e.Id }).OnDelete(DeleteBehavior.Cascade);
        paymentCodes.ToTable(EntryPaymentCodes.Table);
        paymentCodes.HasKey(c => new { c.OwnerId, c.EntryId });
        paymentCodes.HasOne<Entry>().WithOne().HasForeignKey<EntryPaymentCodes>(c => new { c.OwnerId, c.EntryId })
            .HasPrincipalKey<Entry>(e => new { e.OwnerId, e.Id }).OnDelete(DeleteBehavior.Cascade);
        paymentCodes.Property(c => c.Boleto).HasMaxLength(48);
        paymentCodes.Property(c => c.Pix).HasMaxLength(1024);

        EntryReceipt.Configure(model);

        var transfers = Owned<Transfer>("Transfers");
        transfers.HasIndex(t => new { t.OwnerId, t.Date });
        transfers.HasOne<Wallet>().WithMany().HasForeignKey(t => new { t.OwnerId, t.FromWalletId })
            .HasPrincipalKey(w => new { w.OwnerId, w.Id }).OnDelete(DeleteBehavior.Restrict);
        transfers.HasOne<Wallet>().WithMany().HasForeignKey(t => new { t.OwnerId, t.ToWalletId })
            .HasPrincipalKey(w => new { w.OwnerId, w.Id }).OnDelete(DeleteBehavior.Restrict);

        var events = Owned<EntryEvent>("EntryEvents");
        events.HasIndex(e => new { e.OwnerId, e.Date });
        events.HasOne<Entry>().WithMany().HasForeignKey(e => new { e.OwnerId, e.EntryId })
            .HasPrincipalKey(e => new { e.OwnerId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        events.HasOne<Wallet>().WithMany().HasForeignKey(e => new { e.OwnerId, e.WalletId })
            .HasPrincipalKey(w => new { w.OwnerId, w.Id }).OnDelete(DeleteBehavior.Restrict);

        Owned<RequestReceipt>("FinanceRequests").HasIndex(r => new { r.OwnerId, r.RequestId }).IsUnique();
    }

    // Chamado uma vez na criação de cada espaço. O chamador confirma a transação.
    public static void SeedCategories(AppDbContext db, Guid ownerId)
    {
        (string Name, string Color)[] defaults =
        [
            ("Moradia", "#345D8A"), ("Alimentação", "#C2682F"), ("Transporte", "#168174"),
            ("Saúde", "#A94A53"), ("Educação", "#6958AE"), ("Lazer", "#CA8A24"),
            ("Salário", "#22805E"), ("Outros", "#667085")
        ];
        foreach (var item in defaults)
            db.Set<Category>().Add(new Category { OwnerId = ownerId, Name = item.Name, Color = item.Color });
    }
}
