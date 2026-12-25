using System.Data.Common;
using System.Globalization;
using ContasMensais.API.Authorization;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.DbContext;

internal static class LegacyArchive
{
    public static void Map(WebApplication app) =>
        app.MapGet("/legado", Read).RequireAuthorization(AccessPolicies.AccessLegacyData);

    // O histórico pode conter SQLite TEXT e INTEGER ou os tipos nativos PostgreSQL.
    // Uma leitura parametrizada evita converter as colunas reais ou usar nomes para inferir contratos.
    private static async Task<IResult> Read(int ano, int mes, AppDbContext db, CancellationToken cancellation)
    {
        if (ano is < 1 or > 9999 || mes is < 1 or > 12)
            return AccessEndpoints.Invalid("Período inválido.");
        await db.Database.OpenConnectionAsync(cancellation);
        try
        {
            var contas = await Query(db, ano, mes, """
                SELECT "Id","Nome","ValorParcela","QuantidadeParcelas","DataVencimento","Paga"
                FROM "Contas" WHERE "Ano"=@ano AND "Mes"=@mes ORDER BY "DataVencimento","Id"
                """, r => new
                {
                    Id = Guid.Parse(Text(r, 0)), Nome = r.GetString(1), ValorParcela = Amount(r, 2),
                    QuantidadeParcelas = r.GetInt32(3),
                    DataVencimento = r.GetValue(4) is DateOnly date ? date :
                        DateOnly.FromDateTime(Convert.ToDateTime(r.GetValue(4), CultureInfo.InvariantCulture)),
                    Paga = Text(r, 5).ToLowerInvariant() switch
                    {
                        "1" or "true" => true, "0" or "false" => false,
                        _ => throw new FormatException()
                    }
                }, cancellation);
            var receitas = await Query(db, ano, mes, """
                SELECT "Id","ValorTotal","AtualizadoEm" FROM "Receitas"
                WHERE "Ano"=@ano AND "Mes"=@mes ORDER BY "AtualizadoEm","Id"
                """, r => new
                {
                    Id = Guid.Parse(Text(r, 0)), ValorTotal = Amount(r, 1),
                    AtualizadoEm = DateTime.SpecifyKind(Convert.ToDateTime(r.GetValue(2),
                        CultureInfo.InvariantCulture), DateTimeKind.Utc)
                }, cancellation);
            return Results.Ok(new { contas, receitas });
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
        {
            return AccessEndpoints.Conflict("O formato do histórico precisa de conferência antes da leitura.");
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static string Text(DbDataReader reader, int i) =>
        Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)!;
    private static decimal Amount(DbDataReader reader, int i) =>
        decimal.Parse(Text(reader, i), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    private static async Task<List<T>> Query<T>(AppDbContext db, int year, int month, string sql,
        Func<DbDataReader, T> map, CancellationToken cancellation)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in new[] { ("ano", year), ("mes", month) })
        {
            var param = cmd.CreateParameter();
            param.ParameterName = name;
            param.Value = value;
            cmd.Parameters.Add(param);
        }
        await using var reader = await cmd.ExecuteReaderAsync(cancellation);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellation)) rows.Add(map(reader));
        return rows;
    }
}
