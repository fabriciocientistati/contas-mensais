using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using ContasMensais.API.DbContext;
using ContasMensais.API.Models;
using ContasMensais.API.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace ContasMensais.API.Tests;

internal sealed class ApiPrivadaFactory : WebApplicationFactory<Program>
{
    public static readonly Guid Dono = Guid.NewGuid();
    public static readonly Guid Gestor = Guid.NewGuid();
    public static readonly Guid Comum = Guid.NewGuid();
    public static readonly Guid Aberta = Guid.NewGuid();
    public static readonly Guid Paga = Guid.NewGuid();

    private readonly string _senha = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public string Senha => _senha;
    private readonly string _schema = $"teste_{Guid.NewGuid():N}";
    private readonly Dictionary<string, string?> _config;
    private readonly SqliteConnection? _sqlite;
    private readonly NpgsqlConnection? _postgres;
    private bool _schemaCriado;

    public ApiPrivadaFactory(string? dono = null, string? gestor = null)
    {
        var postgres = Environment.GetEnvironmentVariable("CONTAS_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres))
        {
            _sqlite = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _schema, Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared, Pooling = false
            }.ConnectionString);
        }
        else
        {
            var config = new NpgsqlConnectionStringBuilder(postgres)
            {
                SearchPath = _schema, Pooling = false, IncludeErrorDetail = false
            };
            if (config.Host is not ("localhost" or "127.0.0.1" or "::1") ||
                config.Database != "contas_test")
                throw new InvalidOperationException("Use apenas o PostgreSQL local descartável com banco contas_test.");
            _postgres = new NpgsqlConnection(config.ConnectionString);
        }

        _config = new()
        {
            [HostDefaults.EnvironmentKey] = "Testing",
            ["ConnectionStrings:DefaultConnection"] = "",
            ["AuthSettings:SessionMinutes"] = "30",
            ["AuthSettings:LegacyOwnerId"] = dono ?? Dono.ToString(),
            ["AuthSettings:AccessAdminId"] = gestor ?? Gestor.ToString(),
            ["Logging:LogLevel:Default"] = "Warning"
        };
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // A Minimal API consulta a configuração já em CreateBuilder(args).
        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(_config));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(_config));
        // Npgsql oculta a senha em ConnectionString depois de abrir a conexão.
        var conexao = _sqlite?.ConnectionString ?? _postgres!.ConnectionString;
        builder.ConfigureServices(services => services.AddDbContext<AppDbContext>(options =>
        {
            if (_sqlite is not null)
                options.UseSqlite(conexao);
            else
                options.UseNpgsql(conexao);
        }));
    }

    public async Task<string> PrepararBancoAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ambiente = scope.ServiceProvider.GetRequiredService<IHostEnvironment>();
        var conexao = _sqlite?.ConnectionString ?? _postgres!.ConnectionString;
        if (!ambiente.IsEnvironment("Testing") || db.Database.GetConnectionString() != conexao)
            throw new InvalidOperationException("O banco de testes não está isolado.");

        if (_sqlite is not null)
        {
            // Enquanto esta conexão existir, as requisições compartilham o banco em memória.
            await _sqlite.OpenAsync();
        }
        else
        {
            await _postgres!.OpenAsync();
            await using var criar = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", _postgres);
            await criar.ExecuteNonQueryAsync();
            _schemaCriado = true;
        }

        return _sqlite is null ? "postgresql" : "sqlite";
    }

    public async Task InicializarAsync(bool legacy = false)
    {
        var provider = await PrepararBancoAsync();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (legacy)
        {
            // Simula as três tabelas pré-existentes e o esquema misto original.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "Usuarios" ("Id" uuid PRIMARY KEY, "Email" text UNIQUE NOT NULL,
                   "PasswordHash" text NOT NULL, "Nome" text NOT NULL, "CriadoEm" timestamp with time zone NOT NULL);
                CREATE TABLE "Contas" ("Id" text PRIMARY KEY, "Nome" text NOT NULL, "Ano" integer, "Mes" integer,
                   "DataVencimento" text, "Paga" integer, "QuantidadeParcelas" integer, "ValorParcela" text);
                CREATE TABLE "Receitas" ("Id" text PRIMARY KEY, "Ano" integer, "Mes" integer,
                   "ValorTotal" text, "AtualizadoEm" text);
                INSERT INTO "Contas" VALUES ('469f40cc-ea49-49ea-9cb7-e2c6c699049a', 'Teste', 2025, 1,
                   '2025-01-14', 1, 12, '100.00');
                INSERT INTO "Receitas" VALUES ('42b198ea-262d-4680-a768-c1d1ac4f4a45', 2025, 1,
                   '246.90', '2025-01-01 09:30:10');
                """);
        }
        await db.Database.ExecuteSqlRawAsync(Schema.Generate(provider, legacy ? "upgrade" : "new"));

        var hash = new PasswordHasher().Hash(_senha);
        foreach (var id in new[] { Dono, Gestor, Comum })
        {
            db.Usuarios.Add(new Usuario
            {
                Id = id, Email = Email(id), PasswordHash = hash,
                Nome = id == Comum ? "Administrador" : "Teste"
            });
        }

        if (legacy)
        {
            await db.SaveChangesAsync();
            return;
        }
        db.Contas.AddRange(
            new Conta { Id = Aberta, Nome = "Despesa sintética", DataVencimento = new(2025, 1, 10),
                Ano = 2025, Mes = 1, ValorParcela = 25m, QuantidadeParcelas = 1, Paga = false },
            new Conta { Id = Paga, Nome = "Compra sintética", DataVencimento = new(2025, 1, 12),
                Ano = 2025, Mes = 1, ValorParcela = 40m, QuantidadeParcelas = 1, Paga = true });
        db.Receitas.Add(new ReceitaMensal { Ano = 2025, Mes = 1, ValorTotal = 500m });
        await db.SaveChangesAsync();
    }

    public static string Email(Guid id) => $"{id:N}@example.invalid";

    public HttpClient NovoCliente()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-App-Request", "1");
        return client;
    }

    public Task<HttpClient> EntrarAsync(Guid id) => EntrarAsync(Email(id), _senha);

    public async Task<HttpClient> EntrarAsync(string email, string password)
    {
        var client = NovoCliente();
        using var response = await client.PostAsJsonAsync("/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add("X-CSRF-Token", login.GetProperty("csrfToken").GetString());
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            await base.DisposeAsync();
            if (_schemaCriado)
            {
                // Apenas o schema aleatório que esta instância conseguiu criar.
                await using var remover = new NpgsqlCommand($"DROP SCHEMA \"{_schema}\" CASCADE", _postgres);
                await remover.ExecuteNonQueryAsync();
                _schemaCriado = false;
            }
        }
        finally
        {
            if (_sqlite is not null) await _sqlite.DisposeAsync();
            if (_postgres is not null) await _postgres.DisposeAsync();
        }
    }
}
