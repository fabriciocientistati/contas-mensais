using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    private const int CheckMonths = 12;

    private sealed record CheckedMonth(int Year, int Month, long InstallmentCents, long LowestBeforeCents, long LowestCents,
        DateOnly LowestDate, DateOnly? NegativeDate, bool HasIncome);
    private sealed record CheckedBudget(int Year, int Month, long LimitCents, long SpentCents, long AfterCents);

    /// <summary>Mostra o efeito de uma compra feita hoje no saldo previsto e no orçamento. Não grava nada.</summary>
    private static async Task<IResult> CheckPurchase(HttpContext ctx, AppDbContext db, long valor, int parcelas = 1,
        Guid? cartao = null, Guid? categoria = null)
    {
        if (!ValidAmount(valor) || parcelas is < 1 or > 120 || parcelas > valor)
            return Invalid("Informe o valor e até 120 parcelas de pelo menos um centavo.");
        var ct = ctx.RequestAborted;
        var owner = FinanceAccess.Owner(ctx);
        var today = FinanceModule.Today(ctx);
        var card = cartao is null ? null
            : await db.Set<Card>().AsNoTracking().SingleOrDefaultAsync(c => c.OwnerId == owner && c.Id == cartao, ct);
        if (cartao != null && card == null ||
            categoria != null && !await db.Set<Category>().AnyAsync(c => c.OwnerId == owner && c.Id == categoria, ct))
            return Missing();

        // A mesma divisão em centavos e o mesmo ciclo de fatura usados ao registrar a compra.
        var installments = Enumerable.Range(0, parcelas).Select(i => new PendingDay(
            card == null ? today.AddMonths(i) : InvoiceDate(today, card.ClosingDay, card.DueDay, i),
            0, valor / parcelas + (i < valor % parcelas ? 1 : 0))).ToList();
        var first = new DateOnly(today.Year, today.Month, 1);
        var last = installments[^1].Date;
        // O saldo menor continua depois da última parcela. Três meses dão contexto a uma compra à vista.
        var count = Math.Clamp((last.Year - first.Year) * 12 + last.Month - first.Month + 1, 3, CheckMonths);

        var pending = await FinanceModule.PendingUntil(db, owner, first.AddMonths(count), ct);
        var balance = await FinanceModule.BalanceAt(db, owner, today, ct);
        var months = new List<CheckedMonth>();
        for (var i = 0; i < count; i++)
        {
            var month = first.AddMonths(i);
            var end = month.AddMonths(1);
            var known = pending.Where(p => p.Date < end).ToList();
            var before = DailyForecast.Build(balance, today, month, known);
            var after = DailyForecast.Build(balance, today, month, [.. known, .. installments.Where(p => p.Date < end)]);
            months.Add(new(month.Year, month.Month,
                installments.Where(p => p.Date >= month && p.Date < end).Sum(p => p.ExpenseCents),
                before.LowestCents, after.LowestCents, after.LowestDate, after.NegativeDate,
                // No mês atual, a receita pode já ter entrado no saldo.
                i == 0 || known.Any(p => p.Date >= month && p.IncomeCents > 0)));
        }

        var budgets = new List<CheckedBudget>();
        if (categoria != null)
        {
            var until = first.AddMonths(Math.Min(parcelas, CheckMonths));
            var limits = await db.Set<Budget>().AsNoTracking().Where(b => b.OwnerId == owner &&
                b.CategoryId == categoria && b.Month >= first && b.Month < until).OrderBy(b => b.Month).ToListAsync(ct);
            if (limits.Count > 0)
            {
                var spending = (await FinanceModule.SpendingBetween(db, owner, first, until, ct))
                    .Where(s => s.CategoryId == categoria).ToList();
                foreach (var limit in limits)
                {
                    var spent = spending.Where(s => s.Date >= limit.Month && s.Date < limit.Month.AddMonths(1))
                        .Sum(s => s.AmountCents);
                    // No orçamento, cada parcela conta em um mês a partir da compra.
                    var index = (limit.Month.Year - first.Year) * 12 + limit.Month.Month - first.Month;
                    budgets.Add(new(limit.Month.Year, limit.Month.Month, limit.LimitCents, spent,
                        spent + installments[index].ExpenseCents));
                }
            }
        }
        long? available = card == null ? null : card.LimitCents - await db.Set<Entry>().Where(e => e.OwnerId == owner &&
            e.CardId == card.Id && !e.Cancelled && e.PaidDate == null).SumAsync(e => e.AmountCents, ct);
        return Results.Ok(new
        {
            firstDate = installments[0].Date, lastDate = last, installmentCents = installments[0].ExpenseCents,
            availableCents = available, months, budgets
        });
    }
}
