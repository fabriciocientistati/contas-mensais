using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    private sealed record PurchaseEdit(int Version, string Description, long AmountCents, int Count,
        Guid RequestId = default);

    private sealed record PurchaseInstallment(int Number, DateOnly DueDate, long? PreviousCents,
        long? AmountCents, DateOnly? PaidDate);

    private sealed record PurchaseRevision(string Description, long AmountCents, int Count,
        IReadOnlyList<PurchaseInstallment> Installments);

    private sealed record PurchaseEntries(Card Card, Dictionary<int, Entry> Entries)
    {
        public Entry[] Active => Entries.Values.Where(e => !e.Cancelled).ToArray();
    }

    private static async Task<(PurchaseEntries? Purchase, IResult? Error)> LoadPurchaseEdit(HttpContext ctx,
        AppDbContext db, Guid id, Guid purchaseId)
    {
        var owner = FinanceAccess.Owner(ctx);
        var card = await db.Set<Card>().SingleOrDefaultAsync(c => c.OwnerId == owner && c.Id == id);
        var purchase = await db.Set<CardPurchase>().SingleOrDefaultAsync(p =>
            p.OwnerId == owner && p.CardId == id && p.Id == purchaseId);
        if (card is null || purchase is null) return (null, Missing());
        if (purchase.ReversedDate.HasValue) return (null, Conflict("Esta compra já foi estornada."));
        var entries = await db.Set<Entry>().Where(e => e.OwnerId == owner && e.CardId == id &&
            e.PurchaseId == purchaseId).ToDictionaryAsync(e => e.Installment!.Value);
        if (!entries.Values.Any(e => !e.Cancelled)) return (null, Missing());
        return (new PurchaseEntries(card, entries), null);
    }

    private static async Task<IResult> GetPurchase(HttpContext ctx, AppDbContext db, Guid id, Guid purchaseId)
    {
        var (purchase, error) = await LoadPurchaseEdit(ctx, db, id, purchaseId);
        if (purchase is null) return error!;
        var active = purchase.Active;
        var first = active.MinBy(e => e.Installment)!;
        return Results.Ok(new
        {
            purchase.Card.Version, first.Description, AmountCents = first.ContractCents,
            Count = first.InstallmentCount, FirstInstallment = first.Installment,
            PaidCount = active.Count(e => e.PaidDate.HasValue),
            PaidCents = active.Where(e => e.PaidDate.HasValue).Sum(e => e.AmountCents),
            PriorCents = first.ContractCents - active.Sum(e => e.AmountCents),
            MinCount = Math.Max(first.Installment!.Value,
                active.Where(e => e.PaidDate.HasValue).Max(e => e.Installment) ?? 0)
        });
    }

    private static async Task<(PurchaseRevision? Revision, IResult? Error)> BuildPurchaseRevision(
        AppDbContext db, PurchaseEntries purchase, Guid purchaseId, PurchaseEdit edit)
    {
        if (edit.Version != purchase.Card.Version) return (null, Conflict());
        if (!ValidName(edit.Description, 120) || !ValidAmount(edit.AmountCents) || edit.Count is < 1 or > 120)
            return (null, Invalid("Informe a descrição, um valor positivo e até 120 parcelas."));

        var active = purchase.Active;
        var first = active.MinBy(e => e.Installment)!;
        var firstNumber = first.Installment!.Value;
        var paid = active.Where(e => e.PaidDate.HasValue).ToArray();
        if (edit.Count < firstNumber || paid.Any(e => e.Installment > edit.Count))
            return (null, Invalid("A quantidade deve preservar as parcelas pagas e a numeração da importação."));

        // Uma importação pode começar na parcela 4, por exemplo. O valor das três anteriores
        // faz parte do total da compra, mas nunca vira lançamento por meio de uma correção.
        var priorCents = first.ContractCents!.Value - active.Sum(e => e.AmountCents);
        var pendingCents = edit.AmountCents - priorCents - paid.Sum(e => e.AmountCents);
        var pendingCount = edit.Count - firstNumber + 1 - paid.Length;
        if (pendingCents < pendingCount || (pendingCount == 0 && pendingCents != 0))
            return (null, Invalid("O total deve cobrir os valores preservados e deixar pelo menos um centavo por parcela em aberto."));

        var card = purchase.Card;
        var otherEntries = db.Set<Entry>().Where(e => e.OwnerId == card.OwnerId && e.CardId == card.Id &&
            !e.Cancelled && e.PurchaseId != purchaseId);
        var previousPending = active.Where(e => !e.PaidDate.HasValue).Sum(e => e.AmountCents);
        if (pendingCents > previousPending &&
            pendingCents + await otherEntries.Where(e => e.PaidDate == null).SumAsync(e => e.AmountCents) > card.LimitCents)
            return (null, Conflict("O saldo atualizado ultrapassa o limite disponível do cartão."));

        var installments = new List<PurchaseInstallment>();
        var redistributed = edit.AmountCents != first.ContractCents || edit.Count != first.InstallmentCount;
        var pendingIndex = 0;
        var anchor = new DateOnly(first.DueDate.Year, first.DueDate.Month, 1);
        for (var number = firstNumber; number <= Math.Max(edit.Count, first.InstallmentCount!.Value); number++)
        {
            var month = anchor.AddMonths(number - firstNumber);
            purchase.Entries.TryGetValue(number, out var entry);
            var due = entry?.DueDate ?? new DateOnly(month.Year, month.Month,
                Math.Min(card.DueDay, DateTime.DaysInMonth(month.Year, month.Month)));
            long? before = entry is { Cancelled: false } ? entry.AmountCents : null;
            long? after = null;
            if (number <= edit.Count)
            {
                after = entry?.PaidDate != null || !redistributed
                    ? before
                    : pendingCents / pendingCount + (pendingIndex++ < pendingCents % pendingCount ? 1 : 0);
            }
            installments.Add(new PurchaseInstallment(number, due, before, after, entry?.PaidDate));
        }

        var addedDates = installments.Where(i => i.PreviousCents == null && i.AmountCents.HasValue)
            .Select(i => i.DueDate).ToArray();
        if (addedDates.Length > 0 && await otherEntries.AnyAsync(e => e.PaidDate != null && addedDates.Contains(e.DueDate)))
            return (null, Conflict("Uma das novas parcelas cairia em uma fatura já paga."));
        return (new PurchaseRevision(edit.Description.Trim(), edit.AmountCents, edit.Count, installments), null);
    }

    private static async Task<IResult> PreviewPurchaseEdit(HttpContext ctx, AppDbContext db, Guid id,
        Guid purchaseId, PurchaseEdit edit)
    {
        var (purchase, error) = await LoadPurchaseEdit(ctx, db, id, purchaseId);
        if (purchase is null) return error!;
        var (revision, validationError) = await BuildPurchaseRevision(db, purchase, purchaseId, edit);
        return revision is null ? validationError! : Results.Ok(revision);
    }

    private static Task<IResult> EditPurchase(HttpContext ctx, AppDbContext db, Guid id, Guid purchaseId,
        PurchaseEdit edit) => FinanceModule.Execute(ctx, db, edit.RequestId, edit, async () =>
    {
        var (purchase, error) = await LoadPurchaseEdit(ctx, db, id, purchaseId);
        if (purchase is null) return error!;
        var (revision, validationError) = await BuildPurchaseRevision(db, purchase, purchaseId, edit);
        if (revision is null) return validationError!;

        var source = purchase.Active.MinBy(e => e.Installment)!;
        var actor = FinanceAccess.User(ctx);
        var today = FinanceModule.Today(ctx);
        foreach (var change in revision.Installments)
        {
            purchase.Entries.TryGetValue(change.Number, out var entry);
            if (change.AmountCents is not { } cents)
            {
                entry!.Cancelled = true;
                entry.Version++;
                FinanceModule.Record(db, entry, actor, "edição", today);
                continue;
            }

            var created = entry is null;
            entry ??= new Entry
            {
                OwnerId = source.OwnerId, Kind = source.Kind, CardId = id, PurchaseId = purchaseId,
                WalletId = purchase.Card.WalletId, CategoryId = source.CategoryId, Installment = change.Number,
                DueDate = change.DueDate, Competence = new DateOnly(change.DueDate.Year, change.DueDate.Month, 1)
            };
            if (!created && !entry.Cancelled && entry.Description == revision.Description && entry.AmountCents == cents &&
                entry.InstallmentCount == revision.Count && entry.ContractCents == revision.AmountCents)
                continue;
            if (entry.Cancelled) entry.CategoryId = source.CategoryId;
            entry.Cancelled = false;
            entry.Description = revision.Description;
            entry.AmountCents = cents;
            entry.InstallmentCount = revision.Count;
            entry.ContractCents = revision.AmountCents;
            if (created) db.Add(entry);
            else entry.Version++;
            FinanceModule.Record(db, entry, actor, created ? "criação" : "edição", today);
        }
        purchase.Card.Version++;
        return Results.NoContent();
    });
}
