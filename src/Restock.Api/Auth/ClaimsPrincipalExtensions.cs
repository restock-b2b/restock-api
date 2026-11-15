using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Restock.Application.Auth;

namespace Restock.Api.Auth;

/// <summary>Reads Restock's claims from an authenticated principal.</summary>
public static class ClaimsPrincipalExtensions
{
    /// <summary>The user ID from the <c>sub</c> claim.</summary>
    /// <exception cref="InvalidOperationException">The principal has no <c>sub</c> claim; it was not authenticated with a Restock access token.</exception>
    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(JwtRegisteredClaimNames.Sub)
                   ?? throw new InvalidOperationException("Access token has no 'sub' claim."));

    /// <summary>
    /// The caller's company. Always take it from here, never from a request body or route,
    /// or one tenant can act on another's data by editing a payload.
    /// </summary>
    public static Guid GetCompanyId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(RestockClaims.CompanyId)
                   ?? throw new InvalidOperationException("Access token has no 'company_id' claim."));
}
