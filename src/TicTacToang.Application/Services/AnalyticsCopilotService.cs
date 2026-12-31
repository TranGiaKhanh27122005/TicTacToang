using System.Collections.Concurrent;
using System.Globalization;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Membership;
using TicTacToang.Domain.Players;

namespace TicTacToang.Application.Services;

public sealed class AnalyticsCopilotService(IApplicationStore store, KpiDictionaryService dictionary)
{
    private const int RefreshLimit = 5;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan RefreshWindow = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<CacheKey, CacheEntry> _cache = new();
    private readonly ConcurrentDictionary<Guid, RefreshWindowState> _refreshWindows = new();

    public AnalyticsCopilotRevenueDashboard GetRevenueDashboard(PlayerView actor, bool forceRefresh = false, string? requestedScope = null,
        string? fromMonth = null, string? toMonth = null)
    {
        actor = RequireCurrentActor(actor);
        var scope = ResolveScope(actor, requestedScope);
        var now = DateTimeOffset.UtcNow;
        var currentMonth = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var (rangeStart, rangeEnd) = ResolveMonthRange(fromMonth, toMonth, currentMonth);
        var key = new CacheKey(actor.Role.ToLowerInvariant(), scope == "Global" ? null : actor.TenantId, rangeStart, rangeEnd);

        if (forceRefresh && !TryConsumeRefresh(actor.Id, now, out var retryAfter))
            throw new AnalyticsRefreshRateLimitException(retryAfter);

        if (!forceRefresh && _cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return cached.Dashboard with { RefreshesRemaining = GetRefreshesRemaining(actor.Id, now) };

        var dashboard = BuildDashboard(actor, scope, rangeStart, rangeEnd, now);
        _cache[key] = new CacheEntry(dashboard, now.Add(CacheLifetime));
        return dashboard;
    }

    public PlayerView RequireCurrentActor(PlayerView actor)
    {
        var player = store.Players.FirstOrDefault(candidate => candidate.Id == actor.Id)
            ?? throw new DomainException("Player not found.");
        player.RequireActive();
        if (player.SessionVersion != actor.SessionVersion ||
            !player.Role.ToString().Equals(actor.Role, StringComparison.OrdinalIgnoreCase) ||
            player.TenantId != actor.TenantId)
        {
            throw new DomainException("Your session is no longer valid. Please sign in again.");
        }

        var tenant = store.Tenants.FirstOrDefault(candidate => candidate.Id == player.TenantId);
        return new PlayerView(player.Id, player.Name, player.Username, player.Email, player.Country,
            player.Role.ToString().ToLowerInvariant(), true, player.HasPremiumAccess(DateTimeOffset.UtcNow),
            player.SubscriptionEndDate, player.Avatar, player.TenantId, tenant?.Code ?? "unassigned",
            tenant?.Name ?? "Unassigned tenant", player.SessionVersion);
    }

    private AnalyticsCopilotRevenueDashboard BuildDashboard(PlayerView actor, string scope, DateTimeOffset rangeStart, DateTimeOffset rangeEnd, DateTimeOffset now)
    {
        var visibleTenantIds = scope == "Global"
            ? store.Tenants.Where(tenant => tenant.IsActive).Select(tenant => tenant.Id).ToHashSet()
            : new HashSet<Guid> { actor.TenantId };
        var tenantNames = store.Tenants.Where(tenant => visibleTenantIds.Contains(tenant.Id))
            .ToDictionary(tenant => tenant.Id, tenant => tenant.Name);
        var tenantByPlayer = store.Players.ToDictionary(player => player.Id, player => player.TenantId);
        var relevant = store.MembershipTransactions
            .Where(transaction => transaction.OccurredAt >= rangeStart && transaction.OccurredAt < rangeEnd.AddMonths(1))
            .Where(transaction => tenantByPlayer.TryGetValue(transaction.PlayerId, out var tenantId) && visibleTenantIds.Contains(tenantId))
            .Where(transaction => transaction.Status is MembershipTransactionStatus.Succeeded or MembershipTransactionStatus.Refunded)
            .ToList();

        var points = new List<ArenaRevenuePoint>();
        var numberOfMonths = (rangeEnd.Year - rangeStart.Year) * 12 + rangeEnd.Month - rangeStart.Month + 1;
        foreach (var monthOffset in Enumerable.Range(0, numberOfMonths))
        {
            var month = rangeStart.AddMonths(monthOffset);
            var nextMonth = month.AddMonths(1);
            foreach (var tenantId in visibleTenantIds.OrderBy(id => tenantNames.GetValueOrDefault(id, "")))
            {
                var inMonth = relevant.Where(transaction => transaction.OccurredAt >= month && transaction.OccurredAt < nextMonth && tenantByPlayer[transaction.PlayerId] == tenantId).ToList();
                var payments = inMonth.Where(transaction => transaction.Kind == MembershipTransactionKind.Payment).Sum(transaction => transaction.AmountUsd);
                var refunds = inMonth.Where(transaction => transaction.Kind == MembershipTransactionKind.Refund).Sum(transaction => transaction.AmountUsd);
                points.Add(new ArenaRevenuePoint(month.ToString("yyyy-MM"), tenantId, tenantNames.GetValueOrDefault(tenantId, "Unknown Arena"),
                    payments, refunds, payments - refunds, inMonth.Where(transaction => transaction.Kind == MembershipTransactionKind.Payment).Select(transaction => transaction.PlayerId).Distinct().Count(), inMonth.Count));
            }
        }

        return new AnalyticsCopilotRevenueDashboard(scope, points, now, now.Add(CacheLifetime), GetRefreshesRemaining(actor.Id, now), rangeStart);
    }

    private static (DateTimeOffset Start, DateTimeOffset End) ResolveMonthRange(string? fromMonth, string? toMonth, DateTimeOffset currentMonth)
    {
        var defaultStart = currentMonth.AddMonths(-4);
        var start = ParseMonth(fromMonth, defaultStart);
        var end = ParseMonth(toMonth, currentMonth);
        if (start > end) throw new DomainException("The start month must be before or equal to the end month.");
        if (start < currentMonth.AddMonths(-11)) throw new DomainException("Revenue analytics can display at most the latest 12 months.");
        if (end > currentMonth) throw new DomainException("Revenue analytics cannot include future months.");
        return (start, end);
    }

    private static DateTimeOffset ParseMonth(string? value, DateTimeOffset fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (!DateTime.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw new DomainException("Months must use the yyyy-MM format.");
        return new DateTimeOffset(parsed.Year, parsed.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private string ResolveScope(PlayerView actor, string? requestedScope)
    {
        var role = Enum.TryParse<PlayerRole>(actor.Role, true, out var parsed) ? parsed : PlayerRole.Player;
        var effectiveScope = string.IsNullOrWhiteSpace(requestedScope)
            ? role == PlayerRole.Admin ? "Global" : "Tenant"
            : requestedScope.Trim();
        if (!effectiveScope.Equals("Tenant", StringComparison.OrdinalIgnoreCase) &&
            !effectiveScope.Equals("Global", StringComparison.OrdinalIgnoreCase))
            throw new DomainException("Revenue analytics supports Tenant or Global scope only.");
        var validation = dictionary.Validate(actor, new AnalyticsPlanValidationRequest("net_revenue", effectiveScope));
        if (!validation.Allowed)
            throw new DomainException("Your role is not allowed to view the Analytics Copilot revenue dashboard.");
        return validation.EffectiveScope!;
    }

    private bool TryConsumeRefresh(Guid playerId, DateTimeOffset now, out int retryAfter)
    {
        var state = _refreshWindows.GetOrAdd(playerId, _ => new RefreshWindowState());
        lock (state.Sync)
        {
            while (state.Requests.Count > 0 && state.Requests.Peek() <= now - RefreshWindow) state.Requests.Dequeue();
            if (state.Requests.Count >= RefreshLimit)
            {
                retryAfter = Math.Max(1, (int)Math.Ceiling((state.Requests.Peek().Add(RefreshWindow) - now).TotalSeconds));
                return false;
            }
            state.Requests.Enqueue(now);
            retryAfter = 0;
            return true;
        }
    }

    private int GetRefreshesRemaining(Guid playerId, DateTimeOffset now)
    {
        if (!_refreshWindows.TryGetValue(playerId, out var state)) return RefreshLimit;
        lock (state.Sync)
        {
            while (state.Requests.Count > 0 && state.Requests.Peek() <= now - RefreshWindow) state.Requests.Dequeue();
            return RefreshLimit - state.Requests.Count;
        }
    }

    private sealed record CacheKey(string Role, Guid? TenantId, DateTimeOffset RangeStart, DateTimeOffset RangeEnd);
    private sealed record CacheEntry(AnalyticsCopilotRevenueDashboard Dashboard, DateTimeOffset ExpiresAt);
    private sealed class RefreshWindowState { public object Sync { get; } = new(); public Queue<DateTimeOffset> Requests { get; } = new(); }
}

public sealed class AnalyticsRefreshRateLimitException(int retryAfterSeconds)
    : InvalidOperationException($"Refresh limit reached. Try again in {retryAfterSeconds} second(s).")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}
