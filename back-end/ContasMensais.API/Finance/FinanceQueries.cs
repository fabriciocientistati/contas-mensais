using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

public static partial class FinanceModule
{
    private static bool Period(int ano, int mes) => ano is >= 1900 and <= 2199 && mes is >= 1 and <= 12;
    private static IQueryable<Entry> Entries(AppDbContext db, Guid owner) =>
        db.Set<Entry>().Where(e => e.OwnerId == owner);

    public static IQueryable<Entry> Filter(IQueryable<Entry> entries, DateOnly today,
        string? kind, string? status, Guid? categoryId, Guid? walletId, string? paymentMode = null, Guid? cardId = null)
    {
        if (!string.IsNullOrEmpty(kind)) entries = entries.Where(e => e.Kind == kind);
        if (categoryId.HasValue) entries = entries.Where(e => e.CategoryId == categoryId);
        if (walletId.HasValue) entries = entries.Where(e => (e.PaidWalletId ?? e.WalletId) == walletId);
        if (cardId.HasValue) entries = entries.Where(e => e.CardId == cardId);
        entries = paymentMode switch
        {
            "parcelada" => entries.Where(e => e.Kind == "despesa" && e.InstallmentCount > 1),
            "credito-avista" => entries.Where(e => e.CardId != null && (e.InstallmentCount == null || e.InstallmentCount == 1)),
            "sem-cartao" => entries.Where(e => e.Kind == "despesa" && e.CardId == null),
            _ => entries
        };

        return status switch
        {
            "aberto" => entries.Where(e => !e.Cancelled && e.PaidDate == null),
            "vencido" => entries.Where(e => !e.Cancelled && e.PaidDate == null && e.DueDate < today),
            "pago" => entries.Where(e => !e.Cancelled && e.PaidDate != null),
            "cancelado" => entries.Where(e => e.Cancelled),
            null or "" => entries,
            _ => entries.Where(_ => false)
        };
    }

    private static readonly Regex StatementLocation = new(@"\s+\.[\p{L}\d][\p{L}\d .'-]{2,32}\s+(?:BRA|BR)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string SearchText(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        return string.Concat(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
            .ToLowerInvariant();
    }

    internal static string MerchantName(string description)
    {
        var location = StatementLocation.Match(description);
        if (!location.Success || location.Index < 2) return description;
        var name = Regex.Replace(description[..location.Index].Trim(), @"([\p{Ll}])([\p{Lu}](?=\p{Ll}))", "$1 $2");
        name = Regex.Replace(name, @"(\p{Lu})(\p{Lu}\p{Ll})", "$1 $2");
        name = Regex.Replace(name, @"\bcomercioe?\b", "Comércio", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Regex.Replace(name, @"\s{2,}", " ");
    }

    internal static async Task<IQueryable<Entry>> SearchEntries(IQueryable<Entry> entries, string? q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q)) return entries;
        var term = SearchText(q.Trim());
        if (term.Length == 0) return entries.Where(_ => false);

