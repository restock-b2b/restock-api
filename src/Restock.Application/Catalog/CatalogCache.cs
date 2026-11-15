using Restock.Application.Abstractions;

namespace Restock.Application.Catalog;

/// <summary>
/// Cache keys and invalidation for catalog data.
///
/// Catalog pages are cached per retailer (prices differ per partnership) under keys that include
/// the current version of every distributor on the page. Anything that changes what a distributor's
/// catalog shows - products, prices, stock, partnership terms - bumps that distributor's version,
/// which turns every affected entry into a miss without having to find it. The short TTL bounds
/// staleness even if a bump is ever missed.
/// </summary>
internal sealed class CatalogCache(IAppCache cache)
{
    public static readonly TimeSpan CatalogTtl = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan TaxonomyTtl = TimeSpan.FromMinutes(10);

    public static string DistributorScope(Guid distributorId) => $"catalog:{distributorId:N}";
    public static string CategoryTreeKey(bool includeInactive) => $"categories:tree:{(includeInactive ? "all" : "active")}";

    /// <summary>Call after a change is committed: products, prices, stock or partnership terms of this distributor.</summary>
    public Task InvalidateDistributorAsync(Guid distributorId, CancellationToken ct = default) =>
        cache.BumpVersionAsync(DistributorScope(distributorId), ct);

    public async Task InvalidateCategoriesAsync(CancellationToken ct = default)
    {
        await cache.RemoveAsync(CategoryTreeKey(true), ct);
        await cache.RemoveAsync(CategoryTreeKey(false), ct);
    }
}
