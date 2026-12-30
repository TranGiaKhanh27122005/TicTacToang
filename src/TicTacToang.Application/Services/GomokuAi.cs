using TicTacToang.Domain.Matches;

namespace TicTacToang.Application.Services;

public sealed class GomokuAi
{
    private const int HardSearchDepth = 2;
    private const int HardCandidateLimit = 10;
    private const int WinScore = 10_000_000;

    public Coordinate ChooseMove(Match match, AiDifficulty difficulty)
    {
        var board = match.BuildBoard();
        var empty = EmptyTiles(board, match.BoardSize).ToList();
        if (empty.Count == 0) throw new InvalidOperationException("There are no available moves.");

        if (difficulty == AiDifficulty.Easy)
        {
            var previous = match.Moves.LastOrDefault(move => move.Marker != match.CurrentTurn);
            var adjacent = previous is null ? [] : empty.Where(tile =>
                Math.Abs(tile.Row - previous.Row) <= 1 && Math.Abs(tile.Column - previous.Column) <= 1).ToList();
            return adjacent.Count > 0 ? adjacent[Random.Shared.Next(adjacent.Count)] : empty[Random.Shared.Next(empty.Count)];
        }

        var opponents = match.Players
            .Where(player => player.Marker != match.CurrentTurn)
            .Select(player => player.Marker)
            .ToList();

        if (difficulty == AiDifficulty.Hard && opponents.Count == 1)
        {
            return ChooseMinimaxMove(board, match.CurrentTurn, opponents[0], match.BoardSize);
        }

        return empty.FirstOrDefault(tile => WouldWin(board, tile, match.CurrentTurn, match.BoardSize))
            ?? empty.FirstOrDefault(tile => opponents.Any(opponent => WouldWin(board, tile, opponent, match.BoardSize)))
            ?? ScoreMoves(board, empty, match.CurrentTurn, opponents, match.BoardSize);
    }

    private static Coordinate ChooseMinimaxMove(string?[,] board, Marker bot, Marker opponent, int size)
    {
        var candidates = CandidateMoves(board, size, bot, opponent);
        var best = candidates[0];
        var bestScore = int.MinValue;
        var alpha = int.MinValue + 1;
        const int beta = int.MaxValue;

        foreach (var candidate in candidates)
        {
            board[candidate.Row, candidate.Column] = bot.ToString();
            var score = HasFiveInRow(board, candidate, bot, size)
                ? WinScore
                : Minimax(board, HardSearchDepth - 1, alpha, beta, false, bot, opponent, size);
            board[candidate.Row, candidate.Column] = null;

            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
            alpha = Math.Max(alpha, bestScore);
        }

        return best;
    }

    private static int Minimax(string?[,] board, int depth, int alpha, int beta, bool maximizing, Marker bot, Marker opponent, int size)
    {
        if (depth == 0)
        {
            return EvaluateBoard(board, bot, opponent, size);
        }

        var current = maximizing ? bot : opponent;
        var choices = CandidateMoves(board, size, current, maximizing ? opponent : bot);
        if (choices.Count == 0)
        {
            return 0;
        }

        if (maximizing)
        {
            var best = int.MinValue + 1;
            foreach (var choice in choices)
            {
                board[choice.Row, choice.Column] = current.ToString();
                var score = HasFiveInRow(board, choice, current, size)
                    ? WinScore + depth
                    : Minimax(board, depth - 1, alpha, beta, false, bot, opponent, size);
                board[choice.Row, choice.Column] = null;
                best = Math.Max(best, score);
                alpha = Math.Max(alpha, best);
                if (beta <= alpha) break;
            }
            return best;
        }

        var minimum = int.MaxValue;
        foreach (var choice in choices)
        {
            board[choice.Row, choice.Column] = current.ToString();
            var score = HasFiveInRow(board, choice, current, size)
                ? -WinScore - depth
                : Minimax(board, depth - 1, alpha, beta, true, bot, opponent, size);
            board[choice.Row, choice.Column] = null;
            minimum = Math.Min(minimum, score);
            beta = Math.Min(beta, minimum);
            if (beta <= alpha) break;
        }
        return minimum;
    }

