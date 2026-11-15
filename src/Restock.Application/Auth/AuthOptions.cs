using System.ComponentModel.DataAnnotations;

namespace Restock.Application.Auth;

/// <summary>
/// Session policy: business rules about how long people stay signed in and when they are locked
/// out. Token signing (issuer, key, access-token lifetime) is Infrastructure's JwtOptions.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Sliding refresh-token lifetime; every rotation issues a fresh one.</summary>
    [Range(1, 90)] public int RefreshTokenDays { get; init; } = 30;

    /// <summary>
    /// A token rotated less than this many seconds ago is treated as a concurrent refresh
    /// (two browser tabs) rather than theft, so its session is not revoked.
    /// </summary>
    [Range(0, 60)] public int RefreshReuseGraceSeconds { get; init; } = 10;

    [Range(1, 20)] public int MaxFailedLogins { get; init; } = 5;

    [Range(1, 1440)] public int LockoutMinutes { get; init; } = 15;
}
