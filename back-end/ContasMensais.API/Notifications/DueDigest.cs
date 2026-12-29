using System.Globalization;
using System.Text;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

internal sealed record DueDigest(string Subject, string Text, string Html)
{
    private const int MaxRows = 30;
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    /// <param name="Purchases">Quantidade de compras quando o pagamento é uma fatura de cartão.</param>
    /// <param name="Code">Forma de pagamento com código salvo na conta. O código não vai no e-mail.</param>
    private sealed record Item(string Name, DateOnly Due, decimal Amount, bool Archived = false, int Purchases = 0,
        string Code = "");

    internal static async Task<DueDigest?> Build(AppDbContext db, Guid ownerId, DateOnly today, DateOnly through,
        bool includeLegacy, CancellationToken ct, DateOnly[]? dates = null, string? spaceName = null)
    {
        if (dates is { Length: 0 }) return null;
        var items = await Payments(db, ownerId, through, dates, ct);
        if (includeLegacy) items.AddRange(await LegacyItems(db, through, ct, dates));
        if (items.Count == 0) return null;

        // No limite de linhas entram as faturas, os próximos vencimentos e, por fim, os atrasos mais recentes.
        var shown = items.OrderBy(x => x.Purchases == 0).ThenBy(x => x.Due < today)
            .ThenBy(x => x.Due < today ? -x.Due.DayNumber : x.Due.DayNumber)
            .ThenByDescending(x => x.Amount).Take(MaxRows).ToHashSet<Item>(ReferenceEqualityComparer.Instance);
        var total = Money(items.Sum(x => x.Amount));
        var overdue = items.Count(x => x.Due < today);
        var dueToday = items.Count(x => x.Due == today);
        var upcoming = items.Count - overdue - dueToday;
        var counts = string.Join(" · ", new[]
        {
            overdue == 0 ? "" : overdue == 1 ? "1 vencida" : $"{overdue} vencidas",
            dueToday == 0 ? "" : dueToday == 1 ? "1 vence hoje" : $"{dueToday} vencem hoje",
            upcoming == 0 ? "" : $"{upcoming} a vencer"
        }.Where(x => x != ""));
        var heading = dates == null ? $"Em aberto até {through:dd/MM/yyyy}" : "Total dos lembretes de hoje";

        var text = new StringBuilder();
        var html = new StringBuilder();
        text.AppendLine("Contas Mensais");
        if (spaceName != null) text.AppendLine(spaceName);
        text.AppendLine().AppendLine($"{heading}: {total}").AppendLine(counts);
        html.Append(MailLayout.Hero(heading, total, counts));
        // Quem não consegue quitar tudo vê de imediato quanto precisa para as contas avulsas, sem a fatura.
        var blocks = items.GroupBy(x => x.Purchases > 0).OrderBy(g => g.Key).ToList();
        foreach (var block in blocks)
        {
            var title = !block.Key ? "Contas avulsas" : block.Count() == 1 ? "Fatura de cartão" : "Faturas de cartão";
            var subtotal = blocks.Count == 1 ? "" : Money(block.Sum(x => x.Amount));
            text.AppendLine().AppendLine(subtotal == "" ? title : $"{title}: {subtotal}");
            var rows = new StringBuilder();
            foreach (var item in block.Where(shown.Contains).OrderBy(x => x.Due).ThenByDescending(x => x.Amount))
            {
                var name = new string(item.Name.Where(c => !char.IsControl(c)).Take(180).ToArray()) +
                    (item.Archived ? " (arquivo antigo)" : "");
                var (status, color) = Status(item.Due, today);
                var detail = item.Purchases == 0 ? item.Code : item.Purchases == 1 ? "1 compra" : $"{item.Purchases} compras";
                var amount = Money(item.Amount);
                text.AppendLine($"- {name}: {amount} ({status}{(detail == "" ? "" : $" · {detail}")})");
                rows.Append(MailLayout.Row(name, detail, amount, status, color));
            }
            html.Append(MailLayout.Section(title, subtotal, "#08785f", rows.ToString()));
        }
        if (items.Count > shown.Count)
        {
            var hidden = items.Count - shown.Count;
            var rest = Money(items.Sum(x => x.Amount) - shown.Sum(x => x.Amount));
            var limit = hidden == 1 ? $"Há mais 1 pagamento no aplicativo, de {rest}."
                : $"Há mais {hidden} pagamentos no aplicativo, somando {rest}.";
            text.AppendLine().AppendLine(limit);
            html.Append($"<tr><td class=\"pad\" style=\"padding:14px 28px 0;{MailLayout.Font};font-size:14px;line-height:20px;color:#526475\">{MailLayout.Encode(limit)}</td></tr>");
        }
        html.Append(MailLayout.OpenApp);
        var footer = $"Posição de {today:dd/MM/yyyy}. Confira no aplicativo antes de pagar. " +
            "Para alterar ou desativar este resumo, abra Configurações, Avisos e Vencimentos por e-mail.";
        text.AppendLine().AppendLine($"Abrir o aplicativo: {MailLayout.AppUrl}").AppendLine().AppendLine(footer);
        const string subject = "Contas Mensais · Resumo de vencimentos";
        return new DueDigest(subject, text.ToString(),
            MailLayout.Page(subject, $"Neste resumo: {counts}.", spaceName, html.ToString(), footer));
    }

