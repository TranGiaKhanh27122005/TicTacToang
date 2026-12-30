using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Services;
using TicTacToang.Domain.Analytics;
using TicTacToang.Domain.Membership;
using TicTacToang.Domain.Matches;
using TicTacToang.Domain.Players;
using TicTacToang.Domain.Rooms;
using TicTacToang.Domain.Social;
using TicTacToang.Domain.Tenants;
using TicTacToang.Infrastructure.Security;

namespace TicTacToang.Infrastructure.Persistence;

public sealed class SqliteApplicationStore : IApplicationStore
{
    private const int LegacyStateId = 1;
    private const int AnalyticsMoveTarget = 10_000;
    private const int BusinessAnalyticsAccountTarget = 5_000;
    private const int BusinessAnalyticsPremiumTarget = 2_575;
    private const string BusinessAnalyticsUsernamePrefix = "analytics-player-";
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;
    private readonly bool _seedDemoData;
    private readonly bool _seedBusinessAnalyticsData;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    public List<Player> Players { get; private set; } = [];
    public List<Tenant> Tenants { get; private set; } = [];
    public List<Match> Matches { get; private set; } = [];
    public List<GameRoom> Rooms { get; private set; } = [];
    public List<FriendRequest> FriendRequests { get; private set; } = [];
    public List<Friendship> Friendships { get; private set; } = [];
    public List<RoomInvite> RoomInvites { get; private set; } = [];
    public List<AiAnalysisAudit> AiAnalysisAudits { get; private set; } = [];
    public List<MembershipTransaction> MembershipTransactions { get; private set; } = [];

