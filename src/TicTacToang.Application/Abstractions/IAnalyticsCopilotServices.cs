using TicTacToang.Application.Contracts;

namespace TicTacToang.Application.Abstractions;

public interface IAnalyticsPlanInterpreter
{
    string ProviderName => "LLM structured plan";
    Task<AnalyticsStructuredPlan?> TryPlanAsync(AnalyticsPlanPrompt prompt, CancellationToken cancellationToken = default);
}

public interface IAnalyticsPlanReviewer
{
    Task<AnalyticsPlanReview?> ReviewAsync(AnalyticsPlanReviewPrompt prompt, CancellationToken cancellationToken = default);
}

public interface IAnalyticsCopilotCache
{
    Task<string?> GetAsync(string cacheKey, CancellationToken cancellationToken = default);
    Task SetAsync(string cacheKey, string payload, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);
}

public interface IAnalyticsQueryAudit
{
    Task RecordAsync(AnalyticsQueryAuditEntry entry, CancellationToken cancellationToken = default);
}
