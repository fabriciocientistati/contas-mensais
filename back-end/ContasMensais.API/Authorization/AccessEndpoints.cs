using System.Net.Mail;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Services;
using Microsoft.EntityFrameworkCore;
using static ContasMensais.API.Authorization.SessionHandler;

namespace ContasMensais.API.Authorization;

internal static class AccessEndpoints
{
    internal sealed record PasswordInput(string Password);
    internal sealed record ChangePassword(string Password, string NewPassword);
    internal sealed record RecoveryInput(string Email, string Codigo, string NewPassword);
    internal sealed record InvitationInput(string Email);
    internal sealed record AcceptInput(string Email, string Nome, string Password, string Codigo);
    internal sealed record AccessInput(bool? Ativo);
    internal sealed record ZoneInput(string TimeZone);

    public static void Map(WebApplication app)
    {
        var auth = app.MapGroup("/auth");
        auth.MapPost("/login", Login).AllowAnonymous().RequireRateLimiting("credentials");
        auth.MapPost("/aceitar-convite", Accept).AllowAnonymous().RequireRateLimiting("credentials");
        auth.MapPost("/recuperar", Recover).AllowAnonymous().RequireRateLimiting("credentials");
        auth.MapGet("/me", (HttpContext ctx) => Current(ctx)).RequireAuthorization();
        auth.MapGet("/permissoes", (HttpContext ctx) => new
        {
            Current(ctx).PodeGerenciarUsuarios, Current(ctx).PodeAcessarFinanceiro, Current(ctx).PodeAcessarLegado
        }).RequireAuthorization();
        auth.MapPost("/logout", Logout).RequireAuthorization();
        auth.MapPost("/logout-all", LogoutAll).RequireAuthorization();
        auth.MapPost("/senha", UpdatePassword).RequireAuthorization().RequireRateLimiting("credentials");
        auth.MapPost("/codigo-recuperacao", RecoveryCode).RequireAuthorization().RequireRateLimiting("credentials");
        auth.MapPost("/exclusao", DeleteRequest).RequireAuthorization().RequireRateLimiting("credentials");
        auth.MapPut("/fuso", Zone).RequireAuthorization();

        var users = app.MapGroup("/usuarios").RequireAuthorization(AccessPolicies.ManageUsers);
        users.MapGet("", async (AppDbContext db) => await db.Usuarios.AsNoTracking()
            .OrderBy(u => u.Nome).ThenBy(u => u.Email)
            .Select(u => new { u.Id, u.Email, u.Nome, Ativo = u.Access == null || u.Access.Active,
                u.CriadoEm, ExclusaoSolicitada = u.Access != null && u.Access.DeletionRequestedUtc != null })
            .ToListAsync());
        users.MapPost("/convites", Invite).RequireRateLimiting("credentials");
        users.MapPut("/{id:guid}/acesso", ToggleAccess);
    }

    internal static string? ValidEmail(string? email)
    {
        var normalized = email?.Trim().ToLowerInvariant();
        return normalized is { Length: > 2 and <= 254 } && MailAddress.TryCreate(normalized, out var address)
            && address.Address == normalized ? normalized : null;
    }

    internal static IResult Invalid(string message) => Results.Problem(statusCode: 400, detail: message);
    internal static IResult Conflict(string message) => Results.Problem(statusCode: 409, detail: message);

    internal static void NewUser(AppDbContext db, Guid id, string email, string name, string passwordHash)
    {
        db.Usuarios.Add(new Usuario { Id = id, Email = email, Nome = name, PasswordHash = passwordHash,
            Access = NewProfile(db, id) });
    }

    private static AccessProfile NewProfile(AppDbContext db, Guid id)
    {
        db.FinancialSpaces.Add(FinancialSpace.Personal(id));
        FinanceModule.SeedCategories(db, id);
        return new AccessProfile { UserId = id };
    }

