using System.Net;
using System.Threading.RateLimiting;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Planning;
using ContasMensais.API.Services;
using ContasMensais.API.Jobs;
using ContasMensais.API.Notifications;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Infrastructure;

if (args is ["--schema", var provider, var action])
{
    Console.WriteLine(Schema.Generate(provider, action));
    return;
}

var builder = WebApplication.CreateBuilder(args);
var testing = builder.Environment.IsEnvironment("Testing");
var local = builder.Environment.IsDevelopment();
var config = builder.Configuration;
var settings = config.GetSection("AuthSettings").Get<AuthSettings>() ?? new();
var railwayEdge = config.GetValue<bool>("Deployment:TrustRailwayPublicEdge");
if (railwayEdge && (!builder.Environment.IsProduction() ||
    string.IsNullOrWhiteSpace(config["RAILWAY_PUBLIC_DOMAIN"])))
    throw new InvalidOperationException("A opção de proxy exige o domínio público do Railway em produção.");
if (settings.SessionMinutes is < 5 or > 1440)
    throw new InvalidOperationException("A sessão deve durar entre 5 e 1440 minutos.");

QuestPDF.Settings.License = LicenseType.Community;
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<IGmailSender, GmailEmailSender>(client =>
    client.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    .RemoveAllLoggers();
builder.Services.AddScoped<MailDispatcher>();
builder.Services.AddSingleton<MailGate>();
if (!testing && PushDevice.Configured(config))
{
    builder.Services.AddHttpClient("due-push", client => client.Timeout = TimeSpan.FromSeconds(12))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        }).RemoveAllLoggers();
    builder.Services.AddHostedService<WebPushJob>();
}
if (!testing && bool.TryParse(config["EmailSettings:Enabled"], out var sendMail) && sendMail)
    builder.Services.AddHostedService<EmailJob>();
var connection = config.GetConnectionString("DefaultConnection");
if (!testing)
{
    if (string.IsNullOrWhiteSpace(connection))
        throw new InvalidOperationException("Configure a conexão do banco para este ambiente.");
    builder.Services.AddDbContext<AppDbContext>(o =>
    {
        if (local) o.UseSqlite(connection);
        else o.UseNpgsql(connection);
    });
}

builder.Services.AddAuthentication(SessionHandler.Method)
    .AddScheme<AuthenticationSchemeOptions, SessionHandler>(SessionHandler.Method, _ => { });
builder.Services.AddAuthorization(options => AccessPolicies.Configure(options, settings));
var origins = config.GetSection("AllowedOrigins").Get<string[]>() ?? [];
if (origins.Any(origin => !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
    uri.GetLeftPart(UriPartial.Authority) != origin || !(uri.Scheme == "https" ||
        local && uri.Scheme == "http" && uri.IsLoopback)))
    throw new InvalidOperationException("Origem da interface inválida.");
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
{
    if (origins.Length > 0)
        policy.WithOrigins(origins).WithMethods("GET", "POST", "PUT", "DELETE", "PATCH")
            .WithHeaders("Content-Type", "X-App-Request", "X-CSRF-Token", "X-Espaco")
            .WithExposedHeaders("Content-Disposition", "X-Request-Id").AllowCredentials();
}));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
    options.ForwardLimit = 1;
    if (railwayEdge)
    {
        // O edge HTTP do Railway substitui os cabeçalhos. A API não pode ter proxy TCP
        // nem compartilhar a rede privada com serviços que não sejam confiáveis.
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        return;
    }
    foreach (var proxy in config.GetSection("TrustedProxies").Get<string[]>() ?? [])
        options.KnownProxies.Add(IPAddress.Parse(proxy));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("credentials", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(5), PermitLimit = testing ? 200 : 20, QueueLimit = 0
        }));
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
            _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 600 }));
});

var app = builder.Build();
if (args is ["--provision"])
{
    using var scope = app.Services.CreateScope();
    await Schema.Provision(scope.ServiceProvider.GetRequiredService<AppDbContext>(), config);
    return;
}
if (local && config.GetValue<bool>("Database:InitializeNew"))
    await Schema.InitializeLocal(app.Services, config, connection!);

if (!testing) app.UseForwardedHeaders();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers["X-Request-Id"] = ctx.TraceIdentifier;
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    if (!local && !testing && !ctx.Request.IsHttps && ctx.Request.Path != "/health")
    {
        ctx.Response.StatusCode = 400;
        return;
    }
    try { await next(); }
    catch (Exception error) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
    {
        var (status, detail) = error switch
        {
            BadHttpRequestException => (400, "Dados da solicitação inválidos."),
            DbUpdateConcurrencyException => (409, "Os dados mudaram em outro dispositivo. Recarregue antes de continuar."),
            DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: "23505" or "23503" } }
                or DbUpdateException { InnerException: Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 } }
                => (409, "Registro repetido ou vínculo inválido. Recarregue os dados."),
            _ => (500, "Não foi possível concluir a operação.")
        };
        if (status == 500) app.Logger.LogError("Falha {Tipo}. Referência {Id}", error.GetType().Name, ctx.TraceIdentifier);
        await Results.Problem(detail: detail, statusCode: status,
            extensions: new Dictionary<string, object?> { ["requestId"] = ctx.TraceIdentifier }).ExecuteAsync(ctx);
    }
});
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Use(SessionHandler.ValidateRequest);

app.MapGet("/health", async (AppDbContext db, CancellationToken cancel) =>
{
    try
    {
        _ = await db.Profiles.AsNoTracking().AnyAsync(cancel);
        _ = await db.FinancialSpaces.AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<CategoryRule>().AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<EntryPaymentCodes>().AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<EntryReceipt>().AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<AlertDelivery>().AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<GoalAccount>().AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<MainWallet>().AsNoTracking().AnyAsync(cancel);
        await InApp.CheckAsync(db, cancel);
        // A tela de preferências também consulta essas tabelas quando a integração está desligada.
        _ = await db.Set<MailPreference>().AsNoTracking().AnyAsync(cancel);
        _ = await db.Set<MailDelivery>().AsNoTracking().Select(x => x.ChannelKey).Take(1).ToListAsync(cancel);
        _ = await db.Set<MailRecipient>().AsNoTracking().AnyAsync(cancel);
        return Results.Ok(new { status = "ok" });
    }
    catch (Exception) when (!cancel.IsCancellationRequested)
    {
        return Results.StatusCode(503);
    }
}).AllowAnonymous();
app.MapGet("/", () => Results.Ok(new { servico = "Contas Mensais" }));
AccessEndpoints.Map(app);
Family.Map(app);
LegacyArchive.Map(app);
var finance = app.MapGroup("").RequireAuthorization().AddEndpointFilter(FinanceAccess.Authorize);
FinanceModule.Map(finance);
PlanningModule.Map(finance);
MailEndpoints.Map(finance);
InApp.Map(finance);
DueSchedule.Map(app);

app.Run();

public partial class Program { }
