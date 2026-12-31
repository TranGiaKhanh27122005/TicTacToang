using TicTacToang.Domain.Matches;

namespace TicTacToang.Application.Contracts;

public sealed record RegisterRequest(string Name, string Username, string Email, string Password, string Country);
public sealed record LoginRequest(string UsernameOrEmail, string Password);
public sealed record UpdateProfileRequest(string Name, string Username, string Email, string Country, string Avatar);
public sealed record CreateRoomRequest(
    string Name,
    int Capacity,
    int BoardSize,
    string BoardStyle,
    int TimeToThinkSeconds,
    string Marker = "X",
    int HostPosition = 1);
public sealed record CreateMatchRequest(GameMode Mode, int BoardSize, int TimeControlSeconds, Guid PlayerId, AiDifficulty Difficulty = AiDifficulty.Medium);
public sealed record PlayMoveRequest(Guid? PlayerId, int Row, int Column, int TimeTakenSeconds = 0);
public sealed record AuthResult(PlayerView Player, string Token, int SessionVersion, DateTimeOffset ExpiresAt);

public sealed record AdminUserQuery(string? Search, string? Role, string? Status, string? Premium);

public sealed record AdminDashboardStats(
    int TotalUsers,
    int ActiveUsers,
    int InactiveUsers,
    int PremiumUsers,
    int TotalMatches,
    int ActiveMatches,
    int CompletedMatches,
    int OpenRooms,
    int RoomsCreated,
    int MovesPlayed,
    double AverageMovesPerMatch,
    int TenByTenMatches,
    int FifteenByFifteenMatches);

public sealed record SuspiciousMatchReport(
    string MatchId,
    string Mode,
    string Status,
    string PlayerX,
    string PlayerO,
    int MoveCount,
    double AverageSecondsPerMove,
    int Severity,
    IReadOnlyList<string> Reasons);

public sealed record AiDifficultyAnalytics(
    string Difficulty,
    int Matches,
    int PlayerWins,
    int AiWins,
    int Draws,
    double PlayerWinRate,
    double AverageMoves);

public sealed record AiAnalyticsSummary(
    int TotalAiMatches,
    int PlayerWins,
    int AiWins,
    int Draws,
    double PlayerWinRate,
    IReadOnlyList<AiDifficultyAnalytics> ByDifficulty);

public sealed record MoveAnalysisCandidate(
    int Row,
    int Column,
    double Score,
    bool WinsImmediately,
    bool BlocksOpponentWin,
    int LongestLine,
    string Reason);

public sealed record MoveAnalysisEvidence(
    string MatchId,
    int BoardSize,
    int MoveNumber,
    string CurrentMarker,
    IReadOnlyList<MoveAnalysisCandidate> Candidates,
    string DeterministicSummary);

public sealed record MoveNarrative(string Title, string Explanation, string Advice);

public sealed record MoveAnalysisResult(
    MoveAnalysisCandidate RecommendedMove,
    IReadOnlyList<MoveAnalysisCandidate> Alternatives,
    string RiskLevel,
    string Summary,
    string Provider,
    string Model,
    MoveNarrative Narrative);

public sealed record MonthlyRevenuePoint(string Month, decimal Payments, decimal Refunds, decimal NetRevenue, int PayingMembers);
public sealed record RevenueForecastEvidence(
    IReadOnlyList<MonthlyRevenuePoint> MonthlyRevenue,
    decimal CurrentMonthRevenue,
    decimal PreviousMonthRevenue,
    decimal PredictedNextMonthRevenue,
    int ActivePremiumMembers);
public sealed record ManagementNarrative(string Title, string Summary, string Recommendation);
public sealed record MembershipRevenueSummary(
    decimal GrossRevenue,
    decimal Refunds,
    decimal NetRevenue,
    decimal PredictedNextMonthRevenue,
    decimal MonthOverMonthPercent,
    int ActivePremiumMembers,
    IReadOnlyList<MonthlyRevenuePoint> MonthlyRevenue,
    string Provider,
    ManagementNarrative Narrative);

public sealed record ArenaRevenuePoint(
    string Month,
    Guid TenantId,
    string TenantName,
    decimal GrossRevenue,
    decimal Refunds,
    decimal NetRevenue,
    int PayingMembers,
    int? TransactionCount = null);

public sealed record AnalyticsCopilotRevenueDashboard(
    string Scope,
    IReadOnlyList<ArenaRevenuePoint> RevenueByArena,
    DateTimeOffset GeneratedAt,
    DateTimeOffset RefreshAfter,
    int RefreshesRemaining,
    DateTimeOffset WindowStart);

public sealed record AnalyticsCopilotQuestionRequest(string Question);

public sealed record AnalyticsStructuredPlan(
    string Intent,
    string KpiId,
    string Scope,
    string TimeRange,
    string GroupBy,
    string Chart,
    bool NeedsClarification,
    string ClarificationQuestion);

public sealed record AnalyticsPlanPrompt(
    string Question,
    string Role,
    string TenantName,
    IReadOnlyList<string> AllowedKpis);

public sealed record AnalyticsPlanReviewPrompt(
    string Question,
    string Role,
    IReadOnlyList<string> AllowedKpis,
    AnalyticsStructuredPlan ProposedPlan);

public sealed record AnalyticsPlanReview(bool Approved, string Reason);

public sealed record AnalyticsCopilotQuestionResult(
    bool NeedsClarification,
    string Message,
    AnalyticsStructuredPlan Plan,
    AnalyticsCopilotRevenueDashboard? Dashboard,
    string Provider,
    bool FromCache);

public sealed record AnalyticsQueryAuditEntry(
    Guid ActorId,
    Guid? TenantId,
    string Role,
    string QuestionHash,
    AnalyticsStructuredPlan? Plan,
    string Provider,
    string Outcome,
    bool FromCache,
    int DurationMilliseconds,
    int RowCount,
    DateTimeOffset CreatedAt);

public sealed record KpiCatalogItem(
    string Id,
    string Name,
    string Description,
    string Formula,
    string Unit,
    string DataSources,
    string MaximumScope,
    string AvailableScope,
    IReadOnlyList<string> AllowedRoles,
    IReadOnlyList<string> ExampleQuestions);

public sealed record AnalyticsPlanValidationRequest(string KpiId, string RequestedScope);
public sealed record AnalyticsPlanValidationResult(
    bool Allowed,
    string Message,
    string? EffectiveScope = null,
    KpiCatalogItem? Kpi = null);

public sealed record FairPlayFlag(
    Guid PlayerId,
    string PlayerName,
    int CompletedMatches,
    int Wins,
    double WinRate,
    double AverageSecondsPerMove,
    int RiskScore,
    IReadOnlyList<string> Reasons,
    string ReviewStatus,
    ManagementNarrative Narrative);

public sealed record PlayerView(
    Guid Id,
    string Name,
    string Username,
    string Email,
    string Country,
    string Role,
    bool IsActive,
    bool IsPremium,
    DateTimeOffset? SubscriptionEndDate,
    string Avatar,
    Guid TenantId,
    string TenantCode,
    string TenantName,
    int SessionVersion = 1);
