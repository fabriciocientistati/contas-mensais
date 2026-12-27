using System.Text;
using System.Text.RegularExpressions;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

internal sealed class CategoryRule
{
    public Guid OwnerId { get; set; }
    public string Merchant { get; set; } = "";
    public string Description { get; set; } = "";
    public Guid CategoryId { get; set; }
    public int Version { get; set; } = 1;
}

internal static class CategoryLearning
{
    public const string Table = "CategoryRules";
    public const string OtherName = "Outros";

    public static async Task<Category> Other(AppDbContext db, Guid owner)
    {
        var category = await db.Set<Category>().Where(c => c.OwnerId == owner && c.Name.ToLower() == "outros")
            .OrderBy(c => c.Name == OtherName ? 0 : 1).ThenBy(c => c.Id).FirstOrDefaultAsync();
        if (category is not null) return category;
        category = new Category { OwnerId = owner, Name = OtherName, Color = "#667085" };
        db.Add(category);
        return category;
    }

    public static void Configure(ModelBuilder model)
    {
        var rule = model.Entity<CategoryRule>().ToTable(Table);
        rule.HasKey(x => new { x.OwnerId, x.Merchant });
        rule.Property(x => x.Merchant).HasMaxLength(180);
        rule.Property(x => x.Description).HasMaxLength(180);
        rule.Property(x => x.Version).IsConcurrencyToken();
        rule.HasOne<FinancialSpace>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        rule.HasOne<Category>().WithMany().HasForeignKey(x => new { x.OwnerId, x.CategoryId })
            .HasPrincipalKey(c => new { c.OwnerId, c.Id }).OnDelete(DeleteBehavior.Cascade);
    }

    public static string MerchantKey(string description)
    {
        var folded = Regex.Replace(description.Normalize(NormalizationForm.FormD).ToLowerInvariant(), @"\p{M}+", "");
        folded = Regex.Replace(folded.Trim(), @"^(?:(?:mp|mercadopago|pagseguro|sumup|stone)\s*[*:]\s*)+", "");
        return Regex.Replace(folded, @"[^a-z0-9]+", " ").Trim();
    }

    public static async Task Remember(AppDbContext db, Guid owner, string description, Guid categoryId)
    {
        var merchant = MerchantKey(description);
        if (merchant.Length < 2) return;
        var rule = await db.Set<CategoryRule>().FindAsync(owner, merchant);
        if (rule is null)
        {
            db.Add(new CategoryRule { OwnerId = owner, Merchant = merchant, Description = description, CategoryId = categoryId });
        }
        else if (rule.CategoryId != categoryId)
        {
            rule.CategoryId = categoryId;
            rule.Version++;
        }
    }

    public static async Task<IResult> List(HttpContext ctx, AppDbContext db)
    {
        var owner = FinanceAccess.Owner(ctx);
        return Results.Ok(await db.Set<CategoryRule>().AsNoTracking()
            .Where(rule => rule.OwnerId == owner)
            .Select(rule => new { rule.Description, rule.CategoryId })
            .ToListAsync(ctx.RequestAborted));
    }
}
