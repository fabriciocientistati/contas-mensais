using System.Security.Cryptography;
using System.Text.Json;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;
using ContasMensais.API.Notifications;
using ContasMensais.API.Planning;

namespace ContasMensais.API.Finance;

internal sealed record RemoveRegistration(Guid RequestId, int Version);

public static partial class FinanceModule
{
    private const long MaximumCents = 9_999_999_999L;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static IResult Invalid(string message) => Results.Problem(detail: message, statusCode: 400);
    private static IResult Missing() => Results.Problem(detail: "Registro não encontrado.", statusCode: 404);
    private static IResult Conflict(string message = "O registro mudou. Atualize a página e confira os dados.") =>
        Results.Problem(detail: message, statusCode: 409);

    public static DateOnly Today(HttpContext ctx) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, FinanceAccess.TimeZone(ctx)));

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/financeiro/resumo", Summary);
        group.MapGet("/financeiro/agenda-pagamentos", PaymentAgenda);
        group.MapGet("/lancamentos", ListEntries);
        group.MapPost("/lancamentos/classificar", ClassifyEntries);
        group.MapGet("/lancamentos/{id:guid}", GetEntry);
        group.MapGet("/lancamentos/{id:guid}/codigos-pagamento", GetPaymentCodes);
        group.MapGet("/lancamentos/{id:guid}/serie", SeriesPreview);
        group.MapGet("/lancamentos/{id:guid}/historico", History);
        group.MapGet("/financeiro/responsaveis", ResponsibilityPeople);
        group.MapGet("/lancamentos/{id:guid}/responsavel", GetResponsibility);
        group.MapPost("/lancamentos", CreateEntry);
        group.MapPut("/lancamentos/{id:guid}", EditEntry);
        group.MapPost("/lancamentos/{id:guid}/pagar", Pay);
        group.MapPost("/lancamentos/{id:guid}/estornar", Undo);
        group.MapPost("/lancamentos/{id:guid}/cancelar", Cancel);
        group.MapPost("/recorrencias/gerar", Extend);
        group.MapGet("/financeiro/assinaturas", ListRecurringCharges);
        group.MapGet("/financeiro/gastos", ListSpending);
        MapReceipts(group);
        group.MapGet("/transferencias", ListTransfers);
        group.MapPost("/transferencias", Move);
        group.MapPost("/carteiras", (HttpContext ctx, AppDbContext db, WalletInput data) => SaveWallet(ctx, db, null, data));
        group.MapPut("/carteiras/{id:guid}", (HttpContext ctx, AppDbContext db, Guid id, WalletInput data) => SaveWallet(ctx, db, id, data));
        group.MapPost("/carteiras/{id:guid}/excluir", RemoveWallet);
        group.MapPost("/categorias", (HttpContext ctx, AppDbContext db, CategoryInput data) => SaveCategory(ctx, db, null, data));
        group.MapGet("/categorias/regras", CategoryLearning.List);
        group.MapPut("/categorias/{id:guid}", (HttpContext ctx, AppDbContext db, Guid id, CategoryInput data) => SaveCategory(ctx, db, id, data));
    }

    // A gravação do comando e de todos os seus efeitos usa a mesma transação de SaveChanges.
    // A resposta é reaproveitada somente para a mesma pessoa, rota e conteúdo.
    public static async Task<IResult> Execute(HttpContext ctx, AppDbContext db, Guid requestId,
        object payload, Func<Task<IResult>> action)
    {
        if (requestId == Guid.Empty) return Invalid("Informe o identificador da operação.");
        var owner = FinanceAccess.Owner(ctx);
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            actor = FinanceAccess.User(ctx), ctx.Request.Method, path = ctx.Request.Path.Value, payload
        }, Json)));

        Task<RequestReceipt?> FindReceipt() => db.Set<RequestReceipt>().AsNoTracking().SingleOrDefaultAsync(
            r => r.OwnerId == owner && r.RequestId == requestId, ctx.RequestAborted);

        IResult Replay(RequestReceipt receipt)
        {
            if (receipt.Fingerprint != fingerprint)
                return Conflict("Esse identificador já foi usado em outra operação.");
            return receipt.Response is null ? Results.StatusCode(receipt.Status) :
                Results.Content(receipt.Response, "application/json", statusCode: receipt.Status);
        }

        if (await FindReceipt() is { } existing) return Replay(existing);
        var result = await action();
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? 200;
        if (status is < 200 or >= 300) return result;

        db.Set<RequestReceipt>().Add(new RequestReceipt
        {
            OwnerId = owner, RequestId = requestId, Fingerprint = fingerprint, Status = status,
            Response = result is IValueHttpResult { Value: { } value } ? JsonSerializer.Serialize(value, Json) : null
        });
        try
        {
            InApp.Capture(db);
            await db.SaveChangesAsync(ctx.RequestAborted);
            return result;
        }
        catch (DbUpdateException error)
        {
            // Uma segunda requisição em paralelo pode ter gravado o mesmo comando.
            db.ChangeTracker.Clear();
            if (await FindReceipt() is { } winner) return Replay(winner);
            return error is DbUpdateConcurrencyException ? Conflict() :
                Conflict("Operação em conflito. Verifique duplicidades e se os registros ainda existem.");
        }
    }

    public static void Record(AppDbContext db, Entry entry, Guid actor, string action, DateOnly date,
        Guid? walletId = null, long delta = 0)
    {
        db.Set<EntryEvent>().Add(new EntryEvent
        {
            OwnerId = entry.OwnerId, EntryId = entry.Id, ActorId = actor, Action = action,
            Kind = entry.Kind, Description = entry.Description, DueDate = entry.DueDate, Date = date,
            WalletId = walletId, DeltaCents = delta, AmountCents = entry.AmountCents, Version = entry.Version
        });
    }

    public static void Settle(AppDbContext db, Entry entry, Guid walletId, DateOnly date, Guid actorId)
    {
        if (entry.PaidDate.HasValue || entry.Cancelled)
            throw new InvalidOperationException("Somente lançamentos em aberto podem ser liquidados.");
        entry.PaidDate = date;
        entry.PaidWalletId = walletId;
        entry.Version++;
        Record(db, entry, actorId, entry.Kind == "receita" ? "recebimento" : "pagamento", date,
            walletId, entry.Kind == "receita" ? entry.AmountCents : -entry.AmountCents);
    }

    public static void Reverse(AppDbContext db, Entry entry, DateOnly date, Guid actorId, bool cancel = false)
    {
        if (entry.Cancelled || (!entry.PaidDate.HasValue && !cancel) || entry.PaidDate > date)
            throw new InvalidOperationException("O lançamento não pode ser estornado nessa data.");
        var wallet = entry.PaidWalletId;
        var delta = entry.PaidDate is null ? 0 : entry.Kind == "receita" ? -entry.AmountCents : entry.AmountCents;
        entry.PaidDate = null;
        entry.PaidWalletId = null;
        entry.Cancelled = cancel;
        entry.Version++;
        Record(db, entry, actorId, cancel ? "cancelamento" : "estorno", date, wallet, delta);
    }

    private sealed record WalletInput(string Name, string Kind, long OpeningCents, DateOnly OpeningDate,
        int? Version = null, Guid? RequestId = null, bool Main = false);
    private sealed record CategoryInput(string Name, string Color, int? Version = null, Guid? RequestId = null);
    private sealed record TransferInput(Guid FromWalletId, Guid ToWalletId, long AmountCents, DateOnly Date, Guid RequestId);

    private static Task<IResult> SaveWallet(HttpContext ctx, AppDbContext db, Guid? id, WalletInput data) =>
        Execute(ctx, db, data.RequestId ?? Guid.NewGuid(), data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            if (string.IsNullOrWhiteSpace(data.Name) || data.Name.Length > 80 ||
                data.Kind is not ("banco" or "carteira" or "reserva" or "investimento") ||
                data.OpeningCents is < -MaximumCents or > MaximumCents ||
                data.OpeningDate.Year < 1900 || data.OpeningDate > Today(ctx))
                return Invalid("Confira o nome, o tipo, o saldo e a data de abertura da conta financeira.");

            var wallets = db.Set<Wallet>();
            var item = id is null ? new Wallet { OwnerId = owner } :
                await wallets.SingleOrDefaultAsync(w => w.OwnerId == owner && w.Id == id);
            if (item is null) return Missing();
            if (id is null) wallets.Add(item);
            else
            {
                if (item.Version != data.Version) return Conflict();
                if ((data.OpeningDate != item.OpeningDate || data.OpeningCents != item.OpeningCents) &&
                    (await db.Set<EntryEvent>().AnyAsync(e => e.OwnerId == owner && e.WalletId == id) ||
                     await db.Set<Transfer>().AnyAsync(t => t.OwnerId == owner && (t.FromWalletId == id || t.ToWalletId == id))))
                    return Conflict("A conta já possui movimentações. Preserve o saldo e a data de abertura.");
                item.Version++;
            }
            item.Name = data.Name.Trim();
            item.Kind = data.Kind;
            item.OpeningCents = data.OpeningCents;
            item.OpeningDate = data.OpeningDate;
            await MainWallet.Choose(db, item, data.Main);
            return id is null ? Results.Created($"/carteiras/{item.Id}", item) : Results.Ok(item);
        });

    private static Task<IResult> RemoveWallet(HttpContext ctx, AppDbContext db, Guid id, RemoveRegistration data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var wallet = await db.Set<Wallet>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id);
            if (wallet is null) return Missing();
            if (wallet.Version != data.Version) return Conflict();
            if (await db.Set<Card>().AnyAsync(x => x.OwnerId == owner && x.WalletId == id))
                return Conflict("Há um cartão usando esta conta. Altere a conta de pagamento do cartão antes de excluir.");
            if (await db.Set<Entry>().AnyAsync(x => x.OwnerId == owner && (x.WalletId == id || x.PaidWalletId == id)) ||
                await db.Set<EntrySeries>().AnyAsync(x => x.OwnerId == owner && x.WalletId == id) ||
                await db.Set<EntryEvent>().AnyAsync(x => x.OwnerId == owner && x.WalletId == id) ||
                await db.Set<Transfer>().AnyAsync(x => x.OwnerId == owner && (x.FromWalletId == id || x.ToWalletId == id)))
                return Conflict("Esta conta está vinculada a lançamentos ou transferências e precisa permanecer no histórico.");
            db.Remove(wallet);
            return Results.NoContent();
        });

    private static Task<IResult> SaveCategory(HttpContext ctx, AppDbContext db, Guid? id, CategoryInput data) =>
        Execute(ctx, db, data.RequestId ?? Guid.NewGuid(), data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            if (string.IsNullOrWhiteSpace(data.Name) || data.Name.Length > 60 ||
                data.Color is not { Length: 7 } || data.Color[0] != '#' || !data.Color.Skip(1).All(Uri.IsHexDigit))
                return Invalid("Informe um nome e uma cor hexadecimal, por exemplo #008866.");
            var categories = db.Set<Category>();
            var item = id is null ? new Category { OwnerId = owner } :
                await categories.SingleOrDefaultAsync(c => c.OwnerId == owner && c.Id == id);
            if (item is null) return Missing();
            if (id is null) categories.Add(item);
            else
            {
                if (item.Version != data.Version) return Conflict();
                item.Version++;
            }
            item.Name = data.Name.Trim();
            item.Color = data.Color;
            return id is null ? Results.Created($"/categorias/{item.Id}", item) : Results.Ok(item);
        });

    private static Task<IResult> Move(HttpContext ctx, AppDbContext db, TransferInput data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            if (data.FromWalletId == data.ToWalletId || data.AmountCents is <= 0 or > MaximumCents ||
                data.Date.Year < 1900 || data.Date > Today(ctx))
                return Invalid("Use contas diferentes, valor positivo e data até hoje.");
            var dates = await db.Set<Wallet>().Where(w => w.OwnerId == owner &&
                (w.Id == data.FromWalletId || w.Id == data.ToWalletId)).Select(w => w.OpeningDate).ToListAsync();
            if (dates.Count != 2) return Missing();
            if (dates.Any(d => d > data.Date)) return Invalid("As duas contas devem estar abertas na data escolhida.");
            var transfer = new Transfer
            {
                OwnerId = owner, ActorId = FinanceAccess.User(ctx), FromWalletId = data.FromWalletId,
                ToWalletId = data.ToWalletId, AmountCents = data.AmountCents, Date = data.Date
            };
            db.Set<Transfer>().Add(transfer);
            return Results.Created($"/transferencias/{transfer.Id}", transfer);
        });
}
