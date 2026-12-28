using System.Text.Json.Serialization;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/orcamentos", Budgets);
        group.MapPut("/orcamentos", SaveBudget);
        group.MapPost("/orcamentos/copiar", CopyBudgets);
        group.MapPost("/orcamentos/excluir", RemoveBudget);
        group.MapGet("/planejamento/simular-compra", CheckPurchase);
        group.MapGet("/metas", Goals);
        group.MapPost("/metas", CreateGoal);
        group.MapPut("/metas/{id:guid}", UpdateGoal);
        group.MapGet("/lembretes", Reminders);
        group.MapPut("/lembretes", SaveReminders);
        group.MapGet("/cartoes", Cards);
        group.MapGet("/cartoes/opcoes", CardOptions);
        group.MapPost("/cartoes", NewCard);
        group.MapPut("/cartoes/{id:guid}", UpdateCard);
        group.MapPost("/cartoes/{id:guid}/excluir", RemoveCard);
        group.MapPost("/cartoes/{id:guid}/compras", Buy);
        group.MapGet("/cartoes/{id:guid}/compras/{purchaseId:guid}", GetPurchase);
        group.MapPost("/cartoes/{id:guid}/compras/{purchaseId:guid}/previa", PreviewPurchaseEdit);
        group.MapPut("/cartoes/{id:guid}/compras/{purchaseId:guid}", EditPurchase);
        group.MapPut("/cartoes/{id:guid}/compras/{purchaseId:guid}/categoria", ChangePurchaseCategory);
        group.MapPost("/cartoes/{id:guid}/faturas/{due:datetime}/pagar", PayInvoice);
        group.MapPost("/cartoes/{id:guid}/compras/{purchaseId:guid}/estornar", Refund);
        group.MapGet("/lancamentos/exportar/{format}", Export);
        group.MapPost("/importacao/previa", Preview);
        group.MapPost("/importacao/confirmar", Confirm);
        group.MapPost("/importacao/extrato/previa", PreviewStatement);
        group.MapPost("/importacao/extrato/confirmar", ConfirmStatement);
    }

    private const long MaximumCents = 9_999_999_999L;
    private static bool ValidMonth(int year, int month) => year is >= 1900 and <= 2199 && month is >= 1 and <= 12;
    private static bool ValidName(string? name, int length = 80) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= length && !name.Any(char.IsControl);
    private static bool ValidAmount(long cents) => cents is > 0 and <= MaximumCents;
    private static IResult Invalid(string detail) => Results.Problem(detail: detail, statusCode: 400);
    private static IResult Missing() => Results.Problem(detail: "Registro não encontrado.", statusCode: 404);
    private static IResult Conflict(string detail = "Os dados foram atualizados. Recarregue a tela antes de continuar.") =>
        Results.Problem(detail: detail, statusCode: 409);

    private record BudgetRequest(Guid RequestId, int Year, int Month, Guid CategoryId, long LimitCents, int Version);
    private record RemoveBudgetRequest(Guid RequestId, int Year, int Month, Guid CategoryId, int Version);
    private record CopyBudgetsRequest(Guid RequestId, int Year, int Month, Guid[]? CategoryIds);
    private record GoalRequest(Guid RequestId, string Name, string Kind, long TargetCents, long CurrentCents,
        DateOnly? DueDate, int Version = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? WalletId = null);
    private record ReminderRequest(Guid RequestId, bool Enabled, int DaysBefore, int Version);

    private static async Task<IResult> Budgets(HttpContext ctx, AppDbContext db, int ano, int mes)
    {
        if (!ValidMonth(ano, mes)) return Invalid("Informe o mês e o ano.");
        var owner = FinanceAccess.Owner(ctx);
        var start = new DateOnly(ano, mes, 1);
        var end = start.AddMonths(1);
        var limits = await db.Set<Budget>().AsNoTracking()
            .Where(x => x.OwnerId == owner && x.Month == start)
            .Select(x => new { x.CategoryId, x.LimitCents, x.Version }).ToListAsync();
        var spent = limits.Count == 0 ? [] : (await FinanceModule.SpendingBetween(db, owner, start, end, ctx.RequestAborted))
            .Where(x => x.CategoryId != null).GroupBy(x => x.CategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountCents));
        return Results.Ok(limits.Select(x => new
        {
            x.CategoryId, x.LimitCents, x.Version, SpentCents = spent.GetValueOrDefault(x.CategoryId)
        }));
    }

    private static Task<IResult> SaveBudget(HttpContext ctx, AppDbContext db, BudgetRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidMonth(request.Year, request.Month) || !ValidAmount(request.LimitCents))
                return Invalid("Informe um mês e um limite positivo.");
            var owner = FinanceAccess.Owner(ctx);
            var month = new DateOnly(request.Year, request.Month, 1);
            if (!await db.Set<Category>().AnyAsync(x => x.OwnerId == owner && x.Id == request.CategoryId))
                return Missing();

            var current = await db.Set<Budget>().SingleOrDefaultAsync(x =>
                x.OwnerId == owner && x.CategoryId == request.CategoryId && x.Month == month);
            if ((current?.Version ?? 0) != request.Version) return Conflict();
            if (current == null)
            {
                current = new Budget { OwnerId = owner, CategoryId = request.CategoryId, Month = month };
                db.Add(current);
            }
            else current.Version++;
            current.LimitCents = request.LimitCents;
            return Results.Ok(new { current.Id, current.Version });
        });

    // O limite é só uma referência de planejamento. Nenhum lançamento muda com a exclusão.
    private static Task<IResult> RemoveBudget(HttpContext ctx, AppDbContext db, RemoveBudgetRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidMonth(request.Year, request.Month)) return Invalid("Informe o mês e o ano.");
            var owner = FinanceAccess.Owner(ctx);
            var month = new DateOnly(request.Year, request.Month, 1);
            var budget = await db.Set<Budget>().SingleOrDefaultAsync(x =>
                x.OwnerId == owner && x.CategoryId == request.CategoryId && x.Month == month);
            if (budget == null) return Missing();
            if (budget.Version != request.Version) return Conflict();
            db.Remove(budget);
            return Results.NoContent();
        });

    /// <summary>Copia os limites escolhidos do mês anterior. Limites já definidos no destino são mantidos.</summary>
    private static Task<IResult> CopyBudgets(HttpContext ctx, AppDbContext db, CopyBudgetsRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidMonth(request.Year, request.Month) || request.CategoryIds is not { Length: > 0 and <= 500 })
                return Invalid("Informe o mês e ao menos uma categoria.");
            var owner = FinanceAccess.Owner(ctx);
            var month = new DateOnly(request.Year, request.Month, 1);
            var previous = month.AddMonths(-1);
            var limits = await db.Set<Budget>().AsNoTracking().Where(x => x.OwnerId == owner &&
                (x.Month == month || x.Month == previous) && request.CategoryIds.Contains(x.CategoryId)).ToListAsync();
            var defined = limits.Where(x => x.Month == month).Select(x => x.CategoryId).ToHashSet();
            var copies = limits.Where(x => x.Month == previous && !defined.Contains(x.CategoryId))
                .Select(x => new Budget
                {
                    OwnerId = owner, CategoryId = x.CategoryId, Month = month, LimitCents = x.LimitCents
                }).ToList();
            if (copies.Count == 0) return Conflict("Não há limites novos para copiar. Recarregue a tela.");
            db.AddRange(copies);
            return Results.Ok(new { Copied = copies.Count });
        });

    private static async Task<IResult> Goals(HttpContext ctx, AppDbContext db)
    {
        var owner = FinanceAccess.Owner(ctx);
        return Results.Ok(await db.Set<Goal>().AsNoTracking().Where(x => x.OwnerId == owner)
            .OrderBy(x => x.Name).Select(x => new
            {
                x.Id, x.Name, x.Kind, x.TargetCents, x.CurrentCents, x.DueDate, x.Version,
                WalletId = db.Set<GoalAccount>().Where(l => l.GoalId == x.Id).Select(l => (Guid?)l.WalletId).FirstOrDefault()
            }).ToListAsync());
    }

    private static Task<IResult> CreateGoal(HttpContext ctx, AppDbContext db, GoalRequest request) =>
        SaveGoal(ctx, db, null, request);
    private static Task<IResult> UpdateGoal(HttpContext ctx, AppDbContext db, Guid id, GoalRequest request) =>
        SaveGoal(ctx, db, id, request);
    private static Task<IResult> SaveGoal(HttpContext ctx, AppDbContext db, Guid? id, GoalRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (!ValidName(request.Name) || request.Kind is not ("reserva" or "divida") ||
                !ValidAmount(request.TargetCents) || request.CurrentCents < 0 ||
                request.CurrentCents > request.TargetCents)
                return Invalid("Informe uma meta válida com progresso entre zero e o objetivo.");

            var owner = FinanceAccess.Owner(ctx);
            var goal = id.HasValue
                ? await db.Set<Goal>().SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id.Value)
                : new Goal { OwnerId = owner, Kind = request.Kind };
            if (goal == null) return Missing();
            if (id.HasValue)
            {
                if (request.Version != goal.Version || request.Kind != goal.Kind) return Conflict();
                goal.Version++;
            }
            else db.Add(goal);

            if (await GoalAccount.Link(db, goal, request.WalletId) is { } refused) return refused;
            // Progresso é uma anotação de planejamento. O dinheiro já está no saldo das carteiras.
            goal.Name = request.Name.Trim();
            goal.CurrentCents = request.CurrentCents;
            goal.TargetCents = request.TargetCents;
            goal.DueDate = request.DueDate;
            return Results.Ok(new { goal.Id, goal.Version });
        });

    private static async Task<IResult> Reminders(HttpContext ctx, AppDbContext db)
    {
        var owner = FinanceAccess.Owner(ctx);
        var actor = FinanceAccess.User(ctx);
        var setting = await db.Set<ReminderPreference>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.OwnerId == owner && x.UserId == actor);
        var enabled = setting?.Enabled ?? false;
        var daysBefore = setting?.DaysBefore ?? 3;
        var through = FinanceModule.Today(ctx).AddDays(daysBefore);
        if (!enabled)
            return Results.Ok(new { Enabled = false, DaysBefore = daysBefore, Version = setting?.Version ?? 0, Items = Array.Empty<object>() });

        var open = db.Set<Entry>().AsNoTracking()
            .Where(x => x.OwnerId == owner && !x.Cancelled && x.PaidDate == null && x.DueDate <= through);
        var rows = await FinanceModule.GroupPayments(open).OrderBy(x => x.DueDate).ThenBy(x => x.Id)
            .Take(30).ToListAsync(ctx.RequestAborted);
        var cardIds = rows.Where(x => x.Invoice).Select(x => x.Id).Distinct().ToArray();
        var entryIds = rows.Where(x => !x.Invoice).Select(x => x.Id).ToArray();
        var cards = await db.Set<Card>().AsNoTracking().Where(x => x.OwnerId == owner && cardIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ctx.RequestAborted);
        var entries = await open.Where(x => entryIds.Contains(x.Id)).Select(x => new { x.Id, x.Kind, x.Description })
            .ToDictionaryAsync(x => x.Id, ctx.RequestAborted);
        var items = rows.Select(x =>
        {
            var entry = entries.GetValueOrDefault(x.Id);
            return new
            {
                x.Id, x.Invoice, x.DueDate, x.AmountCents,
                Kind = x.Invoice ? "despesa" : entry?.Kind,
                Description = x.Invoice ? cards.GetValueOrDefault(x.Id, "Cartão") : entry?.Description
            };
        }).Where(x => x.Description != null);
        return Results.Ok(new { Enabled = true, DaysBefore = daysBefore, Version = setting?.Version ?? 0, Items = items });
    }

    private static Task<IResult> SaveReminders(HttpContext ctx, AppDbContext db, ReminderRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, async () =>
        {
            if (request.DaysBefore is < 0 or > 30) return Invalid("Escolha entre 0 e 30 dias de antecedência.");
            var owner = FinanceAccess.Owner(ctx);
            var user = FinanceAccess.User(ctx);
            var setting = await db.Set<ReminderPreference>()
                .SingleOrDefaultAsync(x => x.OwnerId == owner && x.UserId == user);
            if ((setting?.Version ?? 0) != request.Version) return Conflict();
            if (setting == null)
            {
                setting = new ReminderPreference { OwnerId = owner, UserId = user };
                db.Add(setting);
            }
            else setting.Version++;
            setting.Enabled = request.Enabled;
            setting.DaysBefore = request.DaysBefore;
            return Results.Ok(new { setting.Version });
        });
}
