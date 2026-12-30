using Microsoft.EntityFrameworkCore;

namespace TicTacToang.Infrastructure.Persistence;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    public DbSet<ApplicationStateRecord> ApplicationStates => Set<ApplicationStateRecord>();
    public DbSet<TenantRecord> Tenants => Set<TenantRecord>();
    public DbSet<PlayerRecord> Players => Set<PlayerRecord>();
    public DbSet<MatchRecord> Matches => Set<MatchRecord>();
    public DbSet<GameRoomRecord> Rooms => Set<GameRoomRecord>();
    public DbSet<FriendRequestRecord> FriendRequests => Set<FriendRequestRecord>();
    public DbSet<FriendshipRecord> Friendships => Set<FriendshipRecord>();
    public DbSet<RoomInviteRecord> RoomInvites => Set<RoomInviteRecord>();
    public DbSet<AiAnalysisAuditRecord> AiAnalysisAudits => Set<AiAnalysisAuditRecord>();
    public DbSet<MembershipTransactionRecord> MembershipTransactions => Set<MembershipTransactionRecord>();
    public DbSet<AnalyticsCopilotCacheRecord> AnalyticsCopilotCache => Set<AnalyticsCopilotCacheRecord>();
    public DbSet<AnalyticsQueryAuditRecord> AnalyticsQueryAudits => Set<AnalyticsQueryAuditRecord>();
    public DbSet<SiteActivityDailyRecord> SiteActivityDaily => Set<SiteActivityDailyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApplicationStateRecord>(entity =>
        {
            entity.ToTable("ApplicationStates");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Payload).IsRequired();
            entity.Property(state => state.UpdatedAt).IsRequired();
        });

        modelBuilder.Entity<TenantRecord>(entity =>
        {
            entity.ToTable("Tenants");
            entity.HasKey(tenant => tenant.Id);
            entity.HasIndex(tenant => tenant.Code).IsUnique();
            entity.Property(tenant => tenant.Payload).IsRequired();
        });

        modelBuilder.Entity<PlayerRecord>(entity =>
        {
            entity.ToTable("Players");
            entity.HasKey(player => player.Id);
            entity.HasIndex(player => player.Username).IsUnique();
            entity.HasIndex(player => player.Email).IsUnique();
            entity.HasIndex(player => player.TenantId);
            entity.Property(player => player.Payload).IsRequired();
        });

        modelBuilder.Entity<MatchRecord>(entity =>
        {
            entity.ToTable("Matches");
            entity.HasKey(match => match.Id);
            entity.HasIndex(match => match.StartedAt);
            entity.Property(match => match.Payload).IsRequired();
        });

        modelBuilder.Entity<GameRoomRecord>(entity =>
        {
            entity.ToTable("Rooms");
            entity.HasKey(room => room.Id);
            entity.HasIndex(room => room.RoomCode).IsUnique();
            entity.Property(room => room.Payload).IsRequired();
        });

        modelBuilder.Entity<FriendRequestRecord>(entity =>
        {
            entity.ToTable("FriendRequests");
            entity.HasKey(request => request.Id);
            entity.HasIndex(request => request.RecipientId);
            entity.Property(request => request.Payload).IsRequired();
        });

        modelBuilder.Entity<FriendshipRecord>(entity =>
        {
            entity.ToTable("Friendships");
            entity.HasKey(friendship => friendship.Id);
            entity.HasIndex(friendship => friendship.UserA);
            entity.HasIndex(friendship => friendship.UserB);
            entity.Property(friendship => friendship.Payload).IsRequired();
        });

        modelBuilder.Entity<RoomInviteRecord>(entity =>
        {
            entity.ToTable("RoomInvites");
            entity.HasKey(invite => invite.Id);
            entity.HasIndex(invite => invite.RecipientId);
            entity.Property(invite => invite.Payload).IsRequired();
        });

        modelBuilder.Entity<AiAnalysisAuditRecord>(entity =>
        {
            entity.ToTable("AiAnalysisAudits");
            entity.HasKey(audit => audit.Id);
            entity.HasIndex(audit => audit.MatchId);
            entity.HasIndex(audit => audit.RequestedBy);
            entity.Property(audit => audit.Provider).IsRequired();
            entity.Property(audit => audit.Payload).IsRequired();
        });

        modelBuilder.Entity<MembershipTransactionRecord>(entity =>
        {
            entity.ToTable("MembershipTransactions");
            entity.HasKey(transaction => transaction.Id);
            entity.HasIndex(transaction => transaction.PlayerId);
            entity.HasIndex(transaction => transaction.OccurredAt);
            entity.Property(transaction => transaction.Payload).IsRequired();
        });

        modelBuilder.Entity<AnalyticsCopilotCacheRecord>(entity =>
        {
            entity.ToTable("AnalyticsCopilotCache");
            entity.HasKey(cache => cache.CacheKey);
            entity.HasIndex(cache => cache.ExpiresAtUnixMilliseconds);
            entity.Property(cache => cache.Payload).IsRequired();
        });

        modelBuilder.Entity<AnalyticsQueryAuditRecord>(entity =>
        {
            entity.ToTable("AnalyticsQueryAudits");
            entity.HasKey(audit => audit.Id);
            entity.HasIndex(audit => audit.CreatedAt);
            entity.HasIndex(audit => audit.ActorId);
            entity.HasIndex(audit => audit.TenantId);
            entity.Property(audit => audit.Role).IsRequired();
            entity.Property(audit => audit.QuestionHash).IsRequired();
            entity.Property(audit => audit.Provider).IsRequired();
            entity.Property(audit => audit.Outcome).IsRequired();
        });
    }
}

