using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

public sealed record Charge(string Description, long AmountCents, DateOnly DueDate, Guid? CategoryId,
    bool OnCard, bool Recurring);

/// <param name="Variable">Verdadeiro quando a comparação usa a média dos três meses anteriores.</param>
public sealed record ChargeIncrease(long PreviousCents, long CurrentCents, DateOnly Date, bool Variable);

public sealed record RecurringCharge(string Description, long AmountCents, Guid? CategoryId, bool OnCard,
    DateOnly LastDate, DateOnly? NextDate, int Months, bool Variable, ChargeIncrease? Increase);

/// <summary>Reconhece cobranças mensais pelo histórico, sem gravar nada.</summary>
public static class RecurringCharges
{
    private static int MonthOf(DateOnly date) => date.Year * 12 + date.Month;
    private static bool Same(long a, long b) => Math.Abs(a - b) <= Math.Max(a, b) / 100;

    internal static string Key(string description) => string.Join(' ',
        CategoryLearning.MerchantKey(FinanceModule.MerchantName(description)).Split(' ')
            .Where(part => part.Length > 0 && !part.All(char.IsAsciiDigit)));

    public static List<RecurringCharge> Detect(IEnumerable<Charge> charges, DateOnly today)
    {
        var current = MonthOf(today);
        var result = new List<RecurringCharge>();
        foreach (var merchant in charges.GroupBy(c => Key(c.Description)).Where(g => g.Key.Length >= 2))
        {
            var months = merchant.GroupBy(c => MonthOf(c.DueDate)).OrderByDescending(g => g.Key).ToList();
            if (months[0].Key < current - 1) continue;
            // Mais de uma cobrança no mês indica compras avulsas, como mercado e farmácia.
            var chain = new List<Charge>();
            foreach (var month in months)
            {
                if (month.Key != months[0].Key - chain.Count || month.Count() != 1) break;
                chain.Insert(0, month.Single());
            }
            var registered = chain.Count > 0 && chain[^1].Recurring;
            if (chain.Count < (registered ? 2 : 3)) continue;
            if (!registered && chain.Max(c => c.AmountCents) > chain.Min(c => c.AmountCents) * 5 / 2) continue;

            var changes = Enumerable.Range(1, chain.Count - 1)
                .Count(i => !Same(chain[i].AmountCents, chain[i - 1].AmountCents));
            var variable = changes > 1 && changes * 2 >= chain.Count - 1;
            var latest = chain.LastOrDefault(c => MonthOf(c.DueDate) <= current) ?? chain[0];
            var next = chain.FirstOrDefault(c => c.DueDate >= today);
            result.Add(new(latest.Description, latest.AmountCents, latest.CategoryId, latest.OnCard, latest.DueDate,
                next?.DueDate, chain.Count, variable, Increase(chain, current, variable)));
        }
        return result.OrderByDescending(r => r.AmountCents).ThenBy(r => r.Description, StringComparer.Ordinal).ToList();
    }

    private static ChargeIncrease? Increase(List<Charge> chain, int current, bool variable)
    {
        for (var i = chain.Count - 1; i > 0 && MonthOf(chain[i].DueDate) >= current - 1; i--)
        {
            var charge = chain[i];
            if (variable)
            {
                // Contas de consumo oscilam. Avisa somente quando fogem bastante do habitual.
                if (i < 3) return null;
                var average = (chain[i - 1].AmountCents + chain[i - 2].AmountCents + chain[i - 3].AmountCents) / 3;
                if (charge.AmountCents * 5 > average * 6 && charge.AmountCents - average >= 1000)
                    return new(average, charge.AmountCents, charge.DueDate, true);
                continue;
            }
            var previous = chain[i - 1].AmountCents;
            if (charge.AmountCents - previous >= 100 && !Same(charge.AmountCents, previous))
                return new(previous, charge.AmountCents, charge.DueDate, false);
        }
        return null;
    }
}

public static partial class FinanceModule
{
    private static async Task<IResult> ListRecurringCharges(HttpContext ctx, AppDbContext db) =>
        Results.Ok(await RecurringChargesOf(db, FinanceAccess.Owner(ctx), Today(ctx), ctx.RequestAborted));

    internal static async Task<List<RecurringCharge>> RecurringChargesOf(AppDbContext db, Guid owner, DateOnly today,
        CancellationToken ct)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        var from = month.AddMonths(-12);
        var until = month.AddMonths(2);
        var charges = await Entries(db, owner).AsNoTracking()
            .Where(e => !e.Cancelled && e.Kind == "despesa" && e.DueDate >= from && e.DueDate < until &&
                (e.InstallmentCount == null || e.InstallmentCount == 1))
            .Select(e => new Charge(e.Description, e.AmountCents, e.DueDate, e.CategoryId, e.CardId != null,
                e.SeriesKind == "recorrente"))
            .ToListAsync(ct);
        return RecurringCharges.Detect(charges, today);
    }
}
