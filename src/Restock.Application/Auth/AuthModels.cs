using System.Net;
using Restock.Application.Abstractions;
using Restock.Domain.Enums;

namespace Restock.Application.Auth;

// ---------------------------------------------------------------- input

/// <summary>Registers a company and its first administrator.</summary>
/// <remarks>
/// <see cref="CompanyType"/> is nullable so that a missing value is reported as a validation error
/// instead of silently defaulting to the enum's first member.
/// </remarks>
/// <param name="LegalName">The registered legal name, up to 255 characters.</param>
/// <param name="BrandName">An optional trading name, up to 255 characters.</param>
/// <param name="TaxId">The Georgian tax identification number: 9 to 11 digits. Unique per company.</param>
/// <param name="CompanyType"><c>distributor</c>, <c>retailer</c> or <c>both</c>.</param>
/// <param name="CompanyPhone">An optional contact phone, up to 32 characters.</param>
/// <param name="FirstName">The administrator's first name, up to 100 characters.</param>
/// <param name="LastName">The administrator's last name, up to 100 characters.</param>
/// <param name="Email">The administrator's sign-in email; also the company's contact email.</param>
/// <param name="Password">The administrator's password: 8 to 128 characters.</param>
/// <param name="Language">
/// The administrator's language for emails and notifications. When omitted, the request's
/// <c>Accept-Language</c> decides, and otherwise Georgian.
/// </param>
public sealed record RegisterCommand(
    string LegalName,
    string? BrandName,
    string TaxId,
    CompanyType? CompanyType,
    string? CompanyPhone,
    string FirstName,
    string LastName,
    string Email,
    string Password,
    Language? Language = null);

/// <summary>Changes the current user's own name and phone.</summary>
/// <param name="FirstName">The first name, up to 100 characters.</param>
/// <param name="LastName">The last name, up to 100 characters.</param>
/// <param name="Phone">An optional phone number, up to 32 characters; empty or null removes it.</param>
public sealed record UpdateProfileCommand(string FirstName, string LastName, string? Phone);

/// <summary>Sets the current user's language.</summary>
/// <param name="Language">The language for the user's emails and notifications: <c>ka</c> or <c>en</c>.</param>
public sealed record LanguageCommand(Language Language);

/// <summary>Signs in with email and password.</summary>
/// <param name="Email">The sign-in email address; case-insensitive.</param>
/// <param name="Password">The password.</param>
public sealed record LoginCommand(string Email, string Password);

/// <summary>Accepts a staff invitation.</summary>
/// <param name="Token">The token from the invitation link.</param>
/// <param name="Password">The new password: 8 to 128 characters.</param>
public sealed record AcceptInvitationCommand(string Token, string Password);

/// <summary>Request metadata stored with a session, for the list of signed-in devices.</summary>
/// <param name="IpAddress">The client's IP address, if known.</param>
/// <param name="UserAgent">The client's <c>User-Agent</c> header, if sent.</param>
public sealed record ClientInfo(IPAddress? IpAddress, string? UserAgent)
{
    /// <summary>A short, human-readable device description derived from the user agent, for example <c>Chrome / Windows</c>.</summary>
    public string DeviceLabel => DescribeDevice(UserAgent);

    private static string DescribeDevice(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return "Unknown device";
        var browser = ua.Contains("Edg/") ? "Edge"
            : ua.Contains("Chrome/") ? "Chrome"
            : ua.Contains("Firefox/") ? "Firefox"
            : ua.Contains("Safari/") ? "Safari"
            : "Browser";
        var os = ua.Contains("Windows") ? "Windows"
            : ua.Contains("Android") ? "Android"
            : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS"
            : ua.Contains("Mac OS") ? "macOS"
            : ua.Contains("Linux") ? "Linux"
            : "Unknown OS";
        return $"{browser} / {os}";
    }
}

// --------------------------------------------------------------- output

/// <summary>The result of a successful registration.</summary>
/// <param name="CompanyId">The new company.</param>
/// <param name="UserId">The company's first administrator.</param>
/// <param name="Status">The company's status: <c>pending</c>.</param>
public sealed record RegisteredCompany(Guid CompanyId, Guid UserId, CompanyStatus Status);

/// <summary>The essentials of a user's company.</summary>
/// <param name="Id">The company ID.</param>
/// <param name="Name">The display name (the brand name, or else the legal name).</param>
/// <param name="Type">Whether the company sells, buys, or both.</param>
/// <param name="Status">The moderation status; only active companies can trade.</param>
public sealed record CompanySummary(Guid Id, string Name, CompanyType Type, CompanyStatus Status);

/// <summary>A signed-in user, with what they are allowed to do.</summary>
/// <param name="Id">The user ID.</param>
/// <param name="Email">The sign-in email address.</param>
/// <param name="FirstName">The first name.</param>
/// <param name="LastName">The last name.</param>
/// <param name="Phone">The user's phone number, if they gave one.</param>
/// <param name="EmailVerified">Whether the user has confirmed their email address.</param>
/// <param name="Language">
/// The user's language: their emails and notifications are written in it. Clients start the
/// interface in it after sign-in, so the choice follows the user across devices.
/// </param>
/// <param name="Roles">The user's role codes, sorted.</param>
/// <param name="Permissions">The effective permission codes granted by those roles, sorted. Clients use these to decide what to show.</param>
/// <param name="Company">The user's company.</param>
public sealed record UserProfile(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string? Phone,
    bool EmailVerified,
    Language Language,
    IReadOnlyCollection<string> Roles,
    IReadOnlyCollection<string> Permissions,
    CompanySummary Company);

/// <summary>The result of a successful login or refresh.</summary>
/// <remarks>
/// <see cref="RefreshToken"/> is the raw token value. It leaves the server exactly once; the API
/// layer decides how to deliver it (an <c>HttpOnly</c> cookie). Only its hash is stored.
/// </remarks>
/// <param name="AccessToken">The signed access token and its expiry.</param>
/// <param name="RefreshToken">The raw refresh token.</param>
/// <param name="RefreshTokenExpiresAt">When the refresh token expires.</param>
/// <param name="User">The signed-in user.</param>
public sealed record AuthSession(
    AccessToken AccessToken,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    UserProfile User);

/// <summary>A signed-in device.</summary>
/// <param name="SessionId">The session ID; pass it to <c>DELETE /auth/sessions/{sessionId}</c> to sign the device out.</param>
/// <param name="DeviceLabel">A description such as <c>Chrome / Windows</c>.</param>
/// <param name="IpAddress">The IP address of the last sign-in or refresh.</param>
/// <param name="LastUsedAt">When the session last signed in or refreshed.</param>
/// <param name="ExpiresAt">When the session ends unless it is refreshed.</param>
/// <param name="IsCurrent">Whether this is the session making the request.</param>
public sealed record SessionInfo(
    Guid SessionId,
    string? DeviceLabel,
    string? IpAddress,
    DateTimeOffset LastUsedAt,
    DateTimeOffset ExpiresAt,
    bool IsCurrent);
