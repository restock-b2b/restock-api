using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Catalog;
using Restock.Application.Common;
using Restock.Application.Platform;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Partnerships;

/// <summary>A reference to a price list.</summary>
/// <param name="Id">The price list ID.</param>
/// <param name="Name">The price list name.</param>
public sealed record PriceListRef(Guid Id, string Name);

/// <summary>A trading relationship between a distributor and a retailer, with its terms.</summary>
/// <param name="Id">The partnership ID.</param>
/// <param name="Status">The partnership's status; the retailer can order only when it is approved.</param>
/// <param name="Distributor">The selling company.</param>
/// <param name="Retailer">The buying company.</param>
/// <param name="PriceList">The assigned price list; <see langword="null"/> means the distributor's default list applies.</param>
/// <param name="CreditLimit">The most the retailer may owe the distributor at any time.</param>
/// <param name="PaymentTermDays">Days to pay after delivery; 0 means payment on delivery, without a credit check.</param>
/// <param name="DiscountPercent">The retailer's discount on every price, in percent.</param>
/// <param name="Note">The retailer's request note, or the distributor's last reason for rejecting or suspending.</param>
/// <param name="RequestedAt">When the partnership was last requested.</param>
/// <param name="ApprovedAt">When it was last approved.</param>
public sealed record PartnershipDto(
    Guid Id, PartnershipStatus Status, CompanyRef Distributor, CompanyRef Retailer, PriceListRef? PriceList,
    decimal CreditLimit, short PaymentTermDays, decimal DiscountPercent, string? Note,
    DateTimeOffset RequestedAt, DateTimeOffset? ApprovedAt);

/// <summary>Requests a partnership with a distributor.</summary>
/// <param name="DistributorId">An active distributor.</param>
/// <param name="Note">An optional message to the distributor.</param>
public sealed record RequestPartnershipCommand(Guid DistributorId, string? Note);

/// <summary>The commercial terms of a partnership, set by the distributor when approving and changeable later.</summary>
/// <param name="PriceListId">One of the distributor's active price lists, or <see langword="null"/> for the default list.</param>
/// <param name="CreditLimit">The most the retailer may owe at any time; checked at checkout when the payment term is above 0.</param>
/// <param name="PaymentTermDays">Days to pay after delivery, from 0 to 365.</param>
/// <param name="DiscountPercent">A discount on every price, from 0 to 100 percent with up to 2 decimal places.</param>
public sealed record PartnershipTermsCommand(Guid? PriceListId, decimal CreditLimit, short PaymentTermDays, decimal DiscountPercent);

/// <summary>Filters for the partnership list.</summary>
/// <param name="Role"><c>buyer</c> (the caller is the retailer) or <c>seller</c> (the caller is the distributor); both when omitted.</param>
/// <param name="Status">Only partnerships in this status.</param>
public sealed record PartnershipFilter(string? Role, PartnershipStatus? Status);

/// <summary>Validates <see cref="PartnershipTermsCommand"/>.</summary>
public sealed class PartnershipTermsValidator : AbstractValidator<PartnershipTermsCommand>
{
    public PartnershipTermsValidator()
    {
        RuleFor(x => x.CreditLimit).Money();
        RuleFor(x => x.PaymentTermDays).InclusiveBetween((short)0, (short)365);
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100).PrecisionScale(5, 2, ignoreTrailingZeros: true);
    }
}

/// <summary>Errors of partnerships.</summary>
public static class PartnershipErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("partnership");

    public static Error AlreadyExists(PartnershipStatus status) =>
        new("partnership.already_exists", $"A partnership with this distributor already exists and is {status.ToString().ToLowerInvariant()}.", ErrorType.Conflict);

    public static readonly Error NotARetailer =
        new("partnership.not_a_retailer", "Only retailers can request partnerships.", ErrorType.Forbidden);

    public static readonly Error DistributorNotFound = CommonErrors.NotFound("distributor");

    public static Error InvalidStatusChange(PartnershipStatus from, string action) =>
        new("partnership.invalid_status_change", $"A {from.ToString().ToLowerInvariant()} partnership cannot be {action}.", ErrorType.Conflict);

    public static readonly Error PriceListNotFound = CommonErrors.NotFound("price_list");
}

/// <summary>
/// Partnerships between distributors and retailers. A retailer requests one; the distributor
/// approves it and sets the commercial terms in the same step. Status changes notify the other
/// party, and every change refreshes the distributor's cached catalog pages.
/// </summary>
public interface IPartnershipService
{
    /// <summary>Lists the caller's partnerships, pending requests first.</summary>
    Task<PagedResult<PartnershipDto>> ListAsync(PartnershipFilter filter, PageRequest page, CancellationToken ct = default);

    /// <summary>Gets a partnership the caller is a party to.</summary>
    Task<Result<PartnershipDto>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>The retailer requests a partnership, or reopens a rejected one.</summary>
    Task<Result<PartnershipDto>> RequestAsync(RequestPartnershipCommand command, CancellationToken ct = default);

