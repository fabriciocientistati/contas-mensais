using ContasMensais.API.Authorization;
using System.Text.Json.Serialization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    private record NewCardRequest(Guid RequestId, string Name, long LimitCents, int ClosingDay, int DueDay, Guid WalletId);
    private record UpdateCardRequest(Guid RequestId, int Version, long LimitCents, int ClosingDay, int DueDay,
        Guid WalletId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? MoveOpenInvoiceMonth = null);
    private record PurchaseRequest(Guid RequestId, string Description, Guid? CategoryId, long AmountCents,
        DateOnly PurchaseDate, int Count, DateOnly? InvoiceDue = null, int FirstInstallment = 1,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RememberCategory = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DefaultToOther = false);
    private record InvoiceRequest(Guid RequestId, int Version, DateOnly Date, Guid? WalletId);
    private record PurchaseCategoryRequest(Guid RequestId, Guid EntryId, int Version, Guid CategoryId);

    private static async Task<IResult> CardOptions(HttpContext ctx, AppDbContext db)
    {
        var owner = FinanceAccess.Owner(ctx);
        return Results.Ok(await db.Set<Card>().AsNoTracking().Where(x => x.OwnerId == owner)
            .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync());
    }

    private static async Task<IResult> Cards(HttpContext ctx, AppDbContext db, int ano, int mes, bool visao = false)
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
                           where item.DueDate >= first && item.DueDate < next &&
                               (!item.Cancelled || purchase.ReversedDate != null && db.Set<EntryEvent>().Any(e =>
                                   e.OwnerId == owner && e.EntryId == item.Id && e.Version == item.Version &&
                                   e.Action == "cancelamento"))
                           orderby item.DueDate, purchase.PurchaseDate, item.Description
                           select new
                           {
                               item.Id, item.CardId, item.PurchaseId, purchase.PurchaseDate, purchase.ReversedDate,
                               item.Description, item.DueDate, item.AmountCents, item.PaidDate,
                               item.Installment, item.InstallmentCount, item.ContractCents
                           }).ToListAsync();
        var byCard = items.ToLookup(x => x.CardId);
        Dictionary<Guid, CardOutlook> outlook = [];
        if (visao)
        {
            var future = entries.Where(e => !e.Cancelled && e.PaidDate == null && e.DueDate >= next);
            var firstDates = future.GroupBy(e => e.CardId).Select(g => new { CardId = g.Key, DueDate = g.Min(e => e.DueDate) });
            var nextBills = await (from e in future
                                   join d in firstDates on new { e.CardId, e.DueDate } equals new { d.CardId, d.DueDate }
                                   group e by new { e.CardId, e.DueDate } into g
                                   select new { Id = g.Key.CardId!.Value, g.Key.DueDate, Total = g.Sum(e => e.AmountCents) })
                .ToDictionaryAsync(x => x.Id);
            var installments = await future.Where(e => e.InstallmentCount > 1).GroupBy(e => e.CardId!.Value)
                .Select(g => new { Id = g.Key, Count = g.Count(), Total = g.Sum(e => e.AmountCents) })
                .ToDictionaryAsync(x => x.Id);
            foreach (var c in cards)
            {
                var bill = nextBills.GetValueOrDefault(c.Id);
                var remaining = installments.GetValueOrDefault(c.Id);
                outlook[c.Id] = new CardOutlook(bill?.DueDate, bill?.Total ?? 0, remaining?.Count ?? 0, remaining?.Total ?? 0);
            }
        }
        return Results.Ok(cards.Select(c => new
        {
            c.Id, c.Name, c.LimitCents, c.ClosingDay, c.DueDay, c.WalletId, c.Version,
            OpenCents = openAmounts.GetValueOrDefault(c.Id), Items = byCard[c.Id], Outlook = outlook.GetValueOrDefault(c.Id)
        }));
    }

    private sealed record CardOutlook(DateOnly? NextDueDate, long NextCents, int InstallmentCount, long InstallmentCents);

    private static Task<IResult> NewCard(HttpContext ctx, AppDbContext db, NewCardRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidName(request.Name) || !ValidCardTerms(request.LimitCents, request.ClosingDay, request.DueDay))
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

    private static bool ValidCardTerms(long limitCents, int closingDay, int dueDay) =>
        ValidAmount(limitCents) && closingDay is >= 1 and <= 31 && dueDay is >= 1 and <= 31;

    private static Task<IResult> UpdateCard(HttpContext ctx, AppDbContext db, Guid id, UpdateCardRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidCardTerms(request.LimitCents, request.ClosingDay, request.DueDay) || request.Version < 1)
                return Invalid("Informe um limite positivo e dias de fechamento e vencimento de 1 a 31.");

            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(c => c.OwnerId == owner && c.Id == id);
            if (card is null) return Missing();
            if (card.Version != request.Version) return Conflict();
            if (!await db.Set<Wallet>().AnyAsync(w => w.OwnerId == owner && w.Id == request.WalletId))
                return Missing();

            if (request.MoveOpenInvoiceMonth is { } month)
            {
                if (month.Day != 1 || !ValidMonth(month.Year, month.Month))
                    return Invalid("Informe o mês da fatura em aberto.");
                var next = month.AddMonths(1);
                var due = month.AddDays(Math.Min(request.DueDay, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
                var entries = await db.Set<Entry>().Where(e => e.OwnerId == owner && e.CardId == id &&
                    !e.Cancelled && e.DueDate >= month && e.DueDate < next).ToListAsync();
                var moved = entries.Where(e => e.PaidDate == null && e.DueDate != due).ToArray();
                if (moved.Length > 0 && entries.Any(e => e.DueDate == due && e.PaidDate != null))
                    return Conflict("Já existe uma fatura paga no novo vencimento. Escolha outro dia para reunir as compras.");
                foreach (var entry in moved)
                {
                    entry.DueDate = due;
                    entry.Competence = month;
                    entry.Version++;
                    FinanceModule.Record(db, entry, FinanceAccess.User(ctx), "edição", FinanceModule.Today(ctx));
                }
            }

            card.LimitCents = request.LimitCents;
            card.ClosingDay = request.ClosingDay;
            card.DueDay = request.DueDay;
            card.WalletId = request.WalletId;
            card.Version++;
            return Results.Ok(new { card.Id, card.Version });
        });

    private static Task<IResult> RemoveCard(HttpContext ctx, AppDbContext db, Guid id, RemoveRegistration request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id);
            if (card is null) return Missing();
            if (card.Version != request.Version) return Conflict();
            if (await db.Set<CardPurchase>().AnyAsync(x => x.OwnerId == owner && x.CardId == id) ||
                await db.Set<Entry>().AnyAsync(x => x.OwnerId == owner && x.CardId == id))
                return Conflict("Este cartão tem compras ou faturas e precisa permanecer no histórico.");
            db.Remove(card);
            return Results.NoContent();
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

            if (request.FirstInstallment < 1 || request.FirstInstallment > request.Count ||
                (request.InvoiceDue is null && request.FirstInstallment != 1) ||
                request.InvoiceDue is { } invoice && (invoice < request.PurchaseDate || invoice.Year > 2190))
                return Invalid("Confira o vencimento da fatura e o número da parcela exibida.");

            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id);
            if (request.DefaultToOther && request.CategoryId.HasValue) return Invalid("Confira a categoria da importação.");
            if (card == null || !request.DefaultToOther &&
                !await db.Set<Category>().AnyAsync(x => x.OwnerId == owner && x.Id == request.CategoryId))
                return Missing();

            var active = db.Set<Entry>().Where(x => x.OwnerId == owner && x.CardId == id && !x.Cancelled);
            var firstIndex = request.FirstInstallment - 1;
            var remainingAmount = request.AmountCents - firstIndex * (request.AmountCents / request.Count)
                - Math.Min(firstIndex, request.AmountCents % request.Count);
            var open = await active.Where(x => x.PaidDate == null).SumAsync(x => x.AmountCents);
            if (open + remainingAmount > card.LimitCents)
                return Conflict("Esta compra ultrapassa o limite disponível do cartão.");
            DateOnly Due(int index)
            {
                if (request.InvoiceDue is not { } invoiceDate)
                    return InvoiceDate(request.PurchaseDate, card.ClosingDay, card.DueDay, index);
                if (index == firstIndex) return invoiceDate;
                var month = new DateOnly(invoiceDate.Year, invoiceDate.Month, 1).AddMonths(index - firstIndex);
                return new DateOnly(month.Year, month.Month, Math.Min(card.DueDay, DateTime.DaysInMonth(month.Year, month.Month)));
            }

            var start = Due(firstIndex);
            var end = Due(request.Count - 1);
            if (request.InvoiceDue.HasValue)
            {
                var monthStart = new DateOnly(start.Year, start.Month, 1);
                var nextMonth = monthStart.AddMonths(1);
                var description = request.Description.Trim();
                var cents = request.AmountCents / request.Count + (firstIndex < request.AmountCents % request.Count ? 1 : 0);
                var candidates = from entry in db.Set<Entry>()
                    join recordedPurchase in db.Set<CardPurchase>() on entry.PurchaseId equals recordedPurchase.Id
                    where entry.OwnerId == owner && entry.CardId == id &&
                        recordedPurchase.OwnerId == owner && recordedPurchase.ReversedDate == null &&
                        recordedPurchase.PurchaseDate == request.PurchaseDate
                        && entry.DueDate >= monthStart && entry.DueDate < nextMonth
                        && entry.Installment == request.FirstInstallment
                    select entry;
                var currentNames = candidates.Where(e => !e.Cancelled && e.InstallmentCount == request.Count &&
                    e.AmountCents == cents).Select(e => e.Description);
                // A parcela corrigida pode continuar aparecendo no arquivo do banco com os dados originais.
                var entriesWithEdits = candidates.Where(item => db.Set<EntryEvent>().Any(e =>
                    e.OwnerId == owner && e.EntryId == item.Id && e.Action == "edição"));
                var originalNames = from entry in entriesWithEdits
                                    join change in db.Set<EntryEvent>() on entry.Id equals change.EntryId
                                    where change.OwnerId == owner && change.Action == "criação" && change.AmountCents == cents
                                    select change.Description;
                var candidateNames = await currentNames.Concat(originalNames).ToListAsync();
                if (candidateNames.Contains(description, StringComparer.OrdinalIgnoreCase))
                    return Conflict("Esta parcela já aparece no cartão. Confira a fatura antes de adicionar novamente.");
            }
            if (await active.AnyAsync(x => x.PaidDate != null && x.DueDate >= start && x.DueDate <= end))
                return Conflict("Uma das faturas já foi paga. Confira a data da compra.");

            var categoryId = request.DefaultToOther ? (await CategoryLearning.Other(db, owner)).Id : request.CategoryId!.Value;
            var purchase = new CardPurchase
            {
                OwnerId = owner, CardId = id, PurchaseDate = request.PurchaseDate, ActorId = FinanceAccess.User(ctx)
            };
            db.Add(purchase);
            for (int i = firstIndex; i < request.Count; i++)
            {
                var due = Due(i);
                var cents = request.AmountCents / request.Count + (i < request.AmountCents % request.Count ? 1 : 0);
                var entry = new Entry
                {
                    OwnerId = owner, Kind = "despesa", Description = request.Description.Trim(),
                    CardId = card.Id, PurchaseId = purchase.Id, CategoryId = categoryId, WalletId = card.WalletId,
                    DueDate = due, Competence = new DateOnly(due.Year, due.Month, 1),
                    AmountCents = cents, Installment = i + 1, InstallmentCount = request.Count,
                    ContractCents = request.AmountCents
                };
                db.Add(entry);
                FinanceModule.Record(db, entry, purchase.ActorId, "criação", FinanceModule.Today(ctx));
            }
            // A versão compartilhada protege o limite entre duas compras simultâneas.
            card.Version++;
            if (request.RememberCategory)
                await CategoryLearning.Remember(db, owner, request.Description.Trim(), categoryId);
            return Results.Ok(new { purchase.Id, FirstDueDate = start, card.Version });
        });

    private static Task<IResult> ChangePurchaseCategory(HttpContext ctx, AppDbContext db, Guid id, Guid purchaseId,
        PurchaseCategoryRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var card = await db.Set<Card>().SingleOrDefaultAsync(c => c.OwnerId == owner && c.Id == id);
            var purchase = await db.Set<CardPurchase>().SingleOrDefaultAsync(p =>
                p.OwnerId == owner && p.CardId == id && p.Id == purchaseId);
            if (card is null || purchase is null || !await db.Set<Category>().AnyAsync(c =>
                c.OwnerId == owner && c.Id == request.CategoryId)) return Missing();
            if (purchase.ReversedDate.HasValue) return Conflict("Não é possível classificar uma compra estornada.");
            var installments = await db.Set<Entry>().Where(e => e.OwnerId == owner && e.CardId == id &&
                e.PurchaseId == purchaseId && !e.Cancelled).ToListAsync();
            var selected = installments.SingleOrDefault(e => e.Id == request.EntryId);
            if (selected is null) return Missing();
            if (selected.Version != request.Version) return Conflict();

            foreach (var entry in installments.Where(e => e.CategoryId != request.CategoryId))
            {
                entry.CategoryId = request.CategoryId;
                entry.Version++;
                FinanceModule.Record(db, entry, FinanceAccess.User(ctx), "edição", FinanceModule.Today(ctx));
            }
            card.Version++;
            await CategoryLearning.Remember(db, owner, selected.Description, request.CategoryId);
            return Results.NoContent();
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
                x.OwnerId == owner && x.CardId == id && x.PurchaseId == purchaseId && !x.Cancelled).ToListAsync();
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
