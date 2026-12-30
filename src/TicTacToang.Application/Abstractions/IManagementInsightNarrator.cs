using TicTacToang.Application.Contracts;

namespace TicTacToang.Application.Abstractions;

public interface IManagementInsightNarrator
{
    Task<ManagementNarrative?> TryNarrateRevenueAsync(RevenueForecastEvidence evidence, CancellationToken cancellationToken = default);
    Task<ManagementNarrative?> TryNarrateFairPlayAsync(FairPlayFlag flag, CancellationToken cancellationToken = default);
}
