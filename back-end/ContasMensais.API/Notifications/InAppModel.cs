using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

// Resumo imutável de uma ação, não uma cópia do estado atual ou um saldo adicional.
internal sealed class InAppActivity
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string Description { get; set; } = "";
    public int Count { get; set; }
    public long AmountCents { get; set; }
    public DateOnly DueDate { get; set; }
    public DateTime RecordedAt { get; set; }
}

internal sealed class InAppRead
{
    public Guid OwnerId { get; set; }
    public Guid UserId { get; set; }
    public Guid ActivityId { get; set; }
}

internal sealed class InAppPreference
{
    public Guid OwnerId { get; set; }
    public Guid UserId { get; set; }
    public int DaysBefore { get; set; } = 7;
    public int Version { get; set; }

    // Nulo silencia. Ao reativar, somente novos eventos entram no contador.
    public DateTime? CreatedFromUtc { get; set; } = DateTime.UnixEpoch;
    public DateTime? PaidFromUtc { get; set; } = DateTime.UnixEpoch;
    public DateTime? ChangesFromUtc { get; set; } = DateTime.UnixEpoch;
}

internal static partial class InApp
{
    public static void Configure(ModelBuilder model)
    {
        var activity = model.Entity<InAppActivity>();
        activity.ToTable("InAppActivities");
        activity.HasKey(a => new { a.OwnerId, a.Id });
        activity.HasIndex(a => new { a.OwnerId, a.RecordedAt, a.Id });
        activity.HasOne<Entry>().WithMany().HasForeignKey(a => new { a.OwnerId, a.EntryId })
            .HasPrincipalKey(e => new { e.OwnerId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        activity.HasOne<Usuario>().WithMany().HasForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.Restrict);

        var read = model.Entity<InAppRead>();
        read.ToTable("InAppReads");
        read.HasKey(r => new { r.OwnerId, r.UserId, r.ActivityId });
        read.HasOne<InAppActivity>().WithMany().HasForeignKey(r => new { r.OwnerId, r.ActivityId });
        read.HasOne<Usuario>().WithMany().HasForeignKey(r => r.UserId);

        var prefs = model.Entity<InAppPreference>();
        prefs.ToTable("InAppPreferences");
        prefs.HasKey(p => new { p.OwnerId, p.UserId });
        prefs.HasOne<FinancialSpace>().WithMany().HasForeignKey(p => p.OwnerId);
        prefs.HasOne<Usuario>().WithMany().HasForeignKey(p => p.UserId);
        prefs.Property(p => p.Version).IsConcurrencyToken();
    }

    public static async Task CheckAsync(AppDbContext db, CancellationToken ct)
    {
        _ = await db.Set<InAppActivity>().AnyAsync(ct);
        _ = await db.Set<InAppRead>().AnyAsync(ct);
        _ = await db.Set<InAppPreference>().AnyAsync(ct);
    }

    // Na mesma transação do comando financeiro e do recibo de idempotência.
    // Um parcelamento gera uma atividade. A extensão de várias recorrências
    // mantém cada série distinta, mesmo quando as descrições são iguais.
    public static void Capture(AppDbContext db)
    {
        var events = db.ChangeTracker.Entries<EntryEvent>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).Where(e => e.Kind == "despesa").ToArray();
        if (events.Length == 0) return;
        var series = db.ChangeTracker.Entries<Entry>().Select(e => e.Entity)
            .ToDictionary(e => e.Id, e => e.SeriesId);

        var cards = db.ChangeTracker.Entries<Entry>().Select(e => e.Entity).ToDictionary(e => e.Id, e => e.CardId);

        foreach (var group in events.GroupBy(e => new
                 { e.OwnerId, e.ActorId, e.Action, Series = series.GetValueOrDefault(e.EntryId) }))
        {
            var first = group.OrderBy(e => e.DueDate).ThenBy(e => e.RecordedAt).First();
            var count = group.Count();
            var description = first.Description;
            if (count > 1 && group.Key.Series is null)
            {
                if (first.Action == "importação") description = "Despesas importadas";
                if (first.Action == "pagamento")
                {
                    // Um extrato pode quitar contas avulsas e faturas no mesmo comando.
                    var paidCards = group.Select(e => cards.GetValueOrDefault(e.EntryId)).Distinct().ToArray();
                    description = paidCards is [not null] ? "Fatura do cartão" : "Pagamentos importados";
                }
            }
            db.Add(new InAppActivity
            {
                Id = first.Id, OwnerId = first.OwnerId, ActorId = first.ActorId, EntryId = first.EntryId,
                Action = first.Action, Description = description, AmountCents = group.Sum(e => e.AmountCents),
                Count = count, DueDate = first.DueDate, RecordedAt = group.Max(e => e.RecordedAt)
            });
        }
    }
}