public sealed class ApplicationStateRecord
{
    public int Id { get; set; }
    public string Payload { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class TenantRecord
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class PlayerRecord
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string Country { get; set; } = "";
    public Guid? TenantId { get; set; }
    public string Role { get; set; } = "";
    public string Status { get; set; } = "";
    public bool IsPremium { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class MatchRecord
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Status { get; set; } = "";
    public int BoardSize { get; set; }
    public int MoveCount { get; set; }
    public Guid? PlayerXId { get; set; }
    public Guid? PlayerOId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class GameRoomRecord
{
    public Guid Id { get; set; }
    public int RoomCode { get; set; }
    public string Name { get; set; } = "";
    public Guid HostId { get; set; }
    public int Capacity { get; set; }
    public string Status { get; set; } = "";
    public int MemberCount { get; set; }
    public int BoardSize { get; set; }
    public string BoardStyle { get; set; } = "";
    public string Payload { get; set; } = "";
}

public sealed class FriendRequestRecord
{
    public Guid Id { get; set; }
    public Guid RequesterId { get; set; }
    public Guid RecipientId { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class FriendshipRecord
{
    public string Id { get; set; } = "";
    public Guid UserA { get; set; }
    public Guid UserB { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class RoomInviteRecord
{
    public Guid Id { get; set; }
    public Guid SenderId { get; set; }
    public Guid RecipientId { get; set; }
    public Guid RoomId { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class AiAnalysisAuditRecord
{
    public Guid Id { get; set; }
    public string MatchId { get; set; } = "";
    public Guid RequestedBy { get; set; }
    public int MoveNumber { get; set; }
    public string BoardHash { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public string RecommendedMove { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Payload { get; set; } = "";
}

public sealed class MembershipTransactionRecord
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public decimal AmountUsd { get; set; }
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public string Provider { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public string Reference { get; set; } = "";
    public string Payload { get; set; } = "";
}

public sealed class AnalyticsCopilotCacheRecord
{
    public string CacheKey { get; set; } = "";
    public string Payload { get; set; } = "";
    public long ExpiresAtUnixMilliseconds { get; set; }
    public long UpdatedAtUnixMilliseconds { get; set; }
}

public sealed class AnalyticsQueryAuditRecord
{
    public Guid Id { get; set; }
    public Guid ActorId { get; set; }
    public Guid? TenantId { get; set; }
    public string Role { get; set; } = "";
    public string QuestionHash { get; set; } = "";
    public string? PlanJson { get; set; }
    public string Provider { get; set; } = "";
    public string Outcome { get; set; } = "";
    public bool FromCache { get; set; }
    public int DurationMilliseconds { get; set; }
    public int RowCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class SiteActivityDailyRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateOnly Date { get; set; }
    public int UniqueVisitors { get; set; }
    public int Visits { get; set; }
}
