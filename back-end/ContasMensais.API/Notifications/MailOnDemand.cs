using System.Globalization;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Services;
using Microsoft.EntityFrameworkCore;
using static ContasMensais.API.Authorization.AccessEndpoints;
using static ContasMensais.API.Authorization.SessionHandler;

namespace ContasMensais.API.Notifications;

/// <summary>Contém cliques repetidos. Vive em memória: um reinício apenas libera uma nova tentativa.</summary>
internal sealed class MailGate(TimeProvider clock)
{
    internal static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);
    internal const int DailyLimit = 20;
    private readonly List<(Guid User, string Key, DateTime At)> _sent = [];

    /// <returns>Espera necessária ou null quando o envio foi reservado.</returns>
    internal TimeSpan? Enter(Guid user, string key)
    {
        lock (_sent)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            _sent.RemoveAll(s => s.At <= now.AddDays(-1));
            var mine = _sent.Where(s => s.User == user).ToList();
            var same = mine.Where(s => s.Key == key && s.At > now - Pause).Select(s => (DateTime?)s.At).Max();
            if (same is DateTime last) return last + Pause - now;
            if (mine.Count >= DailyLimit) return mine.Min(s => s.At).AddDays(1) - now;
            _sent.Add((user, key, now));
            return null;
        }
    }

    internal void Release(Guid user, string key)
    {
        lock (_sent)
        {
            var index = _sent.FindLastIndex(s => s.User == user && s.Key == key);
            if (index >= 0) _sent.RemoveAt(index);
        }
    }
}

/// <summary>Envios pedidos na tela. Não alteram a agenda nem o registro do resumo diário.</summary>
internal static class MailOnDemand
{
    internal const string Path = "/avisos-email/envios";
    private const int SummaryDays = 7;
    /// <param name="Destination">Destinatário adicional ou null para o e-mail da conta.</param>
    private sealed record SummaryRequest(Guid? Destination);
    private sealed record InvoiceRequest(Guid? Destination, Guid CardId, DateOnly Due);
    private sealed record Address(Guid? Id, string Email);

    internal static void Map(RouteGroupBuilder group)
    {
        var sends = group.MapGroup(Path);
        sends.MapGet("", Read);
        sends.MapPost("/resumo", SendSummary);
        sends.MapPost("/fatura", SendInvoice);
    }

    // Somente endereços que a própria pessoa confirmou. O e-mail da conta vale em todos os seus espaços.
    private static async Task<List<Address>> Addresses(HttpContext ctx, AppDbContext db, CancellationToken ct)
    {
        var me = Current(ctx);
        var space = FinanceAccess.Owner(ctx);
        var result = new List<Address>();
        if (await db.Set<MailPreference>().AnyAsync(p => p.OwnerId == me.Id && p.VerifiedEmail == me.Email, ct))
            result.Add(new(null, me.Email));
        var others = await db.Set<MailRecipient>().AsNoTracking()
            .Where(r => r.UserId == me.Id && r.SpaceId == space && r.Verified).OrderBy(r => r.Slot)
            .Select(r => new { r.Id, r.Email }).ToListAsync(ct);
        result.AddRange(others.Where(r => result.All(a => a.Email != r.Email)).Select(r => new Address(r.Id, r.Email)));
        return result;
    }

    private static async Task<IResult> Read(HttpContext ctx, AppDbContext db, IGmailSender sender, CancellationToken ct) =>
        Results.Ok(new { available = MailEndpoints.Ready(sender), addresses = await Addresses(ctx, db, ct) });

    private static async Task<IResult> SendSummary(SummaryRequest input, HttpContext ctx, AppDbContext db,
        IGmailSender sender, MailGate gate, TimeProvider clock, CancellationToken ct)
    {
        var me = Current(ctx);
        var space = FinanceAccess.Owner(ctx);
        return await Send(input.Destination, "resumo", ctx, db, sender, gate, clock, async (today, name) =>
        {
            var pref = space != me.Id ? null : await db.Set<MailPreference>().AsNoTracking()
                .SingleOrDefaultAsync(p => p.OwnerId == me.Id, ct);
            // O pedido manual não depende dos prazos de lembrete: mostra os atrasos e a próxima semana.
            return await DueDigest.Build(db, space, today, today.AddDays(Math.Max(SummaryDays, pref?.DaysBefore ?? 0)),
                me.PodeAcessarLegado && pref?.IncludeLegacy == true, ct, spaceName: name);
        }, "Não há contas vencidas nem a vencer nos próximos dias. Nenhum e-mail foi enviado.", ct);
    }

    private static Task<IResult> SendInvoice(InvoiceRequest input, HttpContext ctx, AppDbContext db,
        IGmailSender sender, MailGate gate, TimeProvider clock, CancellationToken ct) =>
        Send(input.Destination, $"fatura/{input.CardId:N}/{input.Due.DayNumber}", ctx, db, sender, gate, clock,
            (today, name) => InvoiceMail.Build(db, FinanceAccess.Owner(ctx), input.CardId, input.Due, today, name, ct),
            "Esta fatura não tem compras. Atualize a tela do cartão.", ct);

    private static async Task<IResult> Send(Guid? destination, string kind, HttpContext ctx, AppDbContext db,
        IGmailSender sender, MailGate gate, TimeProvider clock, Func<DateOnly, string, Task<DueDigest?>> build,
        string empty, CancellationToken ct)
    {
        if (!MailEndpoints.Ready(sender)) return MailEndpoints.Unavailable();
        var me = Current(ctx);
        var space = FinanceAccess.Owner(ctx);
        var address = (await Addresses(ctx, db, ct)).SingleOrDefault(a => a.Id == destination);
        if (address == null) return Invalid("Escolha um e-mail confirmado em Configurações, Avisos.");
        var name = space == me.Id ? "Meu espaço" : await Family.Accessible(db, me.Id)
            .Where(s => s.Id == space).Select(s => s.Name).SingleOrDefaultAsync(ct);
        if (name == null) return Results.Forbid();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime,
            TimeZoneInfo.FindSystemTimeZoneById(me.TimeZone)));
        var message = await build(today, name);
        if (message == null) return Conflict(empty);

        var key = $"{space:N}/{kind}/{address.Email}";
        if (gate.Enter(me.Id, key) is TimeSpan wait)
        {
            ctx.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return Results.Problem(statusCode: 429, detail: wait <= MailGate.Pause
                ? "Este e-mail acabou de ser enviado. Aguarde dois minutos para repetir."
                : "Você atingiu o limite de envios de hoje. Tente novamente amanhã.");
        }
        MailResult result;
        try
        {
            // Sem o token da requisição: fechar a tela não pode deixar o resultado do envio desconhecido.
            result = await sender.SendAsync(address.Email, message.Subject, message.Text, message.Html,
                Guid.NewGuid().ToString("N"), CancellationToken.None);
        }
        catch (Exception) { result = new(false, "delivery_unknown", Uncertain: true); }
        if (result.Success) return Results.NoContent();
        if (result.Uncertain)
            return Results.Problem(statusCode: 503,
                detail: "O envio ficou sem confirmação. Confira a caixa de entrada antes de repetir.");
        gate.Release(me.Id, key);
        return Results.Problem(statusCode: 503, detail: result.Retryable
            ? "O serviço de e-mail está temporariamente indisponível. Tente novamente em alguns minutos."
            : "O envio foi recusado. Peça ao administrador que verifique o serviço de e-mail.");
    }
}