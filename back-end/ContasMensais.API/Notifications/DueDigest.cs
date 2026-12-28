using System.Globalization;
using System.Net;
using System.Text;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

internal sealed record DueDigest(string Subject, string Text, string Html)
{
    private const int MaxRows = 30;
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    private sealed record Item(string Name, DateOnly Due, decimal Amount, bool Archived);

    internal static async Task<DueDigest?> Build(AppDbContext db, Guid ownerId, DateOnly today, DateOnly through,
        bool includeLegacy, CancellationToken ct, DateOnly[]? dates = null, string? spaceName = null)
    {
        if (dates is { Length: 0 }) return null;
        // O mês civil não limita o aviso. Uma pendência em janeiro pode vencer amanhã em dezembro.
        var query = db.Set<Entry>().AsNoTracking()
            .Where(e => e.OwnerId == ownerId && e.Kind == "despesa" && e.PaidDate == null &&
                !e.Cancelled && e.DueDate <= through);
        if (dates != null) query = query.Where(e => dates.Contains(e.DueDate));
        var rows = await query
            .OrderBy(e => e.DueDate < today).ThenBy(e => e.DueDate < today ? through : e.DueDate)
            .ThenByDescending(e => e.DueDate).ThenBy(e => e.Id).Take(MaxRows + 1)
            .Select(e => new { e.Description, e.DueDate, e.AmountCents }).ToListAsync(ct);
        var items = rows.Select(r => new Item(r.Description, r.DueDate, r.AmountCents / 100m, false)).ToList();
        if (includeLegacy) items.AddRange(await LegacyItems(db, today, through, ct, dates));
        if (items.Count == 0) return null;

        var sorted = items.OrderBy(x => x.Due < today)
            .ThenBy(x => x.Due < today ? -x.Due.DayNumber : x.Due.DayNumber).Take(MaxRows);
        var text = new StringBuilder();
        var html = new StringBuilder();
        var heading = dates == null ? $"Despesas em aberto até {through:dd/MM/yyyy}" : "Lembretes de vencimento de hoje";
        text.AppendLine("Contas Mensais");
        if (spaceName != null) text.AppendLine(spaceName);
        text.AppendLine(heading).AppendLine();
        html.Append($$"""
            <!doctype html><html lang="pt-BR"><head>
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <style>@media(max-width:480px){main{padding:12px!important;margin:0!important}table{font-size:12px}td,th{padding:6px 3px!important}h1{font-size:17px!important} }</style>
            </head><body style="margin:0;background:#f5f7fa;color:#172936;font:15px Arial,sans-serif">
            <main style="max-width:580px;margin:20px auto;background:white;padding:24px;border:1px solid #dfe8e8;border-radius:16px">
            <p style="color:#08785f;font-weight:bold;margin:0">Contas Mensais</p>
            {{(spaceName == null ? "" : $"<p>{WebUtility.HtmlEncode(spaceName)}</p>")}}
            <h1 style="font-size:21px;margin:10px 0 18px">{{heading}}</h1>
            <table style="width:100%;border-collapse:collapse" cellpadding="8">
            <thead><tr style="text-align:left;background:#f3f7f7"><th>Despesa</th><th>Vencimento</th><th align="right">Valor</th></tr></thead><tbody>
            """);
        foreach (var item in sorted)
        {
            var name = new string(item.Name.Where(c => !char.IsControl(c)).Take(180).ToArray());
            var source = item.Archived ? " (arquivo antigo)" : "";
            var status = item.Due < today ? "Vencida" : item.Due == today ? "Hoje" :
                item.Due == today.AddDays(1) ? "Amanhã" : "Em breve";
            var color = item.Due < today ? "#b33137" : item.Due == today ? "#8a5105" : "#08785f";
            var amount = item.Amount.ToString("C2", Br);
            text.AppendLine($"{status} · {item.Due:dd/MM/yyyy} · {name}{source} · {amount}");
            html.Append($"""
                <tr style="border-bottom:1px solid #e3e9ed">
                <td style="overflow-wrap:anywhere">{WebUtility.HtmlEncode(name)}{source}</td>
                <td><b style="color:{color}">{status}</b><br>{item.Due:dd/MM/yyyy}</td>
                <td align="right">{WebUtility.HtmlEncode(amount)}</td></tr>
                """);
        }
        html.Append("</tbody></table>");
        if (items.Count > MaxRows)
        {
            const string limit = "Mostramos até 30 despesas. Consulte os demais vencimentos no aplicativo.";
            text.AppendLine(limit);
            html.Append($"<p>{limit}</p>");
        }
        var footer = $"Posição de {today:dd/MM/yyyy}. Confira no aplicativo antes de pagar. " +
            "Para alterar ou desativar este resumo, abra Configurações, Avisos e Vencimentos por e-mail.";
        text.AppendLine().AppendLine(footer);
        html.Append($"<p style=\"font-size:13px;color:#526475;line-height:1.6\">{footer}</p></main></body></html>");
        return new DueDigest("Contas Mensais · Resumo de vencimentos", text.ToString(), html.ToString());
    }

    // A tabela antiga não tem OwnerId. Só o titular explicitamente mapeado pode optar por incluí-la.
    // Formatos históricos aceitos: data civil/texto ISO, boolean/integer e valor numérico/texto.
    private static async Task<List<Item>> LegacyItems(AppDbContext db, DateOnly today, DateOnly through,
        CancellationToken ct, DateOnly[]? dates)
    {
        var sqlite = db.Database.IsSqlite();
        var date = sqlite ? "date(\"DataVencimento\")" : "CAST(\"DataVencimento\" AS date)";
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            var selected = dates?.Select((value, index) => (Key: $"@selected{index}", Value: value)).ToArray() ?? [];
            var filter = selected.Length == 0 ? "" : $"AND {date} IN ({string.Join(", ", selected.Select(x => x.Key))})";
            command.CommandText = $"""
                SELECT "Nome", {date} AS due, "ValorParcela" FROM "Contas"
                WHERE lower(CAST("Paga" AS text)) IN ('0','false') AND {date} <= @through {filter}
                ORDER BY CASE WHEN {date} < @today THEN 1 ELSE 0 END,
                    CASE WHEN {date} < @today THEN @through ELSE {date} END,
                    {date} DESC, "Id"
                LIMIT 31
                """;
            foreach (var (key, value) in new[] { ("today", today), ("through", through) }.Concat(selected))
            {
                var p = command.CreateParameter();
                p.ParameterName = key;
                p.Value = sqlite ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : value;
                command.Parameters.Add(p);
            }
            var result = new List<Item>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var due = reader.GetValue(1) switch
                {
                    DateOnly d => d,
                    DateTime stamp => DateOnly.FromDateTime(stamp),
                    string raw => DateOnly.ParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    _ => throw new FormatException()
                };
                var amount = decimal.Parse(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture)!,
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                result.Add(new Item(reader.GetString(0), due, amount, true));
            }
            return result;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
