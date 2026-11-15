using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Domain.Entities;

namespace Restock.Infrastructure.Persistence;

// PostgreSQL-specific implementations of Application abstractions. This is the only place the
// codebase writes raw SQL or uses Npgsql-only functions.

/// <summary>Row locks on stock with <c>SELECT ... FOR UPDATE</c>.</summary>
internal sealed class PostgresInventoryLocking(RestockDbContext db) : IInventoryLocking
{
    public Task<List<Inventory>> LockAsync(Guid distributorId, IReadOnlyCollection<Guid> productIds, Guid? warehouseId = null, CancellationToken ct = default)
    {
        var ids = productIds.ToArray();
        // ORDER BY i.id: every transaction takes locks in the same order, so two checkouts touching
        // the same products wait for each other instead of deadlocking.
        return db.Inventories.FromSql($"""
            SELECT i.* FROM inventory i
            JOIN warehouses w ON w.id = i.warehouse_id
            WHERE w.distributor_id = {distributorId}
              AND w.is_active
              AND i.product_id = ANY({ids})
              AND ({warehouseId}::uuid IS NULL OR i.warehouse_id = {warehouseId}::uuid)
            ORDER BY i.id
            FOR UPDATE OF i
            """).ToListAsync(ct);
    }
}

/// <summary>Order numbers of the form <c>RS-{year}-{sequence}</c>, from the <c>order_number_seq</c> sequence.</summary>
internal sealed class PostgresOrderNumberGenerator(RestockDbContext db, TimeProvider clock) : IOrderNumberGenerator
{
    public async Task<string> NextAsync(CancellationToken ct = default)
    {
        // A sequence never hands out the same value twice, even to concurrent transactions.
        var next = await db.Database.SqlQuery<long>($"SELECT nextval('order_number_seq') AS \"Value\"").SingleAsync(ct);
        return $"RS-{clock.GetUtcNow().Year}-{next:D6}";
    }
}

/// <summary>Prefix full-text search over product names, plus exact SKU and barcode matches.</summary>
internal sealed partial class PostgresProductSearch : IProductSearch
{
    public IQueryable<Product> Apply(IQueryable<Product> products, string term)
    {
        // Prefix match on every word, so "borj 0.5" finds "Borjomi 0.5L". Letters of any script
        // (Georgian included) count as word characters; everything else is dropped, which also
        // makes the tsquery safe to build from user input.
        var words = Word().Matches(term.ToLowerInvariant()).Select(m => m.Value).Take(8).ToList();
        if (words.Count == 0) return products.Where(_ => false);
        var tsQuery = string.Join(" & ", words.Select(w => w + ":*"));
        var exact = term.Trim();

        // The expression matches ix_products_search, so the GIN index is used.
        return products.Where(p =>
            EF.Functions.ToTsVector("simple", p.Name + " " + (p.NameEn ?? "")).Matches(EF.Functions.ToTsQuery("simple", tsQuery))
            || p.Sku == exact
            || p.Barcode == exact);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