    private static async Task<IResult> Login(Dtos.LoginRequest request, AppDbContext db, PasswordHasher passwords,
        HttpContext ctx, AuthSettings settings)
    {
        var email = ValidEmail(request.Email);
        if (email is null || request.Password is not { Length: > 0 and <= 1024 }) return Results.Unauthorized();
        var user = await db.Usuarios.Include(u => u.Access).SingleOrDefaultAsync(u => u.Email == email);
        if (!passwords.Verify(request.Password, user?.PasswordHash) || user is null || user.Access is { Active: false })
            return Results.Unauthorized();

        if (user.Access is null)
        {
            // Apenas a identidade existente obteve consentimento de entrada. Não traz o histórico financeiro.
            user.Access = NewProfile(db, user.Id);
        }
        if (PasswordHasher.NeedsUpgrade(user.PasswordHash)) user.PasswordHash = passwords.Hash(request.Password);

        var raw = Secret();
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(settings.SessionMinutes);
        var oldHash = Hash(ctx.Request.Cookies[Cookie(ctx)] ?? "");
        await db.Sessions.Where(s => s.Id == oldHash || s.ExpiresUtc <= now).ExecuteDeleteAsync();
        db.Sessions.Add(new PrivateSession { Id = Hash(raw), UserId = user.Id,
            Generation = user.Access.SessionGeneration, ExpiresUtc = expires });
        await db.SaveChangesAsync();
        var options = CookieSettings(ctx);
        options.Expires = expires;
        ctx.Response.Cookies.Append(Cookie(ctx), raw, options);
        return Results.Ok(SessionUser.From(user, expires, raw, settings));
    }

    private static async Task<IResult> Logout(AppDbContext db, HttpContext ctx)
    {
        var hash = Hash(ctx.Request.Cookies[Cookie(ctx)]!);
        await db.Sessions.Where(s => s.Id == hash).ExecuteDeleteAsync();
        ctx.Response.Cookies.Delete(Cookie(ctx), CookieSettings(ctx));
        return Results.NoContent();
    }

    private static async Task<IResult> LogoutAll(AppDbContext db, HttpContext ctx)
    {
        var me = await Me(db, ctx);
        await InvalidateSessions(db, me.Access!);
        ctx.Response.Cookies.Delete(Cookie(ctx), CookieSettings(ctx));
        return Results.NoContent();
    }

    private static async Task InvalidateSessions(AppDbContext db, AccessProfile profile)
    {
        // A geração protege inclusive uma sessão criada por login concorrente.
        profile.SessionGeneration++;
        profile.Version++;
        db.Sessions.RemoveRange(await db.Sessions.Where(s => s.UserId == profile.UserId).ToListAsync());
        await db.SaveChangesAsync();
    }

    private static Task<Usuario> Me(AppDbContext db, HttpContext ctx)
    {
        var id = Current(ctx).Id;
        return db.Usuarios.Include(x => x.Access).SingleAsync(x => x.Id == id);
    }

    private static async Task<IResult> UpdatePassword(ChangePassword input, PasswordHasher passwords,
        AppDbContext db, HttpContext ctx)
    {
        if (!PasswordHasher.Valid(input.NewPassword)) return Invalid("Use de 12 a 128 caracteres.");
        var user = await Me(db, ctx);
        if (input.Password is not { Length: > 0 and <= 1024 } || !passwords.Verify(input.Password, user.PasswordHash))
            return Invalid("Senha atual incorreta.");
        user.PasswordHash = passwords.Hash(input.NewPassword);
        user.Access!.RecoveryHash = null;
        await InvalidateSessions(db, user.Access);
        ctx.Response.Cookies.Delete(Cookie(ctx), CookieSettings(ctx));
        return Results.NoContent();
    }

    private static async Task<IResult> RecoveryCode(PasswordInput input, PasswordHasher passwords,
        AppDbContext db, HttpContext ctx)
    {
        var user = await Me(db, ctx);
        if (input.Password is not { Length: > 0 and <= 1024 } || !passwords.Verify(input.Password, user.PasswordHash))
            return Invalid("Senha atual incorreta.");
        var codigo = Secret();
        user.Access!.RecoveryHash = Hash(codigo);
        user.Access.Version++;
        await db.SaveChangesAsync();
        return Results.Ok(new { codigo });
    }

