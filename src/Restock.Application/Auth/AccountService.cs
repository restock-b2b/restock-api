using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Auth;

/// <summary>A request body that carries a single-use token from an emailed link.</summary>
/// <param name="Token">The <c>token</c> query parameter of the link.</param>
public sealed record TokenCommand(string Token);

/// <summary>Requests a password reset link.</summary>
/// <param name="Email">The account's email address.</param>
public sealed record ForgotPasswordCommand(string Email);

/// <summary>Sets a new password using a reset link.</summary>
/// <param name="Token">The <c>token</c> query parameter of the reset link.</param>
/// <param name="Password">The new password: 8 to 128 characters.</param>
public sealed record ResetPasswordCommand(string Token, string Password);

/// <summary>Changes the signed-in user's password.</summary>
/// <param name="CurrentPassword">The current password.</param>
/// <param name="NewPassword">The new password: 8 to 128 characters, different from the current one.</param>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword);

/// <summary>Validates <see cref="ResetPasswordCommand"/>.</summary>
public sealed class ResetPasswordValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordValidator()
    {
        RuleFor(x => x.Token).NotEmpty();
        RuleFor(x => x.Password).Password();
    }
}

/// <summary>Validates <see cref="ChangePasswordCommand"/>.</summary>
public sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).Password()
            .NotEqual(x => x.CurrentPassword).WithMessage("The new password must differ from the current one.");
    }
}

/// <summary>Atomic operations on single-use account tokens.</summary>
internal static class AccountTokenExtensions
{
    /// <summary>
    /// Marks an account token consumed if, and only if, it is still unused.
    /// </summary>
    /// <returns><see langword="true"/> if this call consumed the token; <see langword="false"/> if another request already had.</returns>
    public static async Task<bool> TryConsumeAccountTokenAsync(this IApplicationDbContext db, Guid tokenId, DateTime now, CancellationToken ct) =>
        await db.AccountTokens
            .Where(t => t.Id == tokenId && t.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, (DateTime?)now), ct) == 1;
}

/// <summary>Errors of email verification and password management.</summary>
public static class AccountErrors
{
    public static readonly Error TokenInvalid =
        new("account.token_invalid", "This link is invalid, already used, or expired. Request a new one.", ErrorType.Validation);

    public static readonly Error WrongPassword =
        new("account.wrong_password", "The current password is not correct.", ErrorType.Validation);

    /// <summary>The language is not one the platform offers (only reachable with a forged enum value).</summary>
    public static readonly Error UnsupportedLanguage =
        new("account.unsupported_language", "The language must be one of: ka, en.", ErrorType.Validation);
}

/// <summary>
/// Email verification and password reset/change (driven by single-use emailed tokens), and the
/// user's own preferences such as their language.
/// </summary>
public interface IAccountService
{
    /// <summary>
    /// Emails a new verification link, invalidating any earlier unused one. Does nothing if the
    /// address is already confirmed.
    /// </summary>
    Task SendEmailVerificationAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Consumes a verification token and marks the email address as confirmed.</summary>
    Task<Result> VerifyEmailAsync(TokenCommand command, CancellationToken ct = default);

    /// <summary>Always succeeds, so the response never reveals whether the email is registered.</summary>
    Task ForgotPasswordAsync(ForgotPasswordCommand command, CancellationToken ct = default);

    /// <summary>Consumes a reset token, sets the new password, and ends every session of the user.</summary>
    Task<Result> ResetPasswordAsync(ResetPasswordCommand command, CancellationToken ct = default);

    /// <summary>
    /// Verifies the current password and sets the new one. Every session except the one the given
    /// refresh token belongs to is ended.
    /// </summary>
    Task<Result> ChangePasswordAsync(ChangePasswordCommand command, string? currentRefreshToken, CancellationToken ct = default);

    /// <summary>
    /// Sets the current user's language. Emails and notifications created from now on use it;
    /// notifications already delivered keep the language they were written in.
    /// </summary>
    Task<Result> SetLanguageAsync(Language language, CancellationToken ct = default);

