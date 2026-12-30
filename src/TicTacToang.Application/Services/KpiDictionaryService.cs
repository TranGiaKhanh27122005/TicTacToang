using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Players;

namespace TicTacToang.Application.Services;

public sealed class KpiDictionaryService
{
    private static readonly IReadOnlyList<PlayerRole> AllRoles = [
        PlayerRole.Player, PlayerRole.Moderator, PlayerRole.Analyst, PlayerRole.Manager, PlayerRole.Admin
    ];

    private static readonly IReadOnlyList<PlayerRole> BusinessReaders = [
        PlayerRole.Analyst, PlayerRole.Manager, PlayerRole.Admin
    ];

    private static readonly IReadOnlyList<KpiRule> Rules =
    [
        new("my_match_history", "My Match History", "Completed matches belonging to the signed-in player.",
            "Count completed matches where PlayerId is the current user.", "matches", "Matches", KpiScope.Own,
            AllRoles, ["Tháng này tôi đã hoàn thành bao nhiêu trận?"]),
        new("my_match_win_rate", "My Win Rate", "Personal win rate across completed matches.",
            "Wins / completed matches * 100.", "percent", "Matches", KpiScope.Own,
            AllRoles, ["Tỷ lệ thắng của tôi trong 30 ngày gần đây là bao nhiêu?"]),
        new("gross_revenue", "Gross Membership Revenue", "Successful membership payments before refunds.",
            "Sum successful payment amounts.", "USD", "MembershipTransactions", KpiScope.Global,
            BusinessReaders, ["Doanh thu gộp theo tháng của tenant tôi trong năm 2026 là bao nhiêu?"]),
        new("refund_amount", "Refund Amount", "Total value of completed membership refunds.",
            "Sum refunded transaction amounts.", "USD", "MembershipTransactions", KpiScope.Global,
            BusinessReaders, ["Hiển thị số tiền hoàn theo tháng của tenant tôi."]),
        new("net_revenue", "Net Membership Revenue", "Revenue after deducting refunds.",
            "Successful payments - refunded amounts.", "USD", "MembershipTransactions", KpiScope.Global,
            BusinessReaders, ["Doanh thu thuần theo tháng của tenant tôi trong năm 2026 là bao nhiêu?"]),
        new("premium_members", "Active Premium Members", "Distinct active players whose Premium access has not expired.",
            "Count active players with Premium access at query time.", "players", "Players", KpiScope.Global,
            BusinessReaders, ["Tenant tôi hiện có bao nhiêu thành viên Premium đang hoạt động?"]),
        new("premium_conversion", "Premium Conversion Rate", "Share of active players with Premium access.",
            "Active Premium members / active players * 100.", "percent", "Players", KpiScope.Global,
            BusinessReaders, ["Tỷ lệ chuyển đổi Premium của tenant trong tháng này là bao nhiêu?"]),
        new("match_usage", "Completed Match Usage", "Completed game sessions and their usage trend.",
            "Count completed matches; group by date, mode, or board size.", "matches", "Matches", KpiScope.Global,
            BusinessReaders, ["Số trận đã hoàn thành theo tháng của tenant tôi là bao nhiêu?"]),
        new("revenue_forecast", "Revenue Forecast", "Next-month membership revenue forecast based on the revenue ledger.",
            "Three-month weighted average plus trend adjustment.", "USD", "MembershipTransactions", KpiScope.Global,
            [PlayerRole.Manager, PlayerRole.Admin], ["Dự báo doanh thu thuần tháng tiếp theo của tenant tôi."]),
        new("fair_play_signals", "Fair Play Review Signals", "Rule-based review flags from win rate and average move time.",
            "Flag when documented risk thresholds are crossed; no automatic sanction.", "flags", "Matches, Players", KpiScope.Global,
            [PlayerRole.Moderator, PlayerRole.Manager, PlayerRole.Admin], ["Liệt kê các cờ fair-play cần xem xét trong tenant của tôi."]),
        new("tenant_comparison", "Tenant Revenue Comparison", "Cross-tenant comparison of membership revenue and Premium adoption.",
            "Aggregate tenant-scoped KPI values and compare them.", "USD", "Tenants, Players, MembershipTransactions", KpiScope.Global,
            [PlayerRole.Admin], ["So sánh doanh thu thuần giữa Arena Vietnam và Arena Singapore trong năm 2026."])
    ];

    public IReadOnlyList<KpiCatalogItem> GetAvailable(PlayerView player)
    {
        var role = ParseRole(player.Role);
        return Rules
            .Where(rule => rule.AllowedRoles.Contains(role))
            .Select(rule => ToItem(rule, MaximumScopeFor(role, rule.MaximumScope)))
            .OrderBy(item => item.Name)
            .ToList();
    }

    public AnalyticsPlanValidationResult Validate(PlayerView player, AnalyticsPlanValidationRequest request)
    {
        var rule = Rules.FirstOrDefault(candidate => candidate.Id.Equals(request.KpiId, StringComparison.OrdinalIgnoreCase));
        if (rule is null)
        {
            return new AnalyticsPlanValidationResult(false, "The requested KPI is not in the approved KPI dictionary.");
        }

        var role = ParseRole(player.Role);
        if (!rule.AllowedRoles.Contains(role))
        {
            return new AnalyticsPlanValidationResult(false, "Your role is not allowed to ask for this KPI.");
        }

        if (!Enum.TryParse<KpiScope>(request.RequestedScope, true, out var requestedScope))
        {
            return new AnalyticsPlanValidationResult(false, "Requested scope must be Own, Tenant, or Global.");
        }

        var allowedScope = MaximumScopeFor(role, rule.MaximumScope);
        if (requestedScope > allowedScope)
        {
            return new AnalyticsPlanValidationResult(false,
                $"Your role can access this KPI only at {allowedScope} scope or below.", allowedScope.ToString(), ToItem(rule, allowedScope));
        }

        return new AnalyticsPlanValidationResult(true, "KPI and scope are approved.", requestedScope.ToString(), ToItem(rule, allowedScope));
    }

    private static PlayerRole ParseRole(string role) =>
        Enum.TryParse<PlayerRole>(role, true, out var parsed) ? parsed : PlayerRole.Player;

    private static KpiScope MaximumScopeFor(PlayerRole role, KpiScope definitionMaximum)
    {
        var roleMaximum = role switch
        {
            PlayerRole.Player => KpiScope.Own,
            PlayerRole.Moderator => KpiScope.Tenant,
            PlayerRole.Analyst => KpiScope.Tenant,
            PlayerRole.Manager => KpiScope.Tenant,
            PlayerRole.Admin => KpiScope.Global,
            _ => KpiScope.Own
        };
        return (KpiScope)Math.Min((int)roleMaximum, (int)definitionMaximum);
    }

    private static KpiCatalogItem ToItem(KpiRule rule, KpiScope availableScope) => new(
        rule.Id, rule.Name, rule.Description, rule.Formula, rule.Unit, rule.DataSources,
        rule.MaximumScope.ToString(), availableScope.ToString(),
        rule.AllowedRoles.Select(role => role.ToString()).ToList(), rule.ExampleQuestions);

    private enum KpiScope { Own = 1, Tenant = 2, Global = 3 }

    private sealed record KpiRule(
        string Id,
        string Name,
        string Description,
        string Formula,
        string Unit,
        string DataSources,
        KpiScope MaximumScope,
        IReadOnlyList<PlayerRole> AllowedRoles,
        IReadOnlyList<string> ExampleQuestions);
}
