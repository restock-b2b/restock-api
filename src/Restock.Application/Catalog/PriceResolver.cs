using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Domain.Enums;
using Restock.Domain.Pricing;

namespace Restock.Application.Catalog;

/// <summary>What an approved partnership means for prices and credit.</summary>
internal sealed record PartnerTerms(
    Guid PartnershipId, Guid DistributorId, Guid? PriceListId, decimal DiscountPercent,
    decimal CreditLimit, short PaymentTermDays, bool DistributorIsVatPayer);

/// <summary>
/// Finds which price list applies to a retailer and loads its tiers. Used by the catalog, the cart
/// and checkout, so all three always agree on price. The arithmetic itself is Domain's PriceMath.
/// </summary>
internal sealed class PriceResolver(IApplicationDbContext db, TimeProvider clock)
{
    /// <summary>Approved partnerships of a retailer, keyed by distributor.</summary>
    public async Task<Dictionary<Guid, PartnerTerms>> GetTermsAsync(Guid retailerId, Guid? distributorId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var rows = await db.Partnerships.AsNoTracking()
            .Where(p => p.RetailerId == retailerId && p.Status == PartnershipStatus.Approved
                        && p.Distributor.Status == CompanyStatus.Active && p.Distributor.DeletedAt == null
                        && (distributorId == null || p.DistributorId == distributorId))
            .Select(p => new
            {
                p.Id, p.DistributorId, p.DiscountPercent, p.CreditLimit, p.PaymentTermDays, p.Distributor.VatPayer,
                // The assigned list if it is usable today, otherwise the distributor's default list.
                Assigned = p.PriceList != null && p.PriceList.IsActive
                           && (p.PriceList.ValidFrom == null || p.PriceList.ValidFrom <= today)
                           && (p.PriceList.ValidTo == null || p.PriceList.ValidTo >= today)
                    ? (Guid?)p.PriceList.Id : null,
                Default = p.Distributor.PriceLists
                    .Where(l => l.IsDefault && l.IsActive
                                && (l.ValidFrom == null || l.ValidFrom <= today)
                                && (l.ValidTo == null || l.ValidTo >= today))
                    .Select(l => (Guid?)l.Id).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.DistributorId, r => new PartnerTerms(
            r.Id, r.DistributorId, r.Assigned ?? r.Default, r.DiscountPercent, r.CreditLimit, r.PaymentTermDays, r.VatPayer));
    }

    public async Task<PartnerTerms?> GetTermsAsync(Guid retailerId, Guid distributorId, CancellationToken ct) =>
        (await GetTermsAsync(retailerId, (Guid?)distributorId, ct)).GetValueOrDefault(distributorId);

    /// <summary>Price tiers per product, for the given price lists. Products without tiers are absent.</summary>
    public async Task<Dictionary<(Guid ListId, Guid ProductId), PriceTier[]>> GetTiersAsync(
        IReadOnlyCollection<Guid> priceListIds, IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        if (priceListIds.Count == 0 || productIds.Count == 0) return [];
        var rows = await db.PriceListItems.AsNoTracking()
            .Where(i => priceListIds.Contains(i.PriceListId) && productIds.Contains(i.ProductId))
            .Select(i => new { i.PriceListId, i.ProductId, i.MinQuantity, i.UnitPrice })
            .ToListAsync(ct);
        return rows.GroupBy(r => (r.PriceListId, r.ProductId))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.MinQuantity).Select(r => new PriceTier(r.MinQuantity, r.UnitPrice)).ToArray());
    }

    public static PriceTier[] TiersFor(Dictionary<(Guid, Guid), PriceTier[]> tiers, PartnerTerms terms, Guid productId) =>
        terms.PriceListId is { } list && tiers.TryGetValue((list, productId), out var found) ? found : [];
}