    /// <summary>The distributor approves a pending or suspended partnership and sets its terms.</summary>
    Task<Result<PartnershipDto>> ApproveAsync(Guid id, PartnershipTermsCommand terms, CancellationToken ct = default);

    /// <summary>The distributor rejects a pending request.</summary>
    Task<Result<PartnershipDto>> RejectAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>The distributor suspends an approved partnership.</summary>
    Task<Result<PartnershipDto>> SuspendAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>The distributor changes the terms of an approved or suspended partnership.</summary>
    Task<Result<PartnershipDto>> UpdateTermsAsync(Guid id, PartnershipTermsCommand terms, CancellationToken ct = default);
}

/// <inheritdoc cref="IPartnershipService"/>
internal sealed class PartnershipService(
    IApplicationDbContext db,
    ICurrentUser user,
    IValidator<PartnershipTermsCommand> termsValidator,
    INotifier notifier,
    CatalogCache catalogCache,
    TimeProvider clock) : IPartnershipService
{
    public Task<PagedResult<PartnershipDto>> ListAsync(PartnershipFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var me = user.CompanyId;
        var query = filter.Role?.ToLowerInvariant() switch
        {
            "buyer" => db.Partnerships.Where(p => p.RetailerId == me),
            "seller" => db.Partnerships.Where(p => p.DistributorId == me),
            _ => Mine(),
        };
        if (filter.Status is { } status) query = query.Where(p => p.Status == status);

        return query.AsNoTracking()
            .OrderBy(p => p.Status == PartnershipStatus.Pending ? 0 : 1)   // requests waiting for an answer first
            .ThenByDescending(p => p.RequestedAt)
            .Select(Projection)
            .ToPagedAsync(page, ct);
    }

    public async Task<Result<PartnershipDto>> GetAsync(Guid id, CancellationToken ct = default) =>
        await Mine().AsNoTracking().Where(p => p.Id == id).Select(Projection).SingleOrDefaultAsync(ct) is { } dto
            ? dto
            : PartnershipErrors.NotFound;

    // --------------------------------------------------------------- retailer
    public async Task<Result<PartnershipDto>> RequestAsync(RequestPartnershipCommand command, CancellationToken ct = default)
    {
        if (user.CompanyType is not (CompanyType.Retailer or CompanyType.Both)) return PartnershipErrors.NotARetailer;
        if (command.DistributorId == user.CompanyId) return PartnershipErrors.DistributorNotFound;

        var distributorExists = await db.Companies.AnyAsync(c =>
            c.Id == command.DistributorId && c.DeletedAt == null && c.Status == CompanyStatus.Active
            && (c.Type == CompanyType.Distributor || c.Type == CompanyType.Both), ct);
        if (!distributorExists) return PartnershipErrors.DistributorNotFound;

        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await db.Partnerships.SingleOrDefaultAsync(
            p => p.DistributorId == command.DistributorId && p.RetailerId == user.CompanyId, ct);

        Partnership partnership;
        if (existing is null)
        {
            partnership = new Partnership
            {
                Id = Guid.CreateVersion7(),
                DistributorId = command.DistributorId,
                RetailerId = user.CompanyId,
                Status = PartnershipStatus.Pending,
                RequestedAt = now,
                Note = command.Note,
            };
            db.Partnerships.Add(partnership);
        }
        else if (existing.Status == PartnershipStatus.Rejected)
        {
            // One row per pair (partnerships_pair_key): a new request after a rejection reopens it.
            partnership = existing;
            partnership.Status = PartnershipStatus.Pending;
            partnership.RequestedAt = now;
            partnership.Note = command.Note;
        }
        else
        {
            return PartnershipErrors.AlreadyExists(existing.Status);
        }

        db.Audit(user, clock, "request", "partnership", partnership.Id, new { command.DistributorId });
        var retailerName = await CompanyNameAsync(user.CompanyId, ct);
        await notifier.NotifyAsync(command.DistributorId, "partners.approve", NotificationTypes.PartnershipRequested,
            NotificationTexts.PartnershipRequested(retailerName, command.Note), new { partnershipId = partnership.Id }, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return PartnershipErrors.AlreadyExists(PartnershipStatus.Pending); }
        return (await GetAsync(partnership.Id, ct)).Value;
    }

    // ------------------------------------------------------------ distributor
    public async Task<Result<PartnershipDto>> ApproveAsync(Guid id, PartnershipTermsCommand terms, CancellationToken ct = default)
    {
        if (await termsValidator.CheckAsync(terms, ct) is { } invalid) return invalid;
        var p = await AsDistributor().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return PartnershipErrors.NotFound;
        if (p.Status is not (PartnershipStatus.Pending or PartnershipStatus.Suspended))
            return PartnershipErrors.InvalidStatusChange(p.Status, "approved");
        if (await ApplyTermsAsync(p, terms, ct) is { } error) return error;

        p.Status = PartnershipStatus.Approved;
        p.ApprovedAt = clock.GetUtcNow().UtcDateTime;
        p.ApprovedBy = user.UserId;
        db.Audit(user, clock, "approve", "partnership", p.Id, terms);
        await notifier.NotifyAsync(p.RetailerId, "partners.request", NotificationTypes.PartnershipApproved,
            NotificationTexts.PartnershipApproved(await CompanyNameAsync(user.CompanyId, ct)),
            new { partnershipId = p.Id, distributorId = p.DistributorId }, ct);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(p.DistributorId, ct);
        return (await GetAsync(p.Id, ct)).Value;
    }

    public Task<Result<PartnershipDto>> RejectAsync(Guid id, string? reason, CancellationToken ct = default) =>
        ChangeStatusAsync(id, PartnershipStatus.Pending, PartnershipStatus.Rejected, "rejected", reason, ct);

    public Task<Result<PartnershipDto>> SuspendAsync(Guid id, string? reason, CancellationToken ct = default) =>
        ChangeStatusAsync(id, PartnershipStatus.Approved, PartnershipStatus.Suspended, "suspended", reason, ct);

    public async Task<Result<PartnershipDto>> UpdateTermsAsync(Guid id, PartnershipTermsCommand terms, CancellationToken ct = default)
    {
        if (await termsValidator.CheckAsync(terms, ct) is { } invalid) return invalid;
        var p = await AsDistributor().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return PartnershipErrors.NotFound;
        if (p.Status is not (PartnershipStatus.Approved or PartnershipStatus.Suspended))
            return PartnershipErrors.InvalidStatusChange(p.Status, "given new terms");
        if (await ApplyTermsAsync(p, terms, ct) is { } error) return error;

        db.Audit(user, clock, "update_terms", "partnership", p.Id, terms);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(p.DistributorId, ct);
        return (await GetAsync(p.Id, ct)).Value;
    }

    // ---------------------------------------------------------------- helpers
    private async Task<Result<PartnershipDto>> ChangeStatusAsync(
        Guid id, PartnershipStatus from, PartnershipStatus to, string action, string? reason, CancellationToken ct)
    {
        var p = await AsDistributor().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return PartnershipErrors.NotFound;
        if (p.Status != from) return PartnershipErrors.InvalidStatusChange(p.Status, action);

        p.Status = to;
        if (reason is not null) p.Note = reason;
        db.Audit(user, clock, action, "partnership", p.Id, new { reason });
        var distributor = await CompanyNameAsync(user.CompanyId, ct);
        var (type, text) = to == PartnershipStatus.Rejected
            ? (NotificationTypes.PartnershipRejected, NotificationTexts.PartnershipRejected(distributor, reason))
            : (NotificationTypes.PartnershipSuspended, NotificationTexts.PartnershipSuspended(distributor, reason));
        await notifier.NotifyAsync(p.RetailerId, "partners.request", type, text, new { partnershipId = p.Id }, ct);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(p.DistributorId, ct);
        return (await GetAsync(p.Id, ct)).Value;
    }

    private async Task<Error?> ApplyTermsAsync(Partnership p, PartnershipTermsCommand terms, CancellationToken ct)
    {
        if (terms.PriceListId is { } listId
            && !await db.PriceLists.AnyAsync(l => l.Id == listId && l.DistributorId == user.CompanyId && l.IsActive, ct))
            return PartnershipErrors.PriceListNotFound;

        p.PriceListId = terms.PriceListId;   // null: the distributor's default list applies
        p.CreditLimit = terms.CreditLimit;
        p.PaymentTermDays = terms.PaymentTermDays;
        p.DiscountPercent = terms.DiscountPercent;
        return null;
    }

    private Task<string> CompanyNameAsync(Guid id, CancellationToken ct) =>
        db.Companies.Where(c => c.Id == id).Select(c => c.BrandName ?? c.LegalName).SingleAsync(ct);

    private IQueryable<Partnership> Mine() =>
        db.Partnerships.Where(p => p.RetailerId == user.CompanyId || p.DistributorId == user.CompanyId);

    private IQueryable<Partnership> AsDistributor() => db.Partnerships.Where(p => p.DistributorId == user.CompanyId);

    private static readonly System.Linq.Expressions.Expression<Func<Partnership, PartnershipDto>> Projection = p => new PartnershipDto(
        p.Id, p.Status,
        new CompanyRef(p.DistributorId, p.Distributor.BrandName ?? p.Distributor.LegalName),
        new CompanyRef(p.RetailerId, p.Retailer.BrandName ?? p.Retailer.LegalName),
        p.PriceList == null ? null : new PriceListRef(p.PriceList.Id, p.PriceList.Name),
        p.CreditLimit, p.PaymentTermDays, p.DiscountPercent, p.Note,
        new DateTimeOffset(p.RequestedAt, TimeSpan.Zero),
        p.ApprovedAt == null ? null : new DateTimeOffset(p.ApprovedAt.Value, TimeSpan.Zero));
}
