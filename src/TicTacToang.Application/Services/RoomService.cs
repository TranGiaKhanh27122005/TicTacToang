using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Matches;
using TicTacToang.Domain.Rooms;

namespace TicTacToang.Application.Services;

public sealed class RoomService(IApplicationStore store, PlayerService players, GomokuAi ai, ApplicationActionRateLimiter? actionLimiter = null)
{
    private readonly ApplicationActionRateLimiter _actionLimiter = actionLimiter ?? new ApplicationActionRateLimiter();
    public IReadOnlyList<GameRoom> List() => store.Rooms.OrderByDescending(room => room.RoomCode).ToList();
    public GameRoom Get(Guid roomId) => store.Rooms.FirstOrDefault(room => room.Id == roomId)
        ?? throw new DomainException("Room not found.");

    public async Task<GameRoom> CreateAsync(Guid hostId, CreateRoomRequest request)
    {
        var host = players.Find(hostId);
        host.RequireActive();
        _actionLimiter.Require("room creation", hostId.ToString("N"), 5, TimeSpan.FromHours(1));
        if (request.Name.Trim().Length is < 3 or > 80) throw new DomainException("Room name must be 3 to 80 characters.");
        if (request.Capacity is not (2 or 3)) throw new DomainException("Room capacity must be 2 or 3.");
        if (request.BoardSize is not (10 or 15)) throw new DomainException("Board size must be 10 or 15.");
        if (request.TimeToThinkSeconds is < 30 or > 720) throw new DomainException("Time control must be between 30 and 720 seconds.");
        if (request.BoardStyle is not ("Classic" or "Modern" or "Minimal")) throw new DomainException("Choose a valid board style.");
        if (request.HostPosition < 1 || request.HostPosition > request.Capacity) throw new DomainException("Host position is outside the room capacity.");
        var room = new GameRoom
        {
            Name = request.Name.Trim(),
            HostId = hostId,
            Capacity = request.Capacity,
            Settings = new RoomSettings
            {
                BoardSize = request.BoardSize,
                BoardStyle = request.BoardStyle,
                TimeToThinkSeconds = request.TimeToThinkSeconds,
                Marker = request.Marker,
                HostPosition = request.HostPosition
            }
        };
        room.AddMember(new RoomMember(host.Id, host.Name, host.Avatar, false, null, request.Marker, "#f6c94d"));
        store.Rooms.Add(room);
        await store.SaveAsync();
        return room;
    }

    public async Task<GameRoom> JoinAsync(Guid roomId, Guid playerId)
    {
        var player = players.Find(playerId);
        player.RequireActive();
        var room = Get(roomId);
        var seatStyle = NextSeatStyle(room);
        room.AddMember(new RoomMember(player.Id, player.Name, player.Avatar, false, null, seatStyle.Marker, seatStyle.Color));
        await store.SaveAsync();
        return room;
    }

    public async Task<GameRoom> AddAiAsync(Guid roomId, Guid hostId, AiDifficulty difficulty)
    {
        players.Find(hostId).RequireActive();
        var room = Get(roomId);
        if (room.HostId != hostId) throw new DomainException("Only the host can configure AI players.");
        var seatStyle = NextSeatStyle(room);
        room.AddMember(new RoomMember(null, $"AI {room.Members.Count} ({difficulty})", "", true, difficulty, seatStyle.Marker, seatStyle.Color));
        await store.SaveAsync();
        return room;
    }

    public async Task PostChatAsync(Guid roomId, Guid senderId, string text)
    {
        var sender = players.Find(senderId);
        sender.RequireActive();
        _actionLimiter.Require("room chat", senderId.ToString("N"), 30, TimeSpan.FromMinutes(1));
        if (text.Trim().Length > 500) throw new DomainException("Chat messages must be 500 characters or fewer.");
        var room = Get(roomId);
        if (!room.Members.Any(member => member.PlayerId == senderId))
        {
            throw new DomainException("Only room members can send chat messages.");
        }
        room.PostMessage(senderId, sender.Name, text);
        await store.SaveAsync();
    }

    public async Task DeleteAsync(Guid roomId, Guid hostId)
    {
        players.Find(hostId).RequireActive();
        var room = Get(roomId);
        if (room.HostId != hostId)
        {
            throw new DomainException("Only the room owner can delete this room.");
        }

        store.Rooms.Remove(room);
        await store.SaveAsync();
    }

    public async Task<Match> StartAsync(Guid roomId, Guid hostId)
    {
        players.Find(hostId).RequireActive();
        var room = Get(roomId);
        room.Start(hostId);
        var orderedMembers = room.Members.ToList();
        var host = orderedMembers.Single(member => member.PlayerId == room.HostId);
        orderedMembers.Remove(host);
        orderedMembers.Insert(room.Settings.HostPosition - 1, host);
        var first = orderedMembers[0];
        var second = orderedMembers[1];
        var third = orderedMembers.Count > 2 ? orderedMembers[2] : null;
        var match = Match.Create(
            room.Members.Any(member => member.IsAi) ? GameMode.SinglePlayer : GameMode.Multiplayer,
            room.Settings.BoardSize,
            room.Settings.TimeToThinkSeconds,
            new MatchPlayer(first.PlayerId, first.Name, Marker.X, first.Avatar, first.IsAi, first.Difficulty, DisplayMarker: first.Marker),
            new MatchPlayer(second.PlayerId, second.Name, Marker.O, second.Avatar, second.IsAi, second.Difficulty, DisplayMarker: second.Marker),
            third is null ? null : new MatchPlayer(third.PlayerId, third.Name, Marker.A, third.Avatar, third.IsAi, third.Difficulty, DisplayMarker: third.Marker),
            room.Settings.BoardStyle);
        AdvanceAiTurns(match);
        store.Matches.Add(match);
        await store.SaveAsync();
        return match;
    }

    private static (string Marker, string Color) NextSeatStyle(GameRoom room) =>
        room.Members.Count switch
        {
            1 => ("O", "#f27d68"),
            2 => ("A", "#67e8b7"),
            _ => ("B", "#9c6cff")
        };

    private void AdvanceAiTurns(Match match)
    {
        while (match.Status == MatchStatus.Active)
        {
            var current = match.Players.First(player => player.Marker == match.CurrentTurn);
            if (!current.IsAi) return;

            var tile = ai.ChooseMove(match, current.AiDifficulty ?? AiDifficulty.Medium);
            match.Play(null, tile.Row, tile.Column);
        }
    }
}
