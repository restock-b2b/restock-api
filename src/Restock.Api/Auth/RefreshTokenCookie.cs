namespace Restock.Api.Auth;

/// <summary>
/// The refresh token travels only in this HttpOnly cookie: JavaScript (and so any XSS in the
/// React app) can never read it. SameSite=Strict keeps it off cross-site requests, which is
/// the CSRF defence for the endpoints that read it.
/// </summary>
public static class RefreshTokenCookie
{
    public const string Name = "restock_rt";
    private const string Path = "/api";   // every API version, nothing else on the site

    public static void Write(HttpResponse response, string token, DateTimeOffset expiresAt) =>
        response.Cookies.Append(Name, token, Options(expiresAt));

    public static string? Read(HttpRequest request) =>
        request.Cookies.TryGetValue(Name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    public static void Delete(HttpResponse response) =>
        response.Cookies.Delete(Name, Options(null));

    private static CookieOptions Options(DateTimeOffset? expiresAt) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = Path,
        Expires = expiresAt,
        IsEssential = true,
    };
}
