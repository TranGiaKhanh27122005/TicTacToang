using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using TicTacToang.Api.Hubs;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Application.Services;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Matches;
using TicTacToang.Domain.Players;
using TicTacToang.Infrastructure.Persistence;
using TicTacToang.Infrastructure.Security;
using TicTacToang.Infrastructure.Ai;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "DataProtectionKeys")));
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

var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey))
{
    if (!builder.Environment.IsDevelopment())
    {
        throw new InvalidOperationException("Jwt:Key must be configured outside the Development environment.");
    }

    jwtKey = "TicTacToang-development-only-jwt-key-not-for-production";
}
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "TicTacToang";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "TicTacToang.Client";
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = signingKey,
            ClockSkew = TimeSpan.FromMinutes(2)
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                try
                {
                    var playerId = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                    var claimedVersion = context.Principal?.FindFirstValue("session_version");
                    var claimedRole = context.Principal?.FindFirstValue(ClaimTypes.Role);
                    var claimedTenant = context.Principal?.FindFirstValue("tenant_id");
                    var player = context.HttpContext.RequestServices.GetRequiredService<PlayerService>().Get(Guid.Parse(playerId ?? ""));
                    if (!player.IsActive || !int.TryParse(claimedVersion, out var version) || version != player.SessionVersion ||
                        !string.Equals(claimedRole, player.Role, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(claimedTenant, player.TenantId.ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        context.Fail("The account session is no longer valid.");
                    }
                }
                catch { context.Fail("The account session is no longer valid."); }
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.RequireRole("admin"));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };
    options.AddPolicy("login", context => FixedWindow(ClientKey(context), 10, TimeSpan.FromMinutes(1)));
    options.AddPolicy("register", context => FixedWindow(ClientKey(context), 3, TimeSpan.FromMinutes(15)));
    options.AddPolicy("room-create", context => FixedWindow(UserKey(context), 5, TimeSpan.FromHours(1)));
    options.AddPolicy("room-chat", context => FixedWindow(UserKey(context), 30, TimeSpan.FromMinutes(1)));
});
builder.Services.AddSingleton<IApplicationStore>(serviceProvider => new SqliteApplicationStore(
    serviceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(),
    builder.Configuration.GetValue<bool>("Seed:DemoData")));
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
builder.Services.AddSignalR();
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
{
    policy.AllowAnyHeader().AllowAnyMethod();
    if (allowedOrigins.Length > 0)
    {
        policy.WithOrigins(allowedOrigins).AllowCredentials();
    }
    else if (builder.Environment.IsDevelopment())
    {
        policy.AllowAnyOrigin();
    }
    else
    {
        throw new InvalidOperationException("Cors:AllowedOrigins must be configured outside the Development environment.");
    }
}));

var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.Use(async (context, next) =>
{
    context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
    context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
    context.Response.Headers.TryAdd("Referrer-Policy", "no-referrer");
    context.Response.Headers.TryAdd("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    await next();
});
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (ApplicationActionRateLimitException exception)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = exception.RetryAfterSeconds.ToString();
        await context.Response.WriteAsJsonAsync(new { message = exception.Message, retryAfterSeconds = exception.RetryAfterSeconds });
    }
    catch (AnalyticsQuestionRateLimitException exception)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = exception.RetryAfterSeconds.ToString();
        await context.Response.WriteAsJsonAsync(new { message = exception.Message, retryAfterSeconds = exception.RetryAfterSeconds });
    }
    catch (AnalyticsRefreshRateLimitException exception)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = exception.RetryAfterSeconds.ToString();
        await context.Response.WriteAsJsonAsync(new { message = exception.Message, retryAfterSeconds = exception.RetryAfterSeconds });
    }
    catch (DomainException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { message = exception.Message });
    }
});

app.MapGet("/api/health", () => new { status = "ok", timestamp = DateTimeOffset.UtcNow });

