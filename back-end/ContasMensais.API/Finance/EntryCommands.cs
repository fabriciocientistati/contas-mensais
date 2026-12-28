using ContasMensais.API.Authorization;
using System.Text.Json.Serialization;
using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

public static partial class FinanceModule
{
    private sealed record EntryInput(string Kind, string Description, long AmountCents, DateOnly DueDate, Guid RequestId,
        Guid? CategoryId = null, Guid? WalletId = null, DateOnly? PaidDate = null, DateOnly? Competence = null,
        string? SeriesKind = null, int? Count = null, DateOnly? EndDate = null, int? Version = null, string? Scope = null,
        bool FromDocument = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RememberCategory = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaymentCodesInput? PaymentCodes = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DefaultToOther = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ResponsibilityInput? Responsibility = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AnchorDay = null);
    private sealed record EntryAction(int Version, Guid RequestId, Guid? WalletId = null, DateOnly? Date = null,
        string? Scope = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? AmountCents = null);
    private sealed record ThroughInput(DateOnly Through, Guid RequestId);

    private static async Task<IResult?> ValidateEntry(AppDbContext db, Guid owner, DateOnly today, EntryInput data)
    {
        if (data.Kind is not ("receita" or "despesa") ||
            string.IsNullOrWhiteSpace(data.Description) || data.Description.Length > 180 ||
            data.AmountCents is <= 0 or > MaximumCents || data.DueDate.Year is < 1900 or > 2199 ||
            data.Competence?.Year is < 1900 or > 2199 ||
            data.SeriesKind is not (null or "" or "parcelada" or "recorrente") ||
            data.EndDate < data.DueDate || data.EndDate?.Year > 2199)
            return Invalid("Confira o tipo, a descrição, o valor e as datas do lançamento.");
        if (data.PaymentCodes is { } paymentCodes &&
            ((paymentCodes.Boleto is { } boleto && (data.Kind != "despesa" || !ValidBoletoLine(boleto))) ||
             (paymentCodes.Pix is { } pix && (data.Kind != "despesa" || !ValidPixCode(pix)))))
            return Invalid("Confira a linha digitável e o código Pix. Esses códigos pertencem a despesas.");
        if (data.CategoryId != null && !await db.Set<Category>()
            .AnyAsync(c => c.OwnerId == owner && c.Id == data.CategoryId)) return Missing();
        if (data.Responsibility?.UserId is { } assignee && (data.Kind != "despesa" ||
            !await HousePeople(db, owner).AnyAsync(u => u.Id == assignee)))
            return Invalid("Escolha uma pessoa com acesso ao espaço da casa.");
        if (data.PaidDate is not null && (data.WalletId is null || data.PaidDate > today))
            return Invalid("Informe uma conta financeira e uma data de liquidação até hoje.");
        if (data.WalletId != null)
        {
            var wallet = await db.Set<Wallet>().AsNoTracking()
                .SingleOrDefaultAsync(w => w.OwnerId == owner && w.Id == data.WalletId);
            if (wallet is null) return Missing();
            if (data.PaidDate < wallet.OpeningDate)
                return Invalid("A liquidação não pode anteceder a abertura da conta.");
        }
        return null;
    }

    // Uma série que começa em 28/02 e recebe "dia 31" precisa voltar a 31/03. A âncora fica no mês
    // anterior mais próximo que tem esse dia, e a numeração das ocorrências não muda.
    private static (DateOnly Anchor, int Number) AnchorFor(DateOnly due, int day)
    {
        var month = new DateOnly(due.Year, due.Month, 1);
        var number = 1;
        while (DateTime.DaysInMonth(month.Year, month.Month) < day)
        {
            month = month.AddMonths(-1);
            number--;
        }
        return (month.AddDays(day - 1), number);
    }

