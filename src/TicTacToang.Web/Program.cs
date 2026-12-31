using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Services;
using TicTacToang.Infrastructure.Persistence;
using TicTacToang.Infrastructure.Security;
using TicTacToang.Infrastructure.Ai;
using TicTacToang.Web.Components;
using TicTacToang.Web.Services;

var builder = WebApplication.CreateBuilder(args);
if (args.Contains("--seed-analytics", StringComparer.OrdinalIgnoreCase))
{
    builder.Configuration["Seed:DemoData"] = "true";
}
if (args.Contains("--seed-business-data", StringComparer.OrdinalIgnoreCase))
{
    builder.Configuration["Seed:DemoData"] = "true";
    builder.Configuration["Seed:BusinessAnalyticsData"] = "true";
}

// Add services to the container.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

// Keep the server-side UI protection keys in a writable app-local location.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "DataProtectionKeys")));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var databaseProvider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var connectionString = BuildConnectionString(builder.Configuration, builder.Environment.ContentRootPath, databaseProvider);
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
{
    if (databaseProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ||
        databaseProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase))
    {
        options.UseNpgsql(connectionString);
    }
    else
    {
        options.UseSqlite(connectionString);
    }
});
builder.Services.AddSingleton<IApplicationStore>(serviceProvider => new SqliteApplicationStore(
    serviceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(),
    builder.Configuration.GetValue<bool>("Seed:DemoData"),
    builder.Configuration.GetValue<bool>("Seed:BusinessAnalyticsData")));
builder.Services.AddSingleton<IPasswordService, Pbkdf2PasswordService>();
builder.Services.AddSingleton<ApplicationActionRateLimiter>();
builder.Services.AddSingleton<PlayerService>();
builder.Services.AddSingleton<GomokuAi>();
builder.Services.AddHttpClient<IMoveAnalysisNarrator, OpenAiMoveNarrator>(client => client.Timeout = TimeSpan.FromSeconds(12));
builder.Services.AddHttpClient<IManagementInsightNarrator, OpenAiManagementNarrator>(client => client.Timeout = TimeSpan.FromSeconds(12));
builder.Services.AddHttpClient<OpenAiAnalyticsPlanInterpreter>(client => client.Timeout = TimeSpan.FromSeconds(12));
builder.Services.AddHttpClient<OpenAiAnalyticsPlanReviewer>(client => client.Timeout = TimeSpan.FromSeconds(12));
builder.Services.AddHttpClient<OllamaAnalyticsPlanInterpreter>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Ollama:Endpoint"] ?? "http://localhost:11434");
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(builder.Configuration.GetValue("Ollama:TimeoutSeconds", 45), 5, 120));
});
builder.Services.AddHttpClient<OllamaAnalyticsPlanReviewer>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Ollama:Endpoint"] ?? "http://localhost:11434");
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(builder.Configuration.GetValue("Ollama:TimeoutSeconds", 45), 5, 120));
});
builder.Services.AddSingleton<IAnalyticsPlanInterpreter>(serviceProvider =>
    builder.Configuration.GetValue<bool>("Ollama:Enabled")
        ? serviceProvider.GetRequiredService<OllamaAnalyticsPlanInterpreter>()
        : serviceProvider.GetRequiredService<OpenAiAnalyticsPlanInterpreter>());
if (builder.Configuration.GetValue("AnalyticsCopilot:EnableConditionalReviewer", true))
{
    builder.Services.AddSingleton<IAnalyticsPlanReviewer>(serviceProvider =>
        builder.Configuration.GetValue<bool>("Ollama:Enabled")
            ? serviceProvider.GetRequiredService<OllamaAnalyticsPlanReviewer>()
            : serviceProvider.GetRequiredService<OpenAiAnalyticsPlanReviewer>());
}
builder.Services.AddSingleton<SiteActivityService>();
builder.Services.AddSingleton<MoveAnalysisService>();
builder.Services.AddSingleton<MembershipRevenueService>();
builder.Services.AddSingleton<FairPlayScannerService>();
builder.Services.AddSingleton<KpiDictionaryService>();
builder.Services.AddSingleton<AnalyticsCopilotService>();
builder.Services.AddSingleton<AnalyticsCopilotQuestionGuard>();
builder.Services.AddSingleton<AnalyticsPlanReviewPolicy>();
builder.Services.AddSingleton<IAnalyticsCopilotCache, DatabaseAnalyticsCopilotCache>();
builder.Services.AddSingleton<IAnalyticsQueryAudit, DatabaseAnalyticsQueryAudit>();
builder.Services.AddSingleton<AnalyticsConversationService>();
builder.Services.AddSingleton<MatchService>();
builder.Services.AddSingleton<RoomService>();
builder.Services.AddSingleton<SocialService>();
builder.Services.AddSingleton<AdminDashboardService>();
builder.Services.AddScoped<UserSession>();

var app = builder.Build();

if (args.Contains("--seed-analytics", StringComparer.OrdinalIgnoreCase))
{
    _ = app.Services.GetRequiredService<IApplicationStore>();
    Console.WriteLine("Analytics demo data has been seeded.");
    return;
}
if (args.Contains("--seed-business-data", StringComparer.OrdinalIgnoreCase))
{
    _ = app.Services.GetRequiredService<IApplicationStore>();
    Console.WriteLine("Business analytics demo accounts have been seeded.");
    return;
}

// Initialize persistence outside the Blazor renderer synchronization context.
_ = app.Services.GetRequiredService<IApplicationStore>();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next();
});

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

static string BuildConnectionString(IConfiguration configuration, string contentRootPath, string provider)
{
    var configuredConnectionString = configuration.GetConnectionString("DefaultConnection")
        ?? configuration["DATABASE_URL"]
        ?? "Data Source=Data/tictactoang.db";

    if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ||
        provider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase))
    {
        return NormalizePostgresConnectionString(configuredConnectionString);
    }

    var connectionStringBuilder = new SqliteConnectionStringBuilder(configuredConnectionString);
    if (!Path.IsPathRooted(connectionStringBuilder.DataSource))
    {
        connectionStringBuilder.DataSource = Path.GetFullPath(Path.Combine(contentRootPath, "..", "..", connectionStringBuilder.DataSource));
    }
    Directory.CreateDirectory(Path.GetDirectoryName(connectionStringBuilder.DataSource)!);
    return connectionStringBuilder.ToString();
}

static string NormalizePostgresConnectionString(string connectionString)
{
    if (!connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
        !connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
    {
        return connectionString;
    }

    var uri = new Uri(connectionString);
    var userInfo = uri.UserInfo.Split(':', 2);
    var builder = new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.Port > 0 ? uri.Port : 5432,
        Database = uri.AbsolutePath.TrimStart('/'),
        Username = Uri.UnescapeDataString(userInfo[0]),
        Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "",
        SslMode = SslMode.Require
    };
    return builder.ToString();
}