    private static List<Coordinate> CandidateMoves(string?[,] board, int size, Marker current, Marker other)
    {
        var empty = EmptyTiles(board, size).ToList();
        if (empty.Count == size * size)
        {
            return [new Coordinate(size / 2, size / 2)];
        }

        var nearby = empty.Where(tile => HasOccupiedNeighbor(board, tile, size)).ToList();
        var pool = nearby.Count > 0 ? nearby : empty;
        return pool
            .OrderByDescending(tile => Score(board, tile, current, size) + Score(board, tile, other, size) * 0.95)
            .ThenBy(tile => Math.Abs(tile.Row - size / 2) + Math.Abs(tile.Column - size / 2))
            .Take(HardCandidateLimit)
            .ToList();
    }

    private static bool HasOccupiedNeighbor(string?[,] board, Coordinate tile, int size)
    {
        for (var row = Math.Max(0, tile.Row - 2); row <= Math.Min(size - 1, tile.Row + 2); row++)
        for (var column = Math.Max(0, tile.Column - 2); column <= Math.Min(size - 1, tile.Column + 2); column++)
            if (board[row, column] is not null) return true;
        return false;
    }

    private static int EvaluateBoard(string?[,] board, Marker bot, Marker opponent, int size) =>
        EvaluateMarker(board, bot, opponent, size) - EvaluateMarker(board, opponent, bot, size);

    private static int EvaluateMarker(string?[,] board, Marker marker, Marker blockingMarker, int size)
    {
        var weights = new[] { 0, 2, 20, 250, 4_000, WinScore };
        var score = 0;
        foreach (var (dr, dc) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
        for (var row = 0; row < size; row++)
        for (var column = 0; column < size; column++)
        {
            var endRow = row + dr * 4;
            var endColumn = column + dc * 4;
            if (endRow < 0 || endRow >= size || endColumn < 0 || endColumn >= size) continue;

            var marks = 0;
            var blocked = false;
            for (var step = 0; step < 5; step++)
            {
                var value = board[row + dr * step, column + dc * step];
                if (value == blockingMarker.ToString())
                {
                    blocked = true;
                    break;
                }
                if (value == marker.ToString()) marks++;
            }
            if (!blocked) score += weights[marks];
        }
        return score;
    }

    private static Coordinate ScoreMoves(string?[,] board, IEnumerable<Coordinate> choices, Marker marker, IReadOnlyList<Marker> opponents, int size) =>
        choices.OrderByDescending(tile => Score(board, tile, marker, size) + opponents.Max(opponent => Score(board, tile, opponent, size)) * 0.9)
            .ThenBy(tile => Math.Abs(tile.Row - size / 2) + Math.Abs(tile.Column - size / 2)).First();

    private static double Score(string?[,] board, Coordinate tile, Marker marker, int size)
    {
        board[tile.Row, tile.Column] = marker.ToString();
        double best = 0;
        foreach (var (dr, dc) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
        {
            var count = 1 + Count(board, tile, marker, dr, dc, size) + Count(board, tile, marker, -dr, -dc, size);
            best = Math.Max(best, Math.Pow(10, Math.Min(count, 5)));
        }
        board[tile.Row, tile.Column] = null;
        return best;
    }

    private static bool WouldWin(string?[,] board, Coordinate tile, Marker marker, int size)
    {
        board[tile.Row, tile.Column] = marker.ToString();
        var winning = HasFiveInRow(board, tile, marker, size);
        board[tile.Row, tile.Column] = null;
        return winning;
    }

    private static bool HasFiveInRow(string?[,] board, Coordinate tile, Marker marker, int size) =>
        new[] { (1, 0), (0, 1), (1, 1), (1, -1) }
            .Any(direction => 1 + Count(board, tile, marker, direction.Item1, direction.Item2, size)
                + Count(board, tile, marker, -direction.Item1, -direction.Item2, size) >= 5);

    private static int Count(string?[,] board, Coordinate tile, Marker marker, int dr, int dc, int size)
    {
        var count = 0;
        for (var step = 1; step < 5; step++)
        {
            var row = tile.Row + dr * step;
            var col = tile.Column + dc * step;
            if (row < 0 || row >= size || col < 0 || col >= size || board[row, col] != marker.ToString()) break;
            count++;
        }
        return count;
    }

    private static IEnumerable<Coordinate> EmptyTiles(string?[,] board, int size)
    {
        for (var row = 0; row < size; row++)
        for (var col = 0; col < size; col++)
            if (board[row, col] is null) yield return new Coordinate(row, col);
    }
}