    public SqliteApplicationStore(
        IDbContextFactory<ApplicationDbContext> contextFactory,
        bool seedDemoData,
        bool seedBusinessAnalyticsData = false)
    {
        _contextFactory = contextFactory;
        _seedDemoData = seedDemoData;
        _seedBusinessAnalyticsData = seedBusinessAnalyticsData;
        LoadOrSeedAsync().GetAwaiter().GetResult();
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await context.Database.EnsureCreatedAsync(cancellationToken);
            await EnsureSchemaAsync(context, cancellationToken);

            context.Players.RemoveRange(context.Players);
            context.Tenants.RemoveRange(context.Tenants);
            context.Matches.RemoveRange(context.Matches);
            context.Rooms.RemoveRange(context.Rooms);
            context.FriendRequests.RemoveRange(context.FriendRequests);
            context.Friendships.RemoveRange(context.Friendships);
            context.RoomInvites.RemoveRange(context.RoomInvites);
            context.AiAnalysisAudits.RemoveRange(context.AiAnalysisAudits);
            context.MembershipTransactions.RemoveRange(context.MembershipTransactions);

            context.Players.AddRange(Players.Select(ToRecord));
            context.Tenants.AddRange(Tenants.Select(ToRecord));
            context.Matches.AddRange(Matches.Select(ToRecord));
            context.Rooms.AddRange(Rooms.Select(ToRecord));
            context.FriendRequests.AddRange(FriendRequests.Select(ToRecord));
            context.Friendships.AddRange(Friendships.Select(ToRecord));
            context.RoomInvites.AddRange(RoomInvites.Select(ToRecord));
            context.AiAnalysisAudits.AddRange(AiAnalysisAudits.Select(ToRecord));
            context.MembershipTransactions.AddRange(MembershipTransactions.Select(ToRecord));

            await context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LoadOrSeedAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            await context.Database.EnsureCreatedAsync();
            await EnsureSchemaAsync(context);

            if (await context.Players.AnyAsync())
            {
                Players = await ReadPayloads<PlayerRecord, Player>(context.Players, record => record.Payload);
                Tenants = await ReadPayloads<TenantRecord, Tenant>(context.Tenants, record => record.Payload);
                Matches = await ReadPayloads<MatchRecord, Match>(context.Matches, record => record.Payload);
                Rooms = await ReadPayloads<GameRoomRecord, GameRoom>(context.Rooms, record => record.Payload);
                FriendRequests = await ReadPayloads<FriendRequestRecord, FriendRequest>(context.FriendRequests, record => record.Payload);
                Friendships = await ReadPayloads<FriendshipRecord, Friendship>(context.Friendships, record => record.Payload);
                RoomInvites = await ReadPayloads<RoomInviteRecord, RoomInvite>(context.RoomInvites, record => record.Payload);
                AiAnalysisAudits = await ReadPayloads<AiAnalysisAuditRecord, AiAnalysisAudit>(context.AiAnalysisAudits, record => record.Payload);
                MembershipTransactions = await ReadPayloads<MembershipTransactionRecord, MembershipTransaction>(context.MembershipTransactions, record => record.Payload);
                var changed = false;
                if (_seedDemoData)
                {
                    changed |= EnsureDemoData();
                }
                if (_seedBusinessAnalyticsData)
                {
                    changed |= EnsureBusinessAnalyticsAccounts();
                    changed |= RebalanceMembershipTransactionsForAnalytics();
                }
                changed |= EnsureTenantData();

                if (changed)
                {
                    context.Players.RemoveRange(context.Players);
                    context.Tenants.RemoveRange(context.Tenants);
                    context.Matches.RemoveRange(context.Matches);
                    context.Rooms.RemoveRange(context.Rooms);
                    context.FriendRequests.RemoveRange(context.FriendRequests);
                    context.Friendships.RemoveRange(context.Friendships);
                    context.RoomInvites.RemoveRange(context.RoomInvites);
                    context.AiAnalysisAudits.RemoveRange(context.AiAnalysisAudits);
                    context.MembershipTransactions.RemoveRange(context.MembershipTransactions);
                    await context.SaveChangesAsync();
                    await SaveCurrentStateAsync(context);
                }
                return;
            }

            var legacy = await context.ApplicationStates.AsNoTracking()
                .FirstOrDefaultAsync(state => state.Id == LegacyStateId);
            if (legacy is not null && !string.IsNullOrWhiteSpace(legacy.Payload))
            {
                var loaded = JsonSerializer.Deserialize<StoreState>(legacy.Payload, _options);
                if (loaded is not null)
                {
                    Apply(loaded);
                    await SaveCurrentStateAsync(context);
                    return;
                }
            }

            if (_seedDemoData)
            {
                Seed();
                EnsureDemoData();
            }
            EnsureTenantData();
            if (_seedBusinessAnalyticsData)
            {
                EnsureBusinessAnalyticsAccounts();
                RebalanceMembershipTransactionsForAnalytics();
            }
            await SaveCurrentStateAsync(context);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SaveCurrentStateAsync(ApplicationDbContext context)
    {
        context.Players.AddRange(Players.Select(ToRecord));
        context.Tenants.AddRange(Tenants.Select(ToRecord));
        context.Matches.AddRange(Matches.Select(ToRecord));
        context.Rooms.AddRange(Rooms.Select(ToRecord));
        context.FriendRequests.AddRange(FriendRequests.Select(ToRecord));
        context.Friendships.AddRange(Friendships.Select(ToRecord));
        context.RoomInvites.AddRange(RoomInvites.Select(ToRecord));
        context.AiAnalysisAudits.AddRange(AiAnalysisAudits.Select(ToRecord));
        context.MembershipTransactions.AddRange(MembershipTransactions.Select(ToRecord));
        await context.SaveChangesAsync();
    }

    private static async Task EnsureSchemaAsync(ApplicationDbContext context, CancellationToken cancellationToken = default)
    {
        if ((context.Database.ProviderName ?? "").Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await EnsurePostgresSchemaAsync(context, cancellationToken);
            return;
        }

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Tenants" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Tenants" PRIMARY KEY,
                "Code" TEXT NOT NULL,
                "Name" TEXT NOT NULL,
                "IsActive" INTEGER NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Tenants_Code" ON "Tenants" ("Code");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Players" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Players" PRIMARY KEY,
                "Name" TEXT NOT NULL,
                "Username" TEXT NOT NULL,
                "Email" TEXT NOT NULL,
                "Country" TEXT NOT NULL,
                "TenantId" TEXT NULL,
                "Role" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "IsPremium" INTEGER NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "LastLoginAt" TEXT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await EnsureSqlitePlayerTenantColumnAsync(context, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Players_Username" ON "Players" ("Username");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Players_Email" ON "Players" ("Email");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Players_TenantId" ON "Players" ("TenantId");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Matches" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Matches" PRIMARY KEY,
                "Mode" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "BoardSize" INTEGER NOT NULL,
                "MoveCount" INTEGER NOT NULL,
                "PlayerXId" TEXT NULL,
                "PlayerOId" TEXT NULL,
                "StartedAt" TEXT NOT NULL,
                "CompletedAt" TEXT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Matches_StartedAt" ON "Matches" ("StartedAt");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Rooms" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Rooms" PRIMARY KEY,
                "RoomCode" INTEGER NOT NULL,
                "Name" TEXT NOT NULL,
                "HostId" TEXT NOT NULL,
                "Capacity" INTEGER NOT NULL,
                "Status" TEXT NOT NULL,
                "MemberCount" INTEGER NOT NULL,
                "BoardSize" INTEGER NOT NULL,
                "BoardStyle" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Rooms_RoomCode" ON "Rooms" ("RoomCode");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "FriendRequests" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_FriendRequests" PRIMARY KEY,
                "RequesterId" TEXT NOT NULL,
                "RecipientId" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_FriendRequests_RecipientId" ON "FriendRequests" ("RecipientId");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Friendships" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Friendships" PRIMARY KEY,
                "UserA" TEXT NOT NULL,
                "UserB" TEXT NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Friendships_UserA" ON "Friendships" ("UserA");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Friendships_UserB" ON "Friendships" ("UserB");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "RoomInvites" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_RoomInvites" PRIMARY KEY,
                "SenderId" TEXT NOT NULL,
                "RecipientId" TEXT NOT NULL,
                "RoomId" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_RoomInvites_RecipientId" ON "RoomInvites" ("RecipientId");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "AiAnalysisAudits" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_AiAnalysisAudits" PRIMARY KEY,
                "MatchId" TEXT NOT NULL,
                "RequestedBy" TEXT NOT NULL,
                "MoveNumber" INTEGER NOT NULL,
                "BoardHash" TEXT NOT NULL,
                "Provider" TEXT NOT NULL,
                "Model" TEXT NOT NULL,
                "RecommendedMove" TEXT NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_AiAnalysisAudits_MatchId" ON "AiAnalysisAudits" ("MatchId");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_AiAnalysisAudits_RequestedBy" ON "AiAnalysisAudits" ("RequestedBy");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "MembershipTransactions" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_MembershipTransactions" PRIMARY KEY,
                "PlayerId" TEXT NOT NULL,
                "AmountUsd" TEXT NOT NULL,
                "Kind" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "Provider" TEXT NOT NULL,
                "OccurredAt" TEXT NOT NULL,
                "Reference" TEXT NOT NULL,
                "Payload" TEXT NOT NULL
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_MembershipTransactions_PlayerId" ON "MembershipTransactions" ("PlayerId");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_MembershipTransactions_OccurredAt" ON "MembershipTransactions" ("OccurredAt");""", cancellationToken);
    }

    private static async Task EnsureSqlitePlayerTenantColumnAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var connection = context.Database.GetDbConnection();
        var openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(cancellationToken);

        try
        {
            var hasTenantId = false;
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA table_info(\"Players\");";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (reader.GetString(1).Equals("TenantId", StringComparison.OrdinalIgnoreCase))
                    {
                        hasTenantId = true;
                        break;
                    }
                }
            }

            if (!hasTenantId)
            {
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE \"Players\" ADD COLUMN \"TenantId\" TEXT NULL;", cancellationToken);
            }
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }

    private static async Task EnsurePostgresSchemaAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "ApplicationStates" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY,
                "Payload" text NOT NULL,
                "UpdatedAt" timestamp with time zone NOT NULL,
                CONSTRAINT "PK_ApplicationStates" PRIMARY KEY ("Id")
            );
            """, cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Tenants" (
                "Id" uuid NOT NULL,
                "Code" text NOT NULL,
                "Name" text NOT NULL,
                "IsActive" boolean NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_Tenants" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Tenants_Code" ON "Tenants" ("Code");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Players" (
                "Id" uuid NOT NULL,
                "Name" text NOT NULL,
                "Username" text NOT NULL,
                "Email" text NOT NULL,
                "Country" text NOT NULL,
                "TenantId" uuid NULL,
                "Role" text NOT NULL,
                "Status" text NOT NULL,
                "IsPremium" boolean NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "LastLoginAt" timestamp with time zone NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_Players" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""ALTER TABLE "Players" ADD COLUMN IF NOT EXISTS "TenantId" uuid NULL;""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Players_Username" ON "Players" ("Username");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Players_Email" ON "Players" ("Email");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Players_TenantId" ON "Players" ("TenantId");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Matches" (
                "Id" text NOT NULL,
                "Mode" text NOT NULL,
                "Status" text NOT NULL,
                "BoardSize" integer NOT NULL,
                "MoveCount" integer NOT NULL,
                "PlayerXId" uuid NULL,
                "PlayerOId" uuid NULL,
                "StartedAt" timestamp with time zone NOT NULL,
                "CompletedAt" timestamp with time zone NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_Matches" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Matches_StartedAt" ON "Matches" ("StartedAt");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Rooms" (
                "Id" uuid NOT NULL,
                "RoomCode" integer NOT NULL,
                "Name" text NOT NULL,
                "HostId" uuid NOT NULL,
                "Capacity" integer NOT NULL,
                "Status" text NOT NULL,
                "MemberCount" integer NOT NULL,
                "BoardSize" integer NOT NULL,
                "BoardStyle" text NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_Rooms" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Rooms_RoomCode" ON "Rooms" ("RoomCode");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "FriendRequests" (
                "Id" uuid NOT NULL,
                "RequesterId" uuid NOT NULL,
                "RecipientId" uuid NOT NULL,
                "Status" text NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_FriendRequests" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_FriendRequests_RecipientId" ON "FriendRequests" ("RecipientId");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "Friendships" (
                "Id" text NOT NULL,
                "UserA" uuid NOT NULL,
                "UserB" uuid NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_Friendships" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Friendships_UserA" ON "Friendships" ("UserA");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Friendships_UserB" ON "Friendships" ("UserB");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "RoomInvites" (
                "Id" uuid NOT NULL,
                "SenderId" uuid NOT NULL,
                "RecipientId" uuid NOT NULL,
                "RoomId" uuid NOT NULL,
                "Status" text NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_RoomInvites" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_RoomInvites_RecipientId" ON "RoomInvites" ("RecipientId");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "AiAnalysisAudits" (
                "Id" uuid NOT NULL,
                "MatchId" text NOT NULL,
                "RequestedBy" uuid NOT NULL,
                "MoveNumber" integer NOT NULL,
                "BoardHash" text NOT NULL,
                "Provider" text NOT NULL,
                "Model" text NOT NULL,
                "RecommendedMove" text NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_AiAnalysisAudits" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_AiAnalysisAudits_MatchId" ON "AiAnalysisAudits" ("MatchId");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_AiAnalysisAudits_RequestedBy" ON "AiAnalysisAudits" ("RequestedBy");""", cancellationToken);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "MembershipTransactions" (
                "Id" uuid NOT NULL,
                "PlayerId" uuid NOT NULL,
                "AmountUsd" numeric NOT NULL,
                "Kind" text NOT NULL,
                "Status" text NOT NULL,
                "Provider" text NOT NULL,
                "OccurredAt" timestamp with time zone NOT NULL,
                "Reference" text NOT NULL,
                "Payload" text NOT NULL,
                CONSTRAINT "PK_MembershipTransactions" PRIMARY KEY ("Id")
            );
            """, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_MembershipTransactions_PlayerId" ON "MembershipTransactions" ("PlayerId");""", cancellationToken);
        await context.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_MembershipTransactions_OccurredAt" ON "MembershipTransactions" ("OccurredAt");""", cancellationToken);
    }

    private async Task<List<TModel>> ReadPayloads<TRecord, TModel>(
        DbSet<TRecord> set,
        Func<TRecord, string> payload)
        where TRecord : class
    {
        var records = await set.AsNoTracking().ToListAsync();
        return records
            .Select(record => JsonSerializer.Deserialize<TModel>(payload(record), _options))
            .OfType<TModel>()
            .ToList();
    }

    private PlayerRecord ToRecord(Player player) => new()
    {
        Id = player.Id,
        Name = player.Name,
        Username = player.Username,
        Email = player.Email,
        Country = player.Country,
        TenantId = player.TenantId,
        Role = player.Role.ToString(),
        Status = player.Status.ToString(),
        IsPremium = player.HasPremiumAccess(DateTimeOffset.UtcNow),
        CreatedAt = player.CreatedAt,
        LastLoginAt = player.LastLoginAt,
        Payload = JsonSerializer.Serialize(player, _options)
    };

    private TenantRecord ToRecord(Tenant tenant) => new()
    {
        Id = tenant.Id,
        Code = tenant.Code,
        Name = tenant.Name,
        IsActive = tenant.IsActive,
        CreatedAt = tenant.CreatedAt,
        Payload = JsonSerializer.Serialize(tenant, _options)
    };

    private MatchRecord ToRecord(Match match) => new()
    {
        Id = match.Id,
        Mode = match.Mode.ToString(),
        Status = match.Status.ToString(),
        BoardSize = match.BoardSize,
        MoveCount = match.Moves.Count,
        PlayerXId = match.PlayerX.PlayerId,
        PlayerOId = match.PlayerO.PlayerId,
        StartedAt = match.StartedAt,
        CompletedAt = match.CompletedAt,
        Payload = JsonSerializer.Serialize(match, _options)
    };

    private GameRoomRecord ToRecord(GameRoom room) => new()
    {
        Id = room.Id,
        RoomCode = room.RoomCode,
        Name = room.Name,
        HostId = room.HostId,
        Capacity = room.Capacity,
        Status = room.Status.ToString(),
        MemberCount = room.Members.Count,
        BoardSize = room.Settings.BoardSize,
        BoardStyle = room.Settings.BoardStyle,
        Payload = JsonSerializer.Serialize(room, _options)
    };

    private FriendRequestRecord ToRecord(FriendRequest request) => new()
    {
        Id = request.Id,
        RequesterId = request.RequesterId,
        RecipientId = request.RecipientId,
        Status = request.Status.ToString(),
        CreatedAt = request.CreatedAt,
        Payload = JsonSerializer.Serialize(request, _options)
    };

    private FriendshipRecord ToRecord(Friendship friendship)
    {
        var pair = new[] { friendship.UserA, friendship.UserB }.OrderBy(id => id).ToArray();
        return new FriendshipRecord
        {
            Id = $"{pair[0]:N}-{pair[1]:N}",
            UserA = pair[0],
            UserB = pair[1],
            CreatedAt = friendship.CreatedAt,
            Payload = JsonSerializer.Serialize(friendship, _options)
        };
    }

    private RoomInviteRecord ToRecord(RoomInvite invite) => new()
    {
        Id = invite.Id,
        SenderId = invite.SenderId,
        RecipientId = invite.RecipientId,
        RoomId = invite.RoomId,
        Status = invite.Status.ToString(),
        CreatedAt = invite.CreatedAt,
        Payload = JsonSerializer.Serialize(invite, _options)
    };

    private AiAnalysisAuditRecord ToRecord(AiAnalysisAudit audit) => new()
    {
        Id = audit.Id,
        MatchId = audit.MatchId,
        RequestedBy = audit.RequestedBy,
        MoveNumber = audit.MoveNumber,
        BoardHash = audit.BoardHash,
        Provider = audit.Provider,
        Model = audit.Model,
        RecommendedMove = audit.RecommendedMove,
        CreatedAt = audit.CreatedAt,
        Payload = JsonSerializer.Serialize(audit, _options)
    };

    private MembershipTransactionRecord ToRecord(MembershipTransaction transaction) => new()
    {
        Id = transaction.Id,
        PlayerId = transaction.PlayerId,
        AmountUsd = transaction.AmountUsd,
        Kind = transaction.Kind.ToString(),
        Status = transaction.Status.ToString(),
        Provider = transaction.Provider,
        OccurredAt = transaction.OccurredAt,
        Reference = transaction.Reference,
        Payload = JsonSerializer.Serialize(transaction, _options)
    };

    private void Seed()
    {
        var passwords = new Pbkdf2PasswordService();
        var admin = new Player
        {
            Name = "Admin",
            Username = "admin",
            Email = "admin@tictactoang.com",
            Country = "Vietnam",
            PasswordHash = passwords.Hash("Admin@1234"),
            Role = PlayerRole.Admin
        };
        var playerA = new Player
        {
            Name = "Player A",
            Username = "playera",
            Email = "playera@tictactoang.com",
            Country = "Vietnam",
            PasswordHash = passwords.Hash("PlayerA@123")
        };
        playerA.ActivatePremium(DateTimeOffset.UtcNow.AddMonths(1));
        var playerB = new Player
        {
            Name = "Player B",
            Username = "playerb",
            Email = "playerb@tictactoang.com",
            Country = "Vietnam",
            PasswordHash = passwords.Hash("PlayerB@123")
        };

        Players.AddRange([admin, playerA, playerB]);
    }

    private bool EnsureTenantData()
    {
        var changed = false;
        foreach (var defaultTenant in TenantCatalog.DefaultTenants)
        {
            if (Tenants.Any(tenant => tenant.Id == defaultTenant.Id)) continue;
            Tenants.Add(defaultTenant);
            changed = true;
        }

        var validTenantIds = Tenants.Where(tenant => tenant.IsActive).Select(tenant => tenant.Id).ToHashSet();
        foreach (var player in Players)
        {
            if (player.TenantId != Guid.Empty && validTenantIds.Contains(player.TenantId)) continue;
            player.TenantId = TenantCatalog.ResolveForCountry(player.Country);
            changed = true;
        }

        return changed;
    }

    private bool EnsureDemoData()
    {
        var changed = false;
        var passwords = new Pbkdf2PasswordService();

        changed |= AddDemoPlayer("Mina Tran", "minat", "mina@tictactoang.com", "Vietnam", true, AccountStatus.Active, PlayerRole.Player, passwords);
        changed |= AddDemoPlayer("Noah Lee", "noahl", "noah@tictactoang.com", "Singapore", false, AccountStatus.Active, PlayerRole.Player, passwords);
        changed |= AddDemoPlayer("Ava Chen", "avac", "ava@tictactoang.com", "Taiwan", true, AccountStatus.Active, PlayerRole.Moderator, passwords);
        changed |= AddDemoPlayer("Liam Pham", "liamp", "liam@tictactoang.com", "Vietnam", false, AccountStatus.Inactive, PlayerRole.Player, passwords);
        changed |= AddDemoPlayer("Sora Kim", "sorak", "sora@tictactoang.com", "South Korea", false, AccountStatus.Active, PlayerRole.Player, passwords);
        changed |= AddDemoPlayer("Kai Nguyen", "kaing", "kai@tictactoang.com", "Vietnam", true, AccountStatus.Active, PlayerRole.Player, passwords);
        changed |= AddDemoPlayer("Ngoc Nguyen", "manager-vn", "manager.vn@tictactoang.com", "Vietnam", true, AccountStatus.Active, PlayerRole.Manager, passwords);
        changed |= AddDemoPlayer("Phuc Le", "analyst-vn", "analyst.vn@tictactoang.com", "Vietnam", false, AccountStatus.Active, PlayerRole.Analyst, passwords);
        changed |= AddDemoPlayer("Nadia Tan", "manager-sg", "manager.sg@tictactoang.com", "Singapore", true, AccountStatus.Active, PlayerRole.Manager, passwords);
        changed |= AddDemoPlayer("Ethan Lim", "analyst-sg", "analyst.sg@tictactoang.com", "Singapore", false, AccountStatus.Active, PlayerRole.Analyst, passwords);

        if (Matches.Count == 0)
        {
            AddDemoMatches();
            changed = true;
        }

        if (!HasFairPlayDemoMatches())
        {
            AddDemoFairPlayMatches();
            changed = true;
        }

        if (EnsureHardBotDemoMatches())
        {
            changed = true;
        }

        if (EnsureAnalyticsDrawMatches())
        {
            changed = true;
        }

        if (Rooms.Count == 0)
        {
            AddDemoRooms();
            changed = true;
        }

        if (Friendships.Count == 0 || FriendRequests.Count == 0 || RoomInvites.Count == 0)
        {
            AddDemoSocialData();
            changed = true;
        }

        if (MembershipTransactions.Count == 0)
        {
            AddDemoMembershipTransactions();
            changed = true;
        }

        return changed;
    }

    private bool AddDemoPlayer(
        string name,
        string username,
        string email,
        string country,
        bool premium,
        AccountStatus status,
        PlayerRole role,
        Pbkdf2PasswordService passwords)
    {
        if (Players.Any(player => player.Username.Equals(username, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var player = new Player
        {
            Name = name,
            Username = username,
            Email = email,
            Country = country,
            PasswordHash = passwords.Hash("Demo@1234"),
            Role = role,
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-Random.Shared.Next(3, 45)),
            LastLoginAt = DateTimeOffset.UtcNow.AddHours(-Random.Shared.Next(1, 120)),
            LastSeenAt = DateTimeOffset.UtcNow.AddMinutes(-Random.Shared.Next(10, 600))
        };

        if (premium)
        {
            player.ActivatePremium(DateTimeOffset.UtcNow.AddMonths(1));
        }

        Players.Add(player);
        return true;
    }

    private void AddDemoMatches()
    {
        var playerA = FindPlayer("playera");
        var playerB = FindPlayer("playerb");
        var mina = FindPlayer("minat");
        var noah = FindPlayer("noahl");
        var ava = FindPlayer("avac");
        var kai = FindPlayer("kaing");

        var classicWin = Match.Create(
            GameMode.Multiplayer,
            15,
            240,
            new MatchPlayer(playerA.Id, playerA.Name, Marker.X, playerA.Avatar),
            new MatchPlayer(mina.Id, mina.Name, Marker.O, mina.Avatar));
        PlaySequence(classicWin, playerA.Id, mina.Id, [(0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2), (0, 3), (1, 3), (0, 4)]);

        var aiWin = Match.Create(
            GameMode.SinglePlayer,
            10,
            360,
            new MatchPlayer(noah.Id, noah.Name, Marker.X, noah.Avatar),
            new MatchPlayer(null, "AI (Medium)", Marker.O, "", true, AiDifficulty.Medium));
        PlaySequence(aiWin, noah.Id, null, [(4, 4), (0, 0), (5, 4), (0, 1), (6, 4), (0, 2), (7, 4), (0, 3), (8, 4)]);

        var activeMatch = Match.Create(
            GameMode.Multiplayer,
            15,
            600,
            new MatchPlayer(ava.Id, ava.Name, Marker.X, ava.Avatar),
            new MatchPlayer(kai.Id, kai.Name, Marker.O, kai.Avatar));
        PlaySequence(activeMatch, ava.Id, kai.Id, [(7, 7), (7, 8), (8, 8), (8, 9), (9, 9), (9, 10)]);

        var waitingMatch = Match.Create(
            GameMode.Multiplayer,
            10,
            480,
            new MatchPlayer(kai.Id, kai.Name, Marker.X, kai.Avatar),
            new MatchPlayer(null, "Waiting Player", Marker.O));

        var abandonedMatch = Match.Create(
            GameMode.Multiplayer,
            10,
            240,
            new MatchPlayer(playerB.Id, playerB.Name, Marker.X, playerB.Avatar),
            new MatchPlayer(noah.Id, noah.Name, Marker.O, noah.Avatar));
        PlaySequence(abandonedMatch, playerB.Id, noah.Id, [(2, 2), (2, 3), (3, 3)]);
        abandonedMatch.Abort();

        Matches.AddRange([classicWin, aiWin, activeMatch, waitingMatch, abandonedMatch]);
    }

    private void AddDemoMembershipTransactions()
    {
        var members = Players.Where(player => player.Status == AccountStatus.Active).ToList();
        var now = DateTimeOffset.UtcNow;
        for (var monthOffset = 5; monthOffset >= 0; monthOffset--)
        {
            var month = new DateTimeOffset(now.Year, now.Month, 1, 12, 0, 0, TimeSpan.Zero).AddMonths(-monthOffset);
            var payments = 2 + ((5 - monthOffset) % 3);
            for (var index = 0; index < payments; index++)
            {
                var player = members[index % members.Count];
                MembershipTransactions.Add(new MembershipTransaction(
                    Guid.NewGuid(), player.Id, 4.99m, MembershipTransactionKind.Payment, MembershipTransactionStatus.Succeeded,
                    "Sandbox PayPal", month.AddDays(index + 2), $"seed-payment-{monthOffset}-{index}"));
            }

            if (monthOffset is 3 or 1)
            {
                var player = members[monthOffset % members.Count];
                MembershipTransactions.Add(new MembershipTransaction(
                    Guid.NewGuid(), player.Id, 4.99m, MembershipTransactionKind.Refund, MembershipTransactionStatus.Refunded,
                    "Sandbox PayPal", month.AddDays(18), $"seed-refund-{monthOffset}"));
            }
        }
    }

    private bool EnsureBusinessAnalyticsAccounts()
    {
        var existingAccounts = Players
            .Where(player => player.Username.StartsWith(BusinessAnalyticsUsernamePrefix, StringComparison.OrdinalIgnoreCase))
            .Select(player => player.Username)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (existingAccounts.Count >= BusinessAnalyticsAccountTarget)
        {
            return false;
        }

        var premiumAccountNumbers = PremiumAccountNumbers();
        var passwordHash = new Pbkdf2PasswordService().Hash("Demo@1234");
        var countries = new[] { "Vietnam", "Singapore", "Thailand", "Malaysia", "Indonesia", "Philippines" };
        var now = DateTimeOffset.UtcNow;
        var changed = false;

        for (var number = 1; number <= BusinessAnalyticsAccountTarget; number++)
        {
            var username = $"{BusinessAnalyticsUsernamePrefix}{number:D5}";
            if (existingAccounts.Contains(username)) continue;

            var random = new Random(20_261_217 + number);
            var premiumMonths = random.Next(1, 6);
            var firstPurchase = now.AddMonths(-premiumMonths).AddDays(-random.Next(0, 15));
            var createdAt = firstPurchase.AddDays(-random.Next(7, 366));
            var lastLogin = now.AddDays(-random.Next(0, 90)).AddMinutes(-random.Next(0, 1_440));
            if (lastLogin < createdAt) lastLogin = createdAt.AddDays(1);
            var lastSeen = now.AddDays(-random.Next(0, 14)).AddMinutes(-random.Next(0, 1_440));
            if (lastSeen < createdAt) lastSeen = createdAt.AddDays(1);
            var player = new Player
            {
                Name = $"Analytics Player {number:D5}",
                Username = username,
                Email = $"{username}@demo.tictactoang.local",
                Country = countries[random.Next(countries.Length)],
                PasswordHash = passwordHash,
                Status = AccountStatus.Active,
                CreatedAt = createdAt,
                LastLoginAt = lastLogin,
                LastSeenAt = lastSeen
            };
            Players.Add(player);

            if (premiumAccountNumbers.Contains(number))
            {
                var paymentDate = firstPurchase;
                var cycle = 1;
                while (paymentDate <= now)
                {
                    MembershipTransactions.Add(new MembershipTransaction(
                        Guid.NewGuid(),
                        player.Id,
                        4.99m,
                        MembershipTransactionKind.Payment,
                        MembershipTransactionStatus.Succeeded,
                        "Synthetic analytics seed",
                        paymentDate,
                        $"analytics-premium-{number:D5}-{cycle:D2}"));
                    paymentDate = paymentDate.AddMonths(1);
                    cycle++;
                }

                // The next monthly renewal is in the future, so each seeded purchaser is premium today.
                player.ActivatePremium(paymentDate);
            }

            changed = true;
        }

        return changed;
    }

    private static HashSet<int> PremiumAccountNumbers()
    {
        var accountNumbers = Enumerable.Range(1, BusinessAnalyticsAccountTarget).ToArray();
        var random = new Random(20_261_217);
        for (var index = accountNumbers.Length - 1; index > 0; index--)
        {
            var swapIndex = random.Next(index + 1);
            (accountNumbers[index], accountNumbers[swapIndex]) = (accountNumbers[swapIndex], accountNumbers[index]);
        }

        return accountNumbers.Take(BusinessAnalyticsPremiumTarget).ToHashSet();
    }

    private bool RebalanceMembershipTransactionsForAnalytics()
    {
        var now = DateTimeOffset.UtcNow;
        var updatedDates = new Dictionary<Guid, DateTimeOffset>();
        RebalanceTransactionGroup(MembershipTransactionKind.Payment, 20_261_220, now, updatedDates);
        RebalanceTransactionGroup(MembershipTransactionKind.Refund, 20_261_221, now, updatedDates);

        var changed = false;
        for (var index = 0; index < MembershipTransactions.Count; index++)
        {
            var transaction = MembershipTransactions[index];
            if (!updatedDates.TryGetValue(transaction.Id, out var occurredAt) || transaction.OccurredAt == occurredAt) continue;
            MembershipTransactions[index] = transaction with { OccurredAt = occurredAt };
            changed = true;
        }

        return changed;
    }

    private void RebalanceTransactionGroup(
        MembershipTransactionKind kind,
        int seed,
        DateTimeOffset now,
        IDictionary<Guid, DateTimeOffset> updatedDates)
    {
        var transactions = MembershipTransactions
            .Where(transaction => transaction.Kind == kind)
            .OrderBy(transaction => transaction.Reference, StringComparer.Ordinal)
            .ThenBy(transaction => transaction.Id)
            .ToList();
        if (transactions.Count == 0) return;

        const int totalWeight = 78; // 1 + 2 + ... + 12
        var transactionIndex = 0;
        var cumulativeWeight = 0;
        for (var month = 1; month <= 12; month++)
        {
            cumulativeWeight += month;
            var throughMonth = transactions.Count * cumulativeWeight / totalWeight;
            var count = throughMonth - transactionIndex;
            for (var offset = 0; offset < count; offset++)
            {
                var random = new Random(seed + transactionIndex);
                var maxDay = month == now.Month
                    ? Math.Max(1, now.Day - 1)
                    : DateTime.DaysInMonth(now.Year, month);
                updatedDates[transactions[transactionIndex].Id] = new DateTimeOffset(
                    now.Year,
                    month,
                    random.Next(1, maxDay + 1),
                    random.Next(0, 24),
                    random.Next(0, 60),
                    0,
                    TimeSpan.Zero);
                transactionIndex++;
            }
        }
    }

    private bool HasFairPlayDemoMatches()
    {
        var playerA = Players.FirstOrDefault(player => player.Username.Equals("playera", StringComparison.OrdinalIgnoreCase));
        var playerB = Players.FirstOrDefault(player => player.Username.Equals("playerb", StringComparison.OrdinalIgnoreCase));
        return playerA is not null && playerB is not null && Matches.Count(match =>
            match.Status == MatchStatus.Completed && match.PlayerX.PlayerId == playerA.Id && match.PlayerO.PlayerId == playerB.Id) >= 3;
    }

    private void AddDemoFairPlayMatches()
    {
        var playerA = FindPlayer("playera");
        var playerB = FindPlayer("playerb");
        for (var round = 0; round < 3; round++)
        {
            var match = Match.Create(
                GameMode.Multiplayer,
                10,
                240,
                new MatchPlayer(playerA.Id, playerA.Name, Marker.X, playerA.Avatar),
                new MatchPlayer(playerB.Id, playerB.Name, Marker.O, playerB.Avatar));
            PlayFastSequence(match, playerA.Id, playerB.Id, [(0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2), (0, 3), (1, 3), (0, 4)]);
            Matches.Add(match);
        }
    }

    private bool EnsureHardBotDemoMatches()
    {
        const int targetMatches = 10;
        var existing = Matches.Count(match =>
            match.PlayerX.IsAi && match.PlayerX.AiDifficulty == AiDifficulty.Hard &&
            match.PlayerO.IsAi && match.PlayerO.AiDifficulty == AiDifficulty.Hard);
        if (existing >= targetMatches)
        {
            return false;
        }

        var ai = new GomokuAi();
        for (var round = existing + 1; round <= targetMatches; round++)
        {
            var match = Match.Create(
                GameMode.SinglePlayer,
                10,
                240,
                new MatchPlayer(null, $"AI (Hard) Alpha {round}", Marker.X, IsAi: true, AiDifficulty: AiDifficulty.Hard),
                new MatchPlayer(null, $"AI (Hard) Beta {round}", Marker.O, IsAi: true, AiDifficulty: AiDifficulty.Hard));

            while (match.Status == MatchStatus.Active)
            {
                var move = ai.ChooseMove(match, AiDifficulty.Hard);
                match.Play(null, move.Row, move.Column, Random.Shared.Next(4, 16));
            }

            Matches.Add(match);
        }

        return true;
    }

    private bool EnsureAnalyticsDrawMatches()
    {
        var existingMoves = Matches.Sum(match => match.Moves.Count);
        if (existingMoves >= AnalyticsMoveTarget)
        {
            return false;
        }

        var participants = Players
            .Where(player => player.Status == AccountStatus.Active && player.Role != PlayerRole.Admin)
            .ToList();
        if (participants.Count < 2)
        {
            return false;
        }

        var matchesNeeded = (int)Math.Ceiling((AnalyticsMoveTarget - existingMoves) / 100d);
        for (var index = 0; index < matchesNeeded; index++)
        {
            var shuffledPlayers = participants.OrderBy(_ => Random.Shared.Next()).Take(2).ToList();
            var match = Match.Create(
                GameMode.Multiplayer,
                10,
                240,
                new MatchPlayer(shuffledPlayers[0].Id, shuffledPlayers[0].Name, Marker.X, shuffledPlayers[0].Avatar),
                new MatchPlayer(shuffledPlayers[1].Id, shuffledPlayers[1].Name, Marker.O, shuffledPlayers[1].Avatar));

            PlayRandomizedDraw(match, shuffledPlayers[0].Id, shuffledPlayers[1].Id);
            Matches.Add(match);
        }

        return true;
    }

    private static void PlayRandomizedDraw(Match match, Guid playerXId, Guid playerOId)
    {
        var xSquares = new List<(int Row, int Column)>();
        var oSquares = new List<(int Row, int Column)>();
        for (var row = 0; row < match.BoardSize; row++)
        for (var column = 0; column < match.BoardSize; column++)
        {
            // This repeating two-player pattern has no five-in-a-row in any direction.
            var isX = ((row + column / 2) & 1) == 0;
            (isX ? xSquares : oSquares).Add((row, column));
        }

        Shuffle(xSquares);
        Shuffle(oSquares);
        for (var move = 0; move < match.BoardSize * match.BoardSize; move++)
        {
            var isXTurn = move % 2 == 0;
            var square = isXTurn ? xSquares[move / 2] : oSquares[move / 2];
            match.Play(isXTurn ? playerXId : playerOId, square.Row, square.Column, Random.Shared.Next(6, 41));
        }

        if (match.Status != MatchStatus.Completed || !match.Result.IsDraw)
        {
            throw new InvalidOperationException("The analytics seed must complete as a draw.");
        }
    }

    private static void Shuffle<T>(IList<T> values)
    {
        for (var index = values.Count - 1; index > 0; index--)
        {
            var swapIndex = Random.Shared.Next(index + 1);
            (values[index], values[swapIndex]) = (values[swapIndex], values[index]);
        }
    }

    private static void PlaySequence(Match match, Guid? playerXId, Guid? playerOId, IReadOnlyList<(int Row, int Column)> moves)
    {
        for (var index = 0; index < moves.Count; index++)
        {
            var playerId = index % 2 == 0 ? playerXId : playerOId;
            match.Play(playerId, moves[index].Row, moves[index].Column, Random.Shared.Next(3, 18));
        }
    }

    private static void PlayFastSequence(Match match, Guid playerXId, Guid playerOId, IReadOnlyList<(int Row, int Column)> moves)
    {
        for (var index = 0; index < moves.Count; index++)
        {
            match.Play(index % 2 == 0 ? playerXId : playerOId, moves[index].Row, moves[index].Column, 2);
        }
    }

    private void AddDemoRooms()
    {
        var playerA = FindPlayer("playera");
        var mina = FindPlayer("minat");
        var ava = FindPlayer("avac");
        var kai = FindPlayer("kaing");

        var openRoom = new GameRoom
        {
            Name = "Evening Ranked Lobby",
            HostId = playerA.Id,
            Capacity = 2,
            Settings = new RoomSettings { BoardSize = 15, BoardStyle = "Classic", TimeToThinkSeconds = 240, Marker = "X", HostPosition = 1 }
        };
        openRoom.AddMember(new RoomMember(playerA.Id, playerA.Name, playerA.Avatar, false, null, "X", "#f6c94d"));
        openRoom.PostMessage(playerA.Id, playerA.Name, "Waiting for one more player.");

        var fullRoom = new GameRoom
        {
            Name = "Premium Practice Table",
            HostId = mina.Id,
            Capacity = 2,
            Settings = new RoomSettings { BoardSize = 10, BoardStyle = "Modern", TimeToThinkSeconds = 360, Marker = "★", HostPosition = 1 }
        };
        fullRoom.AddMember(new RoomMember(mina.Id, mina.Name, mina.Avatar, false, null, "★", "#f6c94d"));
        fullRoom.AddMember(new RoomMember(null, "AI (Hard)", "", true, AiDifficulty.Hard, "O", "#f27d68"));
        fullRoom.PostMessage(mina.Id, mina.Name, "Trying hard AI tonight.");

        var battleRoom = new GameRoom
        {
            Name = "Moderator Review Room",
            HostId = ava.Id,
            Capacity = 3,
            Settings = new RoomSettings { BoardSize = 15, BoardStyle = "Minimal", TimeToThinkSeconds = 600, Marker = "▲", HostPosition = 2 }
        };
        battleRoom.AddMember(new RoomMember(ava.Id, ava.Name, ava.Avatar, false, null, "▲", "#f6c94d"));
        battleRoom.AddMember(new RoomMember(kai.Id, kai.Name, kai.Avatar, false, null, "O", "#f27d68"));
        battleRoom.AddMember(new RoomMember(null, "AI (Medium)", "", true, AiDifficulty.Medium, "A", "#67e8b7"));
        battleRoom.PostMessage(kai.Id, kai.Name, "Ready when you are.");
        battleRoom.Start(ava.Id);

        Rooms.AddRange([openRoom, fullRoom, battleRoom]);
    }

    private void AddDemoSocialData()
    {
        var playerA = FindPlayer("playera");
        var playerB = FindPlayer("playerb");
        var mina = FindPlayer("minat");
        var noah = FindPlayer("noahl");
        var ava = FindPlayer("avac");
        var kai = FindPlayer("kaing");

        AddFriendship(playerA.Id, mina.Id);
        AddFriendship(ava.Id, kai.Id);
        AddFriendship(noah.Id, playerB.Id);

        if (!FriendRequests.Any())
        {
            FriendRequests.AddRange([
                new FriendRequest { RequesterId = noah.Id, RecipientId = playerA.Id },
                new FriendRequest { RequesterId = kai.Id, RecipientId = mina.Id }
            ]);
        }

        var room = Rooms.FirstOrDefault();
        if (room is not null && !RoomInvites.Any())
        {
            RoomInvites.AddRange([
                new RoomInvite { SenderId = playerA.Id, RecipientId = playerB.Id, RoomId = room.Id },
                new RoomInvite { SenderId = mina.Id, RecipientId = ava.Id, RoomId = room.Id }
            ]);
        }
    }

    private void AddFriendship(Guid first, Guid second)
    {
        var pair = new[] { first, second }.OrderBy(id => id).ToArray();
        if (Friendships.Any(friendship => friendship.UserA == pair[0] && friendship.UserB == pair[1]))
        {
            return;
        }

        Friendships.Add(new Friendship(pair[0], pair[1], DateTimeOffset.UtcNow.AddDays(-Random.Shared.Next(1, 20))));
    }

    private Player FindPlayer(string username) => Players.First(player => player.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

    private void Apply(StoreState state)
    {
        Players = state.Players;
        Tenants = state.Tenants ?? [];
        Matches = state.Matches;
        Rooms = state.Rooms;
        FriendRequests = state.FriendRequests;
        Friendships = state.Friendships;
        RoomInvites = state.RoomInvites;
        AiAnalysisAudits = state.AiAnalysisAudits ?? [];
        MembershipTransactions = state.MembershipTransactions ?? [];
    }

    private sealed record StoreState(
        List<Player> Players,
        List<Match> Matches,
        List<GameRoom> Rooms,
        List<FriendRequest> FriendRequests,
        List<Friendship> Friendships,
        List<RoomInvite> RoomInvites,
        List<AiAnalysisAudit>? AiAnalysisAudits = null,
        List<MembershipTransaction>? MembershipTransactions = null,
        List<Tenant>? Tenants = null);
}
