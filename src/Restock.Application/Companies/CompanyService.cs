using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Restock.Application.Abstractions;
using Restock.Application.Auth;
using Restock.Application.Common;
using Restock.Application.Platform;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Companies;

/// <summary>Company profiles, the distributor directory, and platform moderation.</summary>
public interface ICompanyService
{
    /// <summary>Gets the caller's company.</summary>
    Task<CompanyProfile> GetMineAsync(CancellationToken ct = default);

    /// <summary>Updates the caller's company profile.</summary>
    Task<Result<CompanyProfile>> UpdateMineAsync(UpdateCompanyCommand command, CancellationToken ct = default);

    /// <summary>Stores a new logo for the caller's company and deletes the previous one.</summary>
    Task<Result<CompanyProfile>> UploadLogoAsync(Stream content, CancellationToken ct = default);

    /// <summary>Gets the public card of an active company.</summary>
    Task<Result<PublicCompany>> GetPublicAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists active distributors, with the caller's partnership status for each.</summary>
    Task<PagedResult<DistributorCard>> ListDistributorsAsync(string? q, PageRequest page, CancellationToken ct = default);

    // platform administration

    /// <summary>Lists companies for moderation, pending registrations first.</summary>
    Task<PagedResult<CompanyAdminRow>> ListForAdminAsync(CompanyAdminFilter filter, PageRequest page, CancellationToken ct = default);

    /// <summary>Approves a pending company and notifies it.</summary>
    Task<Result<CompanyProfile>> ApproveAsync(Guid id, CancellationToken ct = default);

    /// <summary>Rejects a pending company, notifies it, and ends its users' sessions.</summary>
    Task<Result<CompanyProfile>> RejectAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>Suspends an active company, notifies it, and ends its users' sessions.</summary>
    Task<Result<CompanyProfile>> SuspendAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>Reactivates a suspended company and notifies it.</summary>
    Task<Result<CompanyProfile>> ReactivateAsync(Guid id, CancellationToken ct = default);
}

