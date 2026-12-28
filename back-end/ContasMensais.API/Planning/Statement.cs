using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

// O navegador lê o OFX e envia só data, valor, descrição e identificador. O arquivo não sai do aparelho.
public static partial class PlanningModule
{
    private const int StatementLimit = 500;
    private sealed record StatementItem(string? Id, DateOnly Date, long AmountCents, string Description);
    private sealed record StatementChoice(int Index, string Action, string? Target = null, Guid? CategoryId = null);
    private sealed record StatementRequest(Guid WalletId, StatementItem[]? Items, string? PreviewId = null,
        StatementChoice[]? Choices = null, Guid RequestId = default);
    private sealed record StatementMatch(string Target, string Description, DateOnly DueDate, bool Invoice, int Version);
    private sealed record StatementRow(int Index, DateOnly Date, long AmountCents, string Kind, string Description,
        string Status, string? Suggested, Guid? CategoryId, List<StatementMatch> Matches);
    private sealed record OpenBill(StatementMatch Match, string Kind, long AmountCents, DateOnly EarliestPayment);

    private static async Task<IResult> PreviewStatement(HttpContext ctx, AppDbContext db, StatementRequest request)
    {
        var (preview, _, error) = await AnalyzeStatement(ctx, db, request);
        return error ?? Results.Ok(new { preview!.Value.Id, preview.Value.Rows });
    }

    private static string Kind(long cents) => cents < 0 ? "despesa" : "receita";

    private static async Task<((string Id, List<StatementRow> Rows)? Preview, string[] Keys, IResult? Error)> AnalyzeStatement(
        HttpContext ctx, AppDbContext db, StatementRequest request)
    {
        var items = request.Items ?? [];
        if (items.Length is 0 or > StatementLimit)
            return (null, [], Invalid($"O extrato deve ter entre 1 e {StatementLimit} movimentações."));
        if (items.Any(x => x is null || x.AmountCents is < -MaximumCents or > MaximumCents or 0 ||
                x.Date.Year is < 1900 or > 2199 || !ValidName(x.Description, 120) || x.Id?.Length > 255))
            return (null, [], Invalid("O extrato tem movimentações com data, valor ou descrição inválidos."));
        var owner = FinanceAccess.Owner(ctx);
        var ct = ctx.RequestAborted;
        var today = FinanceModule.Today(ctx);
        var wallet = await db.Set<Wallet>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == request.WalletId, ct);
        if (wallet is null) return (null, [], Missing());

        // Alguns bancos repetem o identificador. Data, valor, texto e ordem completam a chave.
        var repeated = new Dictionary<string, int>();
        var keys = items.Select(x =>
        {
            var basis = Hash(new { ofx = request.WalletId, x.Id, x.Date, x.AmountCents, Description = x.Description.Trim() });
            var order = repeated[basis] = repeated.GetValueOrDefault(basis) + 1;
            return Hash(new { basis, order });
        }).ToArray();
        var (first, last) = (items.Min(x => x.Date), items.Max(x => x.Date));
        var (nearStart, nearEnd) = (first.AddDays(-3), last.AddDays(3));
        var (openStart, openEnd) = (first.AddDays(-60), last.AddDays(30));

        var entries = db.Set<Entry>().AsNoTracking().Where(x => x.OwnerId == owner);
        var known = await entries.Where(x => x.ExternalKey != null && keys.Contains(x.ExternalKey))
            .Select(x => new { x.Id, x.ExternalKey }).ToListAsync(ct);
        var knownIds = known.Select(x => x.Id).ToHashSet();
        var knownKeys = known.Select(x => x.ExternalKey).ToHashSet();
        var paid = (await entries.Where(x => !x.Cancelled && x.PaidWalletId == wallet.Id &&
                x.PaidDate >= nearStart && x.PaidDate <= nearEnd)
            .Select(x => new { x.Id, x.Kind, x.AmountCents, Date = x.PaidDate!.Value, x.CardId, x.DueDate }).ToListAsync(ct))
            .Where(x => !knownIds.Contains(x.Id)).ToList();
        var transfers = await db.Set<Transfer>().AsNoTracking().Where(x => x.OwnerId == owner &&
            (x.FromWalletId == wallet.Id || x.ToWalletId == wallet.Id) && x.Date >= nearStart && x.Date <= nearEnd).ToListAsync(ct);
        // A fatura aparece no banco como um único débito.
        var recorded = paid.Where(x => x.CardId == null)
            .Select(x => (Cents: x.Kind == "despesa" ? -x.AmountCents : x.AmountCents, x.Date))
            .Concat(paid.Where(x => x.CardId != null).GroupBy(x => new { x.CardId, x.DueDate, x.Date })
                .Select(g => (Cents: -g.Sum(x => x.AmountCents), g.Key.Date)))
            .Concat(transfers.Select(x => (Cents: x.FromWalletId == wallet.Id ? -x.AmountCents : x.AmountCents, x.Date)))
            .ToList();