    private static Task<IResult> CreateEntry(HttpContext ctx, AppDbContext db, EntryInput data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var actor = FinanceAccess.User(ctx);
            var today = Today(ctx);
            if (await ValidateEntry(db, owner, today, data) is { } error) return error;
            if (data.DefaultToOther && (!data.FromDocument || data.CategoryId.HasValue))
                return Invalid("Confira a categoria da importação.");
            if (data.FromDocument)
            {
                var description = data.Description.Trim().ToUpperInvariant();
                var count = data.SeriesKind == "parcelada" ? data.Count.GetValueOrDefault(1) : 1;
                var firstCents = count > 1 ? data.AmountCents / count + (data.AmountCents % count > 0 ? 1 : 0) : data.AmountCents;
                if (await db.Set<Entry>().AnyAsync(x => x.OwnerId == owner && x.CardId == null &&
                    !x.Cancelled && x.Kind == data.Kind && x.DueDate == data.DueDate &&
                    x.AmountCents == firstCents && x.Description.ToUpper() == description &&
                    (count == 1 ? x.InstallmentCount == null : x.Installment == 1 && x.InstallmentCount == count)))
                    return Conflict("Já existe um lançamento com a mesma descrição, valor e vencimento.");
            }
            var categoryId = data.DefaultToOther ? (await CategoryLearning.Other(db, owner)).Id : data.CategoryId;
            Entry first;
            if (string.IsNullOrEmpty(data.SeriesKind))
            {
                if (data.Count > 1 || data.EndDate.HasValue)
                    return Invalid("Informe o tipo de série para gerar mais de uma ocorrência.");
                first = new Entry
                {
                    OwnerId = owner, Kind = data.Kind, Description = data.Description.Trim(),
                    DueDate = data.DueDate, AmountCents = data.AmountCents, CategoryId = categoryId,
                    WalletId = data.WalletId, Competence = data.Competence
                };
                db.Set<Entry>().Add(first);
                Record(db, first, actor, "criação", today);
                if (data.Responsibility?.UserId is { } assignee)
                    db.Add(new EntryResponsibility { OwnerId = owner, EntryId = first.Id, UserId = assignee });
            }
            else
            {
                var split = data.SeriesKind == "parcelada";
                if (data.AnchorDay is { } day && (split || data.Competence.HasValue || day is < 1 or > 31 ||
                    data.DueDate.Day != Math.Min(day, DateTime.DaysInMonth(data.DueDate.Year, data.DueDate.Month))))
                    return Invalid("O dia de repetição não corresponde à primeira data.");
                var (anchor, anchorNumber) = AnchorFor(data.DueDate, data.AnchorDay ?? data.DueDate.Day);
                if (split && (data.Count is null or < 2 or > 360 || data.Count > data.AmountCents || data.EndDate.HasValue))
                    return Invalid("Divida o valor entre 2 e 360 parcelas, com ao menos um centavo por parcela.");
                var through = split ? data.DueDate.AddMonths(data.Count!.Value - 1) :
                    data.EndDate ?? (data.DueDate > today ? data.DueDate : today).AddMonths(12);
                var months = (through.Year - data.DueDate.Year) * 12 + through.Month - data.DueDate.Month;
                if (months >= 600 || through.Year > 2199 || data.Competence?.AddMonths(months).Year > 2199)
                    return Invalid("Confira a duração da série. Gere até 600 meses por vez.");
                var series = new EntrySeries
                {
                    OwnerId = owner, SeriesKind = data.SeriesKind, Description = data.Description.Trim(),
                    Kind = data.Kind, AmountCents = data.AmountCents, WalletId = data.WalletId,
                    CategoryId = categoryId, Anchor = anchor, AnchorNumber = anchorNumber, AnchorCompetence = data.Competence,
                    Count = split ? data.Count : null, EndDate = data.EndDate
                };
                db.Set<EntrySeries>().Add(series);
                first = Generate(db, series, through, actor, today, data.Responsibility?.UserId).First!;
            }
            if (data.PaymentCodes is not null) await SetPaymentCodes(db, first, data.PaymentCodes, creating: true);
            // A liquidação opcional pertence apenas à primeira ocorrência.
            if (data.PaidDate is { } date) Settle(db, first, data.WalletId!.Value, date, actor);
            if (data.FromDocument && data.RememberCategory && categoryId is { } rememberedCategory)
                await CategoryLearning.Remember(db, owner, first.Description, rememberedCategory);
            return Results.Created($"/lancamentos/{first.Id}", first);
        });

    private static (Entry? First, int Generated) Generate(AppDbContext db, EntrySeries series,
        DateOnly through, Guid actor, DateOnly today, Guid? assignee = null)
    {
        var start = series.NextNumber;
        Entry? first = null;
        while (!series.Ended)
        {
            var number = series.NextNumber;
            var offset = number - series.AnchorNumber;
            var due = series.Anchor.AddMonths(offset);
            if (due > series.EndDate || number > series.Count)
            {
                series.Ended = true;
                break;
            }
            if (due > through) break;
            var amount = series.AmountCents;
            if (series.Count is int count)
            {
                // Os centavos restantes vão para as primeiras parcelas.
                amount = series.AmountCents / count + (number <= series.AmountCents % count ? 1 : 0);
            }
            var entry = new Entry
            {
                OwnerId = series.OwnerId, SeriesId = series.Id, SeriesKind = series.SeriesKind,
                Kind = series.Kind, Description = series.Description, CategoryId = series.CategoryId,
                WalletId = series.WalletId, DueDate = due, Competence = series.AnchorCompetence?.AddMonths(offset),
                AmountCents = amount, Installment = number, InstallmentCount = series.Count,
                ContractCents = series.Count.HasValue ? series.AmountCents : null
            };
            db.Set<Entry>().Add(entry);
            if (assignee.HasValue)
                db.Add(new EntryResponsibility { OwnerId = series.OwnerId, EntryId = entry.Id, UserId = assignee.Value });
            Record(db, entry, actor, "criação", today);
            first ??= entry;
            series.NextNumber++;
        }
        if (series.NextNumber > start) series.Version++;
        return (first, series.NextNumber - start);
    }

    private static Task<IResult> Extend(HttpContext ctx, AppDbContext db, ThroughInput data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var actor = FinanceAccess.User(ctx);
            var today = Today(ctx);
            if (data.Through.Year < 1900 || data.Through > today.AddYears(5))
                return Invalid("Escolha uma data de geração dentro dos próximos cinco anos.");
            var series = await db.Set<EntrySeries>().Where(s => s.OwnerId == owner && !s.Ended &&
                s.SeriesKind == "recorrente" && s.Anchor <= data.Through).ToListAsync();
            var generated = series.Sum(s => Generate(db, s, data.Through, actor, today).Generated);
            return Results.Ok(new { generated });
        });

    private static async Task<(Entry? Item, IResult? Error)> Editable(AppDbContext db, Guid owner, Guid id, int? version)
    {
        var item = await Entries(db, owner).SingleOrDefaultAsync(e => e.Id == id);
        if (item is null) return (null, Missing());
        if (item.CardId.HasValue) return (null, Conflict("Use a área de cartões para alterar compras ou faturas."));
        if (item.Version != version) return (null, Conflict());
        if (item.Cancelled) return (null, Conflict("Este lançamento já foi cancelado."));
        return (item, null);
    }

    private static async Task<List<Entry>> Targets(AppDbContext db, Entry item, string? scope)
    {
        if (scope != "future" || !item.SeriesId.HasValue) return [item];
        return await Entries(db, item.OwnerId).Where(e => e.SeriesId == item.SeriesId &&
            !e.Cancelled && e.PaidDate == null && e.Installment >= item.Installment).ToListAsync();
    }

    private static Task<IResult> EditEntry(HttpContext ctx, AppDbContext db, Guid id, EntryInput data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var actor = FinanceAccess.User(ctx);
            var today = Today(ctx);
            var (entry, error) = await Editable(db, owner, id, data.Version);
            if (error is not null) return error;
            var item = entry!;
            if (item.PaidDate.HasValue) return Conflict("Estorne a liquidação antes de corrigir o lançamento.");
            if (data.PaidDate.HasValue || data.Scope is not ("one" or "future") ||
                (!string.IsNullOrEmpty(data.SeriesKind) && data.SeriesKind != item.SeriesKind) ||
                (item.SeriesId.HasValue && data.Kind != item.Kind))
                return Invalid("Confira o alcance e o tipo da edição. Use a ação de pagamento para liquidar.");
            if (await ValidateEntry(db, owner, today, data) is { } validation) return validation;
            var targets = await Targets(db, item, data.Scope);
            var changeKind = data.Kind != item.Kind;
            var changeAmount = data.AmountCents != item.AmountCents;
            var changeDue = data.DueDate != item.DueDate;
            var changeCompetence = data.Competence != item.Competence;
            var lastOffset = targets.Max(t => (t.Installment ?? 0) - (item.Installment ?? 0));
            if ((changeDue && data.DueDate.AddMonths(lastOffset).Year > 2199) ||
                (changeCompetence && data.Competence?.AddMonths(lastOffset).Year > 2199))
                return Invalid("A última ocorrência ultrapassa o período aceito.");
            if (item.SeriesId.HasValue)
            {
                var series = await db.Set<EntrySeries>().SingleAsync(s => s.OwnerId == owner && s.Id == item.SeriesId);
                series.Version++;
                if (series.SeriesKind == "recorrente" && data.Scope == "future")
                {
                    // Renomear em fevereiro não deve converter o dia 31 da série em 28 ou 29.
                    if (changeDue)
                    {
                        series.Anchor = data.DueDate;
                        series.AnchorNumber = item.Installment!.Value;
                    }
                    if (changeDue || changeCompetence)
                        series.AnchorCompetence = data.Competence?.AddMonths(series.AnchorNumber - item.Installment!.Value);
                    series.Description = data.Description.Trim();
                    series.WalletId = data.WalletId;
                    series.CategoryId = data.CategoryId;
                    series.AmountCents = data.AmountCents;
                }
                if (series.SeriesKind == "parcelada" && changeAmount)
                {
                    var difference = targets.Sum(e => data.AmountCents - e.AmountCents);
                    if (series.AmountCents + difference > MaximumCents)
                        return Invalid("O total do contrato ultrapassa o limite aceito.");
                    series.AmountCents += difference;
                    var installments = await Entries(db, owner).Where(e => e.SeriesId == series.Id).ToListAsync();
                    foreach (var part in installments) part.ContractCents = series.AmountCents;
                }
            }
            foreach (var target in targets)
            {
                var offset = (target.Installment ?? 0) - (item.Installment ?? 0);
                target.Description = data.Description.Trim();
                target.Kind = data.Kind;
                target.CategoryId = data.CategoryId;
                target.WalletId = data.WalletId;
                if (changeDue) target.DueDate = data.DueDate.AddMonths(offset);
                if (changeCompetence) target.Competence = data.Competence?.AddMonths(offset);
                if (changeAmount) target.AmountCents = data.AmountCents;
                target.Version++;
                Record(db, target, actor, "edição", today);
            }
            if (data.PaymentCodes is not null || data.Kind == "receita" && changeKind)
                await SetPaymentCodes(db, item, data.PaymentCodes);
            if (data.Responsibility is not null || data.Kind == "receita" && changeKind)
                await SetResponsibilities(db, owner, targets, data.Responsibility ?? new ResponsibilityInput(null));
            return Results.Ok(item);
        });

    // O valor real pode diferir do previsto: desconto por falta, aumento, juros. Por padrão muda só
    // esta ocorrência. Com "future", as próximas em aberto e as que ainda serão geradas acompanham.
    private static async Task<IResult?> AdjustAmount(AppDbContext db, Entry item, long cents, string? scope,
        Guid actor, DateOnly today)
    {
        if (cents is <= 0 or > MaximumCents) return Invalid("Informe um valor positivo.");
        if (cents == item.AmountCents) return null;
        var future = scope == "future";
        if (future && item.SeriesKind != "recorrente")
            return Invalid("Somente lançamentos mensais podem atualizar os próximos.");
        var targets = await Targets(db, item, scope);
        if (item.SeriesId.HasValue)
        {
            var series = await db.Set<EntrySeries>().SingleAsync(s => s.OwnerId == item.OwnerId && s.Id == item.SeriesId);
            series.Version++;
            if (future) series.AmountCents = cents;
            if (series.SeriesKind == "parcelada")
            {
                series.AmountCents += cents - item.AmountCents;
                if (series.AmountCents > MaximumCents) return Invalid("O total do contrato ultrapassa o limite aceito.");
                foreach (var part in await Entries(db, item.OwnerId).Where(e => e.SeriesId == series.Id).ToListAsync())
                    part.ContractCents = series.AmountCents;
            }
        }
        foreach (var target in targets)
        {
            target.AmountCents = cents;
            target.Version++;
            Record(db, target, actor, "edição", today);
        }
        return null;
    }

    private static Task<IResult> Pay(HttpContext ctx, AppDbContext db, Guid id, EntryAction data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var (entry, error) = await Editable(db, owner, id, data.Version);
            if (error is not null) return error;
            var item = entry!;
            if (item.PaidDate.HasValue) return Conflict("O lançamento já está liquidado.");
            var walletId = data.WalletId ?? item.WalletId;
            if (walletId is null) return Invalid("Escolha a conta financeira da liquidação.");
            var wallet = await db.Set<Wallet>().AsNoTracking().SingleOrDefaultAsync(w => w.OwnerId == owner && w.Id == walletId);
            if (wallet is null) return Missing();
            var today = Today(ctx);
            var date = data.Date ?? today;
            if (date < wallet.OpeningDate || date > today)
                return Invalid("A liquidação deve ocorrer entre a abertura da conta e hoje.");
            if (data.AmountCents is { } cents &&
                await AdjustAmount(db, item, cents, data.Scope, FinanceAccess.User(ctx), today) is { } invalid) return invalid;
            Settle(db, item, wallet.Id, date, FinanceAccess.User(ctx));
            return Results.Ok(item);
        });

    private static Task<IResult> Undo(HttpContext ctx, AppDbContext db, Guid id, EntryAction data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var (entry, error) = await Editable(db, FinanceAccess.Owner(ctx), id, data.Version);
            if (error is not null) return error;
            var item = entry!;
            var today = Today(ctx);
            var date = data.Date ?? today;
            if (!item.PaidDate.HasValue) return Conflict("Não há liquidação para estornar.");
            if (date < item.PaidDate || date > today) return Invalid("Escolha uma data entre a liquidação e hoje.");
            Reverse(db, item, date, FinanceAccess.User(ctx));
            return Results.Ok(item);
        });

    private static Task<IResult> Cancel(HttpContext ctx, AppDbContext db, Guid id, EntryAction data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            var (entry, error) = await Editable(db, owner, id, data.Version);
            if (error is not null) return error;
            var item = entry!;
            if (item.PaidDate.HasValue) return Conflict("Estorne a liquidação antes de cancelar.");
            if (data.Scope is not (null or "one" or "future")) return Invalid("Confira o alcance do cancelamento.");
            if (item.SeriesId.HasValue && data.Scope == "future")
            {
                var series = await db.Set<EntrySeries>().SingleAsync(s => s.OwnerId == owner && s.Id == item.SeriesId);
                series.Ended = true;
                series.Version++;
            }
            var targets = await Targets(db, item, data.Scope);
            foreach (var target in targets) Reverse(db, target, Today(ctx), FinanceAccess.User(ctx), cancel: true);
            return Results.Ok(item);
        });
}
