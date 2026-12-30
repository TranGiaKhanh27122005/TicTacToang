namespace TicTacToang.Application.Contracts;

public sealed record SiteActivityDailyPoint(
    DateOnly Date,
    int UniqueVisitors,
    int Visits);

public sealed record SiteActivityMonth(
    string Scope,
    string Month,
    IReadOnlyList<SiteActivityDailyPoint> Days,
    int TotalUniqueVisitors,
    int TotalVisits,
    DateTimeOffset GeneratedAt);
