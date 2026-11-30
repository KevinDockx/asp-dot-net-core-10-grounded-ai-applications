using System.Security.Claims;

namespace Morrowfield.Assistant.Authentication;

/// <summary>
/// The two fictional users the course needs, and nobody else.
/// </summary>
/// <remarks>
/// The plant and group claims are fixed here, on the server. They are never taken from a form, a
/// cookie, or a question. Signing in only chooses which of these users you are.
/// </remarks>
public static class DevelopmentUsers
{
    public static IReadOnlyList<DevelopmentUser> All { get; } =
    [
        new("elena", "Elena", PlantId: "Rotterdam", Groups: ["Production"]),
        new("marcus", "Marcus", PlantId: "Rotterdam", Groups: ["Quality"])
    ];

    /// <summary>
    /// Finds a supported user, or returns <see langword="null"/> for anything else.
    /// </summary>
    public static DevelopmentUser? Find(string? id) =>
        string.IsNullOrEmpty(id) ? null : All.FirstOrDefault(user => string.Equals(user.Id, id, StringComparison.Ordinal));
}

/// <summary>
/// One fictional application user, with the plant and groups the assistant trusts.
/// </summary>
public sealed record DevelopmentUser(string Id, string DisplayName, string PlantId, IReadOnlyList<string> Groups)
{
    public ClaimsIdentity ToIdentity(string authenticationType) =>
        new(
            [
                new Claim(ClaimTypes.NameIdentifier, Id),
                new Claim(ClaimTypes.Name, DisplayName),
                new Claim(MorrowfieldClaimTypes.PlantId, PlantId),
                .. Groups.Select(group => new Claim(MorrowfieldClaimTypes.Group, group))
            ],
            authenticationType,
            ClaimTypes.Name,
            ClaimTypes.Role);
}

/// <summary>
/// The claim types the assistant trusts for applicability and authorization.
/// </summary>
public static class MorrowfieldClaimTypes
{
    public const string PlantId = "morrowfield/plant";

    public const string Group = "morrowfield/group";
}