var auth = app.MapGroup("/api/auth");
auth.MapPost("/register", async (RegisterRequest request, PlayerService service) => Results.Created("/api/profile", await service.RegisterAsync(request))).RequireRateLimiting("register");
auth.MapPost("/login", async (LoginRequest request, PlayerService service) =>
{
    var result = await service.LoginAsync(request);
    return Results.Ok(result with { Token = CreateJwt(result.Player, jwtIssuer, jwtAudience, signingKey) });
}).RequireRateLimiting("login");
auth.MapPost("/logout", async (PlayerService service, ClaimsPrincipal user) =>
{
    await service.InvalidateSessionsAsync(CurrentPlayerId(user));
    return Results.Ok(new { success = true, message = "Logged out." });
}).RequireAuthorization();
auth.MapPost("/change-password", async (ChangePasswordRequest request, PlayerService service, ClaimsPrincipal user) =>
{
    if (!OwnsOrIsAdmin(user, request.PlayerId)) return Results.Forbid();
    await service.ChangePasswordAsync(request.PlayerId, request.CurrentPassword, request.NewPassword);
    return Results.Ok(new { success = true });
}).RequireAuthorization();

var profile = app.MapGroup("/api/profile").RequireAuthorization();
profile.MapGet("/{playerId:guid}", (Guid playerId, PlayerService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(service.Get(playerId)) : Results.Forbid());
profile.MapPut("/{playerId:guid}", async (Guid playerId, UpdateProfileRequest request, PlayerService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(await service.UpdateProfileAsync(playerId, request)) : Results.Forbid());
profile.MapPost("/{playerId:guid}/subscription", async (Guid playerId, PlayerService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(await service.ActivateSubscriptionAsync(playerId)) : Results.Forbid());

var games = app.MapGroup("/api/games").RequireAuthorization();
games.MapGet("/", (MatchService service, ClaimsPrincipal user) => service.History(CurrentPlayerId(user)));
games.MapGet("/user/{playerId:guid}/history", (Guid playerId, MatchService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(service.History(playerId)) : Results.Forbid());
games.MapGet("/{id}", (string id, MatchService service, ClaimsPrincipal user) =>
{
    var match = service.Get(id);
    return CanAccessMatch(user, match) ? Results.Ok(match) : Results.Forbid();
});
games.MapGet("/{id}/replay", (string id, MatchService service, ClaimsPrincipal user) =>
{
    var match = service.Get(id);
    return CanAccessMatch(user, match) ? Results.Ok(match) : Results.Forbid();
});
games.MapPost("/", async (CreateMatchRequest request, MatchService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, request.PlayerId)
        ? Results.Created("/api/games", await service.CreateAsync(request))
        : Results.Forbid());
games.MapPost("/{id}/join/{playerId:guid}", async (string id, Guid playerId, MatchService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(await service.JoinAsync(id, playerId)) : Results.Forbid());
games.MapPost("/{id}/move", async (string id, PlayMoveRequest request, MatchService service, ClaimsPrincipal user) =>
{
    var playerId = CurrentPlayerId(user);
    return Results.Ok(await service.PlayAsync(id, request with { PlayerId = playerId }));
});
games.MapPost("/{id}/resign/{playerId:guid}", async (string id, Guid playerId, MatchService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(await service.ResignAsync(id, playerId)) : Results.Forbid());
games.MapPost("/{id}/analysis/{playerId:guid}", async (string id, Guid playerId, MoveAnalysisService service, ClaimsPrincipal user) =>
{
    if (!OwnsOrIsAdmin(user, playerId))
    {
        return Results.Forbid();
    }
    return Results.Ok(await service.AnalyzeAsync(id, playerId));
});

var rooms = app.MapGroup("/api/gameroom").RequireAuthorization();
rooms.MapGet("/", (RoomService service) => service.List());
rooms.MapPost("/{hostId:guid}", async (Guid hostId, CreateRoomRequest request, RoomService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, hostId)
        ? Results.Created("/api/gameroom", await service.CreateAsync(hostId, request))
        : Results.Forbid()).RequireRateLimiting("room-create");
rooms.MapPost("/{roomId:guid}/player/{playerId:guid}", async (Guid roomId, Guid playerId, RoomService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(await service.JoinAsync(roomId, playerId)) : Results.Forbid());
rooms.MapPost("/{roomId:guid}/ai/{hostId:guid}/{difficulty}", async (Guid roomId, Guid hostId, AiDifficulty difficulty, RoomService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, hostId) ? Results.Ok(await service.AddAiAsync(roomId, hostId, difficulty)) : Results.Forbid());
rooms.MapPost("/{roomId:guid}/chat/{senderId:guid}", async (Guid roomId, Guid senderId, ChatRequest request, RoomService service, ClaimsPrincipal user) =>
{
    if (!OwnsOrIsAdmin(user, senderId)) return Results.Forbid();
    await service.PostChatAsync(roomId, senderId, request.Text);
    return Results.Ok();
}).RequireRateLimiting("room-chat");
rooms.MapPost("/{roomId:guid}/start/{hostId:guid}", async (Guid roomId, Guid hostId, RoomService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, hostId) ? Results.Ok(await service.StartAsync(roomId, hostId)) : Results.Forbid());
rooms.MapDelete("/{roomId:guid}/{hostId:guid}", async (Guid roomId, Guid hostId, RoomService service, ClaimsPrincipal user) =>
{
    if (!OwnsOrIsAdmin(user, hostId)) return Results.Forbid();
    await service.DeleteAsync(roomId, hostId);
    return Results.NoContent();
});

var social = app.MapGroup("/api/social").RequireAuthorization();
social.MapGet("/{playerId:guid}/requests", (Guid playerId, SocialService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(service.Requests(playerId)) : Results.Forbid());
social.MapGet("/{playerId:guid}/friends", (Guid playerId, SocialService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(service.Friends(playerId)) : Results.Forbid());
social.MapGet("/{playerId:guid}/invites", (Guid playerId, SocialService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, playerId) ? Results.Ok(service.Invites(playerId)) : Results.Forbid());
social.MapPost("/friend-requests", async (FriendRequestInput request, SocialService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, request.RequesterId) ? Results.Ok(await service.SendRequestAsync(request.RequesterId, request.RecipientId)) : Results.Forbid());
social.MapPost("/friend-requests/{id:guid}/accept/{recipientId:guid}", async (Guid id, Guid recipientId, SocialService service, ClaimsPrincipal user) =>
{
    if (!OwnsOrIsAdmin(user, recipientId)) return Results.Forbid();
    await service.AcceptRequestAsync(id, recipientId);
    return Results.Ok();
});
social.MapPost("/room-invites", async (RoomInviteInput request, SocialService service, ClaimsPrincipal user) =>
    OwnsOrIsAdmin(user, request.SenderId) ? Results.Ok(await service.InviteToRoomAsync(request.SenderId, request.RecipientId, request.RoomId)) : Results.Forbid());

var analytics = app.MapGroup("/api/analytics").RequireAuthorization();
analytics.MapGet("/kpis", (KpiDictionaryService dictionary, PlayerService players, ClaimsPrincipal user) =>
    Results.Ok(dictionary.GetAvailable(players.Get(CurrentPlayerId(user)))));
analytics.MapPost("/plans/validate", (AnalyticsPlanValidationRequest request, KpiDictionaryService dictionary, PlayerService players, ClaimsPrincipal user) =>
{
    var result = dictionary.Validate(players.Get(CurrentPlayerId(user)), request);
    return result.Allowed ? Results.Ok(result) : Results.BadRequest(result);
});
analytics.MapGet("/copilot/revenue", (string? fromMonth, string? toMonth, AnalyticsCopilotService service, PlayerService players, ClaimsPrincipal user) =>
    Results.Ok(service.GetRevenueDashboard(players.Get(CurrentPlayerId(user)), fromMonth: fromMonth, toMonth: toMonth)));
analytics.MapPost("/copilot/revenue/refresh", (string? fromMonth, string? toMonth, AnalyticsCopilotService service, PlayerService players, ClaimsPrincipal user) =>
    Results.Ok(service.GetRevenueDashboard(players.Get(CurrentPlayerId(user)), forceRefresh: true, fromMonth: fromMonth, toMonth: toMonth)));
analytics.MapPost("/copilot/questions", async (AnalyticsCopilotQuestionRequest request, AnalyticsConversationService service, PlayerService players, ClaimsPrincipal user, CancellationToken cancellationToken) =>
    Results.Ok(await service.AskAsync(players.Get(CurrentPlayerId(user)), request.Question, cancellationToken)));
analytics.MapGet("/site-activity", async (string? month, SiteActivityService service, PlayerService players, ClaimsPrincipal user, CancellationToken cancellationToken) =>
    Results.Ok(await service.GetMonthAsync(players.Get(CurrentPlayerId(user)), month, cancellationToken)));

var admin = app.MapGroup("/api/admin").RequireAuthorization("AdminOnly");
admin.MapGet("/users", (PlayerService service) => service.GetAll());
admin.MapGet("/dashboard", (AdminDashboardService service) => service.GetStats());
admin.MapGet("/suspicious-matches", (AdminDashboardService service) => service.GetSuspiciousMatches());
admin.MapGet("/ai-analytics", (AdminDashboardService service) => service.GetAiAnalytics());
admin.MapGet("/membership/revenue", async (MembershipRevenueService service) => await service.GetSummaryAsync());
admin.MapGet("/fair-play-flags", async (FairPlayScannerService service) => await service.ScanAsync());
admin.MapGet("/users/search", (string? search, string? role, string? status, string? premium, PlayerService service) =>
    service.Search(new AdminUserQuery(search, role, status, premium)));
admin.MapPatch("/users/{id:guid}", async (Guid id, AdminPlayerInput request, PlayerService service) =>
    await service.SetAccountStatusAsync(id, request.Active ? AccountStatus.Active : AccountStatus.Inactive, request.Premium));
admin.MapPatch("/users/{id:guid}/role", async (Guid id, AdminRoleInput request, PlayerService service) =>
    Enum.TryParse<PlayerRole>(request.Role, true, out var role)
        ? Results.Ok(await service.SetRoleAsync(id, role))
        : Results.BadRequest(new { message = "Invalid role." }));
admin.MapGet("/games", (MatchService service) => service.List());
admin.MapPost("/games/{id}/abort", async (string id, MatchService service) => await service.AbortAsync(id));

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

static Guid CurrentPlayerId(ClaimsPrincipal user)
{
    var value = user.FindFirstValue(ClaimTypes.NameIdentifier);
    return Guid.TryParse(value, out var playerId)
        ? playerId
        : throw new UnauthorizedAccessException("The authenticated token does not contain a valid player identifier.");
}

static bool OwnsOrIsAdmin(ClaimsPrincipal user, Guid requestedPlayerId) =>
    user.IsInRole("admin") || CurrentPlayerId(user) == requestedPlayerId;

static bool CanAccessMatch(ClaimsPrincipal user, Match match) =>
    user.IsInRole("admin") || match.Players.Any(player => player.PlayerId == CurrentPlayerId(user));

static RateLimitPartition<string> FixedWindow(string key, int limit, TimeSpan window) =>
    RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = limit,
        Window = window,
        QueueLimit = 0,
        AutoReplenishment = true
    });

static string ClientKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
static string UserKey(HttpContext context) => context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ClientKey(context);

static string CreateJwt(PlayerView player, string issuer, string audience, SecurityKey signingKey)
{
    var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);
    var claims = new[]
    {
        new Claim(JwtRegisteredClaimNames.Sub, player.Id.ToString()),
        new Claim(JwtRegisteredClaimNames.UniqueName, player.Username),
        new Claim(ClaimTypes.NameIdentifier, player.Id.ToString()),
        new Claim(ClaimTypes.Name, player.Name),
        new Claim(ClaimTypes.Email, player.Email),
        new Claim(ClaimTypes.Role, player.Role),
        new Claim("tenant_id", player.TenantId.ToString()),
        new Claim("session_version", player.SessionVersion.ToString())
    };
    var token = new JwtSecurityToken(
        issuer: issuer,
        audience: audience,
        claims: claims,
        expires: DateTime.UtcNow.AddHours(8),
        signingCredentials: credentials);
    return new JwtSecurityTokenHandler().WriteToken(token);
}

public sealed record ChangePasswordRequest(Guid PlayerId, string CurrentPassword, string NewPassword);
public sealed record ChatRequest(string Text);
public sealed record FriendRequestInput(Guid RequesterId, Guid RecipientId);
public sealed record RoomInviteInput(Guid SenderId, Guid RecipientId, Guid RoomId);
public sealed record AdminPlayerInput(bool Active, bool? Premium);
public sealed record AdminRoleInput(string Role);
