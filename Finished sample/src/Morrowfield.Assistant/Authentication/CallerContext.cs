using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

namespace Morrowfield.Assistant.Authentication;

/// <summary>
/// The trusted caller context for one request: who is asking, which plant applies, and which groups
/// they belong to. It is built only from the authenticated principal.
/// </summary>
public sealed record CallerContext(string DisplayName, string PlantId, IReadOnlyList<string> GroupIds)
{
    public static bool TryCreate(ClaimsPrincipal principal, [NotNullWhen(true)] out CallerContext? caller)
    {
        caller = null;

        if (principal.Identity is not { IsAuthenticated: true })
        {
            return false;
        }

        string[] plantIds = [.. principal.FindAll(MorrowfieldClaimTypes.PlantId).Select(claim => claim.Value)];
        string[] groupIds = [.. principal.FindAll(MorrowfieldClaimTypes.Group).Select(claim => claim.Value)];

        // Exactly one plant and at least one group, or the request can't be filtered safely.
        if (plantIds.Length != 1 || groupIds.Length == 0)
        {
            return false;
        }

        caller = new CallerContext(principal.Identity?.Name ?? "unknown", plantIds[0], groupIds);
        return true;
    }
}
