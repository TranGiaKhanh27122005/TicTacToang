namespace TicTacToang.Domain.Tenants;

public sealed class Tenant
{
    public Guid Id { get; init; }
    public required string Code { get; init; }
    public required string Name { get; init; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public static class TenantCatalog
{
    public static readonly Guid ArenaVietnamId = Guid.Parse("8aef58ec-1120-4a0f-aac1-000000000001");
    public static readonly Guid ArenaSingaporeId = Guid.Parse("8aef58ec-1120-4a0f-aac1-000000000002");

    public static IReadOnlyList<Tenant> DefaultTenants { get; } =
    [
        new Tenant { Id = ArenaVietnamId, Code = "arena-vietnam", Name = "Arena Vietnam" },
        new Tenant { Id = ArenaSingaporeId, Code = "arena-singapore", Name = "Arena Singapore" }
    ];

    public static Guid ResolveForCountry(string country) =>
        country.Equals("Vietnam", StringComparison.OrdinalIgnoreCase)
            ? ArenaVietnamId
            : ArenaSingaporeId;
}
