using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Auth;

/// <summary>Registration, sign-in, refresh-token rotation, sign-out, sessions and invitations.</summary>
public interface IAuthService
{
    /// <summary>Creates a pending company with its first administrator and sends a verification email.</summary>
    Task<Result<RegisteredCompany>> RegisterAsync(RegisterCommand command, CancellationToken ct = default);

    /// <summary>Verifies the credentials, applies the lockout policy, and starts a new session.</summary>
    Task<Result<AuthSession>> LoginAsync(LoginCommand command, ClientInfo client, CancellationToken ct = default);

    /// <summary>
    /// Rotates a refresh token. A token rotated away more than the grace period ago is treated as
    /// stolen and revokes its whole session.
    /// </summary>
    Task<Result<AuthSession>> RefreshAsync(string rawRefreshToken, ClientInfo client, CancellationToken ct = default);

    /// <summary>Ends the session the refresh token belongs to. Idempotent.</summary>
    Task LogoutAsync(string rawRefreshToken, CancellationToken ct = default);

    /// <summary>Ends every session of the user and rotates their security stamp.</summary>
    Task LogoutAllAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Gets the user's profile, or <see langword="null"/> if the user no longer exists.</summary>
    Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Lists the user's active sessions, marking the one the given refresh token belongs to.</summary>
    Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(Guid userId, string? currentRawRefreshToken, CancellationToken ct = default);

    /// <summary>Ends one of the user's sessions.</summary>
    Task<Result> RevokeSessionAsync(Guid userId, Guid sessionId, CancellationToken ct = default);

    /// <summary>Consumes an invitation token and sets the invited user's password.</summary>
    Task<Result> AcceptInvitationAsync(AcceptInvitationCommand command, CancellationToken ct = default);
}

