using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Pricing;

namespace Restock.Application.Catalog;

/// <summary>
/// What a retailer sees: products of distributors it has an approved partnership with, priced
/// through that partnership. Two shops calling the same endpoint get different prices, which is
/// why these responses must never share a cache key between companies.
/// </summary>
public interface ICatalogService
{
    /// <summary>Lists the distributors the caller has an approved partnership with, with the terms.</summary>
    Task<IReadOnlyList<CatalogDistributor>> ListDistributorsAsync(CancellationToken ct = default);

    /// <summary>Searches the products of those distributors. Cached per company; see <see cref="CatalogCache"/>.</summary>
    Task<PagedResult<CatalogProduct>> SearchAsync(CatalogQuery query, PageRequest page, CancellationToken ct = default);

    /// <summary>Gets a product with its description, images and every price tier.</summary>
    Task<Result<CatalogProductDetail>> GetAsync(Guid productId, CancellationToken ct = default);

    /// <summary>Prices a quantity of a product: tier price, discount, VAT and totals.</summary>
    Task<Result<PriceQuote>> QuoteAsync(Guid productId, decimal quantity, CancellationToken ct = default);
}

/// <inheritdoc cref="ICatalogService"/>
internal sealed class CatalogService(
    IApplicationDbContext db,
    ICurrentUser user,
    PriceResolver prices,
    IProductSearch search,
    IAppCache cache) : ICatalogService
{
    public async Task<IReadOnlyList<CatalogDistributor>> ListDistributorsAsync(CancellationToken ct = default)
    {
        var terms = await prices.GetTermsAsync(user.CompanyId, null, ct);
        var ids = terms.Keys.ToList();
        var companies = await db.Companies.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, Name = c.BrandName ?? c.LegalName, c.LogoUrl }).ToListAsync(ct);
        return companies.OrderBy(c => c.Name)
            .Select(c => new CatalogDistributor(c.Id, c.Name, c.LogoUrl, terms[c.Id].DiscountPercent,
                terms[c.Id].PaymentTermDays, terms[c.Id].CreditLimit))
            .ToList();
    }

    public async Task<PagedResult<CatalogProduct>> SearchAsync(CatalogQuery query, PageRequest page, CancellationToken ct = default)
    {
        var terms = await prices.GetTermsAsync(user.CompanyId, query.DistributorId, ct);
        if (terms.Count == 0) return PagedResult<CatalogProduct>.Empty(page);

        // Per retailer (prices differ per partnership), and stamped with the current version of
        // every distributor involved: any change on their side makes this a fresh key.
        var versions = new List<string>(terms.Count);
        foreach (var distributorId in terms.Keys.Order())
            versions.Add(await cache.GetVersionAsync(CatalogCache.DistributorScope(distributorId), ct));
        var key = $"catalog:search:{user.CompanyId:N}:{Fingerprint(query, page.Page, page.PageSize, versions)}";

        return await cache.GetOrCreateAsync(key, c => SearchUncachedAsync(query, page, terms, c), CatalogCache.CatalogTtl, ct);
    }

    private async Task<PagedResult<CatalogProduct>> SearchUncachedAsync(
        CatalogQuery query, PageRequest page, Dictionary<Guid, PartnerTerms> terms, CancellationToken ct)
    {

        var products = Visible(terms.Keys.ToList());
        if (query.CategoryId is { } categoryId)
        {
            // The category and everything below it, via the indexed materialized path.
            var path = await db.Categories.Where(c => c.Id == categoryId).Select(c => c.Path).SingleOrDefaultAsync(ct);
            if (path is null) return PagedResult<CatalogProduct>.Empty(page);
            products = products.Where(p => p.Category.Path == path || p.Category.Path.StartsWith(path + "/"));
        }
        if (query.BrandId is { } brandId) products = products.Where(p => p.BrandId == brandId);
        if (!string.IsNullOrWhiteSpace(query.Q)) products = search.Apply(products, query.Q);
        if (query.InStock == true)
            products = products.Where(p => p.Inventories.Where(i => i.Warehouse.IsActive).Sum(i => i.QuantityAvailable) > 0);

        products = query.Sort?.ToLowerInvariant() switch
        {
            "newest" => products.OrderByDescending(p => p.CreatedAt),
            "name_desc" => products.OrderByDescending(p => p.Name),
            _ => products.OrderBy(p => p.Name),
        };

        var rows = await products.Select(Row).ToPagedAsync(page, ct);
        var tiers = await LoadTiersAsync(terms, rows.Items.Select(r => r.Id).ToList(), ct);
        return rows.Map(r => ToCatalogProduct(r, terms[r.DistributorId], tiers));
    }

    public async Task<Result<CatalogProductDetail>> GetAsync(Guid productId, CancellationToken ct = default)
    {
        var terms = await prices.GetTermsAsync(user.CompanyId, null, ct);
        var row = await Visible(terms.Keys.ToList()).Where(p => p.Id == productId).Select(Row).SingleOrDefaultAsync(ct);
        if (row is null) return CatalogErrors.ProductNotFound;

        var extra = await db.Products.AsNoTracking().Where(p => p.Id == productId)
            .Select(p => new
            {
                p.Description,
                Images = p.ProductImages.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.SortOrder).Select(i => i.Url).ToList(),
            })
            .SingleAsync(ct);

        var t = terms[row.DistributorId];
        var tiers = await LoadTiersAsync(terms, [productId], ct);
        var catalogTiers = PriceResolver.TiersFor(tiers, t, productId)
            .Select(x => new CatalogTier(x.MinQuantity, x.UnitPrice, Discounted(x.UnitPrice, t.DiscountPercent)))
            .ToList();
        return new CatalogProductDetail(ToCatalogProduct(row, t, tiers), extra.Description, extra.Images, catalogTiers);
    }

    public async Task<Result<PriceQuote>> QuoteAsync(Guid productId, decimal quantity, CancellationToken ct = default)
    {
        var terms = await prices.GetTermsAsync(user.CompanyId, null, ct);
        var product = await Visible(terms.Keys.ToList()).Where(p => p.Id == productId)
            .Select(p => new { p.DistributorId, p.VatRate }).SingleOrDefaultAsync(ct);
        if (product is null) return CatalogErrors.ProductNotFound;

        var t = terms[product.DistributorId];
        var tiers = await LoadTiersAsync(terms, [productId], ct);
        if (PriceMath.ResolveUnitPrice(PriceResolver.TiersFor(tiers, t, productId), quantity) is not { } unitPrice)
            return CatalogErrors.NoPrice;

        var vat = PriceMath.EffectiveVatRate(product.VatRate, t.DistributorIsVatPayer);
        var line = PriceMath.CalculateLine(quantity, unitPrice, t.DiscountPercent, vat);
        return new PriceQuote(productId, quantity, unitPrice, t.DiscountPercent, vat, line.Net, line.Vat, line.Total);
    }

    // ----------------------------------------------------------------- helpers
    private static string Fingerprint(params object[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))))[..32];

    private IQueryable<Product> Visible(IReadOnlyCollection<Guid> distributorIds) =>
        db.Products.AsNoTracking().Where(p => distributorIds.Contains(p.DistributorId) && p.IsActive && p.DeletedAt == null);

    private sealed record ProductRowData(
        Guid Id, Guid DistributorId, string DistributorName, string Sku, string? Barcode, string Name, string? NameEn,
        string? Brand, string Category, string CategoryEn, string? ImageUrl, Domain.Enums.UnitOfMeasure Unit, int UnitsPerCase,
        decimal MinOrderQty, decimal VatRate, decimal Available);

    private static readonly System.Linq.Expressions.Expression<Func<Product, ProductRowData>> Row = p => new ProductRowData(
        p.Id, p.DistributorId, p.Distributor.BrandName ?? p.Distributor.LegalName, p.Sku, p.Barcode, p.Name, p.NameEn,
        p.Brand == null ? null : p.Brand.Name, p.Category.Name, p.Category.NameEn,
        p.ProductImages.Where(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault(),
        p.Unit, p.UnitsPerCase, p.MinOrderQty, p.VatRate,
        p.Inventories.Where(i => i.Warehouse.IsActive).Sum(i => i.QuantityAvailable) ?? 0);

    private Task<Dictionary<(Guid, Guid), PriceTier[]>> LoadTiersAsync(
        Dictionary<Guid, PartnerTerms> terms, IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        prices.GetTiersAsync(terms.Values.Where(t => t.PriceListId != null).Select(t => t.PriceListId!.Value).Distinct().ToList(), productIds, ct);

    private static CatalogProduct ToCatalogProduct(ProductRowData r, PartnerTerms t, Dictionary<(Guid, Guid), PriceTier[]> tiers)
    {
        // The headline price is the one for the smallest amount this shop may order.
        var list = PriceMath.ResolveUnitPrice(PriceResolver.TiersFor(tiers, t, r.Id), r.MinOrderQty);
        return new CatalogProduct(
            r.Id, new CompanyRef(r.DistributorId, r.DistributorName), r.Sku, r.Barcode, r.Name, r.NameEn, r.Brand, r.Category, r.CategoryEn,
            r.ImageUrl, r.Unit, r.UnitsPerCase, r.MinOrderQty, PriceMath.EffectiveVatRate(r.VatRate, t.DistributorIsVatPayer),
            list, t.DiscountPercent, list is { } l ? Discounted(l, t.DiscountPercent) : null,
            r.Available, r.Available >= r.MinOrderQty);
    }

    private static decimal Discounted(decimal unitPrice, decimal discountPercent) =>
        Math.Round(unitPrice * (1 - discountPercent / 100m), 4, MidpointRounding.AwayFromZero);
}
