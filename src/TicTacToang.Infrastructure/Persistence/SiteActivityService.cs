using Microsoft.EntityFrameworkCore;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Players;

namespace TicTacToang.Infrastructure.Persistence;

public sealed class SiteActivityService(IDbContextFactory<ApplicationDbContext> contextFactory)
{
    private static readonly SemaphoreSlim SeedGate = new(1, 1);

    public async Task<SiteActivityMonth> GetMonthAsync(PlayerView actor, string? month = null, CancellationToken cancellationToken = default)
    {
        var requestedMonth = ParseMonth(month);
        var role = Enum.TryParse<PlayerRole>(actor.Role, true, out var parsed) ? parsed : PlayerRole.Player;
        if (role is not (PlayerRole.Analyst or PlayerRole.Manager or PlayerRole.Admin))
            throw new DomainException("Your role is not allowed to view site activity analytics.");

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureSchemaAndSeedAsync(context, cancellationToken);
        var isGlobal = role == PlayerRole.Admin;
        var nextMonth = requestedMonth.AddMonths(1);
        var aggregates = await context.SiteActivityDaily.AsNoTracking()
            .Where(row => row.Date >= requestedMonth && row.Date < nextMonth)
            .Where(row => isGlobal || row.TenantId == actor.TenantId)
            .GroupBy(row => row.Date)
            .Select(group => new { Date = group.Key, UniqueVisitors = group.Sum(row => row.UniqueVisitors), Visits = group.Sum(row => row.Visits) })
            .OrderBy(group => group.Date)
            .ToListAsync(cancellationToken);
        var rows = aggregates.Select(group => new SiteActivityDailyPoint(group.Date, group.UniqueVisitors, group.Visits)).ToList();

        return new SiteActivityMonth(
            isGlobal ? "Global" : "Tenant",
            requestedMonth.ToString("yyyy-MM"),
            rows,
            rows.Sum(row => row.UniqueVisitors),
            rows.Sum(row => row.Visits),
            DateTimeOffset.UtcNow);
    }

    private static DateOnly ParseMonth(string? month)
    {
        if (string.IsNullOrWhiteSpace(month)) return new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        if (!DateOnly.TryParseExact($"{month}-01", "yyyy-MM-dd", out var value))
            throw new DomainException("Month must use YYYY-MM format.");
        var earliest = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-11);
        var latest = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        if (value < earliest || value > latest) throw new DomainException("Site activity is available for the latest 12 months only.");
        return value;
    }

    private static async Task EnsureSchemaAndSeedAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var postgres = (context.Database.ProviderName ?? "").Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
        var schemaSql = postgres
            ? """
                CREATE TABLE IF NOT EXISTS "SiteActivityDaily" (
                    "Id" UUID NOT NULL PRIMARY KEY,
                    "TenantId" UUID NOT NULL,
                    "Date" DATE NOT NULL,
                    "UniqueVisitors" INTEGER NOT NULL,
                    "Visits" INTEGER NOT NULL
                );
                """
            : """
                CREATE TABLE IF NOT EXISTS "SiteActivityDaily" (
                    "Id" TEXT NOT NULL PRIMARY KEY,
                    "TenantId" TEXT NOT NULL,
                    "Date" TEXT NOT NULL,
                    "UniqueVisitors" INTEGER NOT NULL,
                    "Visits" INTEGER NOT NULL
                );
                """;
        await context.Database.ExecuteSqlRawAsync(schemaSql, cancellationToken);
        await context.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SiteActivityDaily_TenantId_Date\" ON \"SiteActivityDaily\" (\"TenantId\", \"Date\");", cancellationToken);

        if (await context.SiteActivityDaily.AnyAsync(cancellationToken)) return;
        await SeedGate.WaitAsync(cancellationToken);
        try
        {
            if (await context.SiteActivityDaily.AnyAsync(cancellationToken)) return;
            var tenants = await context.Tenants.AsNoTracking().Where(tenant => tenant.IsActive).ToListAsync(cancellationToken);
            var start = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-11);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var rows = new List<SiteActivityDailyRecord>();
            foreach (var tenant in tenants)
            {
                for (var date = start; date <= today; date = date.AddDays(1))
                {
                    var random = new Random(HashCode.Combine(tenant.Id, date.DayNumber));
                    var weekdayBoost = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? -18 : 12;
                    var monthlyGrowth = (date.Year - start.Year) * 12 + date.Month - start.Month;
                    var visitors = Math.Max(15, 72 + monthlyGrowth * 7 + weekdayBoost + random.Next(-14, 15));
                    rows.Add(new SiteActivityDailyRecord
                    {
                        Id = Guid.NewGuid(), TenantId = tenant.Id, Date = date,
                        UniqueVisitors = visitors, Visits = visitors + random.Next(8, 45)
                    });
                }
            }
            context.SiteActivityDaily.AddRange(rows);
            await context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            SeedGate.Release();
        }
    }
}
