using ContasMensais.API.Authorization;
using ContasMensais.API.Services;
using ContasMensais.API.Finance;
using ContasMensais.API.Notifications;
using ContasMensais.API.Planning;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ContasMensais.API.DbContext;

// O comando --schema só produz texto. Não abre uma conexão nem aplica SQL.
public static class Schema
{
    public static string Generate(string provider, string action)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        switch (provider)
        {
            case "postgresql": builder.UseNpgsql(); break;
            case "sqlite": builder.UseSqlite(); break;
            default: throw new ArgumentException("Provedor esperado: postgresql ou sqlite.");
        }
        using var db = new AppDbContext(builder.Options);
        var design = db.GetService<IDesignTimeModel>().Model;
        var model = design.GetRelationalModel();
        string script;
        if (action is "new" or "upgrade" or "email" or "casa" or "categorias" or "pagamento" or "responsaveis" or "avisos" or "destinatarios" or "comprovantes" or "alertas" or "metas" or "principal")
        {
            bool SelectTable(string name) => action switch
            {
                "email" => name is MailModel.Preferences or MailModel.Deliveries,
                "categorias" => name == CategoryLearning.Table,
                "pagamento" => name == EntryPaymentCodes.Table,
                "responsaveis" => name == EntryResponsibility.Table,
                "avisos" => name is DueSchedule.Table or PushDevice.Table or PushDelivery.Table,
                "destinatarios" => name == MailRecipient.Table,
                "comprovantes" => name == EntryReceipt.Table,
                "alertas" => name == AlertDelivery.Table,
                "metas" => name == GoalAccount.Table,
                "principal" => name == MainWallet.Table,
                "casa" => provider == "sqlite" || HouseholdTable(name),
                _ => !Legacy(name)
            };
            var operations = db.GetService<IMigrationsModelDiffer>().GetDifferences(null, model);
            var selected = operations.Where(op => action == "new" || op switch
            {
                CreateTableOperation t => SelectTable(t.Name),
                CreateIndexOperation i => SelectTable(i.Table),
                AddForeignKeyOperation k => SelectTable(k.Table),
                _ => throw new InvalidOperationException($"Revisar nova operação do modelo: {op.GetType().Name}")
            }).ToArray();
            var commands = db.GetService<IMigrationsSqlGenerator>().Generate(selected, design);
            script = string.Join(Environment.NewLine, commands.Select(c => c.CommandText));
            if (action == "destinatarios")
                script += """

                    ALTER TABLE "MailDeliveries" ADD COLUMN "ChannelKey" varchar(64) NOT NULL DEFAULT '';
                    CREATE UNIQUE INDEX "IX_MailDeliveries_OwnerId_LocalDay_ChannelKey"
                        ON "MailDeliveries" ("OwnerId", "LocalDay", "ChannelKey");
                    DROP INDEX "IX_MailDeliveries_OwnerId_LocalDay";
                    """;
            if (action == "casa")
                script = provider == "postgresql" ? UpgradePostgres(script)
                    : CopySqlite(script, selected.OfType<CreateTableOperation>());
        }
        else if (action is "archive" or "resume")
        {
            // Bloqueia uma implantação sem descartar registros. Nunca reabra a API antiga para terceiros.
            var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
            script = string.Join(Environment.NewLine, model.Tables.Where(t => !Legacy(t.Name)).Select(t =>
            {
                var normal = sql.DelimitIdentifier(t.Name);
                var archived = sql.DelimitIdentifier("RetiradaV2_" + t.Name);
                return action == "archive" ? $"ALTER TABLE {normal} RENAME TO {archived};" :
                    $"ALTER TABLE {archived} RENAME TO {normal};";
            }));
        }
        else throw new ArgumentException("Ação esperada: new, upgrade, email, casa, categorias, pagamento, responsaveis, avisos, destinatarios, comprovantes, alertas, metas, principal, archive ou resume.");
        var setup = provider == "sqlite" && action == "casa" ? "PRAGMA foreign_keys = ON;\n" : "";
        return $"{setup}BEGIN;\n{script}\nCOMMIT;";
    }

    private static bool Legacy(string table) => table is "Usuarios" or "Contas" or "Receitas";

    private static bool HouseholdTable(string name) =>
        name is "FinancialSpaces" or "InAppActivities" or "InAppReads" or "InAppPreferences" or CategoryLearning.Table;

    private const string PersonalSpaces = """
        INSERT INTO "FinancialSpaces" ("Id", "UserId", "IsHousehold")
        SELECT "UserId", "UserId", FALSE FROM "Profiles";
        """;

    private static string UpgradePostgres(string create)
    {
        // Nomes fixos do esquema privado anterior. Vínculos pessoais de e-mail e usuário não mudam.
        string[] previous = ["Categories", "Entries", "EntryEvents", "EntrySeries", "FinanceRequests",
            "Goals", "Memberships", "ReminderPreferences", "Transfers", "Wallets"];
        var changes = previous.Select(table => $"""
            ALTER TABLE "{table}" ADD CONSTRAINT "FK_{table}_FinancialSpaces_OwnerId"
                FOREIGN KEY ("OwnerId") REFERENCES "FinancialSpaces" ("Id") ON DELETE RESTRICT;
            ALTER TABLE "{table}" DROP CONSTRAINT "FK_{table}_Usuarios_OwnerId";
            """);
        // Valida o novo vínculo antes de retirar o antigo. Qualquer divergência reverte a transação inteira.
        return string.Join(Environment.NewLine, [
            "SET LOCAL lock_timeout = '5s';",
            "LOCK TABLE \"Profiles\", \"MailPreferences\", \"MailDeliveries\" IN SHARE MODE;",
            create, PersonalSpaces, .. changes
        ]);
    }

    private static string CopySqlite(string create, IEnumerable<CreateTableOperation> tables)
    {
        // SQLite não troca FKs com ALTER. O destino deve ser vazio e a origem estar anexada como anterior.
        var result = new List<string>
        {
            """
            CREATE TEMP TABLE "OrigemV2" ("Valida" INTEGER CHECK ("Valida" = 1));
            INSERT INTO "OrigemV2" SELECT NOT EXISTS (
                SELECT 1 FROM anterior.sqlite_schema WHERE type = 'table'
                AND name IN ('FinancialSpaces', 'InAppActivities', 'InAppReads', 'InAppPreferences')
            );
            """,
            create
        };
        foreach (var table in tables)
        {
            if (table.Name == "FinancialSpaces") result.Add(PersonalSpaces);
            if (HouseholdTable(table.Name) || table.Name is EntryPaymentCodes.Table or EntryResponsibility.Table or EntryReceipt.Table
                or DueSchedule.Table or PushDevice.Table or PushDelivery.Table or MailRecipient.Table or AlertDelivery.Table or GoalAccount.Table or MainWallet.Table) continue;
            var columns = string.Join(", ", table.Columns.Where(c => table.Name != MailModel.Deliveries || c.Name != "ChannelKey")
                .Select(c => $"\"{c.Name}\""));
            result.Add($"INSERT INTO main.\"{table.Name}\" ({columns}) " +
                $"SELECT {columns} FROM anterior.\"{table.Name}\";");
        }
        return string.Join(Environment.NewLine, result);
    }

    public static async Task InitializeLocal(IServiceProvider services, IConfiguration config, string connection)
    {
        var sqlite = new SqliteConnectionStringBuilder(connection);
        if (!Path.IsPathFullyQualified(sqlite.DataSource) || sqlite.Mode != SqliteOpenMode.ReadWriteCreate ||
            sqlite.DataSource.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("A prévia exige caminho local absoluto para um novo SQLite.");
        if (File.Exists(sqlite.DataSource)) return;
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Reserva exclusiva. Uma inicialização concorrente não sobrescreve um arquivo existente.
        using (File.Open(sqlite.DataSource, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        await db.Database.ExecuteSqlRawAsync(Generate("sqlite", "new"));
        await Provision(db, config);
    }

    public static async Task Provision(AppDbContext db, IConfiguration config)
    {
        var email = AccessEndpoints.ValidEmail(config["AuthSettings:AdminEmail"]);
        var password = config["AuthSettings:AdminPassword"];
        if (!Guid.TryParseExact(config["AuthSettings:AccessAdminId"], "D", out var id) ||
            id == Guid.Empty || email is null || !PasswordHasher.Valid(password))
            throw new InvalidOperationException("Configuração administrativa ausente ou inválida.");
        if (await db.Usuarios.AnyAsync())
            throw new InvalidOperationException("O provisionamento é exclusivo de uma instalação vazia.");
        AccessEndpoints.NewUser(db, id, email, "Administrador", new PasswordHasher().Hash(password!));
        await db.SaveChangesAsync();
    }
}
