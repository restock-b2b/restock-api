using Restock.Domain.Entities;

namespace Restock.Application.Abstractions;

// Capabilities that need provider-specific SQL (row locks, sequences, full-text search) or an
// external system (email, cache). Application states what it needs; Infrastructure decides how.

/// <summary>Sends transactional email.</summary>
public interface IEmailSender
{
    /// <summary>
    /// Queues a plain-text email for delivery. Returns once the message is queued, not when it is
    /// delivered; delivery is retried in the background, so a slow or failing provider never fails
    /// the calling request.
    /// </summary>
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}

/// <summary>Allocates order numbers.</summary>
public interface IOrderNumberGenerator
{
    /// <summary>A unique, human-readable order number such as RS-2026-000123.</summary>
    Task<string> NextAsync(CancellationToken ct = default);
}

/// <summary>Pessimistic locking of stock rows.</summary>
public interface IInventoryLocking
{
    /// <summary>
    /// Loads and row-locks (SELECT ... FOR UPDATE) the stock rows of a distributor's active
    /// warehouses for the given products, until the current transaction ends. Rows are locked in
    /// a fixed order so two checkouts can never deadlock each other.
    /// </summary>
    /// <param name="distributorId">The distributor whose warehouses are searched.</param>
    /// <param name="productIds">The products to lock.</param>
    /// <param name="warehouseId">Restrict to one warehouse; <see langword="null"/> for all active warehouses.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The locked rows, tracked by the context. Products without a stock row are absent.</returns>
    /// <remarks>Must be called inside a transaction; the locks are released when it commits or rolls back.</remarks>
    Task<List<Inventory>> LockAsync(Guid distributorId, IReadOnlyCollection<Guid> productIds, Guid? warehouseId = null, CancellationToken ct = default);
}

/// <summary>Full-text product search.</summary>
public interface IProductSearch
{
    /// <summary>Filters products by a free-text term (name, SKU, barcode), using the database's search index.</summary>
    IQueryable<Product> Apply(IQueryable<Product> products, string term);
}

/// <summary>Remembers the outcome of idempotent requests, so a retried request gets the original result.</summary>
public interface IIdempotencyStore
{
    /// <summary>Gets the ID of the entity a previous request with this key created, if the key is known.</summary>
    Task<Guid?> GetAsync(string key, CancellationToken ct = default);

    /// <summary>Records the entity a request with this key created, for <paramref name="ttl"/>.</summary>
    Task SetAsync(string key, Guid resultId, TimeSpan ttl, CancellationToken ct = default);
}
