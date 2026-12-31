using System.Collections.Concurrent;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Common;
using TicTacToang.Domain.Players;
using TicTacToang.Domain.Membership;
using TicTacToang.Domain.Tenants;

namespace TicTacToang.Application.Services;

public sealed class PlayerService(IApplicationStore store, IPasswordService passwords, ApplicationActionRateLimiter? actionLimiter = null)
{
    private readonly ApplicationActionRateLimiter _actionLimiter = actionLimiter ?? new ApplicationActionRateLimiter();
    private readonly ConcurrentDictionary<string, Guid> _tokens = new();

    public IReadOnlyList<PlayerView> GetAll() => store.Players.Select(ToView).ToList();

    public IReadOnlyList<PlayerView> Search(AdminUserQuery query)
    {
        var users = store.Players.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            users = users.Where(player =>
                player.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                player.Username.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                player.Email.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Role) && !query.Role.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            users = users.Where(player => player.Role.ToString().Equals(query.Role, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Status) && !query.Status.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            users = users.Where(player => player.Status.ToString().Equals(query.Status, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query.Premium) && !query.Premium.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            var premium = query.Premium.Equals("premium", StringComparison.OrdinalIgnoreCase);
            users = users.Where(player => player.HasPremiumAccess(DateTimeOffset.UtcNow) == premium);
        }

        return users
            .OrderBy(player => player.Status)
            .ThenBy(player => player.Name)
            .Select(ToView)
            .ToList();
    }

    public PlayerView Get(Guid id) => ToView(Find(id));

    public async Task<PlayerView> RegisterAsync(RegisterRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Username) ||
            string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrWhiteSpace(input.Password) || string.IsNullOrWhiteSpace(input.Country))
            throw new DomainException("All registration fields are required.");
        _actionLimiter.Require("registration", $"{input.Username.Trim().ToLowerInvariant()}:{input.Email.Trim().ToLowerInvariant()}", 3, TimeSpan.FromMinutes(15));
        ValidateIdentity(input.Name, input.Username, input.Email, input.Password, input.Country);
        if (store.Players.Any(player => player.Username.Equals(input.Username, StringComparison.OrdinalIgnoreCase)
             || player.Email.Equals(input.Email, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainException("Username or email is already registered.");
        }

        var player = new Player
        {
            Name = input.Name.Trim(),
            Username = input.Username.Trim(),
            Email = input.Email.Trim().ToLowerInvariant(),
            PasswordHash = passwords.Hash(input.Password),
            Country = input.Country.Trim(),
            TenantId = TenantCatalog.ResolveForCountry(input.Country.Trim())
        };
        store.Players.Add(player);
        await store.SaveAsync();
        return ToView(player);
    }

    public async Task<AuthResult> LoginAsync(LoginRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.UsernameOrEmail) || string.IsNullOrEmpty(input.Password) ||
            input.UsernameOrEmail.Length > 254 || input.Password.Length > 128)
            throw new DomainException("Username/email or password is incorrect.");
        _actionLimiter.Require("login", input.UsernameOrEmail.Trim().ToLowerInvariant(), 5, TimeSpan.FromMinutes(1));
        var player = store.Players.FirstOrDefault(candidate =>
            candidate.Username.Equals(input.UsernameOrEmail, StringComparison.OrdinalIgnoreCase) ||
            candidate.Email.Equals(input.UsernameOrEmail, StringComparison.OrdinalIgnoreCase));
        if (player is null || !passwords.Verify(input.Password, player.PasswordHash))
        {
            throw new DomainException("Username/email or password is incorrect.");
        }
        player.RequireActive();
        player.LastLoginAt = DateTimeOffset.UtcNow;
        player.LastSeenAt = DateTimeOffset.UtcNow;
        if (passwords.NeedsRehash(player.PasswordHash)) player.PasswordHash = passwords.Hash(input.Password);
        var token = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        _tokens[token] = player.Id;
        await store.SaveAsync();
        return new AuthResult(ToView(player), token, player.SessionVersion, DateTimeOffset.UtcNow.AddHours(8));
    }

    public PlayerView? ResolveToken(string? token) =>
        token is not null && _tokens.TryGetValue(token, out var id) ? Get(id) : null;

    public async Task<PlayerView> UpdateProfileAsync(Guid id, UpdateProfileRequest input)
    {
        var player = Find(id);
        player.RequireActive();
        ValidateProfile(input);
        if (store.Players.Any(candidate => candidate.Id != id &&
            (candidate.Username.Equals(input.Username, StringComparison.OrdinalIgnoreCase) ||
             candidate.Email.Equals(input.Email, StringComparison.OrdinalIgnoreCase))))
        {
            throw new DomainException("Username or email is already in use.");
        }

        player.Name = input.Name.Trim();
        player.Username = input.Username.Trim();
        player.Email = input.Email.Trim().ToLowerInvariant();
        player.Country = input.Country.Trim();
        player.Avatar = string.IsNullOrWhiteSpace(input.Avatar) ? "Mambo.png" : input.Avatar;
        await store.SaveAsync();
        return ToView(player);
    }

    public async Task ChangePasswordAsync(Guid id, string currentPassword, string newPassword)
    {
        var player = Find(id);
        player.RequireActive();
        if (!passwords.Verify(currentPassword, player.PasswordHash))
        {
            throw new DomainException("Current password is incorrect.");
        }
        ValidatePassword(newPassword);
        player.PasswordHash = passwords.Hash(newPassword);
        player.InvalidateSessions();
        RevokeTokens(player.Id);
        await store.SaveAsync();
    }

    public async Task<PlayerView> ActivateSubscriptionAsync(Guid id)
    {
        var player = Find(id);
        player.RequireActive();
        player.ActivatePremium(DateTimeOffset.UtcNow.AddMonths(1));
        store.MembershipTransactions.Add(new MembershipTransaction(
            Guid.NewGuid(), player.Id, 4.99m, MembershipTransactionKind.Payment, MembershipTransactionStatus.Succeeded,
            "Sandbox PayPal", DateTimeOffset.UtcNow, $"sandbox-{Guid.NewGuid():N}"));
        await store.SaveAsync();
        return ToView(player);
    }

    public async Task<PlayerView> SetAccountStatusAsync(Guid id, AccountStatus status, bool? premium = null)
    {
        var player = Find(id);
        if (player.Status != status)
        {
            player.InvalidateSessions();
            RevokeTokens(player.Id);
        }
        player.Status = status;
        if (premium == true) player.ActivatePremium(DateTimeOffset.UtcNow.AddMonths(1));
        if (premium == false) player.CancelPremium();
        await store.SaveAsync();
        return ToView(player);
    }

    public async Task<PlayerView> SetRoleAsync(Guid id, PlayerRole role)
    {
        var player = Find(id);
        player.ChangeRole(role);
        RevokeTokens(player.Id);
        await store.SaveAsync();
        return ToView(player);
    }

    public async Task InvalidateSessionsAsync(Guid id)
    {
        var player = Find(id);
        player.InvalidateSessions();
        RevokeTokens(player.Id);
        await store.SaveAsync();
    }

    public Player Find(Guid id) => store.Players.FirstOrDefault(player => player.Id == id)
        ?? throw new DomainException("Player not found.");

    private void RevokeTokens(Guid playerId)
    {
        foreach (var token in _tokens.Where(pair => pair.Value == playerId).Select(pair => pair.Key))
        {
            _tokens.TryRemove(token, out _);
        }
    }

    private PlayerView ToView(Player player)
    {
        var tenant = store.Tenants.FirstOrDefault(candidate => candidate.Id == player.TenantId);
        return new PlayerView(
            player.Id, player.Name, player.Username, player.Email, player.Country,
            player.Role.ToString().ToLowerInvariant(), player.Status == AccountStatus.Active,
            player.HasPremiumAccess(DateTimeOffset.UtcNow), player.SubscriptionEndDate, player.Avatar,
            player.TenantId, tenant?.Code ?? "unassigned", tenant?.Name ?? "Unassigned tenant", player.SessionVersion);
    }

    private static void ValidateIdentity(string name, string username, string email, string password, string country)
    {
        if (name.Trim().Length is < 3 or > 80 || username.Trim().Length is < 3 or > 40)
            throw new DomainException("Name and username must be 3 to 80 and 3 to 40 characters respectively.");
        if (email.Length > 254 || !email.Contains('@'))
            throw new DomainException("A valid email address is required.");
        ValidatePassword(password);
        if (country.Trim().Length is < 2 or > 56)
            throw new DomainException("Country must contain 2 to 56 characters.");
    }

    private static void ValidateProfile(UpdateProfileRequest input)
    {
        if (input.Name.Trim().Length is < 3 or > 80 || input.Username.Trim().Length is < 3 or > 40)
            throw new DomainException("Name and username are outside the allowed length.");
        if (input.Email.Length > 254 || !input.Email.Contains('@'))
            throw new DomainException("A valid email address is required.");
        if (input.Country.Trim().Length is < 2 or > 56 || input.Avatar.Length > 512)
            throw new DomainException("Profile input exceeds the allowed length.");
    }

    private static void ValidatePassword(string password)
    {
        if (password.Length is < 12 or > 128 ||
            !password.Any(char.IsUpper) ||
            !password.Any(char.IsLower) ||
            !password.Any(char.IsDigit) ||
            !password.Any(character => !char.IsLetterOrDigit(character)))
        {
            throw new DomainException("Password must be 12 to 128 characters and include upper-case, lower-case, number, and symbol.");
        }
    }
}
