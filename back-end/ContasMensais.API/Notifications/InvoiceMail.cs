using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

/// <summary>Fatura com todas as compras, enviada somente a pedido.</summary>
internal static partial class InvoiceMail
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    internal static async Task<DueDigest?> Build(AppDbContext db, Guid owner, Guid cardId, DateOnly due,
        DateOnly today, string spaceName, CancellationToken ct)
    {
        var card = await db.Set<Card>().AsNoTracking().Where(c => c.OwnerId == owner && c.Id == cardId)
            .Select(c => c.Name).SingleOrDefaultAsync(ct);
        if (card == null) return null;
        var items = await (from e in db.Set<Entry>().AsNoTracking()
                           join p in db.Set<CardPurchase>() on e.PurchaseId equals p.Id
                           where e.OwnerId == owner && e.CardId == cardId && e.DueDate == due && !e.Cancelled
                               && p.OwnerId == owner
                           orderby p.PurchaseDate, e.Description, e.Id
                           select new
                           {
                               e.Description, p.PurchaseDate, e.AmountCents, e.PaidDate, e.Installment, e.InstallmentCount
                           }).ToListAsync(ct);
        if (items.Count == 0) return null;

        var total = Money(items.Sum(i => i.AmountCents));
        var count = items.Count == 1 ? "1 compra" : $"{items.Count} compras";
        var paid = items.All(i => i.PaidDate != null) ? items.Max(i => i.PaidDate) : null;
        var status = paid is DateOnly date ? $"Paga em {date:dd/MM/yyyy}"
            : due < today ? $"Vencida em {due:dd/MM/yyyy}"
            : due == today ? $"Vence hoje, {due:dd/MM/yyyy}" : $"Vence em {due:dd/MM/yyyy}";
        var month = due.ToString("MMMM 'de' yyyy", Br);
        var text = new StringBuilder();
        var rows = new StringBuilder();
        text.AppendLine("Contas Mensais").AppendLine(spaceName).AppendLine()
            .AppendLine($"{card}, fatura de {month}: {total}").AppendLine($"{status} · {count}").AppendLine();
        foreach (var item in items)
        {
            var name = Merchant(new string(item.Description.Where(c => !char.IsControl(c)).Take(180).ToArray()));
            var detail = $"{item.PurchaseDate:dd/MM/yyyy}" +
                (item.InstallmentCount > 1 ? $" · Parcela {item.Installment} de {item.InstallmentCount}" : "");
            text.AppendLine($"- {name}: {Money(item.AmountCents)} ({detail})");
            rows.Append(MailLayout.Row(name, detail, Money(item.AmountCents)));
        }
        var footer = $"Posição de {today:dd/MM/yyyy}, enviada a pedido no aplicativo. " +
            "Os valores são os registrados no Contas Mensais. Confira com a fatura do banco antes de pagar.";
        text.AppendLine().AppendLine($"Abrir o aplicativo: {MailLayout.AppUrl}").AppendLine().AppendLine(footer);
        var subject = $"Contas Mensais · Fatura de {month}";
        var html = MailLayout.Hero($"{card} · Fatura de {month}", total, $"{status} · {count}") +
            MailLayout.Section("Compras", "", "#08785f", rows.ToString()) + MailLayout.OpenApp;
        return new DueDigest(subject, text.ToString(),
            MailLayout.Page(subject, $"Fatura com {count}.", spaceName, html, footer));
    }

    private static string Money(long cents) => (cents / 100m).ToString("C2", Br);

    // Mesma limpeza de merchantDisplay.ts, para o e-mail mostrar os nomes como na tela do cartão.
    internal static string Merchant(string description)
    {
        var location = StatementLocation().Match(description);
        if (!location.Success || location.Index < 2) return description;
        var name = LowerUpper().Replace(description[..location.Index].Trim(), "$1 $2");
        name = UpperWord().Replace(name, "$1 $2");
        name = Spaces().Replace(Commerce().Replace(name, "Comércio"), " ");
        return name == "" ? description : name;
    }

    [GeneratedRegex(@"\s+\.[\p{L}\d][\p{L}\d .'-]{2,32}\s+(?:BRA|BR)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StatementLocation();
    [GeneratedRegex(@"(\p{Ll})(\p{Lu}(?=\p{Ll}))")] private static partial Regex LowerUpper();
    [GeneratedRegex(@"(\p{Lu})(\p{Lu}\p{Ll})")] private static partial Regex UpperWord();
    [GeneratedRegex(@"\bcomercioe?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Commerce();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();
}