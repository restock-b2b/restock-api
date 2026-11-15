namespace Restock.Application.Abstractions;

/// <summary>One-way password hashing.</summary>
public interface IPasswordHasher
{
    /// <summary>Hashes a password with a fresh salt. The result embeds the algorithm parameters.</summary>
    string Hash(string password);

    /// <summary>
    /// Checks a password against a stored hash. Returns <see langword="false"/>, never throws, for a
    /// value that is not a valid hash.
    /// </summary>
    bool Verify(string password, string hash);

    /// <summary>
    /// Takes as long as a real verification. Called when the user does not exist, so response
    /// timing cannot reveal which emails are registered.
    /// </summary>
    void SimulateVerify(string password);
}

/// <summary>A signed access token.</summary>
/// <param name="Token">The compact JWT.</param>
/// <param name="ExpiresAt">When the token stops being accepted.</param>
public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

/// <summary>Everything that goes into an access token.</summary>
/// <param name="UserId">Becomes the <c>sub</c> claim.</param>
/// <param name="Email">The user's email address.</param>
/// <param name="SecurityStamp">
/// The user's current security stamp. Checked on every request, so rotating it (see
/// <c>SecurityStamps</c>) rejects the tokens already issued.
/// </param>
/// <param name="CompanyId">The user's company; every query is scoped to it.</param>
/// <param name="CompanyType">The company type label, for example <c>distributor</c>.</param>
/// <param name="CompanyStatus">The company status label; trading endpoints require <c>active</c>.</param>
/// <param name="Roles">The user's role codes.</param>
/// <param name="Permissions">The effective permission codes; authorization checks these.</param>
public sealed record TokenSubject(
    Guid UserId,
    string Email,
    Guid SecurityStamp,
    Guid CompanyId,
    string CompanyType,
    string CompanyStatus,
    IReadOnlyCollection<string> Roles,
    IReadOnlyCollection<string> Permissions);

/// <summary>Issues access tokens and generates and hashes refresh tokens.</summary>
public interface ITokenService
{
    /// <summary>Issues a signed JWT for the subject, valid for the configured lifetime.</summary>
    AccessToken CreateAccessToken(TokenSubject subject);

    /// <summary>A new opaque refresh token: 256 random bits, base64url. Only its hash is stored.</summary>
    string GenerateRefreshToken();

    /// <summary>SHA-256 of the raw token: the value kept in refresh_tokens.token_hash.</summary>
    byte[] HashToken(string rawToken);
}
