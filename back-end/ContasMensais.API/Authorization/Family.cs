using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using Microsoft.EntityFrameworkCore;
using static ContasMensais.API.Authorization.SessionHandler;
using static ContasMensais.API.Authorization.AccessEndpoints;

namespace ContasMensais.API.Authorization;

internal static class Family
{
    internal sealed record CreateSpace(string Nome);
    internal sealed record ShareInput(string Email, string Role, Guid? EspacoId = null);
    internal sealed record AcceptShare(string Codigo);
    internal sealed record Choice(Guid OwnerId, string Nome, string Role, bool IsHousehold);
    internal sealed class Access
    {
        public required Guid Id { get; init; }
        public required Guid UserId { get; init; }
        public required string Name { get; init; }
        public required bool IsHousehold { get; init; }
        public required string Role { get; init; }
        public required string TimeZone { get; init; }
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/espacos", async (AppDbContext db, HttpContext ctx) =>
        {
            var actor = Current(ctx).Id;
            return await (from s in Accessible(db, actor)
                orderby s.Id == actor descending, s.UserId == actor descending, s.Name, s.Id
                select new Choice(s.Id, s.Name, s.Role, s.IsHousehold))
                .ToListAsync(ctx.RequestAborted);
        }).RequireAuthorization();
        app.MapPost("/espacos", Create).RequireAuthorization();
        // Administrar um espaço é exclusivo do seu titular. O cabeçalho X-Espaco não concede esse direito.
        var family = app.MapGroup("/familia").RequireAuthorization();
        family.MapGet("", async (Guid? espacoId, AppDbContext db, HttpContext ctx) =>
        {
            var actor = Current(ctx).Id;
            var id = espacoId ?? actor;
            if (!await Owned(db, actor).AnyAsync(s => s.Id == id)) return Results.NotFound();
            return Results.Ok(await db.Memberships.AsNoTracking().Where(m => m.OwnerId == id).OrderBy(m => m.Email)
                .Select(m => new { m.Id, m.Email, m.Role, Aceito = m.UserId != null,
                    ExpiresAt = m.UserId == null ? m.ExpiresUtc : (DateTime?)null }).ToListAsync());
        });
        family.MapPost("", Invite).RequireRateLimiting("credentials");
        family.MapPost("/aceitar", Accept).RequireRateLimiting("credentials");
        family.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, HttpContext ctx) =>
        {
            var owned = Owned(db, Current(ctx).Id);
            var ct = ctx.RequestAborted;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var membership = db.Memberships.Where(m => m.Id == id && owned.Any(s => s.Id == m.OwnerId));
            await db.Set<MailRecipient>().Where(r => membership.Any(m => m.OwnerId == r.SpaceId && m.UserId == r.UserId))
                .ExecuteDeleteAsync(ct);
            var deleted = await membership.ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    private static IQueryable<FinancialSpace> Owned(AppDbContext db, Guid actor) =>
        db.FinancialSpaces.Where(s => s.UserId == actor);

    internal static IQueryable<Access> Accessible(AppDbContext db, Guid actor) =>
        from s in db.FinancialSpaces
        join u in db.Usuarios on s.UserId equals u.Id
        join m in db.Memberships.Where(m => m.UserId == actor && m.CodeHash == null &&
            (m.Role == "editor" || m.Role == "leitor")) on s.Id equals m.OwnerId into memberships
        from m in memberships.DefaultIfEmpty()
        where u.Access != null && u.Access.Active && (s.UserId == actor || m != null)
        select new Access
        {
            Id = s.Id, UserId = s.UserId, Name = s.Name ?? u.Nome, IsHousehold = s.IsHousehold,
            Role = s.UserId == actor ? "proprietario" : m!.Role, TimeZone = u.Access!.TimeZone
        };

    private static async Task<IResult> Create(CreateSpace input, AppDbContext db, HttpContext ctx)
    {
        var actor = Current(ctx).Id;
        var name = input.Nome?.Trim();
        if (name is not { Length: > 0 and <= 60 } || name.Any(char.IsControl))
            return Invalid("Informe um nome de até 60 caracteres para a casa.");
        if (await Owned(db, actor).AnyAsync(s => s.IsHousehold))
            return Conflict("Você já tem um espaço da casa.");
        var space = new FinancialSpace { Id = Guid.NewGuid(), UserId = actor, Name = name, IsHousehold = true };
        db.FinancialSpaces.Add(space);
        FinanceModule.SeedCategories(db, space.Id);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Created("/espacos", new Choice(space.Id, name, "proprietario", true));
    }

    private static async Task<IResult> Invite(ShareInput input, AppDbContext db, HttpContext ctx)
    {
        var me = Current(ctx);
        var owner = input.EspacoId ?? me.Id;
        if (!await Owned(db, me.Id).AnyAsync(s => s.Id == owner)) return Results.NotFound();
        var email = ValidEmail(input.Email);
        if (email is null || email == me.Email || input.Role is not ("editor" or "leitor"))
            return Invalid("Escolha outro e-mail e um papel de leitor ou editor.");
        if (await db.Memberships.AnyAsync(m => m.OwnerId == owner && m.Email == email))
            return Conflict("Já existe um convite ou acesso. Revogue-o antes de convidar novamente.");
        var codigo = Secret();
        var expiresAt = DateTime.UtcNow.AddHours(48);
        db.Memberships.Add(new Membership { OwnerId = owner, Email = email, Role = input.Role,
            CodeHash = Hash(codigo), ExpiresUtc = expiresAt });
        await db.SaveChangesAsync();
        return Results.Ok(new { codigo, expiresAt });
    }

    private static async Task<IResult> Accept(AcceptShare input, AppDbContext db, HttpContext ctx)
    {
        var me = Current(ctx);
        var hash = Hash(input.Codigo?.Trim() ?? "");
        var now = DateTime.UtcNow;
        var invitation = await db.Memberships.SingleOrDefaultAsync(m => m.Email == me.Email &&
            m.UserId == null && m.CodeHash == hash && m.ExpiresUtc > now &&
            db.FinancialSpaces.Any(s => s.Id == m.OwnerId && s.UserId != me.Id &&
                db.Profiles.Any(p => p.UserId == s.UserId && p.Active)));
        if (invitation is null) return Invalid("Convite inválido ou expirado.");
        invitation.UserId = me.Id;
        invitation.CodeHash = null;
        await db.SaveChangesAsync();
        return Results.NoContent();
    }
}