    private static async Task<IResult> Recover(RecoveryInput input, PasswordHasher passwords, AppDbContext db)
    {
        if (!PasswordHasher.Valid(input.NewPassword)) return Invalid("Use de 12 a 128 caracteres.");
        var email = ValidEmail(input.Email);
        var codeHash = Hash(input.Codigo?.Trim() ?? "");
        var user = await db.Usuarios.Include(u => u.Access).SingleOrDefaultAsync(u =>
            u.Email == email && u.Access != null && u.Access.Active && u.Access.RecoveryHash == codeHash);
        if (user is null) return Invalid("E-mail ou código inválido.");
        user.PasswordHash = passwords.Hash(input.NewPassword);
        user.Access!.RecoveryHash = null;
        await InvalidateSessions(db, user.Access);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteRequest(PasswordInput input, AppDbContext db, PasswordHasher passwords,
        HttpContext ctx)
    {
        var user = await Me(db, ctx);
        if (input.Password is not { Length: > 0 and <= 1024 } || !passwords.Verify(input.Password, user.PasswordHash))
            return Invalid("Senha atual incorreta.");
        user.Access!.DeletionRequestedUtc = DateTime.UtcNow;
        user.Access.Active = false;
        user.Access.RecoveryHash = null;
        db.Memberships.RemoveRange(await db.Memberships.Where(m => m.UserId == user.Id || m.Email == user.Email ||
            db.FinancialSpaces.Any(s => s.Id == m.OwnerId && s.UserId == user.Id)).ToListAsync());
        db.Invitations.RemoveRange(await db.Invitations.Where(i => i.IssuerId == user.Id).ToListAsync());
        await InvalidateSessions(db, user.Access);
        ctx.Response.Cookies.Delete(Cookie(ctx), CookieSettings(ctx));
        return Results.Accepted();
    }

    private static async Task<IResult> Zone(ZoneInput input, AppDbContext db, HttpContext ctx)
    {
        if (input.TimeZone is not { Length: > 0 and <= 80 } ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out var zone) || !zone.HasIanaId)
            return Invalid("Fuso horário IANA inválido.");
        var user = await Me(db, ctx);
        user.Access!.TimeZone = zone.Id;
        user.Access.Version++;
        await db.SaveChangesAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> Invite(InvitationInput input, AppDbContext db, HttpContext ctx)
    {
        var email = ValidEmail(input.Email);
        if (email is null) return Invalid("E-mail inválido.");
        if (await db.Usuarios.AnyAsync(u => u.Email == email)) return Conflict("E-mail já cadastrado.");
        var previous = await db.Invitations.SingleOrDefaultAsync(i => i.Email == email);
        if (previous is not null) db.Invitations.Remove(previous);
        var codigo = Secret();
        var expiresAt = DateTime.UtcNow.AddHours(48);
        db.Invitations.Add(new SignupInvitation { CodeHash = Hash(codigo), Email = email, ExpiresUtc = expiresAt,
            IssuerId = Current(ctx).Id });
        await db.SaveChangesAsync();
        return Results.Ok(new { codigo, expiresAt });
    }

    private static async Task<IResult> Accept(AcceptInput input, PasswordHasher passwords, AppDbContext db,
        AuthSettings settings)
    {
        var email = ValidEmail(input.Email);
        var name = input.Nome?.Trim();
        if (name is not { Length: > 0 and <= 100 } || !PasswordHasher.Valid(input.Password))
            return Invalid("Informe seu nome e uma senha de 12 a 128 caracteres.");
        var hash = Hash(input.Codigo?.Trim() ?? "");
        var now = DateTime.UtcNow;
        var invite = await db.Invitations.SingleOrDefaultAsync(i =>
            i.Email == email && i.CodeHash == hash && i.ExpiresUtc > now);
        if (invite is null || !AccessPolicies.Permitted(invite.IssuerId, settings.AccessAdminId)
            || !await db.Profiles.AnyAsync(a => a.UserId == invite.IssuerId && a.Active))
            return Invalid("Convite inválido ou expirado.");
        db.Invitations.Remove(invite);
        NewUser(db, Guid.NewGuid(), invite.Email, name, passwords.Hash(input.Password));
        await db.SaveChangesAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> ToggleAccess(Guid id, AccessInput input, AppDbContext db, HttpContext ctx)
    {
        if (id == Current(ctx).Id || input.Ativo is null) return Invalid("Alteração de acesso inválida.");
        var user = await db.Usuarios.Include(u => u.Access).SingleOrDefaultAsync(x => x.Id == id);
        if (user is null) return Results.NotFound();
        if (user.Access?.DeletionRequestedUtc is not null) return Conflict("Exclusão pendente.");
        if (user.Access is null)
        {
            user.Access = NewProfile(db, user.Id);
        }
        user.Access.Active = input.Ativo.Value;
        await InvalidateSessions(db, user.Access);
        return Results.NoContent();
    }
}
