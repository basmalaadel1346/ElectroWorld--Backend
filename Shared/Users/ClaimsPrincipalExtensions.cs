using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Shared.Users;

// Shared extension available to any controller across modules to extract the authenticated
// UserId from JWT claims safely, rather than trusting client-supplied body or query values.
public static class ClaimsPrincipalExtensions
{
    public static Guid GetUserId(this ClaimsPrincipal user)
    {
        // Deliberately InvalidOperationException, not BusinessRuleException: every
        // token this API issues carries sub, so a missing one is a server-side
        // fault (wrong auth scheme or token generator) — a 500, not a 400.
        var idValue = user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
            ?? throw new InvalidOperationException("الـ Token مايحتويش على Claim الـ Sub (UserId)");

        return Guid.Parse(idValue);
    }

    public static string? GetRole(this ClaimsPrincipal user) => user.FindFirst(ClaimTypes.Role)?.Value;
}