        // Apply the scoped filters first and read each description only once, even for installments.
        var descriptions = await entries.Select(e => e.Description).Distinct().ToListAsync(ct);
        var matches = descriptions.Where(d => SearchText(d).Contains(term, StringComparison.Ordinal) ||
            SearchText(MerchantName(d)).Contains(term, StringComparison.Ordinal)).ToArray();
        return matches.Length == 0 ? entries.Where(_ => false) : entries.Where(e => matches.Contains(e.Description));
    }

    private static async Task<IResult> ListEntries(HttpContext ctx, AppDbContext db, int ano, int mes,
        string? q, string? kind, string? status, Guid? categoryId, Guid? walletId, string? paymentMode, Guid? cardId,
        int page = 1, int pageSize = 50, bool grouped = false, DateOnly? dueDate = null, bool includeCancelled = true)
    {
        if (!Period(ano, mes) || q?.Length > 180 || page is < 1 or > 1_000_000 || pageSize is < 1 or > 200 ||
            kind is not (null or "" or "receita" or "despesa") ||
            !ValidPaymentMode(paymentMode) ||
            status is not (null or "" or "aberto" or "vencido" or "pago" or "cancelado"))
            return Invalid("Confira o período, a paginação e os filtros.");
        var start = new DateOnly(ano, mes, 1);
        var end = start.AddMonths(1);
        var owner = FinanceAccess.Owner(ctx);
        var entries = Filter(Entries(db, owner).AsNoTracking()
            .Where(e => e.DueDate >= start && e.DueDate < end), Today(ctx), kind, status, categoryId, walletId, paymentMode, cardId);
        if (dueDate is DateOnly due) entries = entries.Where(e => e.DueDate == due);
        if (!includeCancelled) entries = entries.Where(e => !e.Cancelled);
        entries = await SearchEntries(entries, q, ctx.RequestAborted);
        var totals = await entries.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Income = g.Sum(e => !e.Cancelled && e.Kind == "receita" ? e.AmountCents : 0L),
            Expense = g.Sum(e => !e.Cancelled && e.Kind == "despesa" ? e.AmountCents : 0L)
        }).SingleOrDefaultAsync();
        if (grouped)
        {
            var groups = entries.GroupBy(e => new { Id = e.CardId ?? e.Id, Invoice = e.CardId.HasValue, e.DueDate });
            var groupCount = await groups.CountAsync();
            var headers = await groups.Select(g => new
            {
                g.Key.Id, g.Key.Invoice, g.Key.DueDate,
                Count = g.Count(),
                Open = g.Count(e => !e.Cancelled && e.PaidDate == null),
                Paid = g.Count(e => !e.Cancelled && e.PaidDate != null),
                AmountCents = g.Sum(e => e.Cancelled ? 0L : e.AmountCents)
            }).OrderBy(g => g.DueDate).ThenBy(g => g.Id).ThenBy(g => g.Invoice)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            var singles = headers.Where(h => !h.Invoice).Select(h => h.Id).ToArray();
            var cardIds = headers.Where(h => h.Invoice).Select(h => h.Id).Distinct().ToArray();
            var itemsById = await entries.Where(e => singles.Contains(e.Id)).ToDictionaryAsync(e => e.Id);
            var cards = await db.Set<Card>().Where(c => c.OwnerId == owner && cardIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name);
            var rows = headers.Select(h => new
            {
                h.Id, h.Invoice, h.DueDate, h.Count, h.Open, h.Paid, h.AmountCents,
                CardName = h.Invoice ? cards.GetValueOrDefault(h.Id, "Cartão") : null,
                Entry = h.Invoice ? null : itemsById.GetValueOrDefault(h.Id)
            }).Where(h => h.Invoice || h.Entry != null);
            return Results.Ok(new
            {
                rows, groupCount, total = totals?.Total ?? 0,
                incomeCents = totals?.Income ?? 0L, expenseCents = totals?.Expense ?? 0L
            });
        }
        var items = await entries.OrderBy(e => e.DueDate).ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return Results.Ok(new
        {
            items, total = totals?.Total ?? 0, incomeCents = totals?.Income ?? 0L, expenseCents = totals?.Expense ?? 0L
        });
    }

    public static bool ValidPaymentMode(string? paymentMode) => paymentMode is null or "" or "parcelada" or "credito-avista" or "sem-cartao";

    private static async Task<IResult> GetEntry(HttpContext ctx, AppDbContext db, Guid id)
    {
        var entry = await Entries(db, FinanceAccess.Owner(ctx)).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id);
        return entry is null ? Missing() : Results.Ok(entry);
    }

    private static async Task<IResult> SeriesPreview(HttpContext ctx, AppDbContext db, Guid id)
    {
        var entries = Entries(db, FinanceAccess.Owner(ctx)).AsNoTracking();
        var item = await entries.SingleOrDefaultAsync(e => e.Id == id);
        if (item is null) return Missing();
        var series = item.SeriesId is not null ? entries.Where(e => e.SeriesId == item.SeriesId)
            : item.PurchaseId is not null ? entries.Where(e => e.PurchaseId == item.PurchaseId)
            : entries.Where(e => e.Id == id);
        var selected = item.Installment ?? 1;
        var preview = await series.GroupBy(_ => 1).Select(g => new
        {
            RemainingCents = g.Sum(e => !e.Cancelled && e.PaidDate == null ? e.AmountCents : 0L),
            PendingCount = g.Count(e => !e.Cancelled && e.PaidDate == null),
            FutureCount = g.Count(e => !e.Cancelled && e.PaidDate == null && (e.Installment ?? 1) >= selected),
            PaidCount = g.Count(e => !e.Cancelled && e.PaidDate != null),
            LastDueDate = g.Max(e => e.DueDate)
        }).SingleAsync();
        return Results.Ok(preview);
    }

    private static async Task<IResult> History(HttpContext ctx, AppDbContext db, Guid id)
    {
        var owner = FinanceAccess.Owner(ctx);
        if (!await Entries(db, owner).AnyAsync(e => e.Id == id)) return Missing();
        return Results.Ok(await db.Set<EntryEvent>().AsNoTracking()
            .Where(e => e.OwnerId == owner && e.EntryId == id).OrderBy(e => e.Version)
            .Select(e => new {
                e.Id, e.EntryId, e.OwnerId, e.ActorId, e.Action, e.Kind, e.Description,
                e.AmountCents, e.DueDate, e.Date, e.WalletId, e.DeltaCents, e.Version,
                RecordedAt = DateTime.SpecifyKind(e.RecordedAt, DateTimeKind.Utc),
                ActorName = db.Usuarios.Where(u => u.Id == e.ActorId).Select(u => u.Nome).FirstOrDefault()
            }).ToListAsync());
    }

    private static async Task<IResult> ListTransfers(HttpContext ctx, AppDbContext db, int ano, int mes)
    {
        if (!Period(ano, mes)) return Invalid("Período inválido.");
        var owner = FinanceAccess.Owner(ctx);
        var start = new DateOnly(ano, mes, 1);
        var end = start.AddMonths(1);
        return Results.Ok(await db.Set<Transfer>().AsNoTracking()
            .Where(t => t.OwnerId == owner && t.Date >= start && t.Date < end)
            .OrderBy(t => t.Date).ThenBy(t => t.RecordedAt).ToListAsync());
    }

    private static async Task<IResult> Summary(HttpContext ctx, AppDbContext db, int ano, int mes)
    {
        if (!Period(ano, mes)) return Invalid("Período inválido.");
        var owner = FinanceAccess.Owner(ctx);
        var today = Today(ctx);
        var start = new DateOnly(ano, mes, 1);
        var end = start.AddMonths(1);
        var year = new DateOnly(ano, 1, 1);
        var nextYear = year.AddYears(1);
        var through = end.AddYears(1);
        var active = Entries(db, owner).AsNoTracking().Where(e => !e.Cancelled);
        var open = active.Where(e => e.PaidDate == null);
        var cash = db.Set<EntryEvent>().AsNoTracking()
            .Where(m => m.OwnerId == owner && m.WalletId != null && m.DeltaCents != 0 && m.Date <= today);
        var accounts = db.Set<Wallet>().AsNoTracking().Where(w => w.OwnerId == owner);
        var transfers = db.Set<Transfer>().AsNoTracking().Where(t => t.OwnerId == owner && t.Date <= today);

        // Os dois lados da transferência se anulam no saldo consolidado.
        var wallets = await accounts.OrderBy(w => w.Name).Select(w => new
        {
            w.Id, w.OwnerId, w.Name, w.Kind, w.OpeningCents, w.OpeningDate, w.Version,
            BalanceCents = (w.OpeningDate <= today ? w.OpeningCents : 0L)
                + cash.Where(m => m.WalletId == w.Id).Sum(m => m.DeltaCents)
                + transfers.Where(t => t.ToWalletId == w.Id).Sum(t => t.AmountCents)
                - transfers.Where(t => t.FromWalletId == w.Id).Sum(t => t.AmountCents)
        }).ToListAsync();
        var balanceCents = wallets.Sum(w => w.BalanceCents);

        // Composição do mês por data de caixa efetiva. Um estorno é a inversão da mesma classe.
        var realized = await cash.Where(m => m.Date >= start && m.Date < end)
            .GroupBy(m => m.Kind).Select(g => new { Kind = g.Key, Value = g.Sum(m => m.DeltaCents) })
            .ToDictionaryAsync(g => g.Kind, g => g.Value);
        var pending = await open.Where(e => e.DueDate < end)
            .GroupBy(e => e.Kind).Select(g => new
            {
                Kind = g.Key,
                ThisMonth = g.Sum(e => e.DueDate >= start ? e.AmountCents : 0L),
                ThroughEnd = g.Sum(e => e.AmountCents)
            }).ToDictionaryAsync(g => g.Kind);
        var late = open.Where(e => e.DueDate < today && e.Kind == "despesa");
        var overdue = await late.OrderBy(e => e.DueDate).ThenBy(e => e.Id).Take(8).ToListAsync();
        var overdueTotals = await late
            .GroupBy(_ => 1).Select(g => new { Amount = g.Sum(e => e.AmountCents), Count = g.Count() })
            .SingleOrDefaultAsync();
        var income = pending.GetValueOrDefault("receita");
        var expense = pending.GetValueOrDefault("despesa");

        // Um mês já encerrado mostra o caixa real de fechamento. Não projeta movimentos para trás.
        var projectedCents = end <= today
            ? await accounts.Where(w => w.OpeningDate < end).SumAsync(w => w.OpeningCents)
                + await cash.Where(m => m.Date < end).SumAsync(m => m.DeltaCents)
            : balanceCents + (income?.ThroughEnd ?? 0L) - (expense?.ThroughEnd ?? 0L);
        DailyForecast? forecast = null;
        if (end > today)
        {
            var pendingDays = await open.Where(e => e.DueDate < end).GroupBy(e => e.DueDate).Select(g => new
            {
                Date = g.Key,
                Income = g.Sum(e => e.Kind == "receita" ? e.AmountCents : 0L),
                Expense = g.Sum(e => e.Kind == "despesa" ? e.AmountCents : 0L)
            }).ToListAsync();
            forecast = DailyForecast.Build(balanceCents, today, start,
                pendingDays.Select(d => new PendingDay(d.Date, d.Income, d.Expense)).ToList());
        }
        var categories = await db.Set<Category>().AsNoTracking().Where(c => c.OwnerId == owner)
            .OrderBy(c => c.Name).ToListAsync();
        var averageStart = start.AddMonths(-3);
        var spending = await SpendingBetween(db, owner, averageStart, end, ctx.RequestAborted);
        var byCategory = spending.Where(e => e.Date >= start).GroupBy(e => e.CategoryId)
            .Select(g => new { CategoryId = g.Key, AmountCents = g.Sum(e => e.AmountCents) })
            .OrderByDescending(g => g.AmountCents).ToList();
        var previousSpending = spending.Where(e => e.Date < start).ToList();
        // O primeiro mês de uso costuma estar incompleto e faria qualquer gasto parecer acima da média.
        if (previousSpending.Count > 0 && !await active.AnyAsync(e => e.Kind == "despesa" && e.DueDate < averageStart))
        {
            var first = previousSpending.Min(e => e.Date);
            var complete = new DateOnly(first.Year, first.Month, 1).AddMonths(1);
            previousSpending.RemoveAll(e => e.Date < complete);
        }
        // Meses sem nenhum registro não reduzem a média.
        var averageMonths = previousSpending.Select(e => (e.Date.Year, e.Date.Month)).Distinct().Count();
        var spendingAverage = new
        {
            months = averageMonths,
            categories = previousSpending.GroupBy(e => e.CategoryId)
                .Select(g => new { categoryId = g.Key, averageCents = g.Sum(e => e.AmountCents) / averageMonths })
        };
        var yearly = await active.Where(e => e.DueDate >= year && e.DueDate < nextYear)
            .GroupBy(e => e.DueDate.Month).Select(g => new
            {
                Month = g.Key,
                Income = g.Sum(e => e.Kind == "receita" ? e.AmountCents : 0L),
                Expense = g.Sum(e => e.Kind == "despesa" ? e.AmountCents : 0L)
            }).ToDictionaryAsync(g => g.Month);
        var annual = Enumerable.Range(1, 12).Select(month => new
        {
            month, incomeCents = yearly.GetValueOrDefault(month)?.Income ?? 0L,
            expenseCents = yearly.GetValueOrDefault(month)?.Expense ?? 0L
        });
        var upcoming = await open.Where(e => e.DueDate >= today && e.Kind == "despesa")
            .OrderBy(e => e.DueDate).ThenBy(e => e.Id).Take(8).ToListAsync();
        var commitments = await open.Where(e => e.Kind == "despesa" && e.DueDate >= end && e.DueDate < through)
            .GroupBy(e => e.DueDate.Month).Select(g => new { Month = g.Key, Value = g.Sum(e => e.AmountCents) })
            .ToDictionaryAsync(g => g.Month, g => g.Value);
        var future = Enumerable.Range(0, 12).Select(i => end.AddMonths(i)).Select(date => new
        {
            date.Year, date.Month, amountCents = commitments.GetValueOrDefault(date.Month)
        });

        return Results.Ok(new
        {
            today, balanceCents, projectedCents, receivedCents = realized.GetValueOrDefault("receita"),
            paidCents = -realized.GetValueOrDefault("despesa"),
            receivableCents = income?.ThisMonth ?? 0L, payableCents = expense?.ThisMonth ?? 0L,
            overdue, overdueCents = overdueTotals?.Amount ?? 0L, overdueCount = overdueTotals?.Count ?? 0,
            wallets, categories, byCategory, annual, upcoming, future, forecast, spendingAverage
        });
    }
}
