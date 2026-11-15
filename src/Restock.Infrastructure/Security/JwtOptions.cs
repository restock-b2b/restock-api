using System.ComponentModel.DataAnnotations;

namespace Restock.Infrastructure.Security;

/// <summary>How access tokens are signed and validated. Session policy lives in Application's AuthOptions.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required] public string Issuer { get; init; } = "";
    [Required] public string Audience { get; init; } = "";

    /// <summary>HMAC-SHA256 key, at least 32 characters. User-secrets or environment variables only, never appsettings.</summary>
    [Required, MinLength(32)] public string SigningKey { get; init; } = "";

    /// <summary>
    /// Access token lifetime. Revocations that rotate the security stamp take effect immediately;
    /// this lifetime bounds only the single-session sign-out, whose access token keeps working
    /// until it expires.
    /// </summary>
    [Range(1, 60)] public int AccessTokenMinutes { get; init; } = 15;
}
