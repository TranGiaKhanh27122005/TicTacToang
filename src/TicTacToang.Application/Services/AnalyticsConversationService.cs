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
            var isClarification = _pending.ContainsKey(actor.Id);
            if (isClarification) guard.EnsureClarificationAnswerAllowed(actor, question);
            else guard.EnsureAllowed(actor, question);

            var now = DateTimeOffset.UtcNow;
            if (!TryConsumeQuestion(actor.Id, now, out var retryAfter))
                throw new AnalyticsQuestionRateLimitException(retryAfter);

            if (HasUnsupportedMetricRequest(question))
            {
                var unsupported = new AnalyticsStructuredPlan("clarification", "", "", "last_5_months", "month", "table", true, "");
                var result = new AnalyticsCopilotQuestionResult(true,
                    "Copilot này hiện chỉ hỗ trợ số tiền doanh thu gộp, doanh thu thuần và hoàn tiền; chưa hỗ trợ dự báo hoặc đếm thành viên/giao dịch.",
                    unsupported, null, provider, false);
                await RecordAuditAsync(actor, questionHash, unsupported, provider, "Clarification", false, null, started, cancellationToken);
                return result;
            }

            if (HasUnsupportedTimeRequest(question))
            {
                var unsupported = new AnalyticsStructuredPlan("clarification", "", "", "last_5_months", "month", "table", true, "");
                var result = new AnalyticsCopilotQuestionResult(true,
                    "Copilot hiện chỉ hỗ trợ 5 tháng gần nhất. Vui lòng hỏi lại cho khoảng thời gian này, hoặc dùng bộ lọc tháng trên dashboard.",
                    unsupported, null, provider, false);
                await RecordAuditAsync(actor, questionHash, unsupported, provider, "Clarification", false, null, started, cancellationToken);
                return result;
            }

            var normalized = NormalizeQuestion(question);
            var cacheKey = BuildCacheKey(actor, normalized, now);
            var cached = isClarification ? null : await ReadCacheAsync(cacheKey, now, cancellationToken);
            if (cached is not null)
            {
                var result = cached with { FromCache = true };
                await RecordAuditAsync(actor, questionHash, result.Plan, result.Provider, "Answered", true, result.Dashboard, started, cancellationToken);
                return result;
            }

            (plan, provider) = await ResolvePlanAsync(actor, question, cancellationToken);
            var explicitKpis = FindExplicitKpis(question);
            if (explicitKpis.Count > 1 || (explicitKpis.Count == 1 && !explicitKpis.Contains(plan.KpiId, StringComparer.OrdinalIgnoreCase)))
            {
                var rejectedPlan = plan with { NeedsClarification = true, Intent = "clarification" };
                var result = new AnalyticsCopilotQuestionResult(true,
                    "Mình chưa xác định chắc chắn chỉ số bạn muốn xem. Vui lòng hỏi lại về một chỉ số: doanh thu thuần, doanh thu gộp hoặc hoàn tiền.",
                    rejectedPlan, null, provider, false);
                await RecordAuditAsync(actor, questionHash, rejectedPlan, provider, "Clarification", false, null, started, cancellationToken);
                return result;
            }
            var explicitScopes = FindExplicitScopes(question);
            if (explicitScopes.Count == 1 && explicitKpis.Count == 1 && plan.KpiId == "net_revenue" &&
                IsUnambiguousNetRevenueQuestion(normalized) &&
                dictionary.Validate(actor, new AnalyticsPlanValidationRequest(plan.KpiId, explicitScopes[0])).Allowed)
            {
                plan = plan with { Scope = explicitScopes[0], Intent = "query", NeedsClarification = false, ClarificationQuestion = "" };
            }
            if (explicitScopes.Count > 1 || (explicitScopes.Count == 1 && !string.IsNullOrWhiteSpace(plan.Scope) &&
                !explicitScopes.Contains(plan.Scope, StringComparer.OrdinalIgnoreCase)))
            {
                var rejectedPlan = plan with { NeedsClarification = true, Intent = "clarification" };
                var result = new AnalyticsCopilotQuestionResult(true,
                    "Mình chưa xác định chắc chắn phạm vi Arena. Vui lòng hỏi lại và nêu rõ Arena hiện tại hoặc toàn hệ thống.",
                    rejectedPlan, null, provider, false);
                await RecordAuditAsync(actor, questionHash, rejectedPlan, provider, "Clarification", false, null, started, cancellationToken);
                return result;
            }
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
            if (!isClarification) await WriteCacheAsync(cacheKey, answer, now.Add(CacheLifetime), cancellationToken);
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
        return planned is null ? (CreateDeterministicPlan(actor, question), "Deterministic parser") : (SanitizePlan(planned), interpreter!.ProviderName);
    }

    private static AnalyticsStructuredPlan CreateDeterministicPlan(PlayerView actor, string question)
    {
        var normalized = NormalizeQuestion(question);
        var kpi = normalized.Contains("hoan tien") || normalized.Contains("refund") ? "refund_amount"
            : normalized.Contains("gop") || normalized.Contains("gross") ? "gross_revenue" : "net_revenue";
        var asksGlobal = AnalyticsCopilotQuestionGuard.HasGlobalScope(normalized) || normalized.Contains("so sanh");
        var asksTenant = FindExplicitScopes(question).Contains("Tenant");
        var role = actor.Role.ToLowerInvariant();
        var scope = asksGlobal ? "Global" : asksTenant || role != "admin" ? "Tenant" : "";
        var needsClarification = role == "admin" && string.IsNullOrWhiteSpace(scope);
        return new AnalyticsStructuredPlan(needsClarification ? "clarification" : "query", kpi, scope, "last_5_months",
            asksGlobal ? "month_and_tenant" : "month", asksGlobal ? "bar" : "line", needsClarification,
            needsClarification ? "Bạn muốn xem Arena hiện tại hay toàn hệ thống?" : "");
    }

    private static AnalyticsStructuredPlan SanitizePlan(AnalyticsStructuredPlan plan)
    {
        var intent = plan.Intent?.Trim().ToLowerInvariant() ?? "";
        var kpi = plan.KpiId?.Trim().ToLowerInvariant() ?? "";
        var scope = plan.Scope?.Trim() ?? "";
        if (scope.Equals("Tenant", StringComparison.OrdinalIgnoreCase)) scope = "Tenant";
        if (scope.Equals("Global", StringComparison.OrdinalIgnoreCase)) scope = "Global";
        var time = plan.TimeRange?.Trim().ToLowerInvariant() ?? "";
        var group = plan.GroupBy?.Trim().ToLowerInvariant() ?? "";
        var chart = plan.Chart?.Trim().ToLowerInvariant() ?? "";
        var valid = (intent is "query" or "clarification") && SupportedKpis.Contains(kpi)
            && (scope.Length == 0 || scope.Equals("Tenant", StringComparison.OrdinalIgnoreCase) || scope.Equals("Global", StringComparison.OrdinalIgnoreCase))
            && time == "last_5_months" && (group is "month" or "month_and_tenant") && (chart is "line" or "bar" or "table");
        if (!valid)
            return new AnalyticsStructuredPlan("clarification", "", "", "last_5_months", "month", "table", true,
                "Mình chưa thể phân tích yêu cầu này một cách an toàn. Vui lòng hỏi về doanh thu hoặc hoàn tiền trong 5 tháng gần nhất.");
        return plan with { Intent = intent, KpiId = kpi, Scope = scope, TimeRange = time, GroupBy = group, Chart = chart,
            NeedsClarification = plan.NeedsClarification || intent == "clarification", ClarificationQuestion = plan.ClarificationQuestion?.Trim() ?? "" };
    }

    private static string? ResolveClarificationScope(string answer)
    {
        var normalized = NormalizeQuestion(answer);
        if (normalized.Contains("toan he thong") || normalized.Contains("tat ca") || normalized.Contains("global")) return "Global";
        if (normalized.Contains("arena cua toi") || normalized.Contains("tenant") || normalized.Contains("hien tai")) return "Tenant";
        return null;
    }

    private static string BuildAnswer(AnalyticsStructuredPlan plan, AnalyticsCopilotRevenueDashboard dashboard)
    {
        if (dashboard.RevenueByArena.All(point => point.TransactionCount == 0))
            return $"Không có giao dịch phù hợp trong 5 tháng gần nhất ở phạm vi {dashboard.Scope}.";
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
        var raw = $"analytics-copilot:v6:{actor.Role.ToLowerInvariant()}:{scope}:{now:yyyy-MM}:{normalizedQuestion}";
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

    private static bool IsUnambiguousNetRevenueQuestion(string normalized) => Regex.IsMatch(normalized,
        @"^(?:cho toi xem\s+)?(?:tong\s+)?doanh thu thuan cua (?:tat ca (?:cac )?arena|arena hien tai) trong 5 thang gan nhat[?.!\s]*$");

    private static bool HasUnsupportedMetricRequest(string question)
    {
        var normalized = NormalizeQuestion(question);
        if (Regex.IsMatch(normalized, @"\b(?:du bao|du doan|forecast|predict|prediction)\b")) return true;
        var asksCount = Regex.IsMatch(normalized, @"\b(?:bao nhieu|so luong|tong so|how many|count|number of)\b");
        var countsEntities = Regex.IsMatch(normalized, @"\b(?:thanh vien|nguoi dung|nguoi choi|giao dich|tai khoan|members?|users?|players?|transactions?|accounts?)\b");
        return asksCount && countsEntities;
    }

    private static bool HasUnsupportedTimeRequest(string question)
    {
        var normalized = NormalizeQuestion(question);
        if (Regex.IsMatch(normalized, @"\b(?:19|20)\d{2}\b|\bthang\s+(?:0?[1-9]|1[0-2])\b|\b(?:quy\s*[1-4]|quarter|q[1-4]|today|yesterday|tomorrow|hom nay|hom qua|ngay mai|nam nay|nam truoc|thang nay|thang truoc|this year|last year|this month|last month|this week|last week|tuan nay|tuan truoc|sap toi|tiep theo|ke tiep|next|future)\b"))
            return true;
        foreach (Match duration in Regex.Matches(normalized, @"\b(?<number>\d+)\s*(?<unit>thang|months?|years?|nam|days?|ngay|weeks?|tuan)\b"))
            if (duration.Groups["number"].Value != "5" || !Regex.IsMatch(duration.Groups["unit"].Value, @"^(?:thang|months?)$")) return true;
        if (Regex.IsMatch(normalized, @"\b(?:last|past)\s+(?:one|two|three|four|six|seven|eight|nine|ten|twelve)\s+months?\b")) return true;
        return false;
    }

    private static List<string> FindExplicitKpis(string question)
    {
        var normalized = NormalizeQuestion(question);
        var result = new List<string>();
        if (normalized.Contains("doanh thu thuan") || normalized.Contains("net revenue")) result.Add("net_revenue");
        if (normalized.Contains("doanh thu gop") || normalized.Contains("gross revenue")) result.Add("gross_revenue");
        if (normalized.Contains("hoan tien") || normalized.Contains("refund")) result.Add("refund_amount");
        return result;
    }

    private static List<string> FindExplicitScopes(string question)
    {
        var normalized = NormalizeQuestion(question);
        var result = new List<string>();
        if (normalized.Contains("arena hien tai") || normalized.Contains("arena cua toi") || normalized.Contains("current arena") || normalized.Contains("my arena")) result.Add("Tenant");
        if (AnalyticsCopilotQuestionGuard.HasGlobalScope(normalized)) result.Add("Global");
        return result;
    }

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
