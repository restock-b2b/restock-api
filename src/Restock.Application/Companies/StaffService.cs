using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;
using Restock.Application.Auth;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Companies;

/// <summary>
/// Staff of the caller's company. Every operation preserves two invariants: users cannot remove
/// their own access, and the company always keeps an active administrator.
/// </summary>
public interface IStaffService
{
    /// <summary>Lists the company's users, by last name.</summary>
    Task<IReadOnlyList<StaffMember>> ListAsync(CancellationToken ct = default);

    /// <summary>Gets one of the company's users.</summary>
    Task<Result<StaffMember>> GetAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Creates an invited user with the given roles and emails them an invitation link.</summary>
    Task<Result<StaffMember>> InviteAsync(InviteStaffCommand command, CancellationToken ct = default);

    /// <summary>Updates a user; deactivating them ends their sessions.</summary>
    Task<Result<StaffMember>> UpdateAsync(Guid userId, UpdateStaffCommand command, CancellationToken ct = default);

    /// <summary>Replaces a user's roles with the given set.</summary>
    Task<Result<StaffMember>> SetRolesAsync(Guid userId, SetRolesCommand command, CancellationToken ct = default);

    /// <summary>Soft-deletes a user and ends their sessions.</summary>
    Task<Result> DeleteAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Lists the roles that users of the caller's company type can be given.</summary>
    Task<IReadOnlyList<RoleInfo>> AssignableRolesAsync(CancellationToken ct = default);
}

/// <summary>Which roles each kind of company may hand out. platform_admin is never assignable through the API.</summary>
internal static class CompanyRoles
{
    public static readonly string[] AdminRoles = ["platform_admin", "distributor_admin", "retailer_admin"];

    public static IReadOnlyList<string> AssignableFor(CompanyType type) => type switch
    {
        CompanyType.Retailer => ["retailer_admin", "retailer_buyer"],
        CompanyType.Distributor => ["distributor_admin", "distributor_manager"],
        CompanyType.Both => ["distributor_admin", "distributor_manager", "retailer_admin", "retailer_buyer"],
        _ => [],
    };
}

