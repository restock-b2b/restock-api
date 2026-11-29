using System.Net;
using System.Security.Claims;
using Restock.Application.Abstractions;
using Restock.Application.Auth;
using Restock.Application.Common;
using Restock.Domain.Enums;

namespace Restock.Api.Auth;

/// <summary>The caller, read from the validated access token of the current request.</summary>
internal sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal Principal =>
        accessor.HttpContext?.User is { Identity.IsAuthenticated: true } principal
            ? principal
            : throw new InvalidOperationException("ICurrentUser was used outside an authenticated request.");

    public Guid UserId => Principal.GetUserId();
    public Guid CompanyId => Principal.GetCompanyId();

    public CompanyType CompanyType =>
        Enum.Parse<CompanyType>(Principal.FindFirstValue(RestockClaims.CompanyType)
                                ?? throw new InvalidOperationException("Access token has no company_type claim."), ignoreCase: true);

    public bool HasPermission(string permission) => Principal.HasClaim(RestockClaims.Permission, permission);

    public IPAddress? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress;
    public string? UserAgent => accessor.HttpContext?.Request.Headers.UserAgent.ToString();

    // The first offered language in the client's order of preference (q-values), e.g. "en-GB,en;q=0.9".
    public Language? RequestLanguage =>
        accessor.HttpContext?.Request.GetTypedHeaders().AcceptLanguage
            .OrderByDescending(l => l.Quality ?? 1)
            .Select(l => Languages.FromTag(l.Value.Value))
            .FirstOrDefault(l => l is not null);
}

/// <summary>Names of the authorization policies that are not permission checks.</summary>
public static class Policies
{
    /// <summary>
    /// The caller's company is approved and not suspended. Trading endpoints require it; setup
    /// endpoints (products, warehouses) do not, so a distributor can prepare while pending.
    /// Read from the token, so it can lag an approval by up to one access-token lifetime:
    /// the frontend refreshes once on a 403 with code company.not_active.
    /// </summary>
    public const string ActiveCompany = "active-company";
}
