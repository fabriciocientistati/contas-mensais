using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

public sealed record PendingDay(DateOnly Date, long IncomeCents, long ExpenseCents);

public sealed record ForecastDay(DateOnly Date, long IncomeCents, long ExpenseCents, long BalanceCents);

/// <summary>Saldo ao fim de cada dia, supondo que tudo o que está em aberto seja quitado no vencimento.</summary>
public sealed record DailyForecast(DateOnly From, long OpeningCents, long LowestCents, DateOnly LowestDate,
    DateOnly? NegativeDate, long LateIncomeCents, long LateExpenseCents, IReadOnlyList<ForecastDay> Days)
{
    /// <param name="pending">Totais em aberto por vencimento, somente até o fim do mês consultado.</param>
    public static DailyForecast Build(long balanceCents, DateOnly today, DateOnly monthStart,
        IReadOnlyCollection<PendingDay> pending)
    {
        var from = monthStart > today ? monthStart : today;
        var late = pending.Where(p => p.Date < today).ToList();
        // Em um mês futuro, atrasos e vencimentos anteriores já compõem o saldo de abertura.
        // No mês atual, os atrasos entram hoje, como no saldo previsto.
        var opening = balanceCents + (from > today
            ? pending.Where(p => p.Date < from).Sum(p => p.IncomeCents - p.ExpenseCents)
            : 0L);
        var days = new List<ForecastDay>();
        var balance = opening;
        foreach (var day in pending.Where(p => from == today || p.Date >= from)
            .GroupBy(p => p.Date < from ? from : p.Date).OrderBy(g => g.Key))
        {
            var income = day.Sum(p => p.IncomeCents);
            var expense = day.Sum(p => p.ExpenseCents);
            balance += income - expense;
            days.Add(new(day.Key, income, expense, balance));
        }

        var first = days.Count > 0 && days[0].Date == from ? days[0].BalanceCents : opening;
        var (lowest, lowestDate) = (first, from);
        DateOnly? negative = first < 0 ? from : null;
        foreach (var day in days)
        {
            if (day.BalanceCents < lowest) (lowest, lowestDate) = (day.BalanceCents, day.Date);
            if (day.BalanceCents < 0) negative ??= day.Date;
        }
        return new(from, opening, lowest, lowestDate, negative,
            late.Sum(p => p.IncomeCents), late.Sum(p => p.ExpenseCents), days);
    }
}

public static partial class FinanceModule
{
    /// <summary>Total em aberto por vencimento, antes da data informada.</summary>
    internal static async Task<List<PendingDay>> PendingUntil(AppDbContext db, Guid owner, DateOnly end, CancellationToken ct)
    {
        var days = await Entries(db, owner).AsNoTracking().Where(e => !e.Cancelled && e.PaidDate == null && e.DueDate < end)
            .GroupBy(e => e.DueDate).Select(g => new
            {
                Date = g.Key,
                Income = g.Sum(e => e.Kind == "receita" ? e.AmountCents : 0L),
                Expense = g.Sum(e => e.Kind == "despesa" ? e.AmountCents : 0L)
            }).ToListAsync(ct);
        return days.Select(d => new PendingDay(d.Date, d.Income, d.Expense)).ToList();
    }

    /// <summary>Saldo consolidado. Os dois lados de uma transferência se anulam.</summary>
    internal static async Task<long> BalanceAt(AppDbContext db, Guid owner, DateOnly date, CancellationToken ct) =>
        await db.Set<Wallet>().Where(w => w.OwnerId == owner && w.OpeningDate <= date).SumAsync(w => w.OpeningCents, ct)
        + await db.Set<EntryEvent>().Where(m => m.OwnerId == owner && m.WalletId != null && m.Date <= date)
            .SumAsync(m => m.DeltaCents, ct);
}
