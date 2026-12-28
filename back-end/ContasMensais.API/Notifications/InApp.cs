using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;
using static ContasMensais.API.Authorization.AccessEndpoints;

namespace ContasMensais.API.Notifications;

internal static partial class InApp
{
    private sealed record Settings(bool? Created, bool? Paid, bool? Changes, int? DaysBefore, int? Version);
    private sealed record MarkInput(Guid[]? Ids, bool All, DateTimeOffset? Through);

    public static void Map(RouteGroupBuilder group)
    {
        var inbox = group.MapGroup("/notificacoes");
        inbox.MapGet("", List);
        inbox.MapGet("/resumo", Summary);
        inbox.MapPut("/preferencias", Update);
        inbox.MapPost("/lidas", Mark);
    }

    private static Task<IResult> Summary(HttpContext ctx, AppDbContext db, CancellationToken ct) =>
        Read(ctx, db, ct, "summary", "all", 1, 1);

    private static Task<IResult> List(HttpContext ctx, AppDbContext db, CancellationToken ct,
        string tab = "agenda", string filter = "all", int page = 1, int pageSize = 20)
    {
        var valid = tab switch
        {
            "agenda" => filter is "all" or "overdue" or "today" or "soon" or "upcoming" or "scheduled",
            "activity" => filter is "all" or "unread" or "paid" or "created" or "changes",
            _ => false
        };
        return valid && page is >= 1 and <= 1_000_000 && pageSize is >= 1 and <= 100
            ? Read(ctx, db, ct, tab, filter, page, pageSize)
            : Task.FromResult(Invalid("Confira a aba, os filtros e a página da central de notificações."));
    }

    private static async Task<IResult> Read(HttpContext ctx, AppDbContext db, CancellationToken ct,
        string tab, string filter, int page, int pageSize)
    {
        var owner = FinanceAccess.Owner(ctx);
        var user = FinanceAccess.User(ctx);
        var today = FinanceModule.Today(ctx);
        // Recibos são imutáveis e incluem também os comandos sem atividade visível, como transferências.
        var commits = await db.Set<RequestReceipt>().LongCountAsync(r => r.OwnerId == owner, ct);
        var asOf = DateTime.UtcNow;
        var pref = await db.Set<InAppPreference>().AsNoTracking()
            .SingleOrDefaultAsync(p => p.OwnerId == owner && p.UserId == user, ct) ?? new InAppPreference();
        var preferences = new Settings(pref.CreatedFromUtc.HasValue, pref.PaidFromUtc.HasValue,
            pref.ChangesFromUtc.HasValue, pref.DaysBefore, pref.Version);
        var end = today.AddDays(pref.DaysBefore);
        var expenses = db.Set<Entry>().AsNoTracking().Where(e =>
            e.OwnerId == owner && e.Kind == "despesa" && !e.Cancelled && e.PaidDate == null);
        var schedule = await db.Set<DueSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.UserId == user, ct)
            ?? new DueSchedule { Version = 0 };
        var scheduledDates = schedule.InApp ? schedule.Dates(today) : [];
        var scheduled = scheduledDates.Length == 0 ? 0
            : await FinanceModule.GroupPayments(expenses.Where(e => scheduledDates.Contains(e.DueDate))).CountAsync(ct);
        var totals = await FinanceModule.GroupPayments(expenses.Where(e => e.DueDate <= end)).GroupBy(_ => 1).Select(g => new
        {
            Overdue = g.Count(e => e.DueDate < today),
            DueToday = g.Count(e => e.DueDate == today),
            Upcoming = g.Count(e => e.DueDate > today),
            OverdueCents = g.Sum(e => e.DueDate < today ? e.AmountCents : 0L),
            DueTodayCents = g.Sum(e => e.DueDate == today ? e.AmountCents : 0L),
            UpcomingCents = g.Sum(e => e.DueDate > today ? e.AmountCents : 0L)
        }).SingleOrDefaultAsync(ct);
        var overdue = totals?.Overdue ?? 0;
        var dueToday = totals?.DueToday ?? 0;
        var upcoming = totals?.Upcoming ?? 0;

