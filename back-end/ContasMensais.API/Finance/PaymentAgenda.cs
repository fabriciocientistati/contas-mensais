using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

public static partial class FinanceModule
{
    internal static IQueryable<AgendaPayment> GroupPayments(IQueryable<Entry> expenses) =>
        expenses.GroupBy(e => new { Id = e.CardId ?? e.Id, Invoice = e.CardId.HasValue, e.DueDate })
            .Select(g => new AgendaPayment
            {
                Id = g.Key.Id, Invoice = g.Key.Invoice, DueDate = g.Key.DueDate,
                AmountCents = g.Sum(e => e.AmountCents)
            });

    internal sealed class AgendaPayment
    {
        public Guid Id { get; init; }
        public bool Invoice { get; init; }
        public DateOnly DueDate { get; init; }
        public long AmountCents { get; init; }
    }

    private sealed record AgendaRow(Guid Id, bool Invoice, DateOnly DueDate, long AmountCents);
    private sealed record AgendaBucket(int Count, long AmountCents, List<AgendaRow> Rows);

    private const int AgendaPageSize = 5;

    private static async Task<IResult> PaymentAgenda(HttpContext ctx, AppDbContext db, CancellationToken ct,
        int? ano = null, int? mes = null, string tipo = "todos", int pagina = 1)
    {
        var owner = FinanceAccess.Owner(ctx);
        var today = Today(ctx);
        var year = ano ?? today.Year;
        var month = mes ?? today.Month;
        if (!Period(year, month) || tipo is not ("todos" or "avulsas" or "faturas") || pagina is < 1 or > 1_000_000)
            return Invalid("Confira o mês, o tipo de pagamento e a página.");
        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1);
        var through = today.AddDays(7);
        var open = Entries(db, owner).AsNoTracking()
            .Where(e => e.Kind == "despesa" && !e.Cancelled && e.PaidDate == null);
        if (tipo == "avulsas") open = open.Where(e => e.CardId == null);
        if (tipo == "faturas") open = open.Where(e => e.CardId != null);

        async Task<AgendaBucket> Group(IQueryable<Entry> entries)
        {
            var groups = GroupPayments(entries);
            var count = await groups.CountAsync(ct);
            var amount = await entries.SumAsync(e => e.AmountCents, ct);
            var rows = await groups
                .OrderBy(g => g.DueDate).ThenBy(g => g.Id).ThenBy(g => g.Invoice)
                .Skip((pagina - 1) * AgendaPageSize).Take(AgendaPageSize).ToListAsync(ct);
            return new AgendaBucket(count, amount, rows.Select(r =>
                new AgendaRow(r.Id, r.Invoice, r.DueDate, r.AmountCents)).ToList());
        }

        var overdue = await Group(open.Where(e => e.DueDate < today));
        var dueToday = await Group(open.Where(e => e.DueDate == today));
        var nextWeek = await Group(open.Where(e => e.DueDate > today && e.DueDate <= through));
        var selectedMonth = await Group(open.Where(e => e.DueDate >= monthStart && e.DueDate < monthEnd));
        var rows = overdue.Rows.Concat(dueToday.Rows).Concat(nextWeek.Rows).Concat(selectedMonth.Rows).ToArray();
        var cardIds = rows.Where(r => r.Invoice).Select(r => r.Id).Distinct().ToArray();
        var entryIds = rows.Where(r => !r.Invoice).Select(r => r.Id).Distinct().ToArray();
        var cards = await db.Set<Card>().AsNoTracking().Where(c => c.OwnerId == owner && cardIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var details = await open.Where(e => entryIds.Contains(e.Id)).Select(e => new
        {
            Entry = e,
            Boleto = db.Set<EntryPaymentCodes>().Any(c => c.OwnerId == owner && c.EntryId == e.Id && c.Boleto != null),
            Pix = db.Set<EntryPaymentCodes>().Any(c => c.OwnerId == owner && c.EntryId == e.Id && c.Pix != null)
        }).ToDictionaryAsync(e => e.Entry.Id, ct);

        object Present(AgendaBucket bucket) => new
        {
            bucket.Count, bucket.AmountCents,
            Rows = bucket.Rows.Select(r =>
            {
                var detail = details.GetValueOrDefault(r.Id);
                return new
                {
                    r.Id, r.Invoice, r.DueDate, r.AmountCents,
                    Description = r.Invoice ? cards.GetValueOrDefault(r.Id, "Cartão") : detail?.Entry.Description,
                    Entry = detail?.Entry, Boleto = detail?.Boleto ?? false, Pix = detail?.Pix ?? false
                };
            }).Where(r => r.Invoice || r.Entry != null)
        };
        return Results.Ok(new
        {
            today, pageSize = AgendaPageSize, overdue = Present(overdue), dueToday = Present(dueToday),
            nextWeek = Present(nextWeek), selectedMonth = Present(selectedMonth)
        });
    }
}
