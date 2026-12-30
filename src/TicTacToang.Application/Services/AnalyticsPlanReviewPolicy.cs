using TicTacToang.Application.Contracts;

namespace TicTacToang.Application.Services;

/// <summary>Free deterministic gate that calls a second model only for ambiguous or high-impact plans.</summary>
public sealed class AnalyticsPlanReviewPolicy
{
    public bool RequiresReview(string question, AnalyticsStructuredPlan plan)
    {
        if (plan.NeedsClarification || string.IsNullOrWhiteSpace(plan.Scope)) return false;

        var normalized = AnalyticsCopilotQuestionGuard.Normalize(question);
        var asksComparison = normalized.Contains("so sanh") || normalized.Contains("compare") || normalized.Contains("arena");
        var asksForecast = normalized.Contains("du doan") || normalized.Contains("forecast") || normalized.Contains("xu huong") || normalized.Contains("trend");
        var invalidShape = plan.Intent is not ("query" or "clarification") ||
            plan.Scope is not ("Tenant" or "Global") ||
            plan.GroupBy is not ("month" or "tenant" or "month_and_tenant") ||
            plan.Chart is not ("line" or "bar" or "table");
        var comparisonMismatch = asksComparison && plan.GroupBy is not ("tenant" or "month_and_tenant");
        var forecastMismatch = asksForecast && plan.Chart != "line";

        return invalidShape || plan.Scope == "Global" || asksComparison || asksForecast || comparisonMismatch || forecastMismatch;
    }
}