        // Silenciar um tipo afeta os alertas pessoais, nunca apaga o histórico da casa.
        var reads = db.Set<InAppRead>().Where(r => r.OwnerId == owner && r.UserId == user);
        var feed = db.Set<InAppActivity>().AsNoTracking()
            .Where(a => a.OwnerId == owner && a.RecordedAt <= asOf)
            .Select(a => new
            {
                Item = a,
                Read = a.ActorId == user ||
                    (a.Action == "criação" || a.Action == "importação"
                        ? pref.CreatedFromUtc == null || a.RecordedAt < pref.CreatedFromUtc
                        : a.Action == "pagamento"
                            ? pref.PaidFromUtc == null || a.RecordedAt < pref.PaidFromUtc
                            : pref.ChangesFromUtc == null || a.RecordedAt < pref.ChangesFromUtc) ||
                    reads.Any(r => r.ActivityId == a.Id)
            });
        var unread = await feed.CountAsync(a => !a.Read, ct);
        var stamp = $"{today.DayNumber}.{commits}.{pref.Version}.{unread}.{schedule.Version}.{scheduled}";
        if (tab == "summary")
            return Results.Ok(new { today, unread, overdue, dueToday, upcoming, scheduled, stamp, preferences });

        var offset = (page - 1) * pageSize;
        int total;
        IEnumerable<object> agenda = [];
        IEnumerable<object> activities = [];
        if (tab == "agenda")
        {
            var query = filter switch
            {
                "overdue" => expenses.Where(e => e.DueDate < today),
                "today" => expenses.Where(e => e.DueDate == today),
                "soon" => expenses.Where(e => e.DueDate > today && e.DueDate <= end),
                "upcoming" => expenses.Where(e => e.DueDate > today),
                "scheduled" => expenses.Where(e => scheduledDates.Contains(e.DueDate)),
                _ => expenses
            };
            var payments = FinanceModule.GroupPayments(query);
            total = await payments.CountAsync(ct);
            var rows = await payments.OrderBy(e => e.DueDate).ThenBy(e => e.Id).ThenBy(e => e.Invoice)
                .Skip(offset).Take(pageSize).ToListAsync(ct);
            var cardIds = rows.Where(r => r.Invoice).Select(r => r.Id).Distinct().ToArray();
            var entryIds = rows.Where(r => !r.Invoice).Select(r => r.Id).ToArray();
            var cards = await db.Set<Card>().AsNoTracking().Where(c => c.OwnerId == owner && cardIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
            var entries = await expenses.Where(e => entryIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
            agenda = rows.Select(r =>
            {
                var entry = r.Invoice ? null : entries.GetValueOrDefault(r.Id);
                return new
                {
                    r.Id, r.Invoice, r.DueDate, r.AmountCents,
                    Description = r.Invoice ? cards.GetValueOrDefault(r.Id, "Cartão") : entry?.Description,
                    Entry = entry
                };
            }).Where(r => r.Invoice || r.Entry != null);
        }
        else
        {
            var query = filter switch
            {
                "unread" => feed.Where(x => !x.Read),
                "created" => feed.Where(x => x.Item.Action == "criação" || x.Item.Action == "importação"),
                "paid" => feed.Where(x => x.Item.Action == "pagamento"),
                "changes" => feed.Where(x => x.Item.Action == "edição" || x.Item.Action == "estorno" ||
                    x.Item.Action == "cancelamento"),
                _ => feed
            };
            total = filter == "unread" ? unread : await query.CountAsync(ct);
            activities = await (from x in query
                join actor in db.Usuarios on x.Item.ActorId equals actor.Id
                orderby x.Item.RecordedAt descending, x.Item.Id descending
                select new
                {
                    x.Item.Id, x.Item.EntryId, ActorName = actor.Nome, Mine = x.Item.ActorId == user,
                    x.Item.Action, x.Item.Description, x.Item.AmountCents, x.Item.Count, x.Item.DueDate,
                    RecordedAt = DateTime.SpecifyKind(x.Item.RecordedAt, DateTimeKind.Utc), x.Read
                }).Skip(offset).Take(pageSize).ToListAsync(ct);
        }

        return Results.Ok(new
        {
            today, asOf, unread, overdue, dueToday, upcoming, scheduled,
            overdueCents = totals?.OverdueCents ?? 0L, dueTodayCents = totals?.DueTodayCents ?? 0L,
            upcomingCents = totals?.UpcomingCents ?? 0L, total, agenda, activities, preferences, stamp
        });
    }

    private static async Task<IResult> Update(Settings data, HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        if (data.DaysBefore is not int days || days is < 0 or > 30 || data.Version is not int version ||
            data.Created is not bool created || data.Paid is not bool paid || data.Changes is not bool changes)
            return Invalid("Escolha os avisos e informe uma antecedência de 0 a 30 dias.");

        var owner = FinanceAccess.Owner(ctx);
        var user = FinanceAccess.User(ctx);
        var pref = await db.Set<InAppPreference>()
            .SingleOrDefaultAsync(p => p.OwnerId == owner && p.UserId == user, ct);
        if ((pref?.Version ?? 0) != version) return Conflict("As preferências mudaram. Atualize a central.");
        if (pref is null) db.Add(pref = new InAppPreference { OwnerId = owner, UserId = user });
        var now = DateTime.UtcNow;
        pref.CreatedFromUtc = created ? pref.CreatedFromUtc ?? now : null;
        pref.PaidFromUtc = paid ? pref.PaidFromUtc ?? now : null;
        pref.ChangesFromUtc = changes ? pref.ChangesFromUtc ?? now : null;
        pref.DaysBefore = days;
        pref.Version++;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Mark(MarkInput input, HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        var owner = FinanceAccess.Owner(ctx);
        var user = FinanceAccess.User(ctx);
        if (input.All)
        {
            if (input.Ids is not null || input.Through is not DateTimeOffset through || through > DateTimeOffset.UtcNow)
                return Invalid("Use a data da última atualização da central.");
            // Uma única operação também para históricos longos. O limite protege eventos mais
            // recentes que a lista aberta. Leituras simultâneas em outros dispositivos são seguras.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "InAppReads" ("OwnerId", "UserId", "ActivityId")
                SELECT "OwnerId", {user}, "Id" FROM "InAppActivities"
                WHERE "OwnerId" = {owner} AND "ActorId" <> {user} AND "RecordedAt" <= {through.UtcDateTime}
                ON CONFLICT DO NOTHING
                """, ct);
            return Results.NoContent();
        }

        if (input.Through is not null || input.Ids is not { Length: >= 1 and <= 100 } requested)
            return Invalid("Selecione de 1 a 100 atividades deste espaço.");
        var ids = requested.Distinct().ToArray();
        var receipts = db.Set<InAppRead>().Where(r => r.OwnerId == owner && r.UserId == user);
        var items = await db.Set<InAppActivity>().Where(a => a.OwnerId == owner && ids.Contains(a.Id))
            .Select(a => new { a.Id, Read = a.ActorId == user || receipts.Any(r => r.ActivityId == a.Id) })
            .ToListAsync(ct);
        if (items.Count != ids.Length) return Results.NotFound();
        var pending = items.Where(a => !a.Read).Select(a => a.Id).ToArray();
        if (pending.Length == 0) return Results.NoContent();
        db.AddRange(pending.Select(id => new InAppRead { OwnerId = owner, UserId = user, ActivityId = id }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // O outro dispositivo pode ter confirmado a mesma seleção nesse intervalo.
            if (await receipts.CountAsync(r => pending.Contains(r.ActivityId), ct) != pending.Length) throw;
        }
        return Results.NoContent();
    }
}
