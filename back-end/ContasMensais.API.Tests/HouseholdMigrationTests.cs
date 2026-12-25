using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class HouseholdMigrationTests
{
    private const string Sample = """
        INSERT INTO "Usuarios" VALUES
            ('10000000-0000-0000-0000-000000000001','um@example.invalid','invalido','Um','2025-12-01'),
            ('10000000-0000-0000-0000-000000000002','dois@example.invalid','invalido','Dois','2025-12-01');
        INSERT INTO "Profiles" ("UserId","Active","TimeZone","Version","SessionGeneration")
            SELECT "Id", TRUE, 'America/Cuiaba', 1, 0 FROM "Usuarios";
        INSERT INTO "Memberships" VALUES ('10000000-0000-0000-0000-000000000003',
            '10000000-0000-0000-0000-000000000001','10000000-0000-0000-0000-000000000002',
            'dois@example.invalid','leitor',NULL,'2026-01-01');
        INSERT INTO "MailPreferences" ("OwnerId","Enabled","Hour","DaysBefore","IncludeLegacy","Failures","Version")
            VALUES ('10000000-0000-0000-0000-000000000001',FALSE,7,3,FALSE,0,1);
        INSERT INTO "Wallets" VALUES ('10000000-0000-0000-0000-000000000004',
            '10000000-0000-0000-0000-000000000001','Banco','banco',5100,'2025-12-01',1);
        INSERT INTO "Entries" ("Id","OwnerId","Kind","Description","AmountCents","DueDate","PaidDate",
            "PaidWalletId","Cancelled","Version") VALUES
            ('10000000-0000-0000-0000-000000000005','10000000-0000-0000-0000-000000000001','despesa',
             'Paga',1590,'2025-12-08','2025-12-07','10000000-0000-0000-0000-000000000004',FALSE,2),
            ('10000000-0000-0000-0000-000000000006','10000000-0000-0000-0000-000000000002','despesa',
             'Aberta',910,'2025-12-08',NULL,NULL,FALSE,1);
        INSERT INTO "EntryEvents" VALUES ('10000000-0000-0000-0000-000000000007',
            '10000000-0000-0000-0000-000000000001','10000000-0000-0000-0000-000000000005',
            '10000000-0000-0000-0000-000000000001','pagamento','despesa','Paga',1590,'2025-12-08',
            '2025-12-07','10000000-0000-0000-0000-000000000004',-1590,2,'2025-12-07');
        """;

    [Fact]
    public async Task AtualizarV2PreservaTitularesPagamentosAcessosEPreferenciasSemCriarUmaCasa()
    {
        await using var api = new ApiPrivadaFactory();
        var provider = await api.PrepararBancoAsync();
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.OpenConnectionAsync();
        using var reader = new StreamReader(typeof(HouseholdMigrationTests).Assembly
            .GetManifestResourceStream("ContasMensais.API.Tests.HouseholdV2.sql")!);
        var old = await reader.ReadToEndAsync() + Environment.NewLine + Sample;
        if (db.Database.IsSqlite())
        {
            // Mesmas colunas da V2 em um banco separado. A migração só lê a origem.
            await db.Database.ExecuteSqlRawAsync("ATTACH DATABASE ':memory:' AS anterior;");
            old = old.Replace("CREATE TABLE ", "CREATE TABLE anterior.")
                .Replace("INDEX \"", "INDEX anterior.\"").Replace("INSERT INTO ", "INSERT INTO anterior.");
        }
        await db.Database.ExecuteSqlRawAsync(old);
        await db.Database.ExecuteSqlRawAsync(Schema.Generate(provider, "casa"));

        var first = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("10000000-0000-0000-0000-000000000002");
        Assert.Equal(2, await db.FinancialSpaces.CountAsync());
        Assert.All(await db.FinancialSpaces.ToListAsync(), s =>
        {
            Assert.False(s.IsHousehold);
            Assert.Equal(s.UserId, s.Id);
        });
        var entries = await db.Set<Entry>().ToDictionaryAsync(e => e.OwnerId);
        Assert.Equal(1590, entries[first].AmountCents);
        Assert.Equal(new DateOnly(2025, 12, 7), entries[first].PaidDate);
        Assert.Equal(910, entries[second].AmountCents);
        Assert.Null(entries[second].PaidDate);
        var payment = await db.Set<EntryEvent>().SingleAsync();
        Assert.Equal(-1590, payment.DeltaCents);
        Assert.Equal(entries[first].Id, payment.EntryId);
        var membership = await db.Memberships.SingleAsync();
        Assert.Equal(first, membership.OwnerId);
        Assert.Equal(second, membership.UserId);
        Assert.Equal("leitor", membership.Role);
        Assert.Equal(3, (await db.Set<MailPreference>().SingleAsync()).DaysBefore);

        var house = new FinancialSpace { Id = Guid.NewGuid(), UserId = first, IsHousehold = true, Name = "Casa" };
        db.FinancialSpaces.Add(house);
        FinanceModule.SeedCategories(db, house.Id);
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.Usuarios.CountAsync());
        Assert.Equal(8, await db.Set<Category>().CountAsync(c => c.OwnerId == house.Id));
        Assert.False(await db.Set<Entry>().AnyAsync(e => e.OwnerId == house.Id));
    }
}
