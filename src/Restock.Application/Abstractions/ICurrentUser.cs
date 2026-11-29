using System.Net;
using Restock.Domain.Enums;

namespace Restock.Application.Abstractions;

/// <summary>
/// Who is making the request. Implemented by the Api from the access token, so services never
/// take a user or company id as a parameter - which is what prevents one tenant from acting on
/// another tenant's data by editing a request.
/// </summary>
public interface ICurrentUser
{
    Guid UserId { get; }
    Guid CompanyId { get; }
    CompanyType CompanyType { get; }
    bool HasPermission(string permission);

    IPAddress? IpAddress { get; }
    string? UserAgent { get; }

    /// <summary>
    /// The language the client asked for in <c>Accept-Language</c>, if the platform offers it;
    /// otherwise null. Available on anonymous requests too, such as registration.
    /// </summary>
    Language? RequestLanguage { get; }
}