    /// <summary>
    /// Changes the current user's own first name, last name and phone. The sign-in email is not
    /// changed here: a new address would first have to be confirmed.
    /// </summary>
    Task<Result> UpdateProfileAsync(UpdateProfileCommand command, CancellationToken ct = default);
}

/// <inheritdoc cref="IAccountService"/>
internal sealed class AccountService(
    IApplicationDbContext db,
    ICurrentUser currentUser,
    ITokenService tokens,
    IPasswordHasher hasher,
    IEmailSender email,
    IValidator<ResetPasswordCommand> resetValidator,
    IValidator<ChangePasswordCommand> changeValidator,
    IValidator<UpdateProfileCommand> profileValidator,
    IOptions<AppOptions> app,
    SecurityStamps stamps,
    TimeProvider clock,
    ILogger<AccountService> log) : IAccountService
{
    private static readonly TimeSpan VerificationLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);   // short: whoever has the link owns the account

    // ---------------------------------------------------------- email verification
    public async Task SendEmailVerificationAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        if (user.EmailConfirmedAt is not null) return;

        var raw = await IssueAsync(user.Id, AccountTokenPurpose.EmailVerification, VerificationLifetime, ct);
        var mail = AccountEmails.ConfirmEmail(user.PreferredLanguage, user.FirstName, Link("verify-email", raw));
        await email.SendAsync(user.Email, mail.Subject, mail.Body, ct);
    }

    public async Task<Result> VerifyEmailAsync(TokenCommand command, CancellationToken ct = default)
    {
        var token = await ConsumeAsync(command.Token, AccountTokenPurpose.EmailVerification, ct);
        if (token is null) return AccountErrors.TokenInvalid;
        token.User.EmailConfirmedAt ??= Now();
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ---------------------------------------------------------------- reset
    public async Task ForgotPasswordAsync(ForgotPasswordCommand command, CancellationToken ct = default)
    {
        var address = command.Email?.Trim() ?? "";
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == address && u.DeletedAt == null && u.IsActive, ct);
        if (user is null)
        {
            log.LogInformation("Password reset requested for an unknown or inactive email");
            return;
        }

        var raw = await IssueAsync(user.Id, AccountTokenPurpose.PasswordReset, ResetLifetime, ct);
        var mail = AccountEmails.ResetPassword(user.PreferredLanguage, user.FirstName, Link("reset-password", raw));
        await email.SendAsync(user.Email, mail.Subject, mail.Body, ct);
    }

    public async Task<Result> ResetPasswordAsync(ResetPasswordCommand command, CancellationToken ct = default)
    {
        if (await resetValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var token = await ConsumeAsync(command.Token, AccountTokenPurpose.PasswordReset, ct);
        if (token is null) return AccountErrors.TokenInvalid;

        var user = token.User;
        user.PasswordHash = hasher.Hash(command.Password);
        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;
        user.EmailConfirmedAt ??= Now();   // they read a mail sent to that address
        await SignOutEverywhereAsync(user, keepFamily: null, ct);
        log.LogInformation("Password reset for user {UserId}; all sessions ended", user.Id);
        return Result.Success();
    }

    // ---------------------------------------------------------------- change
    public async Task<Result> ChangePasswordAsync(ChangePasswordCommand command, string? currentRefreshToken, CancellationToken ct = default)
    {
        if (await changeValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var user = await db.Users.SingleAsync(u => u.Id == currentUser.UserId, ct);
        if (!hasher.Verify(command.CurrentPassword, user.PasswordHash)) return AccountErrors.WrongPassword;

        // Stay signed in on this device; every other device has to sign in again.
        Guid? keep = null;
        if (!string.IsNullOrEmpty(currentRefreshToken))
        {
            var hash = tokens.HashToken(currentRefreshToken);
            keep = await db.RefreshTokens.Where(t => t.TokenHash == hash && t.UserId == user.Id)
                .Select(t => (Guid?)t.FamilyId).SingleOrDefaultAsync(ct);
        }

        user.PasswordHash = hasher.Hash(command.NewPassword);
        await SignOutEverywhereAsync(user, keep, ct);
        return Result.Success();
    }

    // ---------------------------------------------------------------- language
    public async Task<Result> SetLanguageAsync(Language language, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(language)) return AccountErrors.UnsupportedLanguage;

        var user = await db.Users.SingleAsync(u => u.Id == currentUser.UserId, ct);
        if (user.PreferredLanguage == language) return Result.Success();

        var from = user.PreferredLanguage;
        user.PreferredLanguage = language;
        db.Audit(currentUser, clock, "set_language", "user", user.Id, new { from, to = language });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ---------------------------------------------------------------- profile
    public async Task<Result> UpdateProfileAsync(UpdateProfileCommand command, CancellationToken ct = default)
    {
        if (await profileValidator.CheckAsync(command, ct) is { } invalid) return invalid;

        var user = await db.Users.SingleAsync(u => u.Id == currentUser.UserId, ct);
        var next = (First: command.FirstName.Trim(), Last: command.LastName.Trim(), Phone: string.IsNullOrWhiteSpace(command.Phone) ? null : command.Phone.Trim());
        if (user.FirstName == next.First && user.LastName == next.Last && user.Phone == next.Phone) return Result.Success();

        var before = new { user.FirstName, user.LastName, user.Phone };
        (user.FirstName, user.LastName, user.Phone) = next;
        db.Audit(currentUser, clock, "update_profile", "user", user.Id,
            new { before, after = new { user.FirstName, user.LastName, user.Phone } });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ---------------------------------------------------------------- helpers
    /// <summary>A fresh single-use token; any earlier unused token of the same kind stops working.</summary>
    private async Task<string> IssueAsync(Guid userId, AccountTokenPurpose purpose, TimeSpan lifetime, CancellationToken ct)
    {
        var now = Now();
        await db.AccountTokens
            .Where(t => t.UserId == userId && t.Purpose == purpose && t.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, (DateTime?)now), ct);

        var raw = tokens.GenerateRefreshToken();
        db.AccountTokens.Add(new AccountToken
        {
            Id = Guid.CreateVersion7(), UserId = userId, Purpose = purpose,
            TokenHash = tokens.HashToken(raw), ExpiresAt = now.Add(lifetime), CreatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        return raw;
    }

    /// <summary>
    /// Validates a raw token and marks it consumed. Returns <see langword="null"/> if the token is
    /// unknown, of another purpose, expired, already used, or belongs to a deleted user.
    /// </summary>
    /// <remarks>
    /// Consumption is a conditional UPDATE, so of two concurrent requests presenting the same link
    /// exactly one succeeds. A read-then-write would let both pass the check before either wrote.
    /// </remarks>
    private async Task<AccountToken?> ConsumeAsync(string? raw, AccountTokenPurpose purpose, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var now = Now();
        var hash = tokens.HashToken(raw);
        var token = await db.AccountTokens.Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == hash && t.Purpose == purpose, ct);
        if (token is null || token.ConsumedAt is not null || token.ExpiresAt <= now || token.User.DeletedAt is not null)
            return null;

        return await db.TryConsumeAccountTokenAsync(token.Id, now, ct) ? token : null;
    }

    /// <summary>
    /// Saves the pending changes to <paramref name="user"/>, rotates their security stamp (which
    /// rejects every access token already issued), and revokes their sessions except
    /// <paramref name="keepFamily"/>. That session must refresh to get an access token with the new stamp.
    /// </summary>
    private async Task SignOutEverywhereAsync(User user, Guid? keepFamily, CancellationToken ct)
    {
        var now = Now();
        user.SecurityStamp = Guid.NewGuid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAt == null && t.FamilyId != keepFamily)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, (DateTime?)now)
                .SetProperty(t => t.RevokedReason, (RevokeReason?)RevokeReason.PasswordChanged), ct);
        await tx.CommitAsync(ct);
        await stamps.ForgetAsync([user.Id], ct);
    }

    private string Link(string page, string raw) =>
        $"{app.Value.FrontendBaseUrl.TrimEnd('/')}/{page}?token={Uri.EscapeDataString(raw)}";

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
}
