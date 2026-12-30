namespace TicTacToang.Domain.Analytics;

public sealed record AiAnalysisAudit(
    Guid Id,
    string MatchId,
    Guid RequestedBy,
    int MoveNumber,
    string BoardHash,
    string Provider,
    string Model,
    string RecommendedMove,
    DateTimeOffset CreatedAt);
