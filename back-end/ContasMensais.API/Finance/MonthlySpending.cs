using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

/// <param name="Date">Quando o gasto conta: a compra no cartão, ou o vencimento de uma conta avulsa.</param>
internal sealed record Spending(Guid Id, Guid? CategoryId, string Description, DateOnly Date, DateOnly DueDate,
    long AmountCents, bool OnCard, DateOnly? PurchaseDate, int? Installment, int? InstallmentCount);

public static partial class FinanceModule
{
    // O gasto pertence ao mês da compra, mesmo que a fatura vença depois. Cada parcela conta
    // em um mês, a partir da compra. Agenda, faturas e saldo previsto seguem o vencimento.
    internal static async Task<List<Spending>> SpendingBetween(AppDbContext db, Guid owner, DateOnly since,
        DateOnly until, CancellationToken ct)
    {
        var active = Entries(db, owner).AsNoTracking().Where(e => !e.Cancelled && e.Kind == "despesa");
        var bills = await active.Where(e => e.CardId == null && e.DueDate >= since && e.DueDate < until)
            .Select(e => new Spending(e.Id, e.CategoryId, e.Description, e.DueDate, e.DueDate, e.AmountCents, false,
                null, e.Installment, e.InstallmentCount)).ToListAsync(ct);
        // A fatura nunca vence antes da compra, o que limita a leitura sem supor o ciclo do cartão.
        var purchases = await (from e in active
                               join p in db.Set<CardPurchase>() on e.PurchaseId equals p.Id
                               where e.CardId != null && p.OwnerId == owner && e.DueDate >= since && p.PurchaseDate < until
                               select new
                               {
                                   e.Id, e.CategoryId, e.Description, e.DueDate, e.AmountCents, p.PurchaseDate,
                                   e.Installment, e.InstallmentCount
                               }).ToListAsync(ct);
        return bills.Concat(purchases.Select(e => new Spending(e.Id, e.CategoryId, e.Description,
                e.PurchaseDate.AddMonths((e.Installment ?? 1) - 1), e.DueDate, e.AmountCents, true, e.PurchaseDate,
                e.Installment, e.InstallmentCount)).Where(e => e.Date >= since && e.Date < until))
            .OrderBy(e => e.Date).ThenBy(e => e.Description, StringComparer.Ordinal).ThenBy(e => e.Id).ToList();
    }

    // Usa a mesma data do gasto. As primeiras faturas vencem depois do mês em que o uso começou.
    private static async Task<bool> SpentBefore(AppDbContext db, Guid owner, DateOnly date, CancellationToken ct)
    {
        var active = Entries(db, owner).AsNoTracking().Where(e => !e.Cancelled && e.Kind == "despesa");
        if (await active.AnyAsync(e => e.DueDate < date, ct)) return true;
        var purchases = await (from e in active
                               join p in db.Set<CardPurchase>() on e.PurchaseId equals p.Id
                               where e.CardId != null && p.OwnerId == owner && p.PurchaseDate < date
                               select new { p.PurchaseDate, e.Installment }).Distinct().ToListAsync(ct);
        return purchases.Any(e => e.PurchaseDate.AddMonths((e.Installment ?? 1) - 1) < date);
    }

    private static async Task<IResult> ListSpending(HttpContext ctx, AppDbContext db, int ano, int mes)
    {
        if (!Period(ano, mes)) return Invalid("Período inválido.");
        var start = new DateOnly(ano, mes, 1);
        return Results.Ok(await SpendingBetween(db, FinanceAccess.Owner(ctx), start, start.AddMonths(1), ctx.RequestAborted));
    }
}
