using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace ContasMensais.API.Planning;

public static partial class PlanningModule
{
    private const string CsvHeader = "data;tipo;descricao;valor;categoria;conta;liquidacao;status;origem";
    private const int RowLimit = 250;
    private record ImportRequest(string Content, Guid? WalletId = null, Guid? CategoryId = null,
        string? PreviewId = null, Guid RequestId = default);
    private record PreviewRow(int Line, string Description, string Kind, DateOnly? DueDate, long AmountCents,
        DateOnly? PaidDate, string Category, string Wallet, string Status, string? Error);
    private record Candidate(int Line, Entry Item, DateOnly? PaidDate, string Wallet, string Category);
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string Fingerprint(Entry item) => Hash(new
    {
        item.Kind, Description = item.Description.Trim().Normalize().ToUpperInvariant(),
        item.DueDate, item.AmountCents, item.WalletId
    });

    private static Task<IResult> Preview(HttpContext ctx, AppDbContext db, ImportRequest request) =>
        Import(ctx, db, request, confirm: false);

    private static Task<IResult> Confirm(HttpContext ctx, AppDbContext db, ImportRequest request) =>
        FinanceModule.Execute(ctx, db, request.RequestId, request, () => Import(ctx, db, request, confirm: true));

    private static bool TryDate(string raw, out DateOnly date) =>
        DateOnly.TryParseExact(raw, ["dd/MM/yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date) && date.Year is >= 1900 and <= 2199;

    private static bool TryCents(string raw, out long cents)
    {
        cents = 0;
        if (raw.Length > 16 || !Regex.IsMatch(raw, @"^(?:[0-9]{1,8}|[0-9]{1,3}(?:\.[0-9]{3}){1,2})(?:,[0-9]{1,2})?$"))
            return false;
        var amount = decimal.Parse(raw.Replace(".", "").Replace(',', '.'), CultureInfo.InvariantCulture);
        cents = (long)(amount * 100);
        return ValidAmount(cents);
    }

    private static async Task<IResult> Import(HttpContext ctx, AppDbContext db, ImportRequest request, bool confirm)
    {
        if (string.IsNullOrWhiteSpace(request.Content) || Encoding.UTF8.GetByteCount(request.Content) > 512 * 1024)
            return Invalid("Use um arquivo CSV em UTF-8 de até 512 KB.");
        var owner = FinanceAccess.Owner(ctx);
        var actor = FinanceAccess.User(ctx);
        var today = FinanceModule.Today(ctx);
        var wallets = await db.Set<Wallet>().AsNoTracking().Where(x => x.OwnerId == owner).ToListAsync();
        var categories = await db.Set<Category>().AsNoTracking().Where(x => x.OwnerId == owner).ToListAsync();
        if (request.WalletId != null && !wallets.Any(x => x.Id == request.WalletId) ||
            request.CategoryId != null && !categories.Any(x => x.Id == request.CategoryId)) return Missing();
        var defaultCategory = categories.Find(x => x.Id == request.CategoryId);
        var other = categories.Find(x => x.Name == CategoryLearning.OtherName) ??
            categories.Find(x => x.Name.Equals(CategoryLearning.OtherName, StringComparison.OrdinalIgnoreCase));

        var rows = new List<PreviewRow>();
        var candidates = new List<Candidate>();
        using var reader = new TextFieldParser(new StringReader(request.Content.TrimStart('\uFEFF')));
        reader.SetDelimiters(";");
        reader.HasFieldsEnclosedInQuotes = true;
        reader.TrimWhiteSpace = true;
        try
        {
            var header = reader.ReadFields()?.Select(h => h.ToLowerInvariant().Replace("ç", "c").Replace("ã", "a")).ToArray();
            if (header is not { Length: >= 4 and <= 9 } || !header.SequenceEqual(CsvHeader.Split(';').Take(header.Length)))
                return Invalid("O cabeçalho deve começar com data;tipo;descricao;valor e seguir a ordem do modelo.");
            int count = 0;
            while (!reader.EndOfData)
            {
                if (++count > RowLimit) return Invalid($"O arquivo pode conter até {RowLimit} lançamentos.");
                var line = (int)reader.LineNumber;
                var cells = reader.ReadFields() ?? [];
                string Cell(int n) => n < cells.Length ? cells[n].Trim() : "";
                var kind = Cell(1).ToLowerInvariant();
                var description = Cell(2);
                var category = categories.Find(x => x.Name == Cell(4)) ??
                    categories.Find(x => x.Name.Equals(Cell(4), StringComparison.OrdinalIgnoreCase)) ??
                    defaultCategory ?? other;
                var wallet = wallets.Find(x => Cell(5) == "" ? x.Id == request.WalletId : x.Name == Cell(5));
                var validDate = TryDate(Cell(0), out var due);
                var validCents = TryCents(Cell(3), out var cents);
                var validPaid = TryDate(Cell(6), out var paid);
                string? error = null;
                if (cells.Length != header.Length) error = "Confira a quantidade de colunas.";
                else if (!validDate) error = "Data inválida.";
                else if (kind is not ("receita" or "despesa")) error = "Tipo deve ser receita ou despesa.";
                else if (!ValidName(description, 120)) error = "Descrição inválida.";
                else if (!validCents) error = "Valor deve ser positivo e ter até dois centavos decimais.";
                else if (Cell(5) != "" && wallet == null) error = "Conta financeira desconhecida.";
                else if (Cell(6) != "" && (!validPaid || paid > today || wallet == null || paid < wallet.OpeningDate))
                    error = "Liquidação exige conta aberta e data até hoje.";
                else if (Cell(7) is not ("" or "aberto" or "vencido" or "pago" or "recebido") ||
                         Cell(7) != "" && validPaid != (Cell(7) is "pago" or "recebido"))
                    error = "Situação incompatível com a liquidação ou cancelamento.";
                else if (Cell(8) is not ("" or "simples")) error = "Importe apenas lançamentos individuais.";

                if (error != null)
                {
                    rows.Add(new(line, description[..Math.Min(description.Length, 120)], "", null, 0, null, "", "", "erro", error));
                    continue;
                }
                var entry = new Entry
                {
                    OwnerId = owner, Kind = kind, Description = description, AmountCents = cents, DueDate = due,
                    WalletId = wallet?.Id, CategoryId = category?.Id
                };
                entry.ExternalKey = Fingerprint(entry);
                candidates.Add(new(line, entry, validPaid ? paid : null, wallet?.Name ?? "",
                    category?.Name ?? CategoryLearning.OtherName));
            }
            if (count == 0) return Invalid("Não há lançamentos após o cabeçalho.");
        }
        catch (MalformedLineException)
        {
            return Invalid("Não foi possível ler as aspas e colunas do CSV.");
        }

        var dates = candidates.Select(x => x.Item.DueDate).Distinct().ToArray();
        var hashes = candidates.Select(x => x.Item.ExternalKey!).Distinct().ToArray();
        var seen = new HashSet<string>();
        if (dates.Length > 0)
        {
            var existing = db.Set<Entry>().AsNoTracking().Where(x => x.OwnerId == owner &&
                (dates.Contains(x.DueDate) || x.ExternalKey != null && hashes.Contains(x.ExternalKey)));
            await foreach (var item in existing.AsAsyncEnumerable())
            {
                if (item.ExternalKey != null) seen.Add(item.ExternalKey);
                if (!item.Cancelled) seen.Add(Fingerprint(item));
            }
        }
        var accepted = new List<Candidate>();
        foreach (var candidate in candidates)
        {
            var item = candidate.Item;
            var isNew = seen.Add(item.ExternalKey!);
            if (isNew) accepted.Add(candidate);
            rows.Add(new(candidate.Line, item.Description, item.Kind, item.DueDate, item.AmountCents, candidate.PaidDate,
                candidate.Category, candidate.Wallet, isNew ? "novo" : "duplicado", null));
        }
        rows.Sort((a, b) => a.Line.CompareTo(b.Line));
        // Vincula a confirmação aos dados revisados e detecta mudanças ocorridas desde a prévia.
        var previewId = Hash(new
        {
            owner, actor, request.Content, rows, targets = accepted.Select(x => new { x.Item.CategoryId, x.Item.WalletId })
        });
        if (!confirm) return Results.Ok(new { previewId, rows });
        if (previewId != request.PreviewId) return Conflict("O conteúdo ou as duplicidades mudaram. Confira a prévia novamente.");
        if (rows.Any(x => x.Status == "erro") || accepted.Count == 0)
            return Invalid("Corrija as linhas com erro e inclua pelo menos um lançamento novo.");

        Guid? fallbackId = accepted.Any(row => !row.Item.CategoryId.HasValue)
            ? (await CategoryLearning.Other(db, owner)).Id : null;
        foreach (var row in accepted)
        {
            row.Item.CategoryId ??= fallbackId;
            db.Add(row.Item);
            FinanceModule.Record(db, row.Item, actor, "importação", today);
            if (row.PaidDate.HasValue)
                FinanceModule.Settle(db, row.Item, row.Item.WalletId!.Value, row.PaidDate.Value, actor);
        }
        return Results.Ok(new { Imported = accepted.Count, Skipped = rows.Count - accepted.Count });
    }
}
