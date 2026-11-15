using Restock.Application.Common;

namespace Restock.Application.Auth;

/// <summary>Errors of registration, sign-in and sessions.</summary>
public static class AuthErrors
{
    public static readonly Error InvalidCredentials =
        new("auth.invalid_credentials", "Invalid email or password.", ErrorType.Unauthorized);

    public static readonly Error AccountLocked =
        new("auth.account_locked", "Too many failed attempts. The account is temporarily locked.", ErrorType.Locked);

    public static readonly Error AccountDisabled =
        new("auth.account_disabled", "This account is disabled.", ErrorType.Forbidden);

    public static readonly Error CompanyBlocked =
        new("auth.company_blocked", "Your company's account is suspended or was rejected.", ErrorType.Forbidden);

    public static readonly Error EmailTaken =
        new("auth.email_taken", "An account with this email already exists.", ErrorType.Conflict);

    public static readonly Error TaxIdTaken =
        new("auth.tax_id_taken", "A company with this tax ID is already registered.", ErrorType.Conflict);

    public static readonly Error InvalidRefreshToken =
        new("auth.session_expired", "The session has expired. Please sign in again.", ErrorType.Unauthorized);

    public static readonly Error RefreshTokenReused =
        new("auth.session_revoked", "This session was ended for security reasons. Please sign in again.", ErrorType.Unauthorized);

    /// <summary>Another request rotated the token a moment ago. The client should retry once.</summary>
    public static readonly Error ConcurrentRefresh =
        new("auth.concurrent_refresh", "The session was refreshed by another request. Retry once.", ErrorType.Conflict);

    public static readonly Error SessionNotFound =
        new("auth.session_not_found", "Session not found.", ErrorType.NotFound);
}
