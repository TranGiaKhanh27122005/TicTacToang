using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Membership;

namespace TicTacToang.Application.Services;

public sealed class MembershipRevenueService(IApplicationStore store, IManagementInsightNarrator narrator)
{
    public async Task<MembershipRevenueSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var months = Enumerable.Range(0, 6)
            .Select(offset => new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(offset - 5))
            .ToList();
        var succeeded = store.MembershipTransactions
            .Where(transaction => transaction.Status is MembershipTransactionStatus.Succeeded or MembershipTransactionStatus.Refunded)
            .ToList();
        var timeline = months.Select(month =>
        {
            var inMonth = succeeded.Where(transaction => transaction.OccurredAt.Year == month.Year && transaction.OccurredAt.Month == month.Month).ToList();
            var payments = inMonth.Where(transaction => transaction.Kind == MembershipTransactionKind.Payment).Sum(transaction => transaction.AmountUsd);
            var refunds = inMonth.Where(transaction => transaction.Kind == MembershipTransactionKind.Refund).Sum(transaction => transaction.AmountUsd);
            return new MonthlyRevenuePoint(month.ToString("yyyy-MM"), payments, refunds, payments - refunds,
                inMonth.Where(transaction => transaction.Kind == MembershipTransactionKind.Payment).Select(transaction => transaction.PlayerId).Distinct().Count());
        }).ToList();

        var gross = timeline.Sum(point => point.Payments);
        var refunds = timeline.Sum(point => point.Refunds);
        var current = timeline[^1].NetRevenue;
        var previous = timeline[^2].NetRevenue;
        var predicted = PredictNextMonth(timeline.Select(point => point.NetRevenue).ToList());
        var activePremium = store.Players.Count(player => player.HasPremiumAccess(now));
        var evidence = new RevenueForecastEvidence(timeline, current, previous, predicted, activePremium);
        var generatedNarrative = await narrator.TryNarrateRevenueAsync(evidence, cancellationToken);
        var percentage = previous == 0 ? 0 : Math.Round((current - previous) * 100m / previous, 1);
        var narrative = generatedNarrative ?? new ManagementNarrative(
            "Membership revenue forecast",
            $"This month has ${current:N2} in net membership revenue, compared with ${previous:N2} last month.",
            $"The three-month weighted forecast for next month is ${predicted:N2}. Review churn and refund reasons before changing the plan price.");

        return new MembershipRevenueSummary(gross, refunds, gross - refunds, predicted, percentage, activePremium, timeline,
            generatedNarrative is null ? "Deterministic forecast" : "OpenAI", narrative);
    }

    private static decimal PredictNextMonth(IReadOnlyList<decimal> values)
    {
        var recent = values.TakeLast(Math.Min(3, values.Count)).ToList();
        if (recent.Count == 0) return 0;
        var weights = Enumerable.Range(1, recent.Count).ToList();
        var weightedAverage = recent.Zip(weights, (value, weight) => value * weight).Sum() / weights.Sum();
        var trend = recent.Count < 2 ? 0 : (recent[^1] - recent[0]) / (recent.Count - 1);
        return Math.Max(0, Math.Round(weightedAverage + trend * .35m, 2));
    }
}
