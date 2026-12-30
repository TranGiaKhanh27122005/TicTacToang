using System.Text.Json.Serialization;
using TicTacToang.Domain.Common;

namespace TicTacToang.Domain.Matches;

public enum GameMode { SinglePlayer, Multiplayer, Local }
public enum MatchStatus { Waiting, Active, Completed, Abandoned }
public enum Marker { X, O, A }
public enum WinReason { FiveInRow, Timeout, Resignation, DrawAgreement, Aborted }
public enum AiDifficulty { Easy, Medium, Hard }

public sealed record Coordinate(int Row, int Column);

public sealed record MatchPlayer(
    Guid? PlayerId,
    string Name,
    Marker Marker,
    string Avatar = "",
    bool IsAi = false,
    AiDifficulty? AiDifficulty = null,
    int Rank = 1200,
    string DisplayMarker = "")
{
    public string MarkerLabel => string.IsNullOrWhiteSpace(DisplayMarker) ? Marker.ToString() : DisplayMarker;
}

public sealed record Move(int Number, Marker Marker, int Row, int Column, DateTimeOffset PlayedAt, int TimeTakenSeconds);

public sealed class MatchResult
{
    public Marker? Winner { get; set; }
    public bool IsDraw { get; set; }
    public WinReason? Reason { get; set; }
    public List<Coordinate> WinningTiles { get; set; } = [];
}

public sealed class Match
{
    public string Id { get; init; } = $"game-{Guid.NewGuid():N}";
    public int BoardSize { get; init; }
    public string BoardStyle { get; init; } = "Classic";
    public GameMode Mode { get; init; }
    public int TimeControlSeconds { get; init; }
    public MatchPlayer PlayerX { get; init; } = null!;
    [JsonInclude] public MatchPlayer PlayerO { get; private set; } = null!;
    [JsonInclude] public MatchPlayer? PlayerA { get; private set; }
    [JsonInclude] public Marker CurrentTurn { get; private set; } = Marker.X;
    [JsonInclude] public MatchStatus Status { get; private set; }
    public List<Move> Moves { get; init; } = [];
    [JsonInclude] public MatchResult Result { get; private set; } = new();
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    [JsonInclude] public DateTimeOffset? CompletedAt { get; private set; }

    public IReadOnlyList<MatchPlayer> Players => PlayerA is null ? [PlayerX, PlayerO] : [PlayerX, PlayerO, PlayerA];

    public static Match Create(
        GameMode mode,
        int boardSize,
        int timeControlSeconds,
        MatchPlayer playerX,
        MatchPlayer playerO,
        MatchPlayer? playerA = null,
        string boardStyle = "Classic")
    {
        if (boardSize is not (10 or 15))
        {
            throw new DomainException("Board size must be 10 or 15.");
        }

        if (timeControlSeconds is < 30 or > 720)
        {
            throw new DomainException("Time control must be between 30 and 720 seconds.");
        }
        if (boardStyle is not ("Classic" or "Modern" or "Minimal"))
        {
            throw new DomainException("Board style must be Classic, Modern, or Minimal.");
        }

        return new Match
        {
            BoardSize = boardSize,
            BoardStyle = boardStyle,
            Mode = mode,
            TimeControlSeconds = timeControlSeconds,
            PlayerX = playerX with { Marker = Marker.X },
            PlayerO = playerO with { Marker = Marker.O },
            PlayerA = playerA is null ? null : playerA with { Marker = Marker.A },
            Status = mode == GameMode.Multiplayer && playerO.PlayerId is null ? MatchStatus.Waiting : MatchStatus.Active
        };
    }

    public void Join(MatchPlayer opponent)
    {
        if (Mode != GameMode.Multiplayer || Status != MatchStatus.Waiting)
        {
            throw new DomainException("This match is not waiting for an opponent.");
        }

        PlayerO = opponent with { Marker = Marker.O };
        Status = MatchStatus.Active;
    }

