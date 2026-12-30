using TicTacToang.Application.Contracts;

namespace TicTacToang.Web.Services;

public sealed class UserSession
{
    public PlayerView? Player { get; private set; }
    public string? Token { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public int SessionVersion { get; private set; }
    public bool IsAuthenticated => Player is not null;
    public bool IsAdmin => Player?.Role == "admin";
    public bool CanViewBusinessAnalytics => Player?.Role is "analyst" or "manager" or "admin";
    public bool CanManageBusinessData => Player?.Role is "manager" or "admin";

    public void SignIn(AuthResult auth)
    {
        Player = auth.Player;
        Token = auth.Token;
        ExpiresAt = auth.ExpiresAt;
        SessionVersion = auth.SessionVersion;
    }

    public void Restore(AuthResult auth) => SignIn(auth);

    public void Refresh(PlayerView player) => Player = player;

    public void SignOut()
    {
        Player = null;
        Token = null;
        ExpiresAt = default;
        SessionVersion = 0;
    }
}
