using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Authorization;

public static class FinanceAccess
{
    private sealed record Space(Guid OwnerId, string TimeZoneId);

    public static Guid User(HttpContext ctx) => AccessPolicies.UserId(ctx.User);
    public static Guid Owner(HttpContext ctx) => Current(ctx).OwnerId;
    public static TimeZoneInfo TimeZone(HttpContext ctx) => TimeZoneInfo.FindSystemTimeZoneById(Current(ctx).TimeZoneId);
    private static Space Current(HttpContext ctx) => (Space)ctx.Items[typeof(Space)]!;

    public static async ValueTask<object?> Authorize(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var ctx = invocation.HttpContext;
        var actor = User(ctx);
        var owner = actor;
        if (ctx.Request.Headers.TryGetValue("X-Espaco", out var value) &&
            !Guid.TryParseExact(value.ToString(), "D", out owner))
            return Results.Forbid();

        var zone = SessionHandler.Current(ctx).TimeZone;
        if (owner != actor)
        {
            var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
            var access = await Family.Accessible(db, actor)
                .SingleOrDefaultAsync(s => s.Id == owner, ctx.RequestAborted);
            // O leitor só modifica a própria caixa de notificações e recebe por e-mail o que já pode ver.
            var path = ctx.Request.Path;
            var read = HttpMethods.IsGet(ctx.Request.Method) ||
                (HttpMethods.IsPost(ctx.Request.Method) && (path == "/importacao/previa" || path == "/notificacoes/lidas")) ||
                (HttpMethods.IsPut(ctx.Request.Method) && path == "/notificacoes/preferencias") ||
                path.StartsWithSegments("/avisos-email/destinatarios") ||
                path.StartsWithSegments(Notifications.MailOnDemand.Path);
            if (access is null || access.Role == "leitor" && !read)
                return Results.Forbid();
            zone = access.TimeZone;
        }

        ctx.Items[typeof(Space)] = new Space(owner, zone);
        return await next(invocation);
    }
}
