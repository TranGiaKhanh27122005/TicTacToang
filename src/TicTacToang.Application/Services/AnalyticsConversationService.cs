using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Players;

namespace TicTacToang.Application.Services;

public sealed class AnalyticsConversationService(
    AnalyticsCopilotService dashboards,
    KpiDictionaryService dictionary,
    AnalyticsCopilotQuestionGuard guard,
    IAnalyticsPlanInterpreter? interpreter = null,
    IAnalyticsCopilotCache? cache = null,
    IAnalyticsQueryAudit? audit = null,
    IAnalyticsPlanReviewer? reviewer = null,
    AnalyticsPlanReviewPolicy? reviewPolicy = null)
{
    private const int QuestionLimit = 10;
    private static readonly TimeSpan QuestionWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(20);
    private readonly ConcurrentDictionary<Guid, RateWindow> _questionWindows = new();
    private readonly ConcurrentDictionary<Guid, PendingClarification> _pending = new();
    private readonly ConcurrentDictionary<string, CacheValue> _memoryCache = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] SupportedKpis = ["gross_revenue", "refund_amount", "net_revenue"];

    public async Task<AnalyticsCopilotQuestionResult> AskAsync(PlayerView actor, string question, CancellationToken cancellationToken = default)
    {
        actor = dashboards.RequireCurrentActor(actor);
        var started = Stopwatch.GetTimestamp();
        var questionHash = HashQuestion(question);
        AnalyticsStructuredPlan? plan = null;
        var provider = "Not invoked";
        try
        {
            if (string.IsNullOrWhiteSpace(question) || question.Trim().Length > 500)
                throw new DomainException("Analytics question must contain 1 to 500 characters.");
            if (!dictionary.GetAvailable(actor).Any(kpi => SupportedKpis.Contains(kpi.Id, StringComparer.OrdinalIgnoreCase)))
                throw new DomainException("Your role is not allowed to use the Analytics Copilot.");
            if (_pending.ContainsKey(actor.Id)) guard.EnsureClarificationAnswerAllowed(actor, question);
            else guard.EnsureAllowed(actor, question);

            var now = DateTimeOffset.UtcNow;
            if (!TryConsumeQuestion(actor.Id, now, out var retryAfter))
                throw new AnalyticsQuestionRateLimitException(retryAfter);

            var normalized = NormalizeQuestion(question);
            var cacheKey = BuildCacheKey(actor, normalized, now);
            var cached = await ReadCacheAsync(cacheKey, now, cancellationToken);
            if (cached is not null)
            {
                var result = cached with { FromCache = true };
                await RecordAuditAsync(actor, questionHash, result.Plan, result.Provider, "Answered", true, result.Dashboard, started, cancellationToken);
                return result;
            }

            (plan, provider) = await ResolvePlanAsync(actor, question, cancellationToken);
            if (reviewer is not null && reviewPolicy?.RequiresReview(question, plan) == true)
            {
                var review = await reviewer.ReviewAsync(new AnalyticsPlanReviewPrompt(question, actor.Role,
                    dictionary.GetAvailable(actor).Select(kpi => kpi.Id).ToList(), plan), cancellationToken);
                if (review is not null)
                {
                    provider += " | conditional reviewer";
                    if (!review.Approved)
                    {
                        plan = plan with
                        {
                            Intent = "clarification",
                            NeedsClarification = true,
                            ClarificationQuestion = string.IsNullOrWhiteSpace(review.Reason)
                                ? "Bạn có thể làm rõ KPI, phạm vi Arena hoặc cách so sánh mong muốn không?"
                                : review.Reason
                        };
                    }
                }
            }
            if (plan.NeedsClarification || string.IsNullOrWhiteSpace(plan.Scope))
            {
                var clarification = string.IsNullOrWhiteSpace(plan.ClarificationQuestion)
                    ? "Bạn muốn xem dữ liệu của Arena hiện tại hay toàn hệ thống?"
                    : plan.ClarificationQuestion;
                _pending[actor.Id] = new PendingClarification(plan with { NeedsClarification = true }, clarification);
                var result = new AnalyticsCopilotQuestionResult(true, clarification, plan, null, provider, false);
                await RecordAuditAsync(actor, questionHash, plan, provider, "Clarification", false, null, started, cancellationToken);
                return result;
            }

            if (!SupportedKpis.Contains(plan.KpiId, StringComparer.OrdinalIgnoreCase))
            {
                var result = new AnalyticsCopilotQuestionResult(true, "Hiện Copilot hỗ trợ doanh thu gộp, hoàn tiền và doanh thu thuần. Bạn muốn xem chỉ số nào?",
                    plan with { NeedsClarification = true }, null, provider, false);
                await RecordAuditAsync(actor, questionHash, plan, provider, "Clarification", false, null, started, cancellationToken);
                return result;
            }

            var validation = dictionary.Validate(actor, new AnalyticsPlanValidationRequest(plan.KpiId, plan.Scope));
            if (!validation.Allowed)
            {
                var result = new AnalyticsCopilotQuestionResult(false, validation.Message, plan, null, provider, false);
                await RecordAuditAsync(actor, questionHash, plan, provider, "Denied", false, null, started, cancellationToken);
                return result;
            }

            var dashboard = dashboards.GetRevenueDashboard(actor, requestedScope: plan.Scope);
            var answer = new AnalyticsCopilotQuestionResult(false, BuildAnswer(plan, dashboard), plan, dashboard, provider, false);
            await WriteCacheAsync(cacheKey, answer, now.Add(CacheLifetime), cancellationToken);
            await RecordAuditAsync(actor, questionHash, plan, provider, "Answered", false, dashboard, started, cancellationToken);
            return answer;
        }
        catch (Exception exception)
        {
            var outcome = exception is AnalyticsQuestionRateLimitException ? "RateLimited" : exception is DomainException ? "Denied" : "Failed";
            await RecordAuditAsync(actor, questionHash, plan, provider, outcome, false, null, started, cancellationToken);
            throw;
        }
    }

    private async Task RecordAuditAsync(PlayerView actor, string questionHash, AnalyticsStructuredPlan? plan, string provider,
        string outcome, bool fromCache, AnalyticsCopilotRevenueDashboard? dashboard, long startedTimestamp, CancellationToken cancellationToken)
    {
        if (audit is null) return;
        try
        {
            await audit.RecordAsync(new AnalyticsQueryAuditEntry(
                actor.Id, actor.TenantId, actor.Role, questionHash, plan, provider, outcome, fromCache,
                (int)Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds,
                dashboard?.RevenueByArena.Count ?? 0, DateTimeOffset.UtcNow), cancellationToken);
        }
        catch
        {
            // Audit availability must not block a read-only analytics response.
        }
    }

    private async Task<(AnalyticsStructuredPlan Plan, string Provider)> ResolvePlanAsync(PlayerView actor, string question, CancellationToken cancellationToken)
    {
        if (_pending.TryRemove(actor.Id, out var pending))
        {
            var scope = ResolveClarificationScope(question);
            if (scope is not null)
                return (pending.Plan with { Scope = scope, NeedsClarification = false, ClarificationQuestion = "" }, "Clarification template");
            return (pending.Plan with { NeedsClarification = true, ClarificationQuestion = pending.Question }, "Clarification template");
        }

        var allowedKpis = dictionary.GetAvailable(actor).Select(kpi => kpi.Id)
            .Where(id => SupportedKpis.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
        var prompt = new AnalyticsPlanPrompt(question, actor.Role, actor.TenantName, allowedKpis);
        var planned = interpreter is null ? null : await interpreter.TryPlanAsync(prompt, cancellationToken);
        return planned is null ? (CreateDeterministicPlan(actor, question), "Deterministic parser") : (SanitizePlan(planned), "OpenAI structured plan");
    }

    private static AnalyticsStructuredPlan CreateDeterministicPlan(PlayerView actor, string question)
    {
        var normalized = NormalizeQuestion(question);
        var kpi = normalized.Contains("hoan tien") || normalized.Contains("refund") ? "refund_amount"
            : normalized.Contains("gop") || normalized.Contains("gross") ? "gross_revenue" : "net_revenue";
        var asksGlobal = normalized.Contains("toan he thong") || normalized.Contains("tat ca arena") || normalized.Contains("so sanh") || normalized.Contains("global");
        var role = actor.Role.ToLowerInvariant();
        var scope = asksGlobal ? "Global" : role == "admin" ? "" : "Tenant";
        var needsClarification = role == "admin" && string.IsNullOrWhiteSpace(scope);
        return new AnalyticsStructuredPlan(needsClarification ? "clarification" : "query", kpi, scope, "last_5_months",
            asksGlobal ? "month_and_tenant" : "month", asksGlobal ? "bar" : "line", needsClarification,
            needsClarification ? "Bạn muốn xem Arena hiện tại hay toàn hệ thống?" : "");
    }

    private static AnalyticsStructuredPlan SanitizePlan(AnalyticsStructuredPlan plan) => plan with
    {
        KpiId = plan.KpiId?.Trim().ToLowerInvariant() ?? "",
        Scope = plan.Scope?.Trim() ?? "",
        TimeRange = "last_5_months",
        GroupBy = string.IsNullOrWhiteSpace(plan.GroupBy) ? "month" : plan.GroupBy,
        Chart = string.IsNullOrWhiteSpace(plan.Chart) ? "table" : plan.Chart,
        ClarificationQuestion = plan.ClarificationQuestion?.Trim() ?? ""
    };

    private static string? ResolveClarificationScope(string answer)
    {
        var normalized = NormalizeQuestion(answer);
        if (normalized.Contains("toan he thong") || normalized.Contains("tat ca") || normalized.Contains("global")) return "Global";
        if (normalized.Contains("arena cua toi") || normalized.Contains("tenant") || normalized.Contains("hien tai")) return "Tenant";
        return null;
    }

    private static string BuildAnswer(AnalyticsStructuredPlan plan, AnalyticsCopilotRevenueDashboard dashboard)
    {
        var value = plan.KpiId switch
        {
            "gross_revenue" => dashboard.RevenueByArena.Sum(point => point.GrossRevenue),
            "refund_amount" => dashboard.RevenueByArena.Sum(point => point.Refunds),
            _ => dashboard.RevenueByArena.Sum(point => point.NetRevenue)
        };
        var label = plan.KpiId switch { "gross_revenue" => "doanh thu gộp", "refund_amount" => "tổng hoàn tiền", _ => "doanh thu thuần" };
        return $"{label} trong 5 tháng gần nhất ở phạm vi {dashboard.Scope} là {value:C}. Bảng chi tiết bên dưới được tạo từ MembershipTransactions đã được scope bởi server.";
    }

    private async Task<AnalyticsCopilotQuestionResult?> ReadCacheAsync(string cacheKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (cache is not null)
        {
            var payload = await cache.GetAsync(cacheKey, cancellationToken);
            if (!string.IsNullOrWhiteSpace(payload)) return JsonSerializer.Deserialize<AnalyticsCopilotQuestionResult>(payload, JsonOptions);
        }
        if (_memoryCache.TryGetValue(cacheKey, out var value) && value.ExpiresAt > now) return value.Result;
        return null;
    }

    private async Task WriteCacheAsync(string cacheKey, AnalyticsCopilotQuestionResult result, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(result, JsonOptions);
        _memoryCache[cacheKey] = new CacheValue(result, expiresAt);
        if (cache is not null) await cache.SetAsync(cacheKey, payload, expiresAt, cancellationToken);
    }

    private static string BuildCacheKey(PlayerView actor, string normalizedQuestion, DateTimeOffset now)
    {
        var scope = actor.Role.Equals("admin", StringComparison.OrdinalIgnoreCase) ? "global" : actor.TenantId.ToString("N");
        var raw = $"analytics-copilot:v1:{actor.Role.ToLowerInvariant()}:{scope}:{now:yyyy-MM}:{normalizedQuestion}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private bool TryConsumeQuestion(Guid playerId, DateTimeOffset now, out int retryAfter)
    {
        var state = _questionWindows.GetOrAdd(playerId, _ => new RateWindow());
        lock (state.Sync)
        {
            while (state.Requests.Count > 0 && state.Requests.Peek() <= now - QuestionWindow) state.Requests.Dequeue();
            if (state.Requests.Count >= QuestionLimit)
            {
                retryAfter = Math.Max(1, (int)Math.Ceiling((state.Requests.Peek().Add(QuestionWindow) - now).TotalSeconds));
                return false;
            }
            state.Requests.Enqueue(now);
            retryAfter = 0;
            return true;
        }
    }

    private static string NormalizeQuestion(string value) => AnalyticsCopilotQuestionGuard.Normalize(value);

    private static string HashQuestion(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeQuestion(value))));

    private sealed record PendingClarification(AnalyticsStructuredPlan Plan, string Question);
    private sealed record CacheValue(AnalyticsCopilotQuestionResult Result, DateTimeOffset ExpiresAt);
    private sealed class RateWindow { public object Sync { get; } = new(); public Queue<DateTimeOffset> Requests { get; } = new(); }
}

public sealed class AnalyticsQuestionRateLimitException(int retryAfterSeconds)
    : InvalidOperationException($"Question rate limit reached. Try again in {retryAfterSeconds} second(s).")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}
