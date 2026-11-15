using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Bootstrap;

/// <summary>
/// The first platform administrator. Nobody can register as one through the API, so it is created
/// at startup from configuration (user-secrets in development, environment variables in production).
/// </summary>
public sealed class PlatformAdminOptions
{
    public const string SectionName = "Bootstrap:PlatformAdmin";

    public string? Email { get; init; }
    public string? Password { get; init; }
    public string FirstName { get; init; } = "Platform";
    public string LastName { get; init; } = "Admin";
    public string CompanyName { get; init; } = "Restock Platform";
    public string TaxId { get; init; } = "000000000";
}

/// <summary>Creates the marketplace operator's company and first administrator.</summary>
public interface IPlatformBootstrapper
{
    /// <summary>
    /// Creates the configured platform administrator, and the platform company if it does not
    /// exist yet, unless a user with that email already exists. Runs at every startup and acts
    /// only the first time; does nothing when no administrator is configured.
    /// </summary>
    /// <exception cref="InvalidOperationException">The configured password is shorter than 12 characters.</exception>
    Task EnsurePlatformAdminAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="IPlatformBootstrapper"/>
internal sealed class PlatformBootstrapper(
    IApplicationDbContext db,
    IPasswordHasher hasher,
    IOptions<PlatformAdminOptions> options,
    TimeProvider clock,
    ILogger<PlatformBootstrapper> log) : IPlatformBootstrapper
{
    public async Task EnsurePlatformAdminAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Email)) return;   // not configured: nothing to do
        if (o.Password is not { Length: >= 12 })
            throw new InvalidOperationException("Bootstrap:PlatformAdmin:Password must be at least 12 characters.");

        // Idempotent: runs on every startup, acts only the first time.
        if (await db.Users.AnyAsync(u => u.Email == o.Email && u.DeletedAt == null, ct)) return;

        var now = clock.GetUtcNow().UtcDateTime;
        var company = await db.Companies.SingleOrDefaultAsync(c => c.Type == CompanyType.Platform, ct)
                      ?? new Company
                      {
                          Id = Guid.CreateVersion7(),
                          LegalName = o.CompanyName,
                          TaxId = o.TaxId,
                          Type = CompanyType.Platform,
                          Status = CompanyStatus.Active,
                          ApprovedAt = now,
                      };
        var role = await db.Roles.SingleAsync(r => r.Code == "platform_admin", ct);
        var admin = new User
        {
            Id = Guid.CreateVersion7(),
            Company = company,
            Email = o.Email.Trim(),
            PasswordHash = hasher.Hash(o.Password),
            SecurityStamp = Guid.NewGuid(),
            FirstName = o.FirstName,
            LastName = o.LastName,
            EmailConfirmedAt = now,
        };
        admin.UserRoles.Add(new UserRole { Role = role, GrantedAt = now });
        db.Users.Add(admin);
        await db.SaveChangesAsync(ct);
        log.LogWarning("Created platform administrator {Email}. Change its password after first sign-in.", admin.Email);
    }
}
