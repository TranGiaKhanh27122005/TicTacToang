using Microsoft.EntityFrameworkCore;
using TicTacToang.Application.Abstractions;

namespace TicTacToang.Infrastructure.Persistence;

public sealed class DatabaseAnalyticsCopilotCache(IDbContextFactory<ApplicationDbContext> contextFactory) : IAnalyticsCopilotCache
{
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static bool _schemaReady;

    public async Task<string?> GetAsync(string cacheKey, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var record = await context.AnalyticsCopilotCache.FindAsync([cacheKey], cancellationToken);
        if (record is null) return null;
        if (record.ExpiresAtUnixMilliseconds > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return record.Payload;
        context.AnalyticsCopilotCache.Remove(record);
        await context.SaveChangesAsync(cancellationToken);
        return null;
    }

    public async Task SetAsync(string cacheKey, string payload, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var record = await context.AnalyticsCopilotCache.FindAsync([cacheKey], cancellationToken);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (record is null)
        {
            context.AnalyticsCopilotCache.Add(new AnalyticsCopilotCacheRecord
            {
                CacheKey = cacheKey,
                Payload = payload,
                ExpiresAtUnixMilliseconds = expiresAt.ToUnixTimeMilliseconds(),
                UpdatedAtUnixMilliseconds = now
            });
        }
        else
        {
            record.Payload = payload;
            record.ExpiresAtUnixMilliseconds = expiresAt.ToUnixTimeMilliseconds();
            record.UpdatedAtUnixMilliseconds = now;
        }
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady) return;
        await SchemaLock.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady) return;
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "AnalyticsCopilotCache" (
                    "CacheKey" TEXT NOT NULL PRIMARY KEY,
                    "Payload" TEXT NOT NULL,
                    "ExpiresAtUnixMilliseconds" BIGINT NOT NULL,
                    "UpdatedAtUnixMilliseconds" BIGINT NOT NULL
                )
                """, cancellationToken);
            await context.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_AnalyticsCopilotCache_ExpiresAtUnixMilliseconds\" ON \"AnalyticsCopilotCache\" (\"ExpiresAtUnixMilliseconds\")", cancellationToken);
            _schemaReady = true;
        }
        finally { SchemaLock.Release(); }
    }
}