    public Move Play(Guid? playerId, int row, int column, int timeTakenSeconds = 0)
    {
        RequireActive();
        var player = CurrentPlayer();
        if (Mode != GameMode.Local && !player.IsAi && player.PlayerId != playerId)
        {
            throw new DomainException("It is not your turn.");
        }

        if (row < 0 || row >= BoardSize || column < 0 || column >= BoardSize)
        {
            throw new DomainException("Move is outside the board.");
        }

        if (Moves.Any(move => move.Row == row && move.Column == column))
        {
            throw new DomainException("Tile is already occupied.");
        }

        var move = new Move(Moves.Count + 1, CurrentTurn, row, column, DateTimeOffset.UtcNow, Math.Max(0, timeTakenSeconds));
        Moves.Add(move);

        var winningTiles = FindWinningLine(row, column, CurrentTurn);
        if (winningTiles.Count >= 5)
        {
            Complete(new MatchResult { Winner = CurrentTurn, Reason = WinReason.FiveInRow, WinningTiles = winningTiles });
        }
        else if (Moves.Count == BoardSize * BoardSize)
        {
            Complete(new MatchResult { IsDraw = true, Reason = WinReason.DrawAgreement });
        }
        else
        {
            CurrentTurn = NextTurn();
        }

        return move;
    }

    public void Resign(Guid playerId)
    {
        RequireActive();
        var resigningPlayer = Players.FirstOrDefault(player => player.PlayerId == playerId)
            ?? throw new DomainException("Player is not part of this match.");
        var winner = NextTurn(resigningPlayer.Marker);
        Complete(new MatchResult { Winner = winner, Reason = WinReason.Resignation });
    }

    public void Abort(WinReason reason = WinReason.Aborted)
    {
        if (Status is MatchStatus.Completed or MatchStatus.Abandoned)
        {
            return;
        }

        Status = MatchStatus.Abandoned;
        Result = new MatchResult { Reason = reason };
        CompletedAt = DateTimeOffset.UtcNow;
    }

    public string?[,] BuildBoard(int? throughMove = null)
    {
        var board = new string?[BoardSize, BoardSize];
        foreach (var move in Moves.Take(throughMove ?? Moves.Count))
        {
            board[move.Row, move.Column] = move.Marker.ToString();
        }
        return board;
    }

    private List<Coordinate> FindWinningLine(int row, int column, Marker marker)
    {
        var occupied = Moves.Where(move => move.Marker == marker)
            .Select(move => (move.Row, move.Column)).ToHashSet();
        foreach (var (rowStep, columnStep) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
        {
            var line = new List<Coordinate> { new(row, column) };
            AddDirection(line, occupied, row, column, rowStep, columnStep);
            AddDirection(line, occupied, row, column, -rowStep, -columnStep);
            if (line.Count >= 5)
            {
                return line.OrderBy(tile => tile.Row).ThenBy(tile => tile.Column).ToList();
            }
        }

        return [];
    }

    private MatchPlayer CurrentPlayer() =>
        Players.FirstOrDefault(player => player.Marker == CurrentTurn)
            ?? throw new DomainException("Current turn does not belong to a player.");

    private Marker NextTurn() => NextTurn(CurrentTurn);

    private Marker NextTurn(Marker marker)
    {
        var players = Players;
        var currentIndex = players.ToList().FindIndex(player => player.Marker == marker);
        if (currentIndex < 0)
        {
            throw new DomainException("Turn marker does not belong to this match.");
        }

        return players[(currentIndex + 1) % players.Count].Marker;
    }

    private static void AddDirection(List<Coordinate> line, HashSet<(int Row, int Column)> occupied, int row, int column, int dr, int dc)
    {
        for (var distance = 1; distance < 5; distance++)
        {
            var candidate = (row + dr * distance, column + dc * distance);
            if (!occupied.Contains(candidate))
            {
                break;
            }
            line.Add(new Coordinate(candidate.Item1, candidate.Item2));
        }
    }

    private void Complete(MatchResult result)
    {
        Result = result;
        Status = MatchStatus.Completed;
        CompletedAt = DateTimeOffset.UtcNow;
    }

    private void RequireActive()
    {
        if (Status != MatchStatus.Active)
        {
            throw new DomainException("Match is not active.");
        }
    }
}
