using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Api.RateLimiting;
using Restock.Application.Auth;
using Restock.Domain.Enums;

namespace Restock.Api.Controllers.V1;

/// <summary>
/// The response to a successful login or refresh.
/// </summary>
/// <remarks>
/// The refresh token is deliberately absent: it is set as an <c>HttpOnly</c> cookie so that
/// scripts running in the browser can never read it.
/// </remarks>
/// <param name="AccessToken">The JWT to send as <c>Authorization: Bearer &lt;token&gt;</c>.</param>
/// <param name="TokenType">Always <c>Bearer</c>.</param>
/// <param name="ExpiresAt">When the access token expires. Refresh shortly before this time.</param>
/// <param name="User">The signed-in user, their company, roles and permissions.</param>
public sealed record AuthResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt, UserProfile User)
{
    /// <summary>Builds the response from an authenticated session.</summary>
    public static AuthResponse From(AuthSession s) => new(s.AccessToken.Token, "Bearer", s.AccessToken.ExpiresAt, s.User);
}

/// <summary>The response to a successful registration.</summary>
/// <param name="CompanyId">The new company.</param>
/// <param name="UserId">The company's first administrator.</param>
/// <param name="Status">The company's status; always <c>pending</c> until a platform administrator decides.</param>
/// <param name="Message">A human-readable explanation of the next step.</param>
public sealed record RegisterResponse(Guid CompanyId, Guid UserId, CompanyStatus Status, string Message);

