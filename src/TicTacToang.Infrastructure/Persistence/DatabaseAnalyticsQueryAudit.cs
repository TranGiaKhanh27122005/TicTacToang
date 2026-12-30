using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;

namespace TicTacToang.Infrastructure.Persistence;

public sealed class DatabaseAnalyticsQueryAudit(IDbContextFactory<ApplicationDbContext> contextFactory) : IAnalyticsQueryAudit
{
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static bool _schemaReady;

    public async Task RecordAsync(AnalyticsQueryAuditEntry entry, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        context.AnalyticsQueryAudits.Add(new AnalyticsQueryAuditRecord
        {
            Id = Guid.NewGuid(),
            ActorId = entry.ActorId,
            TenantId = entry.TenantId,
            Role = entry.Role,
            QuestionHash = entry.QuestionHash,
            PlanJson = entry.Plan is null ? null : JsonSerializer.Serialize(entry.Plan),
            Provider = entry.Provider,
            Outcome = entry.Outcome,
            FromCache = entry.FromCache,
            DurationMilliseconds = entry.DurationMilliseconds,
            RowCount = entry.RowCount,
            CreatedAt = entry.CreatedAt
        });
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
            var postgres = (context.Database.ProviderName ?? "").Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
            var createTableSql = postgres
                ? """
                CREATE TABLE IF NOT EXISTS "AnalyticsQueryAudits" (
                    "Id" uuid NOT NULL PRIMARY KEY,
                    "ActorId" uuid NOT NULL,
                    "TenantId" uuid NULL,
                    "Role" TEXT NOT NULL,
                    "QuestionHash" TEXT NOT NULL,
                    "PlanJson" TEXT NULL,
                    "Provider" TEXT NOT NULL,
                    "Outcome" TEXT NOT NULL,
                    "FromCache" boolean NOT NULL,
                    "DurationMilliseconds" INTEGER NOT NULL,
                    "RowCount" INTEGER NOT NULL,
                    "CreatedAt" timestamp with time zone NOT NULL
                )
                """
                : """
                CREATE TABLE IF NOT EXISTS "AnalyticsQueryAudits" (
                    "Id" TEXT NOT NULL PRIMARY KEY,
                    "ActorId" TEXT NOT NULL,
                    "TenantId" TEXT NULL,
                    "Role" TEXT NOT NULL,
                    "QuestionHash" TEXT NOT NULL,
                    "PlanJson" TEXT NULL,
                    "Provider" TEXT NOT NULL,
                    "Outcome" TEXT NOT NULL,
                    "FromCache" INTEGER NOT NULL,
                    "DurationMilliseconds" INTEGER NOT NULL,
                    "RowCount" INTEGER NOT NULL,
                    "CreatedAt" TEXT NOT NULL
                )
                """;
            await context.Database.ExecuteSqlRawAsync(createTableSql, cancellationToken);
            await context.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_AnalyticsQueryAudits_CreatedAt\" ON \"AnalyticsQueryAudits\" (\"CreatedAt\")", cancellationToken);
            await context.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_AnalyticsQueryAudits_ActorId\" ON \"AnalyticsQueryAudits\" (\"ActorId\")", cancellationToken);
            await context.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_AnalyticsQueryAudits_TenantId\" ON \"AnalyticsQueryAudits\" (\"TenantId\")", cancellationToken);
            _schemaReady = true;
        }
        finally { SchemaLock.Release(); }
    }
}