/// <inheritdoc cref="IStaffService"/>
internal sealed class StaffService(
    IApplicationDbContext db,
    ICurrentUser user,
    ITokenService tokens,
    IEmailSender email,
    IValidator<InviteStaffCommand> inviteValidator,
    IValidator<UpdateStaffCommand> updateValidator,
    IOptions<AppOptions> app,
    SecurityStamps stamps,
    TimeProvider clock,
    ILogger<StaffService> log) : IStaffService
{
    /// <summary>Stored as the password hash of an invited user: matches no password, so login is impossible until accepted.</summary>
    internal const string UnusablePassword = "!";
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    public async Task<IReadOnlyList<StaffMember>> ListAsync(CancellationToken ct = default) =>
        await Members().OrderBy(u => u.LastName).ThenBy(u => u.FirstName).Select(ToMember).ToListAsync(ct);

    public async Task<Result<StaffMember>> GetAsync(Guid userId, CancellationToken ct = default) =>
        await Members().Where(u => u.Id == userId).Select(ToMember).SingleOrDefaultAsync(ct) is { } member
            ? member
            : StaffErrors.NotFound;

    // ---------------------------------------------------------------- invite
    public async Task<Result<StaffMember>> InviteAsync(InviteStaffCommand command, CancellationToken ct = default)
    {
        if (await inviteValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var roles = await ResolveRolesAsync(command.Roles, ct);
        if (!roles.IsSuccess) return roles.Error;

        var address = command.Email.Trim();
        if (await db.Users.AnyAsync(u => u.Email == address && u.DeletedAt == null, ct))
            return StaffErrors.EmailTaken;

        var now = clock.GetUtcNow().UtcDateTime;
        var invited = new User
        {
            Id = Guid.CreateVersion7(),
            CompanyId = user.CompanyId,
            Email = address,
            FirstName = command.FirstName.Trim(),
            LastName = command.LastName.Trim(),
            Phone = command.Phone,
            PasswordHash = UnusablePassword,
            SecurityStamp = Guid.NewGuid(),
            // The invitation is read before the colleague has ever opened the app: write it in the
            // language the inviter is using; the colleague can change it after signing in.
            PreferredLanguage = user.RequestLanguage
                ?? await db.Users.Where(u => u.Id == user.UserId).Select(u => u.PreferredLanguage).SingleAsync(ct),
        };
        foreach (var role in roles.Value)
            invited.UserRoles.Add(new UserRole { RoleId = role.Id, GrantedAt = now, GrantedBy = user.UserId });

        var rawToken = tokens.GenerateRefreshToken();   // same 256-bit generator; only the hash is stored
        invited.AccountTokens.Add(new AccountToken
        {
            Id = Guid.CreateVersion7(),
            Purpose = AccountTokenPurpose.Invitation,
            TokenHash = tokens.HashToken(rawToken),
            ExpiresAt = now.Add(InvitationLifetime),
            CreatedAt = now,
        });
        db.Users.Add(invited);
        db.Audit(user, clock, "invite", "user", invited.Id, new { invited.Email, roles = command.Roles });

        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return StaffErrors.EmailTaken; }

        var company = await db.Companies.Where(c => c.Id == user.CompanyId).Select(c => c.BrandName ?? c.LegalName).SingleAsync(ct);
        var link = $"{app.Value.FrontendBaseUrl.TrimEnd('/')}/accept-invitation?token={Uri.EscapeDataString(rawToken)}";
        var mail = AccountEmails.Invitation(invited.PreferredLanguage, invited.FirstName, company, link);
        await email.SendAsync(invited.Email, mail.Subject, mail.Body, ct);
        log.LogInformation("User {UserId} invited {InvitedId} to company {CompanyId}", user.UserId, invited.Id, user.CompanyId);

        return (await GetAsync(invited.Id, ct)).Value;
    }

    // ---------------------------------------------------------------- update
    public async Task<Result<StaffMember>> UpdateAsync(Guid userId, UpdateStaffCommand command, CancellationToken ct = default)
    {
        if (await updateValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var target = await Members().SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (target is null) return StaffErrors.NotFound;

        if (!command.IsActive && target.IsActive)
        {
            if (target.Id == user.UserId) return StaffErrors.CannotChangeSelf;
            if (!await AnotherAdminRemainsAsync(target.Id, ct)) return StaffErrors.LastAdmin;
        }

        target.FirstName = command.FirstName.Trim();
        target.LastName = command.LastName.Trim();
        target.Phone = command.Phone;
        var deactivated = target.IsActive && !command.IsActive;
        target.IsActive = command.IsActive;
        db.Audit(user, clock, "update", "user", target.Id, command);
        await db.SaveChangesAsync(ct);
        if (deactivated) await RevokeSessionsAsync(target.Id, ct);

        return (await GetAsync(target.Id, ct)).Value;
    }

    public async Task<Result<StaffMember>> SetRolesAsync(Guid userId, SetRolesCommand command, CancellationToken ct = default)
    {
        if (command.Roles is not { Count: > 0 })
            return new ValidationError(new Dictionary<string, string[]> { ["Roles"] = ["At least one role is required."] });

        var roles = await ResolveRolesAsync(command.Roles, ct);
        if (!roles.IsSuccess) return roles.Error;
        var target = await Members().Include(u => u.UserRoles).SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (target is null) return StaffErrors.NotFound;

        var losesAdmin = !roles.Value.Any(r => CompanyRoles.AdminRoles.Contains(r.Code))
                         && await db.UserRoles.AnyAsync(ur => ur.UserId == userId && CompanyRoles.AdminRoles.Contains(ur.Role.Code), ct);
        if (losesAdmin)
        {
            if (target.Id == user.UserId) return StaffErrors.CannotChangeSelf;
            if (!await AnotherAdminRemainsAsync(target.Id, ct)) return StaffErrors.LastAdmin;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var wanted = roles.Value.Select(r => r.Id).ToHashSet();
        foreach (var stale in target.UserRoles.Where(ur => !wanted.Contains(ur.RoleId)).ToList())
            target.UserRoles.Remove(stale);
        foreach (var roleId in wanted.Where(id => target.UserRoles.All(ur => ur.RoleId != id)))
            target.UserRoles.Add(new UserRole { RoleId = roleId, GrantedAt = now, GrantedBy = user.UserId });

        db.Audit(user, clock, "set_roles", "user", target.Id, command);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(target.Id, ct)).Value;
    }

    public async Task<Result> DeleteAsync(Guid userId, CancellationToken ct = default)
    {
        var target = await Members().SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (target is null) return StaffErrors.NotFound;
        if (target.Id == user.UserId) return StaffErrors.CannotChangeSelf;
        if (!await AnotherAdminRemainsAsync(target.Id, ct)) return StaffErrors.LastAdmin;

        // Soft delete: orders keep pointing at whoever placed them.
        target.DeletedAt = clock.GetUtcNow().UtcDateTime;
        target.IsActive = false;
        db.Audit(user, clock, "delete", "user", target.Id);
        await db.SaveChangesAsync(ct);
        await RevokeSessionsAsync(target.Id, ct);
        return Result.Success();
    }

    public async Task<IReadOnlyList<RoleInfo>> AssignableRolesAsync(CancellationToken ct = default)
    {
        var codes = CompanyRoles.AssignableFor(user.CompanyType);
        return await db.Roles.AsNoTracking().Where(r => codes.Contains(r.Code)).OrderBy(r => r.Id)
            .Select(r => new RoleInfo(r.Code, r.Name, r.Description)).ToListAsync(ct);
    }

    // ---------------------------------------------------------------- helpers
    private IQueryable<User> Members() => db.Users.Where(u => u.CompanyId == user.CompanyId && u.DeletedAt == null);

    private static readonly System.Linq.Expressions.Expression<Func<User, StaffMember>> ToMember = u => new StaffMember(
        u.Id, u.Email, u.FirstName, u.LastName, u.Phone,
        u.UserRoles.OrderBy(ur => ur.RoleId).Select(ur => ur.Role.Code).ToList(),
        u.PasswordHash == UnusablePassword ? "invited" : u.IsActive ? "active" : "disabled",
        u.LastLoginAt == null ? null : new DateTimeOffset(u.LastLoginAt.Value, TimeSpan.Zero),
        new DateTimeOffset(u.CreatedAt, TimeSpan.Zero));

    private async Task<Result<List<Role>>> ResolveRolesAsync(IReadOnlyList<string> codes, CancellationToken ct)
    {
        var assignable = CompanyRoles.AssignableFor(user.CompanyType);
        if (codes.FirstOrDefault(c => !assignable.Contains(c)) is { } bad) return StaffErrors.RoleNotAssignable(bad);
        return await db.Roles.Where(r => codes.Contains(r.Code)).ToListAsync(ct);
    }

    private Task<bool> AnotherAdminRemainsAsync(Guid excludingUserId, CancellationToken ct) =>
        Members().AnyAsync(u => u.Id != excludingUserId && u.IsActive && u.PasswordHash != UnusablePassword
                                && u.UserRoles.Any(ur => CompanyRoles.AdminRoles.Contains(ur.Role.Code)), ct);

    /// <summary>Ends every session of the user and rejects their access tokens from the next request on.</summary>
    private async Task RevokeSessionsAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, (DateTime?)now)
                .SetProperty(t => t.RevokedReason, (RevokeReason?)RevokeReason.AdminRevoked), ct);
        var rotated = await stamps.RotateAsync(db.Users.Where(u => u.Id == userId), ct);
        await tx.CommitAsync(ct);
        await stamps.ForgetAsync(rotated, ct);
    }
}
