using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Restock.Application.Abstractions;
using Restock.Application.Catalog;
using Restock.Application.Common;
using Restock.Application.Platform;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Integrations;

/// <summary>Executes queued sync runs. Called by the background worker, outside any HTTP request.</summary>
public interface IErpSyncService
{
    /// <summary>
    /// Executes a queued run: reads from the ERP and writes products, stock or prices, then
    /// records the outcome on the run. Never throws for remote failures; they are recorded.
    /// </summary>
    Task RunAsync(Guid runId, CancellationToken ct = default);


    /// <summary>At startup: runs left "running" by a crash or restart can never finish, so they are failed.</summary>
    Task<int> FailInterruptedRunsAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="IErpSyncService"/>
internal sealed class ErpSyncService(
    IApplicationDbContext db,
    ICredentialProtector protector,
    ErpConnectors connectors,
    IInventoryLocking locking,
    CatalogCache catalogCache,
    INotifier notifier,
    TimeProvider clock,
    ILogger<ErpSyncService> log) : IErpSyncService
{
    private const int BatchSize = 500;

    public async Task<int> FailInterruptedRunsAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.IntegrationSyncRuns.Where(r => r.Status == SyncStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, SyncStatus.Failed)
                .SetProperty(r => r.FinishedAt, (DateTime?)now)
                .SetProperty(r => r.ErrorMessage, "Interrupted: the server restarted while this sync was running. Start it again."), ct);
    }

    public async Task RunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await db.IntegrationSyncRuns.Include(r => r.Connection).SingleOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != SyncStatus.Running) return;
        var connection = run.Connection;
        var companyId = connection.CompanyId;
        var notes = new List<string>();

        try
        {
            var connector = connectors.For(connection.Provider)
                            ?? throw new InvalidOperationException($"No connector for {connection.Provider}.");
            var erp = ErpConnections.Open(connection, protector);

            (run.RecordsProcessed, run.RecordsFailed) = run.Entity switch
            {
                SyncEntity.Products => await SyncProductsAsync(companyId, erp, connector, notes, ct),
                SyncEntity.Stock => await SyncStockAsync(companyId, erp, connector, notes, ct),
                SyncEntity.Prices => await SyncPricesAsync(companyId, erp, connector, notes, ct),
                _ => throw new InvalidOperationException($"{run.Entity} cannot be synchronised."),
            };
            run.Status = run.RecordsFailed == 0 ? SyncStatus.Success
                : run.RecordsProcessed == 0 ? SyncStatus.Failed   // nothing at all went through
                : SyncStatus.Partial;
            connection.LastSyncAt = clock.GetUtcNow().UtcDateTime;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Sync run {RunId} ({Entity}) failed", runId, run.Entity);
            db.ChangeTracker.Clear();   // drop half-applied work from the failed batch
            run = await db.IntegrationSyncRuns.SingleAsync(r => r.Id == runId, ct);
            run.Status = SyncStatus.Failed;
            notes.Insert(0, ex.Message);
            await notifier.NotifyAsync(companyId, "integrations.manage", NotificationTypes.SyncFailed,
                NotificationTexts.SyncFailed(run.Entity, ex.Message), new { runId }, ct);
        }

        run.FinishedAt = clock.GetUtcNow().UtcDateTime;
        run.ErrorMessage = notes.Count == 0 ? null : string.Join(" ", notes.Take(20));
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(companyId, ct);
        log.LogInformation("Sync run {RunId} {Entity}: {Status}, {Processed} processed, {Failed} failed",
            runId, run.Entity, run.Status, run.RecordsProcessed, run.RecordsFailed);
    }

    // ------------------------------------------------------------------ products
    /// <summary>
    /// Matches by ERP id, then by SKU (linking a product created by hand before the ERP was
    /// connected), and creates the rest in the category named in settings.defaultCategoryId.
    /// </summary>
    private async Task<(int, int)> SyncProductsAsync(Guid companyId, ErpConnection erp, IErpConnector connector, List<string> notes, CancellationToken ct)
    {
        var defaultCategory = erp.Settings.TryGetProperty("defaultCategoryId", out var c) && c.TryGetGuid(out var cid)
                              && await db.Categories.AnyAsync(x => x.Id == cid && x.IsActive, ct) ? cid : (Guid?)null;
        int processed = 0, failed = 0;

        await foreach (var batch in Batches(connector.GetProductsAsync(erp, ct), ct))
        {
            var ids = batch.Select(p => p.ExternalId).ToList();
            var skus = batch.Select(p => p.Sku).ToList();
            var existing = await db.Products
                .Where(p => p.DistributorId == companyId && p.DeletedAt == null
                            && ((p.ErpExternalId != null && ids.Contains(p.ErpExternalId)) || skus.Contains(p.Sku)))
                .ToListAsync(ct);

            foreach (var item in batch)
            {
                var product = existing.FirstOrDefault(p => p.ErpExternalId == item.ExternalId)
                              ?? existing.FirstOrDefault(p => p.Sku == item.Sku && p.ErpExternalId == null);
                if (product is null)
                {
                    if (defaultCategory is null)
                    {
                        failed++;
                        Note(notes, $"{item.Sku}: new product, but settings.defaultCategoryId is not a valid category.");
                        continue;
                    }
                    product = new Product { Id = Guid.CreateVersion7(), DistributorId = companyId, CategoryId = defaultCategory.Value, Sku = item.Sku };
                    db.Products.Add(product);
                    existing.Add(product);
                }

                product.ErpExternalId = item.ExternalId;
                product.Name = item.Name;
                product.NameEn = item.NameEn ?? product.NameEn;
                product.Barcode = item.Barcode ?? product.Barcode;
                if (item.VatRate is { } vat) product.VatRate = vat;
                if (Enum.TryParse<UnitOfMeasure>(item.Unit, ignoreCase: true, out var unit)) product.Unit = unit;
                processed++;
            }
            await db.SaveChangesAsync(ct);
        }
        return (processed, failed);
    }

    // --------------------------------------------------------------------- stock
    /// <summary>
    /// The ERP's count becomes on-hand stock. Rows are locked like a manual adjustment, so a
    /// checkout reserving stock at the same moment is never overwritten.
    /// </summary>
    private async Task<(int, int)> SyncStockAsync(Guid companyId, ErpConnection erp, IErpConnector connector, List<string> notes, CancellationToken ct)
    {
        int processed = 0, failed = 0, oversold = 0;
        var now = clock.GetUtcNow().UtcDateTime;
        var warehouses = await db.Warehouses.Where(w => w.DistributorId == companyId).ToListAsync(ct);

        await foreach (var batch in Batches(connector.GetStockAsync(erp, ct), ct))
        {
            var productIds = batch.Select(s => s.ProductExternalId).Distinct().ToList();
            var products = await db.Products
                .Where(p => p.DistributorId == companyId && p.DeletedAt == null && p.ErpExternalId != null && productIds.Contains(p.ErpExternalId))
                .ToDictionaryAsync(p => p.ErpExternalId!, p => p.Id, ct);

            // Warehouses the ERP knows: match by ERP id, then by name, else create.
            foreach (var w in batch.Select(s => (s.WarehouseExternalId, s.WarehouseName)).Distinct())
            {
                if (warehouses.Any(x => x.ErpExternalId == w.WarehouseExternalId)) continue;
                var byName = warehouses.FirstOrDefault(x => x.ErpExternalId == null && x.Name == w.WarehouseName);
                if (byName is not null) { byName.ErpExternalId = w.WarehouseExternalId; continue; }
                var created = new Warehouse { Id = Guid.CreateVersion7(), DistributorId = companyId, Name = w.WarehouseName, ErpExternalId = w.WarehouseExternalId };
                db.Warehouses.Add(created);
                warehouses.Add(created);
            }
            await db.SaveChangesAsync(ct);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var rows = await locking.LockAsync(companyId, products.Values.ToList(), null, ct);
            foreach (var item in batch)
            {
                if (!products.TryGetValue(item.ProductExternalId, out var productId))
                {
                    failed++;
                    Note(notes, $"Stock for unknown product {item.ProductExternalId}: sync products first.");
                    continue;
                }
                var warehouse = warehouses.First(w => w.ErpExternalId == item.WarehouseExternalId);
                if (!warehouse.IsActive) continue;   // a deactivated warehouse keeps its last numbers

                var row = rows.FirstOrDefault(r => r.ProductId == productId && r.WarehouseId == warehouse.Id);
                if (row is null)
                {
                    row = new Inventory { Id = Guid.CreateVersion7(), ProductId = productId, WarehouseId = warehouse.Id };
                    db.Inventories.Add(row);
                    rows.Add(row);
                }
                // The ERP's count is the truth about the shelf. If it is below what open orders have
                // reserved, those orders were sold from stock that is not there: flag it, do not hide it.
                if (item.Quantity < row.QuantityReserved) oversold++;
                row.QuantityOnHand = Math.Max(0, item.Quantity);
                row.LastSyncedAt = now;
                row.UpdatedAt = now;
                processed++;
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (oversold > 0) Note(notes, $"{oversold} item(s) now have less stock than open orders reserved; check those orders.");
        return (processed, failed);
    }

    // -------------------------------------------------------------------- prices
    /// <summary>ERP prices become the base tier (from 1 unit) of the default price list, created if missing.</summary>
    private async Task<(int, int)> SyncPricesAsync(Guid companyId, ErpConnection erp, IErpConnector connector, List<string> notes, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var list = await db.PriceLists.SingleOrDefaultAsync(l => l.DistributorId == companyId && l.IsDefault && l.IsActive, ct);
        if (list is null)
        {
            list = new PriceList { Id = Guid.CreateVersion7(), DistributorId = companyId, Name = "ERP prices", Currency = "GEL", IsDefault = true, IsActive = true };
            db.PriceLists.Add(list);
            await db.SaveChangesAsync(ct);
        }

        int processed = 0, failed = 0;
        await foreach (var batch in Batches(connector.GetPricesAsync(erp, ct), ct))
        {
            var ids = batch.Select(p => p.ProductExternalId).ToList();
            var products = await db.Products
                .Where(p => p.DistributorId == companyId && p.DeletedAt == null && p.ErpExternalId != null && ids.Contains(p.ErpExternalId))
                .ToDictionaryAsync(p => p.ErpExternalId!, p => p.Id, ct);
            var productIds = products.Values.ToList();
            var tiers = await db.PriceListItems
                .Where(i => i.PriceListId == list.Id && productIds.Contains(i.ProductId) && i.MinQuantity == 1)
                .ToDictionaryAsync(i => i.ProductId, ct);

            foreach (var price in batch)
            {
                if (!products.TryGetValue(price.ProductExternalId, out var productId) || price.UnitPrice < 0)
                {
                    failed++;
                    Note(notes, $"Price for unknown product {price.ProductExternalId}: sync products first.");
                    continue;
                }
                if (tiers.TryGetValue(productId, out var tier)) tier.UnitPrice = price.UnitPrice;
                else
                {
                    tier = new PriceListItem { Id = Guid.CreateVersion7(), PriceListId = list.Id, ProductId = productId, MinQuantity = 1, UnitPrice = price.UnitPrice };
                    db.PriceListItems.Add(tier);
                    tiers[productId] = tier;
                }
                tier.UpdatedAt = now;
                processed++;
            }
            await db.SaveChangesAsync(ct);
        }
        return (processed, failed);
    }

    // ------------------------------------------------------------------- helpers
    private static async IAsyncEnumerable<List<T>> Batches<T>(IAsyncEnumerable<T> source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var batch = new List<T>(BatchSize);
        await foreach (var item in source.WithCancellation(ct))
        {
            batch.Add(item);
            if (batch.Count == BatchSize) { yield return batch; batch = new List<T>(BatchSize); }
        }
        if (batch.Count > 0) yield return batch;
    }

    private static void Note(List<string> notes, string message)
    {
        if (notes.Count < 20) notes.Add(message);   // enough to act on; the counts tell the rest
    }
}
