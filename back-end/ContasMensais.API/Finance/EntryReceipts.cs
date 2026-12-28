using System.Security.Cryptography;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

// O conteúdo fica no banco privado, junto do lançamento, e nunca em um endereço público.
internal sealed class EntryReceipt
{
    internal const string Table = "EntryReceipts";
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public Guid ActorId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int Size { get; set; }
    public byte[] Content { get; set; } = [];
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;

    public static void Configure(ModelBuilder model)
    {
        var receipt = model.Entity<EntryReceipt>();
        receipt.ToTable(Table);
        receipt.HasIndex(x => new { x.OwnerId, x.EntryId });
        receipt.HasOne<Entry>().WithMany().HasForeignKey(x => new { x.OwnerId, x.EntryId })
            .HasPrincipalKey(e => new { e.OwnerId, e.Id }).OnDelete(DeleteBehavior.Cascade);
        receipt.Property(x => x.FileName).HasMaxLength(120);
        receipt.Property(x => x.ContentType).HasMaxLength(40);
    }
}

public static partial class FinanceModule
{
    internal const int ReceiptBytes = 5 * 1024 * 1024;
    internal const int ReceiptsPerEntry = 5;
    private const long ReceiptSpaceBytes = 50L * 1024 * 1024;
    // O volume do banco tem menos de 500 MB. Encher o disco pararia todo o aplicativo.
    private const long ReceiptTotalBytes = 150L * 1024 * 1024;
    private sealed record ReceiptRemoval(Guid RequestId);

    private static void MapReceipts(RouteGroupBuilder group)
    {
        group.MapGet("/lancamentos/{id:guid}/comprovantes", ListReceipts);
        // A sessão já exige um token próprio contra falsificação em toda gravação.
        group.MapPost("/lancamentos/{id:guid}/comprovantes", AddReceipt).DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(ReceiptBytes + 64 * 1024));
        group.MapGet("/comprovantes/{id:guid}", DownloadReceipt);
        group.MapPost("/comprovantes/{id:guid}/excluir", RemoveReceipt);
    }

    // O tipo vem dos primeiros bytes. Nome e tipo informados pelo navegador não são confiáveis.
    internal static (string ContentType, string Extension)? ReceiptType(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith("%PDF-"u8)) return ("application/pdf", ".pdf");
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ("image/jpeg", ".jpg");
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return ("image/png", ".png");
        if (content.Length > 12 && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
            return ("image/webp", ".webp");
        return null;
    }

    internal static string ReceiptName(string? original, string extension)
    {
        var name = (original ?? "").Replace('\\', '/').Split('/')[^1];
        var dot = name.LastIndexOf('.');
        if (dot >= 0) name = name[..dot];
        name = new string(name.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format && !"<>:\"|?*".Contains(c)).ToArray()).Trim(' ', '.');
        if (name.Length == 0) name = "comprovante";
        return name[..Math.Min(name.Length, 100)].TrimEnd() + extension;
    }

    private static async Task<IResult> ListReceipts(HttpContext ctx, AppDbContext db, Guid id)
    {
        var owner = FinanceAccess.Owner(ctx);
        if (!await Entries(db, owner).AnyAsync(e => e.Id == id)) return Missing();
        return Results.Ok(await db.Set<EntryReceipt>().AsNoTracking()
            .Where(x => x.OwnerId == owner && x.EntryId == id).OrderBy(x => x.RecordedAt).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.FileName, x.ContentType, x.Size }).ToListAsync(ctx.RequestAborted));
    }

    private static async Task<IResult> AddReceipt(HttpContext ctx, AppDbContext db, Guid id,
        [FromForm] Guid requestId, IFormFile file)
    {
        if (file.Length is <= 0 or > ReceiptBytes) return Invalid("Escolha um arquivo de até 5 MB.");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ctx.RequestAborted);
        var content = buffer.ToArray();
        if (ReceiptType(content) is not { } type) return Invalid("Use um PDF ou uma imagem JPG, PNG ou WebP.");
        var name = ReceiptName(file.FileName, type.Extension);
        return await Execute(ctx, db, requestId, new { name, hash = Convert.ToHexString(SHA256.HashData(content)) }, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            if (!await Entries(db, owner).AnyAsync(e => e.Id == id)) return Missing();
            var receipts = db.Set<EntryReceipt>().Where(x => x.OwnerId == owner);
            if (await receipts.CountAsync(x => x.EntryId == id) >= ReceiptsPerEntry)
                return Conflict($"Cada lançamento aceita até {ReceiptsPerEntry} comprovantes.");
            if (await receipts.SumAsync(x => (long)x.Size) + content.Length > ReceiptSpaceBytes ||
                await db.Set<EntryReceipt>().SumAsync(x => (long)x.Size) + content.Length > ReceiptTotalBytes)
                return Conflict("O espaço para comprovantes acabou. Exclua arquivos antigos para continuar.");
            var receipt = new EntryReceipt
            {
                OwnerId = owner, EntryId = id, ActorId = FinanceAccess.User(ctx), FileName = name,
                ContentType = type.ContentType, Size = content.Length, Content = content
            };
            db.Add(receipt);
            return Results.Created($"/comprovantes/{receipt.Id}",
                new { receipt.Id, receipt.FileName, receipt.ContentType, receipt.Size });
        });
    }

    private static async Task<IResult> DownloadReceipt(HttpContext ctx, AppDbContext db, Guid id)
    {
        var owner = FinanceAccess.Owner(ctx);
        var receipt = await db.Set<EntryReceipt>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id, ctx.RequestAborted);
        if (receipt is null) return Missing();
        ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return Results.File(receipt.Content, receipt.ContentType, receipt.FileName);
    }

    private static Task<IResult> RemoveReceipt(HttpContext ctx, AppDbContext db, Guid id, ReceiptRemoval data) =>
        Execute(ctx, db, data.RequestId, data, async () =>
        {
            var owner = FinanceAccess.Owner(ctx);
            // Remove pela chave, sem carregar o arquivo para a memória.
            if (!await db.Set<EntryReceipt>().AnyAsync(x => x.OwnerId == owner && x.Id == id)) return Missing();
            db.Remove(new EntryReceipt { Id = id, OwnerId = owner });
            return Results.Ok(new { id });
        });
}