/// <inheritdoc cref="ICompanyService"/>
internal sealed class CompanyService(
    IApplicationDbContext db,
    ICurrentUser user,
    IValidator<UpdateCompanyCommand> updateValidator,
    INotifier notifier,
    IFileStorage storage,
    SecurityStamps stamps,
    ILogger<CompanyService> log,
    TimeProvider clock) : ICompanyService
{
    // ------------------------------------------------------------ own company
    public async Task<CompanyProfile> GetMineAsync(CancellationToken ct = default) =>
        ToProfile(await db.Companies.AsNoTracking().SingleAsync(c => c.Id == user.CompanyId, ct));

    public async Task<Result<CompanyProfile>> UpdateMineAsync(UpdateCompanyCommand command, CancellationToken ct = default)
    {
        if (await updateValidator.CheckAsync(command, ct) is { } invalid) return invalid;

        var company = await db.Companies.SingleAsync(c => c.Id == user.CompanyId, ct);
        company.LegalName = command.LegalName.Trim();
        company.BrandName = Blank(command.BrandName);
        company.Email = Blank(command.Email);
        company.Phone = Blank(command.Phone);
        company.LegalAddress = Blank(command.LegalAddress);
        company.BankAccount = Blank(command.BankAccount);
        company.LogoUrl = Blank(command.LogoUrl);
        company.VatPayer = command.VatPayer;
        db.Audit(user, clock, "update", "company", company.Id, command);
        await db.SaveChangesAsync(ct);
        return ToProfile(company);
    }

    public async Task<Result<CompanyProfile>> UploadLogoAsync(Stream content, CancellationToken ct = default)
    {
        if (!storage.IsConfigured) return FileErrors.StorageNotConfigured;
        var (data, error) = await ImageFiles.ReadAsync(content, ct);
        if (error is not null) return error;
        await using var _ = data;
        if (ImageFiles.Detect(data!.GetBuffer().AsSpan(0, (int)Math.Min(16, data.Length))) is not { } kind)
            return FileErrors.UnsupportedImage;

        var company = await db.Companies.SingleAsync(c => c.Id == user.CompanyId, ct);
        var previous = company.LogoUrl;
        var key = $"companies/{company.Id:N}/logo-{Guid.CreateVersion7():N}.{kind.Extension}";
        company.LogoUrl = await storage.UploadAsync(key, data, kind.ContentType, ct);
        db.Audit(user, clock, "upload_logo", "company", company.Id);
        await db.SaveChangesAsync(ct);

        // The old logo is replaced, not kept: remove it if it was ours.
        if (previous is not null && storage.KeyFromUrl(previous) is { } oldKey)
        {
            try { await storage.DeleteAsync(oldKey, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not delete old logo {Key}", oldKey); }
        }
        return ToProfile(company);
    }

    public async Task<Result<PublicCompany>> GetPublicAsync(Guid id, CancellationToken ct = default)
    {
        var company = await db.Companies.AsNoTracking()
            .Where(c => c.Id == id && c.Status == CompanyStatus.Active && c.DeletedAt == null && c.Type != CompanyType.Platform)
            .Select(c => new PublicCompany(c.Id, c.BrandName ?? c.LegalName, c.Type, c.LogoUrl))
            .SingleOrDefaultAsync(ct);
        return company is null ? CompanyErrors.NotFound : company;
    }

    /// <summary>Active distributors a retailer could trade with, and where each partnership stands.</summary>
    public Task<PagedResult<DistributorCard>> ListDistributorsAsync(string? q, PageRequest page, CancellationToken ct = default)
    {
        var me = user.CompanyId;
        var query = db.Companies.AsNoTracking()
            .Where(c => c.Id != me && c.DeletedAt == null && c.Status == CompanyStatus.Active
                        && (c.Type == CompanyType.Distributor || c.Type == CompanyType.Both));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(c => (c.BrandName ?? c.LegalName).ToLower().Contains(term));
        }

        return query
            .OrderBy(c => c.BrandName ?? c.LegalName)
            .Select(c => new DistributorCard(
                c.Id,
                c.BrandName ?? c.LegalName,
                c.LogoUrl,
                c.Products.Count(p => p.IsActive && p.DeletedAt == null),
                c.PartnershipsAsDistributor.Where(p => p.RetailerId == me).Select(p => (PartnershipStatus?)p.Status).FirstOrDefault()))
            .ToPagedAsync(page, ct);
    }

    // ------------------------------------------------------------ moderation
    public Task<PagedResult<CompanyAdminRow>> ListForAdminAsync(CompanyAdminFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var query = db.Companies.AsNoTracking().Where(c => c.DeletedAt == null && c.Type != CompanyType.Platform);
        if (filter.Status is { } status) query = query.Where(c => c.Status == status);
        if (filter.Type is { } type) query = query.Where(c => c.Type == type);
        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var term = filter.Q.Trim().ToLower();
            query = query.Where(c => c.LegalName.ToLower().Contains(term)
                                     || (c.BrandName != null && c.BrandName.ToLower().Contains(term))
                                     || c.TaxId.Contains(term));
        }

        // Pending first - that is the approval queue - then newest first.
        return query
            .OrderBy(c => c.Status == CompanyStatus.Pending ? 0 : 1)
            .ThenByDescending(c => c.CreatedAt)
            .Select(c => new CompanyAdminRow(
                c.Id, c.LegalName, c.BrandName, c.TaxId, c.Type, c.Status, c.Email, c.Phone,
                c.Users.Count(u => u.DeletedAt == null),
                Utc(c.CreatedAt), c.ApprovedAt == null ? null : Utc(c.ApprovedAt.Value)))
            .ToPagedAsync(page, ct);
    }

    public Task<Result<CompanyProfile>> ApproveAsync(Guid id, CancellationToken ct = default) =>
        ChangeStatusAsync(id, [CompanyStatus.Pending], CompanyStatus.Active, "approved", null, ct);

    public Task<Result<CompanyProfile>> RejectAsync(Guid id, string? reason, CancellationToken ct = default) =>
        ChangeStatusAsync(id, [CompanyStatus.Pending], CompanyStatus.Rejected, "rejected", reason, ct);

    public Task<Result<CompanyProfile>> SuspendAsync(Guid id, string? reason, CancellationToken ct = default) =>
        ChangeStatusAsync(id, [CompanyStatus.Active], CompanyStatus.Suspended, "suspended", reason, ct);

    public Task<Result<CompanyProfile>> ReactivateAsync(Guid id, CancellationToken ct = default) =>
        ChangeStatusAsync(id, [CompanyStatus.Suspended], CompanyStatus.Active, "reactivated", null, ct);

    private async Task<Result<CompanyProfile>> ChangeStatusAsync(
        Guid id, CompanyStatus[] allowedFrom, CompanyStatus to, string action, string? reason, CancellationToken ct)
    {
        var company = await db.Companies.SingleOrDefaultAsync(c => c.Id == id && c.DeletedAt == null, ct);
        if (company is null) return CompanyErrors.NotFound;
        if (company.Type == CompanyType.Platform) return CompanyErrors.PlatformCompany;
        if (!allowedFrom.Contains(company.Status)) return CompanyErrors.InvalidStatusChange(company.Status, action);

        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var from = company.Status;
        company.Status = to;
        if (to == CompanyStatus.Active) company.ApprovedAt ??= now;
        db.Audit(user, clock, action, "company", company.Id, new { from, to, reason });
        var (type, title) = to switch
        {
            CompanyStatus.Rejected => (NotificationTypes.CompanyRejected, "Your registration was not approved"),
            CompanyStatus.Suspended => (NotificationTypes.CompanySuspended, "Your company has been suspended"),
            _ => (NotificationTypes.CompanyApproved, "Your company is approved - you can start trading"),
        };
        await notifier.NotifyAsync(company.Id, "company.manage", type, title, reason, new { companyId = company.Id }, ct);
        await db.SaveChangesAsync(ct);

        IReadOnlyList<Guid> rotated = [];
        if (to is CompanyStatus.Suspended or CompanyStatus.Rejected)
        {
            // Login and refresh already refuse blocked companies. Revoking the sessions and
            // rotating the stamps also ends the access that is open at this moment.
            await db.RefreshTokens
                .Where(t => t.User.CompanyId == company.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.RevokedAt, (DateTime?)now)
                    .SetProperty(t => t.RevokedReason, (RevokeReason?)RevokeReason.AdminRevoked), ct);
            rotated = await stamps.RotateAsync(db.Users.Where(u => u.CompanyId == company.Id), ct);
        }

        await tx.CommitAsync(ct);
        await stamps.ForgetAsync(rotated, ct);
        return ToProfile(company);
    }

    // ------------------------------------------------------------ helpers
    internal static CompanyProfile ToProfile(Company c) => new(
        c.Id, c.LegalName, c.BrandName, c.TaxId, c.Type, c.Status, c.Email, c.Phone, c.LegalAddress,
        c.BankAccount, c.LogoUrl, c.VatPayer, c.ApprovedAt is null ? null : Utc(c.ApprovedAt.Value), Utc(c.CreatedAt));

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
