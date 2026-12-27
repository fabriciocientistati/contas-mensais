using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

internal sealed class EntryResponsibility
{
    internal const string Table = "EntryResponsibilities";
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public Guid UserId { get; set; }
}

public static partial class FinanceModule
{
    private sealed record ResponsibilityInput(Guid? UserId);

    private static IQueryable<Models.Usuario> HousePeople(AppDbContext db, Guid owner) =>
        db.Usuarios.AsNoTracking().Where(u => u.Access != null && u.Access.Active &&
            db.FinancialSpaces.Any(s => s.Id == owner && s.IsHousehold &&
                (s.UserId == u.Id || db.Memberships.Any(m => m.OwnerId == owner && m.UserId == u.Id &&
                    m.CodeHash == null && (m.Role == "editor" || m.Role == "leitor")))));

    private static async Task<IResult> ResponsibilityPeople(HttpContext ctx, AppDbContext db) =>
        Results.Ok(await HousePeople(db, FinanceAccess.Owner(ctx)).OrderBy(u => u.Nome)
            .Select(u => new { u.Id, Name = u.Nome }).ToListAsync());

    private static async Task<IResult> GetResponsibility(HttpContext ctx, AppDbContext db, Guid id)
    {
        var owner = FinanceAccess.Owner(ctx);
        if (!await Entries(db, owner).AnyAsync(e => e.Id == id)) return Missing();
        var userId = await db.Set<EntryResponsibility>().AsNoTracking()
            .Where(x => x.OwnerId == owner && x.EntryId == id).Select(x => (Guid?)x.UserId).SingleOrDefaultAsync();
        var name = userId.HasValue
            ? await HousePeople(db, owner).Where(u => u.Id == userId).Select(u => u.Nome).SingleOrDefaultAsync()
            : null;
        return Results.Ok(new { UserId = name == null ? null : userId, Name = name, Unavailable = userId.HasValue && name == null });
    }

    private static async Task SetResponsibilities(AppDbContext db, Guid owner, IReadOnlyList<Entry> entries,
        ResponsibilityInput input)
    {
        var ids = entries.Select(e => e.Id).ToArray();
        var assignments = db.Set<EntryResponsibility>();
        var existing = await assignments.Where(x => x.OwnerId == owner && ids.Contains(x.EntryId))
            .ToDictionaryAsync(x => x.EntryId);
        foreach (var entry in entries)
        {
            var current = existing.GetValueOrDefault(entry.Id);
            if (input.UserId is { } userId)
            {
                if (current != null) current.UserId = userId;
                else assignments.Add(new EntryResponsibility { OwnerId = owner, EntryId = entry.Id, UserId = userId });
            }
            else if (current != null) assignments.Remove(current);
        }
    }
}
