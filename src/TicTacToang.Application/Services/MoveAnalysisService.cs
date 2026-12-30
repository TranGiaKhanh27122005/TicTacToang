using System.Security.Cryptography;
using System.Text;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Analytics;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Matches;

namespace TicTacToang.Application.Services;

public sealed class MoveAnalysisService(IApplicationStore store, IMoveAnalysisNarrator narrator)
{
    public async Task<MoveAnalysisResult> AnalyzeAsync(string matchId, Guid requestedBy, CancellationToken cancellationToken = default)
    {
        var requestingPlayer = store.Players.FirstOrDefault(player => player.Id == requestedBy)
            ?? throw new DomainException("Player not found.");
        requestingPlayer.RequireActive();
        var match = store.Matches.FirstOrDefault(item => item.Id == matchId)
            ?? throw new DomainException("Match not found.");

        if (!match.Players.Any(player => player.PlayerId == requestedBy))
        {
            throw new DomainException("Only a player in this match can request an analysis.");
        }

        if (match.Status != MatchStatus.Active)
        {
            throw new DomainException("Move analysis is only available while a match is active.");
        }

        var currentPlayer = match.Players.First(player => player.Marker == match.CurrentTurn);
        if (!currentPlayer.IsAi && currentPlayer.PlayerId != requestedBy)
        {
            throw new DomainException("Move analysis is available only for the player whose turn it is.");
        }

        var board = match.BuildBoard();
        var candidates = EmptyTiles(board, match.BoardSize)
            .Select(tile => Evaluate(board, tile, match.CurrentTurn, match.Players.Select(player => player.Marker).Where(marker => marker != match.CurrentTurn), match.BoardSize))
            .OrderByDescending(candidate => candidate.WinsImmediately)
            .ThenByDescending(candidate => candidate.BlocksOpponentWin)
            .ThenByDescending(candidate => candidate.Score)
            .ThenBy(candidate => DistanceFromCenter(candidate.Row, candidate.Column, match.BoardSize))
            .Take(3)
            .ToList();

        if (candidates.Count == 0)
        {
            throw new DomainException("There are no available moves to analyze.");
        }

        var recommended = candidates[0];
        var risk = recommended.WinsImmediately ? "Winning move" : recommended.BlocksOpponentWin ? "Critical defense" : recommended.LongestLine >= 4 ? "High opportunity" : "Strategic";
        var deterministicSummary = $"{MarkerLabel(match.CurrentTurn)} should play {Square(recommended.Row, recommended.Column)}. {recommended.Reason}";
        var evidence = new MoveAnalysisEvidence(match.Id, match.BoardSize, match.Moves.Count, match.CurrentTurn.ToString(), candidates, deterministicSummary);
        var generatedNarrative = await narrator.TryNarrateAsync(evidence, cancellationToken);
        var narrative = generatedNarrative ?? new MoveNarrative(
            risk,
            deterministicSummary,
            "Use this analysis in practice or replay mode. The move is a recommendation, not an automatic action.");
        var provider = generatedNarrative is null ? "Heuristic engine" : "OpenAI";
        var model = generatedNarrative is null ? "deterministic-v1" : "configured model";

        store.AiAnalysisAudits.Add(new AiAnalysisAudit(
            Guid.NewGuid(),
            match.Id,
            requestedBy,
            match.Moves.Count,
            BoardHash(match),
            provider,
            model,
            Square(recommended.Row, recommended.Column),
            DateTimeOffset.UtcNow));
        await store.SaveAsync(cancellationToken);

        return new MoveAnalysisResult(recommended, candidates.Skip(1).ToList(), risk, deterministicSummary, provider, model, narrative);
    }

    private static MoveAnalysisCandidate Evaluate(string?[,] board, Coordinate tile, Marker current, IEnumerable<Marker> opponents, int size)
    {
        var offense = EvaluateMarker(board, tile, current, size);
        var defense = opponents.Select(opponent => EvaluateMarker(board, tile, opponent, size)).OrderByDescending(item => item.Score).FirstOrDefault()
            ?? new LineScore(1, 0, 0);
        var wins = offense.LongestLine >= 5;
        var blocks = !wins && defense.LongestLine >= 5;
        var score = (wins ? 1_000_000 : 0) + (blocks ? 500_000 : 0) + offense.Score + defense.Score * 0.9;
        var reason = wins
            ? "It completes five marks in a row."
            : blocks
                ? "It blocks an opponent's immediate five-in-a-row threat."
                : offense.LongestLine >= 4
                    ? $"It creates a strong {offense.LongestLine}-mark line with {offense.OpenEnds} open end(s)."
                    : $"It improves the best available line to {offense.LongestLine} marks.";

        return new MoveAnalysisCandidate(tile.Row, tile.Column, Math.Round(score, 0), wins, blocks, offense.LongestLine, reason);
    }

    private static LineScore EvaluateMarker(string?[,] board, Coordinate tile, Marker marker, int size)
    {
        var best = new LineScore(1, 0, 0);
        foreach (var (dr, dc) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
        {
            var forward = Count(board, tile, marker, dr, dc, size);
            var backward = Count(board, tile, marker, -dr, -dc, size);
            var openEnds = OpenEnd(board, tile, dr, dc, forward, size) + OpenEnd(board, tile, -dr, -dc, backward, size);
            var line = 1 + forward + backward;
            var score = Math.Pow(10, Math.Min(line, 5)) + openEnds * 75;
            if (score > best.Score)
            {
                best = new LineScore(line, openEnds, score);
            }
        }
        return best;
    }

    private static int Count(string?[,] board, Coordinate tile, Marker marker, int dr, int dc, int size)
    {
        var count = 0;
        for (var step = 1; step < 5; step++)
        {
            var row = tile.Row + dr * step;
            var column = tile.Column + dc * step;
            if (row < 0 || row >= size || column < 0 || column >= size || board[row, column] != marker.ToString()) break;
            count++;
        }
        return count;
    }

    private static int OpenEnd(string?[,] board, Coordinate tile, int dr, int dc, int occupied, int size)
    {
        var row = tile.Row + dr * (occupied + 1);
        var column = tile.Column + dc * (occupied + 1);
        return row >= 0 && row < size && column >= 0 && column < size && board[row, column] is null ? 1 : 0;
    }

    private static IEnumerable<Coordinate> EmptyTiles(string?[,] board, int size)
    {
        for (var row = 0; row < size; row++)
        for (var column = 0; column < size; column++)
            if (board[row, column] is null) yield return new Coordinate(row, column);
    }

    private static int DistanceFromCenter(int row, int column, int size) => Math.Abs(row - size / 2) + Math.Abs(column - size / 2);
    private static string Square(int row, int column) => $"row {row + 1}, column {column + 1}";
    private static string MarkerLabel(Marker marker) => $"Player {marker}";
    private static string BoardHash(Match match)
    {
        var payload = string.Join('|', match.Moves.Select(move => $"{move.Marker}:{move.Row}:{move.Column}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
    }

    private sealed record LineScore(int LongestLine, int OpenEnds, double Score);
}