    private static string Money(decimal value) => value.ToString("C2", Br);

    /// <returns>Vencimento em palavras e a cor. Somente atrasos e contas de hoje ganham destaque.</returns>
    private static (string Text, string? Color) Status(DateOnly due, DateOnly today)
    {
        var date = due.ToString(due >= today || due.Year == today.Year ? "dd/MM" : "dd/MM/yyyy", CultureInfo.InvariantCulture);
        return (due.DayNumber - today.DayNumber) switch
        {
            -1 => ($"Vencida há 1 dia, {date}", "#b33137"),
            < 0 and var late => ($"Vencida há {-late} dias, {date}", "#b33137"),
            0 => ("Vence hoje", "#8a5105"),
            1 => ($"Vence amanhã, {date}", null),
            var days => ($"Vence em {days} dias, {date}", null)
        };
    }

    /// <summary>Compras do mesmo cartão e vencimento formam uma fatura, como na central de notificações.</summary>
    private static async Task<List<Item>> Payments(AppDbContext db, Guid ownerId, DateOnly through,
        DateOnly[]? dates, CancellationToken ct)
    {
        // O mês civil não limita o aviso. Uma pendência em janeiro pode vencer amanhã em dezembro.
        var open = db.Set<Entry>().AsNoTracking()
            .Where(e => e.OwnerId == ownerId && e.Kind == "despesa" && e.PaidDate == null &&
                !e.Cancelled && e.DueDate <= through);
        if (dates != null) open = open.Where(e => dates.Contains(e.DueDate));
        var single = await open.Where(e => e.CardId == null)
            .Select(e => new { e.Id, e.Description, e.DueDate, e.AmountCents }).ToListAsync(ct);
        var codes = await db.Set<EntryPaymentCodes>().AsNoTracking()
            .Where(c => c.OwnerId == ownerId && open.Any(e => e.Id == c.EntryId))
            .Select(c => new { c.EntryId, Boleto = c.Boleto != null, Pix = c.Pix != null })
            .ToDictionaryAsync(c => c.EntryId, c => c.Boleto && c.Pix ? "Boleto ou Pix" : c.Boleto ? "Boleto" : c.Pix ? "Pix" : "", ct);
        var invoices = await open.Where(e => e.CardId != null).GroupBy(e => new { e.CardId, e.DueDate })
            .Select(g => new { g.Key.CardId, g.Key.DueDate, Cents = g.Sum(e => e.AmountCents), Count = g.Count() })
            .ToListAsync(ct);
        var cards = invoices.Count == 0 ? [] : await db.Set<Card>().AsNoTracking().Where(c => c.OwnerId == ownerId)
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return single.Select(e => new Item(e.Description, e.DueDate, e.AmountCents / 100m,
                Code: codes.GetValueOrDefault(e.Id, "")))
            .Concat(invoices.Select(i => new Item(cards.GetValueOrDefault(i.CardId!.Value, "Cartão"), i.DueDate,
                i.Cents / 100m, Purchases: i.Count))).ToList();
    }

    // A tabela antiga não tem OwnerId. Só o titular explicitamente mapeado pode optar por incluí-la.
    // Formatos históricos aceitos: data civil/texto ISO, boolean/integer e valor numérico/texto.
    private static async Task<List<Item>> LegacyItems(AppDbContext db, DateOnly through,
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
                """;
            foreach (var (key, value) in selected.Append(("through", through)))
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
