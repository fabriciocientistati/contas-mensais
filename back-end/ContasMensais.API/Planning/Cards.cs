using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    private record NewCardRequest(Guid RequestId, string Name, long LimitCents, int ClosingDay, int DueDay, Guid WalletId);
    private record PurchaseRequest(Guid RequestId, string Description, Guid CategoryId, long AmountCents, DateOnly PurchaseDate, int Count);
    private record InvoiceRequest(Guid RequestId, int Version, DateOnly Date, Guid? WalletId);

    private static async Task<IResult> Cards(HttpContext ctx, AppDbContext db, int ano, int mes)
    {
        if (!ValidMonth(ano, mes)) return Invalid("Informe o mês e o ano.");
        var owner = FinanceAccess.Owner(ctx);
        var first = new DateOnly(ano, mes, 1);
        var next = first.AddMonths(1);
        var cards = await db.Set<Card>().AsNoTracking().Where(x => x.OwnerId == owner).OrderBy(x => x.Name).ToListAsync();
        var entries = db.Set<Entry>().AsNoTracking().Where(x => x.OwnerId == owner && x.CardId != null);
        var openAmounts = await entries.Where(x => !x.Cancelled && x.PaidDate == null)
            .GroupBy(x => x.CardId!.Value)
            .Select(g => new { Id = g.Key, Total = g.Sum(x => x.AmountCents) })
            .ToDictionaryAsync(x => x.Id, x => x.Total);

        var purchases = db.Set<CardPurchase>().Where(x => x.OwnerId == owner);
        var items = await (from item in entries
                           join purchase in purchases on item.PurchaseId equals purchase.Id
                           where item.DueDate >= first && item.DueDate < next
                           orderby item.DueDate, purchase.PurchaseDate, item.Description
                           select new
                           {
                               item.Id, item.CardId, item.PurchaseId, purchase.PurchaseDate, purchase.ReversedDate,
                               item.Description, item.DueDate, item.AmountCents, item.PaidDate,
                               item.Installment, item.InstallmentCount, item.ContractCents
                           }).ToListAsync();
        var byCard = items.ToLookup(x => x.CardId);
        return Results.Ok(cards.Select(c => new
        {
            c.Id, c.Name, c.LimitCents, c.ClosingDay, c.DueDay, c.WalletId, c.Version,
            OpenCents = openAmounts.GetValueOrDefault(c.Id), Items = byCard[c.Id]
        }));
    }

    private static Task<IResult> NewCard(HttpContext ctx, AppDbContext db, NewCardRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidName(request.Name) || !ValidAmount(request.LimitCents) ||
                request.DueDay is < 1 or > 31 || request.ClosingDay is < 1 or > 31)
                return Invalid("Informe o apelido do cartão, limite positivo e dias de 1 a 31.");
            var owner = FinanceAccess.Owner(ctx);
            if (!await db.Set<Wallet>().AnyAsync(x => x.OwnerId == owner && x.Id == request.WalletId))
                return Missing();
            var card = new Card
            {
                OwnerId = owner, Name = request.Name.Trim(), LimitCents = request.LimitCents,
                ClosingDay = request.ClosingDay, DueDay = request.DueDay, WalletId = request.WalletId
            };
            db.Add(card);
            return Results.Ok(new { card.Id, card.Version });
        });

    // O próprio dia do fechamento já pertence ao ciclo seguinte. Calculamos cada mês
    // pela âncora original, de modo que o ajuste de fevereiro não se propaga a março.
    public static DateOnly InvoiceDate(DateOnly purchaseDate, int closingDay, int dueDay, int offset = 0)
    {
        var month = new DateOnly(purchaseDate.Year, purchaseDate.Month, 1);
        var closing = Math.Min(closingDay, DateTime.DaysInMonth(month.Year, month.Month));
        if (purchaseDate.Day >= closing) month = month.AddMonths(1);
        month = month.AddMonths(offset + (dueDay <= closingDay ? 1 : 0));
        return new DateOnly(month.Year, month.Month, Math.Min(dueDay, DateTime.DaysInMonth(month.Year, month.Month)));
    }

    private static Task<IResult> Buy(HttpContext ctx, AppDbContext db, Guid id, PurchaseRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidName(request.Description, 120) || !ValidAmount(request.AmountCents) ||
                request.Count is < 1 or > 120 || request.Count > request.AmountCents ||
                request.PurchaseDate.Year < 1900 || request.PurchaseDate > FinanceModule.Today(ctx))
                return Invalid("Informe a data da compra até hoje, valor e até 120 parcelas de pelo menos um centavo.");

            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id);
            if (card == null || !await db.Set<Category>().AnyAsync(x => x.OwnerId == owner && x.Id == request.CategoryId))
                return Missing();

            var active = db.Set<Entry>().Where(x => x.OwnerId == owner && x.CardId == id && !x.Cancelled);
            var open = await active.Where(x => x.PaidDate == null).SumAsync(x => x.AmountCents);
            if (open + request.AmountCents > card.LimitCents)
                return Conflict("Esta compra ultrapassa o limite disponível do cartão.");
            var start = InvoiceDate(request.PurchaseDate, card.ClosingDay, card.DueDay);
            var end = InvoiceDate(request.PurchaseDate, card.ClosingDay, card.DueDay, request.Count - 1);
            if (await active.AnyAsync(x => x.PaidDate != null && x.DueDate >= start && x.DueDate <= end))
                return Conflict("Uma das faturas já foi paga. Confira a data da compra.");

            var purchase = new CardPurchase
            {
                OwnerId = owner, CardId = id, PurchaseDate = request.PurchaseDate, ActorId = FinanceAccess.User(ctx)
            };
            db.Add(purchase);
            for (int i = 0; i < request.Count; i++)
            {
                var due = InvoiceDate(request.PurchaseDate, card.ClosingDay, card.DueDay, i);
                var cents = request.AmountCents / request.Count + (i < request.AmountCents % request.Count ? 1 : 0);
                var entry = new Entry
                {
                    OwnerId = owner, Kind = "despesa", Description = request.Description.Trim(),
                    CardId = card.Id, PurchaseId = purchase.Id, CategoryId = request.CategoryId, WalletId = card.WalletId,
                    DueDate = due, Competence = new DateOnly(due.Year, due.Month, 1),
                    AmountCents = cents, Installment = i + 1, InstallmentCount = request.Count,
                    ContractCents = request.AmountCents
                };
                db.Add(entry);
                FinanceModule.Record(db, entry, purchase.ActorId, "criação", FinanceModule.Today(ctx));
            }
            // A versão compartilhada protege o limite entre duas compras simultâneas.
            card.Version++;
            return Results.Ok(new { purchase.Id, FirstDueDate = start, card.Version });
        });

    private static Task<IResult> PayInvoice(HttpContext ctx, AppDbContext db, Guid id, DateOnly due, InvoiceRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id);
            if (card == null) return Missing();
            if (request.Version != card.Version) return Conflict();
            var wallet = await db.Set<Wallet>().SingleOrDefaultAsync(x =>
                x.OwnerId == owner && x.Id == (request.WalletId ?? card.WalletId));
            if (wallet == null) return Missing();
            var entries = await db.Set<Entry>().Where(x =>
                x.OwnerId == owner && x.CardId == id && x.DueDate == due && !x.Cancelled).ToListAsync();
            if (entries.Count == 0) return Missing();
            if (entries.Any(x => x.PaidDate != null)) return Conflict("A fatura já foi paga.");
            var ids = entries.Select(x => x.PurchaseId!.Value).ToArray();
            if (request.Date < wallet.OpeningDate || request.Date > FinanceModule.Today(ctx) ||
                await db.Set<CardPurchase>().AnyAsync(x => x.OwnerId == owner && x.CardId == id &&
                    x.PurchaseDate > request.Date && ids.Contains(x.Id)))
                return Invalid("Pagamento precisa ocorrer após abrir a carteira, a partir da última compra e até hoje.");

            // Só as parcelas movimentam o caixa, nunca se lança uma segunda despesa de fatura.
            foreach (var entry in entries)
                FinanceModule.Settle(db, entry, wallet.Id, request.Date, FinanceAccess.User(ctx));
            card.Version++;
            return Results.Ok(new { card.Version, PaidCents = entries.Sum(x => x.AmountCents) });
        });

    private static Task<IResult> Refund(HttpContext ctx, AppDbContext db, Guid id, Guid purchaseId, InvoiceRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id);
            var purchase = await db.Set<CardPurchase>().SingleOrDefaultAsync(x =>
                x.OwnerId == owner && x.CardId == id && x.Id == purchaseId);
            if (card == null || purchase == null) return Missing();
            if (request.Version != card.Version || purchase.ReversedDate != null) return Conflict();
            var items = await db.Set<Entry>().Where(x =>
                x.OwnerId == owner && x.CardId == id && x.PurchaseId == purchaseId).ToListAsync();
            if (request.Date < purchase.PurchaseDate || request.Date > FinanceModule.Today(ctx) ||
                items.Any(x => x.PaidDate > request.Date))
                return Invalid("Estorno precisa ocorrer a partir da compra e dos pagamentos, até hoje.");
            foreach (var item in items)
                FinanceModule.Reverse(db, item, request.Date, FinanceAccess.User(ctx), cancel: true);
            purchase.ReversedDate = request.Date;
            card.Version++;
            return Results.Ok(new { card.Version });
        });
}