/// <summary>
/// Registration, sign-in, sessions, invitations, email verification and password management.
/// </summary>
/// <remarks>
/// Access tokens are short-lived JWTs; refresh tokens are rotated on every use and travel only in
/// an <c>HttpOnly; Secure; SameSite=Strict</c> cookie. Credential endpoints are rate-limited per
/// client IP address.
/// </remarks>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController(IAuthService auth, IAccountService account) : ApiControllerBase
{
    /// <summary>Registers a company and its first administrator.</summary>
    /// <remarks>
    /// The company starts in the <c>pending</c> state. Its users can sign in immediately, but trading
    /// endpoints stay closed until a platform administrator approves the company. A verification email
    /// is sent to the administrator's address.
    /// </remarks>
    /// <response code="202">The registration was received and is awaiting approval.</response>
    /// <response code="409">The email address or tax ID is already registered.</response>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType<RegisterResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RegisterResponse>> Register(RegisterCommand command, CancellationToken ct)
    {
        var result = await auth.RegisterAsync(command, ct);
        if (!result.IsSuccess) return Problem(result.Error);

        var r = result.Value;
        return Accepted(new RegisterResponse(r.CompanyId, r.UserId, r.Status,
            "Registration received. You can sign in now; trading opens once a platform administrator approves the company."));
    }

    /// <summary>Signs in with email and password.</summary>
    /// <remarks>
    /// Returns a short-lived access token in the body and sets the refresh token as an
    /// <c>HttpOnly; Secure; SameSite=Strict</c> cookie. After repeated failed attempts the account is
    /// locked for a period (see <c>Auth:MaxFailedLogins</c> and <c>Auth:LockoutMinutes</c>).
    /// </remarks>
    /// <response code="200">Signed in.</response>
    /// <response code="401">The email address or password is wrong.</response>
    /// <response code="403">The account is disabled, or the company is suspended or rejected.</response>
    /// <response code="423">The account is temporarily locked after too many failed attempts.</response>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status423Locked)]
    public async Task<ActionResult<AuthResponse>> Login(LoginCommand command, CancellationToken ct)
    {
        var result = await auth.LoginAsync(command, Client(), ct);
        if (!result.IsSuccess) return Problem(result.Error);

        RefreshTokenCookie.Write(Response, result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Ok(AuthResponse.From(result.Value));
    }

    /// <summary>Exchanges the refresh token cookie for a new access token.</summary>
    /// <remarks>
    /// The refresh token is rotated on every call. Presenting a token that was already rotated outside
    /// the grace window is treated as theft and ends the whole session.
    /// </remarks>
    /// <response code="200">A new access token was issued and the cookie was replaced.</response>
    /// <response code="401">The cookie is missing, expired, revoked, or was reused.</response>
    /// <response code="403">The account was disabled, or the company was suspended or rejected, since the last refresh.</response>
    /// <response code="409">Another request (for example, another browser tab) refreshed at the same moment. Retry once; the cookie is already current.</response>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Refresh)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AuthResponse>> Refresh(CancellationToken ct)
    {
        var raw = RefreshTokenCookie.Read(Request);
        if (raw is null) return Problem(AuthErrors.InvalidRefreshToken);

        var result = await auth.RefreshAsync(raw, Client(), ct);
        if (!result.IsSuccess)
        {
            if (result.Error != AuthErrors.ConcurrentRefresh) RefreshTokenCookie.Delete(Response);
            return Problem(result.Error);
        }

        RefreshTokenCookie.Write(Response, result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Ok(AuthResponse.From(result.Value));
    }

    /// <summary>Ends the current session.</summary>
    /// <remarks>
    /// Identifies the session from the refresh token cookie, so it also works with an expired access
    /// token. Idempotent: an unknown or already-revoked session is not an error. The session's current
    /// access token keeps working until it expires; to cut off access at once, use <c>logout-all</c>.
    /// </remarks>
    /// <response code="204">The session was ended and the cookie was cleared.</response>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var raw = RefreshTokenCookie.Read(Request);
        if (raw is not null) await auth.LogoutAsync(raw, ct);
        RefreshTokenCookie.Delete(Response);
        return NoContent();
    }

    /// <summary>Ends every session of the current user, on every device.</summary>
    /// <remarks>Access tokens already issued to the user are rejected from the next request on.</remarks>
    /// <response code="204">All sessions were ended.</response>
    [HttpPost("logout-all")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        await auth.LogoutAllAsync(User.GetUserId(), ct);
        RefreshTokenCookie.Delete(Response);
        return NoContent();
    }

    /// <summary>Gets the current user, their company, roles and effective permissions.</summary>
    /// <response code="200">The current user's profile.</response>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<UserProfile>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserProfile>> Me(CancellationToken ct)
    {
        var profile = await auth.GetProfileAsync(User.GetUserId(), ct);
        return profile is null ? Unauthorized() : Ok(profile);
    }

    /// <summary>Changes the current user's own name and phone.</summary>
    /// <remarks>
    /// Any signed-in user may change their own details; a company administrator changes other
    /// staff members' details with <c>PUT /users/{id}</c>. The sign-in email cannot be changed
    /// here, because a new address would first have to be confirmed. The change is audited.
    /// </remarks>
    /// <response code="200">The updated profile.</response>
    /// <response code="400">A name is empty or a field is too long.</response>
    [HttpPut("me")]
    [Authorize]
    [ProducesResponseType<UserProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UserProfile>> UpdateMe(UpdateProfileCommand command, CancellationToken ct)
    {
        var result = await account.UpdateProfileAsync(command, ct);
        if (!result.IsSuccess) return Problem(result.Error);
        var profile = await auth.GetProfileAsync(User.GetUserId(), ct);
        return profile is null ? Unauthorized() : Ok(profile);
    }

    /// <summary>Sets the language of the current user's emails and notifications.</summary>
    /// <remarks>
    /// The interface language is the client's choice; storing it here makes what the server writes
    /// while the user is away (emails, notifications) use the same language, on every device.
    /// Applies to emails and notifications created from now on; notifications already delivered keep
    /// the language they were written in. Setting the language the user already has is a no-op.
    /// </remarks>
    /// <response code="204">The language was saved.</response>
    /// <response code="400">The language is not one the platform offers (<c>ka</c>, <c>en</c>).</response>
    [HttpPut("me/language")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetLanguage(LanguageCommand command, CancellationToken ct) =>
        NoContentOrProblem(await account.SetLanguageAsync(command.Language, ct));

    /// <summary>Lists the current user's signed-in devices.</summary>
    /// <remarks>One entry per active session. The session making the request is flagged as current.</remarks>
    [HttpGet("sessions")]
    [Authorize]
    [ProducesResponseType<IReadOnlyList<SessionInfo>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SessionInfo>>> Sessions(CancellationToken ct) =>
        Ok(await auth.ListSessionsAsync(User.GetUserId(), RefreshTokenCookie.Read(Request), ct));

    /// <summary>Signs out one device.</summary>
    /// <param name="sessionId">The session ID from <c>GET /auth/sessions</c>.</param>
    /// <response code="204">The session was ended.</response>
    /// <response code="404">No active session with this ID belongs to the current user.</response>
    [HttpDelete("sessions/{sessionId:guid}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeSession(Guid sessionId, CancellationToken ct)
    {
        var result = await auth.RevokeSessionAsync(User.GetUserId(), sessionId, ct);
        return result.IsSuccess ? NoContent() : Problem(result.Error);
    }

    /// <summary>Accepts a staff invitation by setting a password.</summary>
    /// <remarks>The invitation token comes from the emailed link. It is single-use and expires after 7 days.</remarks>
    /// <response code="204">The password was set; the user can now sign in.</response>
    /// <response code="400">The token is invalid, expired or already used, or the password does not meet the requirements.</response>
    [HttpPost("invitations/accept")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AcceptInvitation(AcceptInvitationCommand command, CancellationToken ct) =>
        NoContentOrProblem(await auth.AcceptInvitationAsync(command, ct));

    /// <summary>Confirms an email address.</summary>
    /// <remarks>The token comes from the link sent at registration. It is single-use and expires after 24 hours.</remarks>
    /// <response code="204">The email address is confirmed.</response>
    /// <response code="400">The token is invalid, expired or already used.</response>
    [HttpPost("email/verify")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> VerifyEmail(TokenCommand command, CancellationToken ct) =>
        NoContentOrProblem(await account.VerifyEmailAsync(command, ct));

    /// <summary>Sends the email confirmation link again.</summary>
    /// <remarks>Any earlier unused link stops working. Does nothing if the address is already confirmed.</remarks>
    /// <response code="204">The email was queued, or the address was already confirmed.</response>
    [HttpPost("email/resend")]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResendVerification(CancellationToken ct)
    {
        await account.SendEmailVerificationAsync(User.GetUserId(), ct);
        return NoContent();
    }

    /// <summary>Sends a password reset link.</summary>
    /// <remarks>
    /// Always responds with 204, whether or not the address is registered, so the endpoint cannot be
    /// used to discover accounts. The link is valid for 1 hour.
    /// </remarks>
    /// <response code="204">The request was accepted.</response>
    [HttpPost("password/forgot")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordCommand command, CancellationToken ct)
    {
        await account.ForgotPasswordAsync(command, ct);
        return NoContent();
    }

    /// <summary>Sets a new password using a reset link.</summary>
    /// <remarks>Ends every session of the user on every device and clears any login lockout.</remarks>
    /// <response code="204">The password was changed.</response>
    /// <response code="400">The token is invalid, expired or already used, or the password does not meet the requirements.</response>
    [HttpPost("password/reset")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword(ResetPasswordCommand command, CancellationToken ct) =>
        NoContentOrProblem(await account.ResetPasswordAsync(command, ct));

    /// <summary>Changes the current user's password.</summary>
    /// <remarks>
    /// Every other session is ended, and every access token issued so far is rejected. The device
    /// making the request keeps its session: it receives 401 on its next request and refreshes once.
    /// </remarks>
    /// <response code="204">The password was changed.</response>
    /// <response code="400">The current password is wrong, or the new one does not meet the requirements.</response>
    [HttpPost("password/change")]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Credentials)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePassword(ChangePasswordCommand command, CancellationToken ct) =>
        NoContentOrProblem(await account.ChangePasswordAsync(command, RefreshTokenCookie.Read(Request), ct));

    // Behind a reverse proxy, RemoteIpAddress is the proxy's address until forwarded headers are
    // configured (deployment, stage 7). Sessions and audit entries would then record the proxy.
    private ClientInfo Client() =>
        new(HttpContext.Connection.RemoteIpAddress, Request.Headers.UserAgent.ToString());
}