/// <summary>
/// Registration, login, refresh-token rotation with reuse detection, logout and sessions.
/// A "session" is a refresh-token family: one login creates a family, every refresh rotates
/// the token inside it, and revoking the family ends the session.
/// </summary>
internal sealed class AuthService(
    IApplicationDbContext db,
    ITokenService tokens,
    IPasswordHasher hasher,
    IValidator<RegisterCommand> registerValidator,
    IValidator<LoginCommand> loginValidator,
    IOptions<AuthOptions> options,
    IAccountService account,
    ICurrentUser caller,
    SecurityStamps stamps,
    TimeProvider clock,
    ILogger<AuthService> log) : IAuthService
{
    private readonly AuthOptions _options = options.Value;

    // ------------------------------------------------------------------ register
    public async Task<Result<RegisteredCompany>> RegisterAsync(RegisterCommand command, CancellationToken ct = default)
    {
        var validation = await registerValidator.ValidateAsync(command, ct);
        if (!validation.IsValid) return validation.ToError();

        var email = command.Email.Trim();
        var taxId = command.TaxId.Trim();
        var now = UtcNow();

        // Pre-checks give friendly errors; the unique constraints are the real guarantee (see catch).
        if (await db.Users.AnyAsync(u => u.Email == email && u.DeletedAt == null, ct))
            return AuthErrors.EmailTaken;
        if (await db.Companies.AnyAsync(c => c.TaxId == taxId, ct))
            return AuthErrors.TaxIdTaken;

        // The first user administers the company. A 'both' company starts as a distributor admin.
        var companyType = command.CompanyType!.Value;
        var roleCode = companyType == CompanyType.Retailer ? "retailer_admin" : "distributor_admin";
        var role = await db.Roles.SingleAsync(r => r.Code == roleCode, ct);

        var company = new Company
        {
            Id = Guid.CreateVersion7(),
            LegalName = command.LegalName.Trim(),
            BrandName = command.BrandName?.Trim(),
            TaxId = taxId,
            Type = companyType,
            Status = CompanyStatus.Pending,   // a platform admin approves before trading
            Email = email,
            Phone = command.CompanyPhone,
        };
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Company = company,
            Email = email,
            PasswordHash = hasher.Hash(command.Password),
            SecurityStamp = Guid.NewGuid(),
            FirstName = command.FirstName.Trim(),
            LastName = command.LastName.Trim(),
            PreferredLanguage = command.Language ?? caller.RequestLanguage ?? Language.Ka,
        };
        user.UserRoles.Add(new UserRole { Role = role, GrantedAt = now });
        db.Users.Add(user);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (UniqueConstraintViolationException ex)
        {
            // Lost a race against a concurrent registration with the same email or tax id.
            return ex.ConstraintName == "companies_tax_id_key" ? AuthErrors.TaxIdTaken : AuthErrors.EmailTaken;
        }

        log.LogInformation("Registered company {CompanyId} ({Type}) with admin {UserId}", company.Id, company.Type, user.Id);
        await account.SendEmailVerificationAsync(user.Id, ct);
        return new RegisteredCompany(company.Id, user.Id, company.Status);
    }

    // --------------------------------------------------------------------- login
    public async Task<Result<AuthSession>> LoginAsync(LoginCommand command, ClientInfo client, CancellationToken ct = default)
    {
        var validation = await loginValidator.ValidateAsync(command, ct);
        if (!validation.IsValid) return validation.ToError();

        var now = UtcNow();
        var email = command.Email.Trim();
        var user = await db.Users
            .Include(u => u.Company)
            .SingleOrDefaultAsync(u => u.Email == email && u.DeletedAt == null, ct);

        if (user is null)
        {
            hasher.SimulateVerify(command.Password);   // same timing as a wrong password
            return AuthErrors.InvalidCredentials;
        }

        if (user.LockedUntil > now)
            return AuthErrors.AccountLocked;

        if (!hasher.Verify(command.Password, user.PasswordHash))
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= _options.MaxFailedLogins)
            {
                user.LockedUntil = now.AddMinutes(_options.LockoutMinutes);
                user.FailedLoginAttempts = 0;
                log.LogWarning("User {UserId} locked out after repeated failed logins", user.Id);
            }
            await db.SaveChangesAsync(ct);
            return AuthErrors.InvalidCredentials;
        }

        // Checked only after the password, so someone guessing learns nothing about the account.
        if (!user.IsActive) return AuthErrors.AccountDisabled;
        if (IsCompanyBlocked(user.Company)) return AuthErrors.CompanyBlocked;

        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;
        user.LastLoginAt = now;

        var (rawToken, entity) = NewRefreshToken(user.Id, familyId: Guid.CreateVersion7(), client, now);
        db.RefreshTokens.Add(entity);
        await db.SaveChangesAsync(ct);

        return await BuildSessionAsync(user, rawToken, entity, ct);
    }

    // ------------------------------------------------------------------- refresh
    public async Task<Result<AuthSession>> RefreshAsync(string rawRefreshToken, ClientInfo client, CancellationToken ct = default)
    {
        var now = UtcNow();
        var hash = tokens.HashToken(rawRefreshToken);
        var current = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (current is null)
            return AuthErrors.InvalidRefreshToken;

        if (current.RevokedAt is not null)
        {
            // Rotated a moment ago: almost certainly two tabs refreshing at once, not theft.
            // Refuse, but leave the family alone - the other tab already holds the new token.
            if (current.RevokedReason == RevokeReason.Rotated
                && current.RevokedAt > now.AddSeconds(-_options.RefreshReuseGraceSeconds))
                return AuthErrors.ConcurrentRefresh;

            // A token that was rotated away earlier is being replayed, so a copy exists somewhere.
            // Kill the whole family: neither the thief nor the victim can continue.
            var killed = await RevokeFamilyAsync(current.FamilyId, RevokeReason.ReuseDetected, now, ct);
            if (killed > 0)
                log.LogWarning(
                    "Refresh token reuse detected for user {UserId}, family {FamilyId}; revoked {Count} token(s)",
                    current.UserId, current.FamilyId, killed);
            else // family already dead (earlier reuse, logout): nothing new to report
                log.LogInformation("Revoked refresh token presented again for user {UserId}", current.UserId);
            return AuthErrors.RefreshTokenReused;
        }

        if (current.ExpiresAt <= now)
            return AuthErrors.InvalidRefreshToken;

        var user = await db.Users.Include(u => u.Company).SingleOrDefaultAsync(u => u.Id == current.UserId, ct);
        if (user is null || user.DeletedAt is not null || !user.IsActive || IsCompanyBlocked(user.Company))
        {
            await RevokeFamilyAsync(current.FamilyId, RevokeReason.AdminRevoked, now, ct);
            return AuthErrors.AccountDisabled;
        }

        // Rotate atomically: insert the successor, then revoke the presented token ONLY if it is
        // still live. If another request rotated it in between, zero rows match and we roll back,
        // so a token can never have two successors.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var (rawToken, next) = NewRefreshToken(user.Id, current.FamilyId, client, now);
        db.RefreshTokens.Add(next);
        await db.SaveChangesAsync(ct);

        var rotated = await db.RefreshTokens
            .Where(t => t.Id == current.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, (DateTime?)now)
                .SetProperty(t => t.RevokedReason, (RevokeReason?)RevokeReason.Rotated)
                .SetProperty(t => t.ReplacedById, (Guid?)next.Id), ct);

        if (rotated == 0)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return AuthErrors.ConcurrentRefresh;
        }

        await tx.CommitAsync(ct);
        return await BuildSessionAsync(user, rawToken, next, ct);
    }

    // -------------------------------------------------------------------- logout
    public async Task LogoutAsync(string rawRefreshToken, CancellationToken ct = default)
    {
        var hash = tokens.HashToken(rawRefreshToken);
        var familyId = await db.RefreshTokens
            .Where(t => t.TokenHash == hash)
            .Select(t => (Guid?)t.FamilyId)
            .SingleOrDefaultAsync(ct);

        // Idempotent: logging out with an unknown or already-revoked token is not an error.
        if (familyId is not null)
            await RevokeFamilyAsync(familyId.Value, RevokeReason.Logout, UtcNow(), ct);
    }

    public async Task LogoutAllAsync(Guid userId, CancellationToken ct = default)
    {
        var now = UtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, (DateTime?)now)
                .SetProperty(t => t.RevokedReason, (RevokeReason?)RevokeReason.LogoutAll), ct);

        // A new security stamp rejects the access tokens already issued, from the next request on.
        var rotated = await stamps.RotateAsync(db.Users.Where(u => u.Id == userId), ct);

        await tx.CommitAsync(ct);
        await stamps.ForgetAsync(rotated, ct);
    }

    // ------------------------------------------------------------ me / sessions
    public async Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.Include(u => u.Company)
            .SingleOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null, ct);
        return user is null ? null : (await LoadIdentityAsync(user, ct)).Profile;
    }

    public async Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(Guid userId, string? currentRawRefreshToken, CancellationToken ct = default)
    {
        var now = UtcNow();
        Guid? currentFamily = null;
        if (!string.IsNullOrEmpty(currentRawRefreshToken))
        {
            var hash = tokens.HashToken(currentRawRefreshToken);
            currentFamily = await db.RefreshTokens.Where(t => t.TokenHash == hash)
                .Select(t => (Guid?)t.FamilyId).SingleOrDefaultAsync(ct);
        }

        // Exactly one live token per family, so each live token is one session.
        var live = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.IssuedAt)
            .ToListAsync(ct);

        return live.Select(t => new SessionInfo(
            t.FamilyId,
            t.DeviceLabel,
            t.IpAddress?.ToString(),
            AsUtc(t.IssuedAt),
            AsUtc(t.ExpiresAt),
            t.FamilyId == currentFamily)).ToList();
    }

    public async Task<Result> RevokeSessionAsync(Guid userId, Guid sessionId, CancellationToken ct = default)
    {
        var count = await db.RefreshTokens
            .Where(t => t.FamilyId == sessionId && t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, (DateTime?)UtcNow())
                .SetProperty(t => t.RevokedReason, (RevokeReason?)RevokeReason.Logout), ct);

        return count > 0 ? Result.Success() : AuthErrors.SessionNotFound;
    }

    // ---------------------------------------------------------------- invitations
    public async Task<Result> AcceptInvitationAsync(AcceptInvitationCommand command, CancellationToken ct = default)
    {
        if (command.Password is not { Length: >= 8 and <= 128 })
            return new ValidationError(new Dictionary<string, string[]> { ["Password"] = ["Password must be 8 to 128 characters."] });
        if (string.IsNullOrWhiteSpace(command.Token)) return Companies.StaffErrors.InvitationInvalid;

        var now = UtcNow();
        var hash = tokens.HashToken(command.Token);
        var invitation = await db.AccountTokens
            .Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == hash && t.Purpose == AccountTokenPurpose.Invitation, ct);
        if (invitation is null || invitation.ConsumedAt is not null || invitation.ExpiresAt <= now
            || invitation.User.DeletedAt is not null)
            return Companies.StaffErrors.InvitationInvalid;

        // Single use, enforced atomically: of two concurrent accepts, only one gets past this line.
        if (!await db.TryConsumeAccountTokenAsync(invitation.Id, now, ct)) return Companies.StaffErrors.InvitationInvalid;
        invitation.User.PasswordHash = hasher.Hash(command.Password);
        invitation.User.EmailConfirmedAt = now;            // they proved they own the mailbox
        await db.SaveChangesAsync(ct);
        log.LogInformation("User {UserId} accepted their invitation", invitation.UserId);
        return Result.Success();
    }

    // ------------------------------------------------------------------- helpers
    private (string Raw, RefreshToken Entity) NewRefreshToken(Guid userId, Guid familyId, ClientInfo client, DateTime now)
    {
        var raw = tokens.GenerateRefreshToken();
        var entity = new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            TokenHash = tokens.HashToken(raw),
            FamilyId = familyId,
            IssuedAt = now,
            ExpiresAt = now.AddDays(_options.RefreshTokenDays),
            IpAddress = client.IpAddress,
            UserAgent = client.UserAgent is { Length: > 500 } ua ? ua[..500] : client.UserAgent,
            DeviceLabel = client.DeviceLabel,
        };
        return (raw, entity);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, RevokeReason reason, DateTime now, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, (DateTime?)now)
                .SetProperty(t => t.RevokedReason, (RevokeReason?)reason), ct);

    private async Task<AuthSession> BuildSessionAsync(User user, string rawRefresh, RefreshToken refresh, CancellationToken ct)
    {
        var (subject, profile) = await LoadIdentityAsync(user, ct);
        return new AuthSession(tokens.CreateAccessToken(subject), rawRefresh, AsUtc(refresh.ExpiresAt), profile);
    }

    private async Task<(TokenSubject Subject, UserProfile Profile)> LoadIdentityAsync(User user, CancellationToken ct)
    {
        var roles = await db.UserRoles
            .Where(ur => ur.UserId == user.Id)
            .Select(ur => ur.Role.Code)
            .OrderBy(c => c)
            .ToListAsync(ct);

        var permissions = await db.UserRoles
            .Where(ur => ur.UserId == user.Id)
            .SelectMany(ur => ur.Role.Permissions.Select(p => p.Code))
            .Distinct()
            .OrderBy(c => c)
            .ToListAsync(ct);

        var c = user.Company;
        var subject = new TokenSubject(
            user.Id, user.Email, user.SecurityStamp,
            c.Id, Lower(c.Type), Lower(c.Status), roles, permissions);
        var profile = new UserProfile(
            user.Id, user.Email, user.FirstName, user.LastName, user.Phone, user.EmailConfirmedAt is not null, user.PreferredLanguage, roles, permissions,
            new CompanySummary(c.Id, c.BrandName ?? c.LegalName, c.Type, c.Status));
        return (subject, profile);
    }

    // Pending companies may log in (to see "awaiting approval"); trading is gated by authorization.
    private static bool IsCompanyBlocked(Company c) =>
        c.DeletedAt is not null || c.Status is CompanyStatus.Suspended or CompanyStatus.Rejected;

    // CompanyType and CompanyStatus labels are single words, so lower-casing matches the database label.
    private static string Lower<T>(T value) where T : Enum => value.ToString().ToLowerInvariant();

    private DateTime UtcNow() => clock.GetUtcNow().UtcDateTime;

    private static DateTimeOffset AsUtc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
