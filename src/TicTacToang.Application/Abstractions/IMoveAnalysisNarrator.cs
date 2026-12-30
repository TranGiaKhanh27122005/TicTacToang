using TicTacToang.Application.Contracts;

namespace TicTacToang.Application.Abstractions;

public interface IMoveAnalysisNarrator
{
    Task<MoveNarrative?> TryNarrateAsync(MoveAnalysisEvidence evidence, CancellationToken cancellationToken = default);
}
