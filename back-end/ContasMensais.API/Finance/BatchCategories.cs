using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

public static partial class FinanceModule
{
    private sealed record CategorySelection(Guid Id, int Version);
    private sealed record BatchCategoryRequest(Guid RequestId, Guid CategoryId, CategorySelection[]? Items);

    private static Task<IResult> ClassifyEntries(HttpContext ctx, AppDbContext db, BatchCategoryRequest request) =>
        Execute(ctx, db, request.RequestId, request, async () =>
        {
            var selected = request.Items;
            if (selected is not { Length: > 0 and <= 50 } || selected.Any(e => e == null) ||
                selected.Select(e => e.Id).Distinct().Count() != selected.Length)
                return Invalid("Selecione de 1 a 50 lançamentos diferentes.");

            var owner = FinanceAccess.Owner(ctx);
            var categories = db.Set<Category>().Where(c => c.OwnerId == owner);
            if (!await categories.AnyAsync(c => c.Id == request.CategoryId && c.Name.ToLower() != "outros"))
                return Invalid("Escolha uma categoria de destino diferente de Outros.");
            var others = categories.Where(c => c.Name.ToLower() == "outros").Select(c => c.Id);
            var ids = selected.Select(e => e.Id).ToArray();
            var entries = Entries(db, owner).Where(e => e.Kind == "despesa" && !e.Cancelled);
            var chosen = await entries.Where(e => ids.Contains(e.Id) && e.CategoryId.HasValue &&
                others.Contains(e.CategoryId.Value)).ToDictionaryAsync(e => e.Id);
            if (chosen.Count != selected.Length || selected.Any(e => chosen[e.Id].Version != e.Version))
                return Conflict("Alguns lançamentos mudaram. Atualize a lista e selecione novamente.");

            var purchaseIds = chosen.Values.Where(e => e.CardId.HasValue && e.PurchaseId.HasValue)
                .Select(e => e.PurchaseId!.Value).Distinct().ToArray();
            var purchases = await db.Set<CardPurchase>().Where(p => p.OwnerId == owner && purchaseIds.Contains(p.Id) &&
                p.ReversedDate == null).ToListAsync();
            if (purchases.Count != purchaseIds.Length) return Conflict("Uma compra selecionada já foi estornada.");
            var installments = await entries.Where(e => e.PurchaseId.HasValue && purchaseIds.Contains(e.PurchaseId.Value))
                .ToListAsync();
            var target = chosen.Values.Concat(installments).DistinctBy(e => e.Id)
                .Where(e => e.CategoryId != request.CategoryId).ToArray();
            foreach (var entry in target)
            {
                entry.CategoryId = request.CategoryId;
                entry.Version++;
                Record(db, entry, FinanceAccess.User(ctx), "edição", Today(ctx));
            }
            var cardIds = purchases.Select(p => p.CardId).Distinct().ToArray();
            foreach (var card in await db.Set<Card>().Where(c => c.OwnerId == owner && cardIds.Contains(c.Id)).ToListAsync())
                card.Version++;
            foreach (var entry in chosen.Values.DistinctBy(e => CategoryLearning.MerchantKey(e.Description)))
                await CategoryLearning.Remember(db, owner, entry.Description, request.CategoryId);
            return Results.Ok(new { updated = target.Length });
        });
}
