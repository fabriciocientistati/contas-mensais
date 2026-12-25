using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ContasMensais.API.Authorization;

internal sealed record SessionUser(Guid Id, string Email, string Nome, string TimeZone, DateTime ExpiresAt,
    string CsrfToken, bool PodeGerenciarUsuarios, bool PodeAcessarLegado)
{
    public bool PodeAcessarFinanceiro => true;

    public static SessionUser From(Usuario usuario, DateTime expires, string raw, AuthSettings settings) =>
        new(usuario.Id, usuario.Email, usuario.Nome, usuario.Access!.TimeZone,
            DateTime.SpecifyKind(expires, DateTimeKind.Utc), SessionHandler.Hash("csrf:" + raw),
            AccessPolicies.Permitted(usuario.Id, settings.AccessAdminId),
            AccessPolicies.Permitted(usuario.Id, settings.LegacyOwnerId));
}

internal sealed class SessionHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, AppDbContext db, AuthSettings settings) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Method = "Sessao";
    public static string Cookie(HttpContext ctx) => ctx.Request.IsHttps ? "__Host-contas" : "contas-local";
    public static CookieOptions CookieSettings(HttpContext ctx) => new()
    {
        HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/",
        IsEssential = true
    };
    public static string Secret() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static SessionUser Current(HttpContext context) => (SessionUser)context.Items[typeof(SessionUser)]!;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var raw = Request.Cookies[Cookie(Context)];
        if (raw is not { Length: 43 }) return AuthenticateResult.NoResult();
        var id = Hash(raw);
        var now = DateTime.UtcNow;
        var found = await (from session in db.Sessions.AsNoTracking()
            join user in db.Usuarios.AsNoTracking().Include(x => x.Access) on session.UserId equals user.Id
            where session.Id == id && session.ExpiresUtc > now && user.Access != null &&
                  user.Access.Active && user.Access.SessionGeneration == session.Generation
            select new { User = user, session.ExpiresUtc }).SingleOrDefaultAsync(Context.RequestAborted);
        if (found is null) return AuthenticateResult.NoResult();

        var me = SessionUser.From(found.User, found.ExpiresUtc, raw, settings);
        Context.Items[typeof(SessionUser)] = me;
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, me.Id.ToString())], Method);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Method));
    }

    // GETs nunca gravam. Também exigimos o cabeçalho não simples no login e na recuperação,
    // que não possuem sessão para vincular um token CSRF.
    public static async Task ValidateRequest(HttpContext ctx, RequestDelegate next)
    {
        var request = ctx.Request;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method))
        {
            if (request.Headers["X-App-Request"].ToString() != "1")
            {
                await Results.Problem(statusCode: 403, detail: "Cliente desatualizado ou inválido.").ExecuteAsync(ctx);
                return;
            }
            if (ctx.User.Identity?.IsAuthenticated == true &&
                ctx.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null)
            {
                var supplied = request.Headers["X-CSRF-Token"].ToString();
                if (supplied.Length != 64 || !CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(supplied), Encoding.ASCII.GetBytes(Current(ctx).CsrfToken)))
                {
                    await Results.Problem(statusCode: 403, detail: "Sessão desatualizada. Reabra o aplicativo.").ExecuteAsync(ctx);
                    return;
                }
            }
        }
        await next(ctx);
    }
}
