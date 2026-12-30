using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Matches;

namespace TicTacToang.Application.Services;

public sealed class FairPlayScannerService(IApplicationStore store, IManagementInsightNarrator narrator)
{
    public async Task<IReadOnlyList<FairPlayFlag>> ScanAsync(CancellationToken cancellationToken = default)
    {
        var completedHumanMatches = store.Matches
            .Where(match => match.Status == MatchStatus.Completed && !match.Players.Any(player => player.IsAi))
            .ToList();
        var statistics = completedHumanMatches
            .SelectMany(match => match.Players.Where(player => player.PlayerId.HasValue).Select(player => new
            {
                Player = player,
                Match = match,
                Timings = match.Moves.Where(move => move.Marker == player.Marker).Select(move => move.TimeTakenSeconds).ToList(),
                Won = match.Result.Winner == player.Marker
            }))
            .GroupBy(entry => entry.Player.PlayerId!.Value);

        var results = new List<FairPlayFlag>();
        foreach (var group in statistics)
        {
            var matches = group.ToList();
            if (matches.Count < 3) continue;
            var wins = matches.Count(entry => entry.Won);
            var winRate = Math.Round(wins * 100d / matches.Count, 1);
            var averageSeconds = Math.Round(matches.SelectMany(entry => entry.Timings).DefaultIfEmpty(0).Average(), 1);
            var reasons = new List<string>();
            var risk = 0;

            if (winRate >= 80 && averageSeconds <= 5)
            {
                risk += 75;
                reasons.Add("High win rate combined with unusually fast move timing");
            }
            else if (winRate >= 70 && averageSeconds <= 8)
            {
                risk += 50;
                reasons.Add("Above-average win rate combined with fast move timing");
            }
            else if (winRate >= 90)
            {
                risk += 35;
                reasons.Add("Very high win rate across completed matches");
            }

            if (risk == 0) continue;
            var player = store.Players.FirstOrDefault(candidate => candidate.Id == group.Key);
            if (player is null) continue;
            var provisional = new FairPlayFlag(player.Id, player.Name, matches.Count, wins, winRate, averageSeconds,
                Math.Min(risk, 100), reasons, "Review required", new ManagementNarrative("Fair play review", "Rule-based signal detected.", "No automatic action."));
            var generatedNarrative = await narrator.TryNarrateFairPlayAsync(provisional, cancellationToken);
            results.Add(provisional with
            {
                Narrative = generatedNarrative ?? new ManagementNarrative(
                    "Fair play review required",
                    $"{player.Name} won {winRate:N1}% of {matches.Count} completed human matches with an average move time of {averageSeconds:N1} seconds.",
                    "This is only a review flag. Inspect replay and account context; do not apply an automatic sanction.")
            });
        }

        return results.OrderByDescending(flag => flag.RiskScore).ThenByDescending(flag => flag.WinRate).ToList();
    }
}
