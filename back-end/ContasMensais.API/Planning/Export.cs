using System.Globalization;
using System.Text;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private record ReportRow(DateOnly Date, string Kind, string Description, long Cents,
        string Category, string Wallet, DateOnly? Payment, string Status, string Origin, string Portion);

    private static async Task<IResult> Export(HttpContext ctx, AppDbContext db, string format,
        int ano, int mes, string? q, string? kind, string? status, Guid? categoryId, Guid? walletId,
        string? paymentMode, Guid? cardId)
    {
        if (format is not ("csv" or "pdf") || !ValidMonth(ano, mes) || q?.Length > 180 || !FinanceModule.ValidPaymentMode(paymentMode))
            return Invalid("Confira o formato, o mês e a forma de compra.");
        var owner = FinanceAccess.Owner(ctx);
        var first = new DateOnly(ano, mes, 1);
        var end = first.AddMonths(1);
        var today = FinanceModule.Today(ctx);
        var month = db.Set<Entry>().AsNoTracking().Where(x => x.OwnerId == owner && x.DueDate >= first && x.DueDate < end);
        var query = await FinanceModule.SearchEntries(
            FinanceModule.Filter(month, today, kind, status, categoryId, walletId, paymentMode, cardId), q, ctx.RequestAborted);
        var categories = await db.Set<Category>().Where(x => x.OwnerId == owner).ToDictionaryAsync(x => x.Id, x => x.Name);
        var wallets = await db.Set<Wallet>().Where(x => x.OwnerId == owner).ToDictionaryAsync(x => x.Id, x => x.Name);
        var items = new List<ReportRow>();
        await foreach (var x in query.OrderBy(x => x.DueDate).ThenBy(x => x.Description).ThenBy(x => x.Id).AsAsyncEnumerable())
        {
            var state = x.Cancelled ? "cancelado" : x.PaidDate.HasValue ? x.Kind == "receita" ? "recebido" : "pago"
                : x.DueDate < today ? "vencido" : "aberto";
            var origin = x.CardId != null ? "cartão" : x.SeriesKind ?? "simples";
            var portion = x.InstallmentCount > 1 ? $" ({x.Installment}/{x.InstallmentCount})" : "";
            items.Add(new(x.DueDate, x.Kind, x.Description, x.AmountCents,
                categories.GetValueOrDefault(x.CategoryId ?? Guid.Empty, ""),
                wallets.GetValueOrDefault(x.PaidWalletId ?? x.WalletId ?? Guid.Empty, ""),
                x.PaidDate, state, origin, portion));
        }

        var name = $"lancamentos-{first:yyyy-MM}.{format}";
        return format == "csv"
            ? Results.File(Csv(items), "text/csv; charset=utf-8", name)
            : Results.File(Pdf(items, first), "application/pdf", name);
    }

    // Além das aspas do CSV, neutralizar fórmulas quando abertas em uma planilha.
    private static string CsvCell(string value)
    {
        var clean = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        if (clean.Length > 0 && "=+-@".Contains(clean[0])) clean = "'" + clean;
        return "\"" + clean.Replace("\"", "\"\"") + "\"";
    }

    private static byte[] Csv(List<ReportRow> rows)
    {
        var csv = new StringBuilder("\uFEFF").AppendLine(CsvHeader);
        foreach (var row in rows)
        {
            csv.AppendLine(string.Join(';', row.Date.ToString("dd/MM/yyyy", PtBr), row.Kind,
                CsvCell(row.Description + row.Portion), (row.Cents / 100m).ToString("F2", PtBr),
                CsvCell(row.Category), CsvCell(row.Wallet), row.Payment?.ToString("dd/MM/yyyy", PtBr) ?? "",
                row.Status, row.Origin));
        }
        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    private static byte[] Pdf(List<ReportRow> rows, DateOnly first)
    {
        static string Currency(long cents) => (cents / 100m).ToString("C", PtBr);
        var active = rows.Where(r => r.Status != "cancelado");
        var income = active.Where(x => x.Kind == "receita").Sum(x => x.Cents);
        var expense = active.Where(x => x.Kind == "despesa").Sum(x => x.Cents);
        var document = Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(28);
            page.DefaultTextStyle(s => s.FontSize(9).FontColor("#203A39"));
            page.Header().PaddingBottom(14).Row(row =>
            {
                row.RelativeItem().Text($"Lançamentos · {first:MM/yyyy}").FontSize(18).Bold();
                row.AutoItem().AlignMiddle().Text($"{rows.Count} lançamento(s) por vencimento · filtros da lista");
            });
            page.Content().Column(col =>
            {
                col.Item().Background("#E9F5EF").Padding(10).Text(
                    $"Receitas   {Currency(income)}          Despesas   {Currency(expense)}          Totais sem cancelamentos").SemiBold();
                col.Item().PaddingTop(12).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(66); c.RelativeColumn(3); c.RelativeColumn(1.5f); c.RelativeColumn(1.5f);
                        c.ConstantColumn(66); c.ConstantColumn(62); c.ConstantColumn(70); c.ConstantColumn(95);
                    });
                    table.Header(header =>
                    {
                        foreach (var title in new[] { "Vencimento", "Descrição", "Categoria", "Conta", "Tipo", "Situação", "Liquidação", "Valor" })
                            header.Cell().Background("#125246").Padding(5).Text(title).FontColor(Colors.White).SemiBold();
                    });
                    foreach (var item in rows)
                    {
                        foreach (var value in new[] { item.Date.ToString("dd/MM/yyyy", PtBr), item.Description + item.Portion,
                            item.Category, item.Wallet, item.Kind, item.Status, item.Payment?.ToString("dd/MM/yyyy", PtBr) ?? "—" })
                            table.Cell().Element(Cell).Text(value);
                        table.Cell().Element(Cell).AlignRight().Text(Currency(item.Cents));
                    }
                });
            });
            page.Footer().PaddingTop(10).AlignRight().Text(t =>
            {
                t.Span("Página "); t.CurrentPageNumber(); t.Span(" de "); t.TotalPages();
            });
        }));
        return document.GeneratePdf();

        static IContainer Cell(IContainer cell) => cell.BorderBottom(1).BorderColor("#E0E8E7").Padding(5);
    }
}