        var open = await entries.Where(x => !x.Cancelled && x.PaidDate == null &&
            x.DueDate >= openStart && x.DueDate <= openEnd).ToListAsync(ct);
        var bills = open.Where(x => x.CardId == null).Select(x => new OpenBill(
            new($"lancamento:{x.Id}", x.Description, x.DueDate, false, x.Version), x.Kind, x.AmountCents, wallet.OpeningDate)).ToList();
        var cardIds = open.Where(x => x.CardId != null).Select(x => x.CardId!.Value).Distinct().ToArray();
        if (cardIds.Length > 0)
        {
            var cards = await db.Set<Card>().AsNoTracking().Where(x => x.OwnerId == owner && cardIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var purchaseIds = open.Where(x => x.PurchaseId != null).Select(x => x.PurchaseId!.Value).Distinct().ToArray();
            var purchases = await db.Set<CardPurchase>().AsNoTracking()
                .Where(x => x.OwnerId == owner && purchaseIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.PurchaseDate, ct);
            var partly = (await entries.Where(x => !x.Cancelled && x.PaidDate != null && x.CardId != null &&
                    x.DueDate >= openStart && x.DueDate <= openEnd)
                .Select(x => new { x.CardId, x.DueDate }).Distinct().ToListAsync(ct)).Select(x => (x.CardId!.Value, x.DueDate)).ToHashSet();
            bills.AddRange(open.Where(x => x.CardId != null).GroupBy(x => (Card: x.CardId!.Value, x.DueDate))
                .Where(g => !partly.Contains(g.Key) && cards.ContainsKey(g.Key.Card))
                .Select(g => new OpenBill(
                    new($"fatura:{g.Key.Card}:{g.Key.DueDate:yyyy-MM-dd}", "Fatura " + cards[g.Key.Card].Name,
                        g.Key.DueDate, true, cards[g.Key.Card].Version),
                    "despesa", g.Sum(x => x.AmountCents),
                    g.Select(x => purchases.GetValueOrDefault(x.PurchaseId ?? Guid.Empty)).Append(wallet.OpeningDate).Max())));
        }

        var rules = (await db.Set<CategoryRule>().AsNoTracking().Where(x => x.OwnerId == owner).ToListAsync(ct))
            .ToDictionary(x => x.Merchant, x => x.CategoryId);
        static HashSet<string> Words(string text) => CategoryLearning.MerchantKey(text).Split(' ')
            .Where(word => word.Length > 3 && !word.All(char.IsAsciiDigit)).ToHashSet();
        var suggested = new HashSet<string>();
        var rows = new List<StatementRow>();
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var status = "novo";
            if (item.Date > today || item.Date < wallet.OpeningDate) status = "fora";
            else if (knownKeys.Contains(keys[i])) status = "registrado";
            else
            {
                var found = recorded.Where(x => x.Cents == item.AmountCents &&
                        Math.Abs(x.Date.DayNumber - item.Date.DayNumber) <= 3)
                    .OrderBy(x => Math.Abs(x.Date.DayNumber - item.Date.DayNumber)).Take(1).ToList();
                if (found.Count > 0)
                {
                    recorded.Remove(found[0]);
                    status = "registrado";
                }
            }
            var words = Words(item.Description);
            var matches = status != "novo" ? [] : bills
                .Where(x => x.Kind == Kind(item.AmountCents) && x.AmountCents == Math.Abs(item.AmountCents) &&
                    x.EarliestPayment <= item.Date && x.Match.DueDate >= item.Date.AddDays(-60) &&
                    x.Match.DueDate <= item.Date.AddDays(30))
                .Select(x => (x.Match, Named: Words(x.Match.Description).Overlaps(words),
                    Days: Math.Abs(x.Match.DueDate.DayNumber - item.Date.DayNumber)))
                .OrderByDescending(x => x.Named).ThenBy(x => x.Days).ThenBy(x => x.Match.Target, StringComparer.Ordinal).ToList();
            // O valor igual não basta. A data próxima ou o nome sustentam a sugestão, que a pessoa confirma.
            var best = matches.Where(x => (x.Named || x.Days <= 15) && !suggested.Contains(x.Match.Target))
                .Select(x => x.Match.Target).FirstOrDefault();
            if (best is not null) suggested.Add(best);
            Guid? category = rules.TryGetValue(CategoryLearning.MerchantKey(item.Description), out var rule) ? rule : null;
            rows.Add(new(i, item.Date, item.AmountCents, Kind(item.AmountCents), item.Description.Trim(), status, best,
                category, matches.Select(x => x.Match).ToList()));
        }
        var id = Hash(new { owner, actor = FinanceAccess.User(ctx), request.WalletId, keys, rows });
        return ((id, rows), keys, null);
    }

    private static Task<IResult> ConfirmStatement(HttpContext ctx, AppDbContext db, StatementRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            var (preview, keys, error) = await AnalyzeStatement(ctx, db, request);
            if (error is not null) return error;
            var (id, rows) = preview!.Value;
            if (id != request.PreviewId) return Conflict("Os lançamentos mudaram desde a conferência. Confira o extrato novamente.");
            var choices = request.Choices ?? [];
            if (choices.Length == 0) return Invalid("Escolha ao menos uma movimentação.");
            if (choices.Any(x => x is null || x.Index < 0 || x.Index >= rows.Count || rows[x.Index].Status != "novo" ||
                    !(x.Action == "novo" || x.Action == "baixa" && rows[x.Index].Matches.Any(m => m.Target == x.Target))) ||
                choices.Select(x => x.Index).Distinct().Count() != choices.Length ||
                choices.Where(x => x.Action == "baixa").GroupBy(x => x.Target).Any(g => g.Count() > 1))
                return Invalid("Confira as escolhas. Cada conta pode receber a baixa de uma única movimentação.");

            var owner = FinanceAccess.Owner(ctx);
            var actor = FinanceAccess.User(ctx);
            var today = FinanceModule.Today(ctx);
            var requested = choices.Where(x => x.Action == "novo" && x.CategoryId != null)
                .Select(x => x.CategoryId!.Value).Distinct().ToArray();
            if (await db.Set<Category>().CountAsync(x => x.OwnerId == owner && requested.Contains(x.Id)) != requested.Length)
                return Missing();
            // A tela envia a categoria exibida. Vazio é uma escolha explícita por Outros, não a sugestão.
            Guid? fallback = choices.Any(x => x.Action == "novo" && x.CategoryId == null)
                ? (await CategoryLearning.Other(db, owner)).Id : null;
            var (settled, created) = (0, 0);
            foreach (var choice in choices)
            {
                var row = rows[choice.Index];
                if (choice.Action == "novo")
                {
                    var entry = new Entry
                    {
                        OwnerId = owner, Kind = row.Kind, Description = row.Description, AmountCents = Math.Abs(row.AmountCents),
                        DueDate = row.Date, WalletId = request.WalletId, ExternalKey = keys[choice.Index],
                        CategoryId = choice.CategoryId ?? fallback
                    };
                    db.Add(entry);
                    FinanceModule.Record(db, entry, actor, "importação", today);
                    FinanceModule.Settle(db, entry, request.WalletId, row.Date, actor);
                    created++;
                    continue;
                }
                var target = choice.Target!.Split(':');
                var targetId = Guid.Parse(target[1]);
                if (target[0] == "lancamento")
                {
                    var entry = await db.Set<Entry>().SingleAsync(x => x.OwnerId == owner && x.Id == targetId);
                    FinanceModule.Settle(db, entry, request.WalletId, row.Date, actor);
                }
                else
                {
                    var due = DateOnly.ParseExact(target[2], "yyyy-MM-dd");
                    var card = await db.Set<Card>().SingleAsync(x => x.OwnerId == owner && x.Id == targetId);
                    var invoice = await db.Set<Entry>().Where(x => x.OwnerId == owner && x.CardId == targetId &&
                        x.DueDate == due && !x.Cancelled).ToListAsync();
                    foreach (var entry in invoice) FinanceModule.Settle(db, entry, request.WalletId, row.Date, actor);
                    card.Version++;
                }
                settled++;
            }
            return Results.Ok(new { settled, created });
        });
}
