using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Restock.Application.Auth;

namespace Restock.Api.Auth;

/// <summary>
/// Rejects access tokens whose security stamp is no longer the user's current one. Runs after
/// the token's signature and lifetime have been validated.
/// </summary>
/// <remarks>
/// The stamp is rotated when the user signs out everywhere, changes or resets their password, is
/// deactivated or deleted, or when their company is suspended or rejected. Without this check an
/// access token would remain usable until it expired. A rejected request receives 401; the client
/// then refreshes, which succeeds only if its session was kept.
/// </remarks>
internal static class SecurityStampCheck
{
    public static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (!Guid.TryParse(principal?.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId)
            || !Guid.TryParse(principal?.FindFirstValue(RestockClaims.SecurityStamp), out var stamp))
        {
            context.Fail("The access token has no subject or security stamp.");
            return;
        }

        var validator = context.HttpContext.RequestServices.GetRequiredService<ISecurityStampValidator>();
        if (!await validator.IsCurrentAsync(userId, stamp, context.HttpContext.RequestAborted))
            context.Fail("The access token has been revoked.");
    }
}
