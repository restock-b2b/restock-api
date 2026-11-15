using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Restock.Application.Auth;

namespace Restock.Api.Auth;

/// <summary>
/// Requires a permission claim, e.g. <c>[HasPermission("orders.approve")]</c>.
/// Authorize on permissions, not role names, so roles can be regranted without a code change.
/// </summary>
public sealed class HasPermissionAttribute(string permission)
    : AuthorizeAttribute(PermissionPolicyProvider.Prefix + permission);

/// <summary>Builds "perm:xyz" policies on demand instead of registering one policy per permission.</summary>
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : IAuthorizationPolicyProvider
{
    public const string Prefix = "perm:";
    private readonly DefaultAuthorizationPolicyProvider _fallback = new(options);

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith(Prefix, StringComparison.Ordinal))
            return _fallback.GetPolicyAsync(policyName);

        var policy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(RestockClaims.Permission, policyName[Prefix.Length..])
            .Build();
        return Task.FromResult<AuthorizationPolicy?>(policy);
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _fallback.GetDefaultPolicyAsync();
    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _fallback.GetFallbackPolicyAsync();
}
