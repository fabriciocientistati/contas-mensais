using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

public sealed class Budget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid CategoryId { get; set; }
    public DateOnly Month { get; set; }
    public long LimitCents { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class Goal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public long TargetCents { get; set; }
    public long CurrentCents { get; set; }
    public DateOnly? DueDate { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class ReminderPreference
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid UserId { get; set; }
    public bool Enabled { get; set; }
    public int DaysBefore { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class Card
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid WalletId { get; set; }
    public string Name { get; set; } = "";
    public long LimitCents { get; set; }
    public int ClosingDay { get; set; }
    public int DueDay { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class CardPurchase
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid CardId { get; set; }
    public DateOnly PurchaseDate { get; set; }
    public DateOnly? ReversedDate { get; set; }
    public Guid ActorId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public static partial class PlanningModule
{
    public static void Configure(ModelBuilder model)
    {
        var budget = model.Entity<Budget>().ToTable("Budgets");
        budget.HasIndex(x => new { x.OwnerId, x.Month, x.CategoryId }).IsUnique();
        budget.Property(x => x.Version).IsConcurrencyToken();
        budget.HasOne<Category>().WithMany().HasForeignKey(x => new { x.OwnerId, x.CategoryId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);

        var goal = model.Entity<Goal>().ToTable("Goals");
        goal.HasOne<FinancialSpace>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        goal.Property(x => x.Version).IsConcurrencyToken();
        GoalAccount.Configure(model);

        var reminder = model.Entity<ReminderPreference>().ToTable("ReminderPreferences");
        reminder.HasIndex(x => new { x.OwnerId, x.UserId }).IsUnique();
        reminder.HasOne<FinancialSpace>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        reminder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        reminder.Property(x => x.Version).IsConcurrencyToken();

        var card = model.Entity<Card>().ToTable("Cards");
        card.HasOne<Wallet>().WithMany().HasForeignKey(x => new { x.OwnerId, x.WalletId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        card.Property(x => x.Version).IsConcurrencyToken();
        card.HasIndex(x => new { x.OwnerId, x.Name }).IsUnique();

        var purchase = model.Entity<CardPurchase>().ToTable("CardPurchases");
        purchase.HasOne<Card>().WithMany().HasForeignKey(x => new { x.OwnerId, x.CardId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Entry>().HasOne<CardPurchase>().WithMany()
            .HasForeignKey(x => new { x.OwnerId, x.CardId, x.PurchaseId })
            .HasPrincipalKey(x => new { x.OwnerId, x.CardId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Entry>().HasIndex(x => new { x.OwnerId, x.CardId, x.DueDate });
        model.Entity<Entry>().HasIndex(x => new { x.OwnerId, x.PurchaseId, x.Installment }).IsUnique();
    }
}
