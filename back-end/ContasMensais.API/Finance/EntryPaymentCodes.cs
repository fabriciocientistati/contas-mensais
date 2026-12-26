using System.Globalization;
using System.Text;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

internal sealed class EntryPaymentCodes
{
    internal const string Table = "EntryPaymentCodes";
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public string? Boleto { get; set; }
    public string? Pix { get; set; }
}

public static partial class FinanceModule
{
    private sealed record PaymentCodesInput(string? Boleto, string? Pix);

    private static async Task<IResult> GetPaymentCodes(HttpContext ctx, AppDbContext db, Guid id)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var owner = FinanceAccess.Owner(ctx);
        var entry = await Entries(db, owner).AsNoTracking().Where(e => e.Id == id)
            .Select(e => new { e.Kind, e.Cancelled, e.PaidDate, e.CardId }).SingleOrDefaultAsync();
        if (entry is null) return Missing();
        if (entry.Kind != "despesa" || entry.Cancelled || entry.PaidDate.HasValue || entry.CardId.HasValue)
            return Results.Ok(new PaymentCodesInput(null, null));

        var codes = await db.Set<EntryPaymentCodes>().AsNoTracking()
            .Where(c => c.OwnerId == owner && c.EntryId == id)
            .Select(c => new PaymentCodesInput(c.Boleto, c.Pix)).SingleOrDefaultAsync();
        return Results.Ok(codes ?? new PaymentCodesInput(null, null));
    }

    private static async Task SetPaymentCodes(AppDbContext db, Entry entry, PaymentCodesInput? input, bool creating = false)
    {
        var boleto = input?.Boleto;
        var pix = input?.Pix;
        var codes = db.Set<EntryPaymentCodes>();
        var current = creating ? null : await codes.FindAsync(entry.OwnerId, entry.Id);
        if (boleto is null && pix is null)
        {
            if (current is not null) codes.Remove(current);
            return;
        }
        if (current is null)
        {
            current = new EntryPaymentCodes { OwnerId = entry.OwnerId, EntryId = entry.Id };
            codes.Add(current);
        }
        current.Boleto = boleto;
        current.Pix = pix;
    }

    private static bool ValidBoletoLine(string line)
    {
        if (line.Length is not (47 or 48) || line.Any(c => !char.IsAsciiDigit(c))) return false;
        if (line.Length == 48)
        {
            if (line[0] != '8' || line[1] is not (>= '1' and <= '7' or '9') || line[2] is < '6' or > '9')
                return false;
            var barcode = new StringBuilder(44);
            var useMod10 = line[2] is '6' or '7';
            int Check(string digits)
            {
                if (useMod10) return BoletoMod10(digits);
                var remainder = BoletoRemainder11(digits);
                return remainder <= 1 ? 0 : 11 - remainder;
            }
            for (var start = 0; start < line.Length; start += 12)
            {
                var block = line.Substring(start, 11);
                if (Check(block) != line[start + 11] - '0') return false;
                barcode.Append(block);
            }
            var digits = barcode.ToString();
            return Check(digits.Remove(3, 1)) == digits[3] - '0';
        }

        if (line[3] != '9' || line.StartsWith("000", StringComparison.Ordinal) ||
            BoletoMod10(line[..9]) != line[9] - '0' ||
            BoletoMod10(line[10..20]) != line[20] - '0' ||
            BoletoMod10(line[21..31]) != line[31] - '0') return false;
        var value = 11 - BoletoRemainder11(line[..4] + line[33..] + line[4..9] + line[10..20] + line[21..31]);
        return (value > 9 ? 1 : value) == line[32] - '0';
    }

    private static int BoletoMod10(string value)
    {
        var sum = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var product = (value[^(i + 1)] - '0') * (2 - i % 2);
            sum += product > 9 ? product - 9 : product;
        }
        return (10 - sum % 10) % 10;
    }

    private static int BoletoRemainder11(string value)
    {
        var sum = 0;
        for (var i = 0; i < value.Length; i++)
            sum += (value[^(i + 1)] - '0') * (2 + i % 8);
        return sum % 11;
    }

    private static bool ValidPixCode(string code)
    {
        if (code.Length is < 12 or > 1024 || code.Any(char.IsControl) ||
            !code.StartsWith("000201", StringComparison.Ordinal) ||
            !code.Contains("0014br.gov.bcb.pix", StringComparison.OrdinalIgnoreCase) ||
            code[^8..^4] != "6304" ||
            !ushort.TryParse(code[^4..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var checksum))
            return false;
        var crc = 0xffff;
        foreach (var b in Encoding.UTF8.GetBytes(code[..^4]))
        {
            crc ^= b << 8;
            for (var bit = 0; bit < 8; bit++)
                crc = ((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021)) & 0xffff;
        }
        return crc == checksum;
    }
}
