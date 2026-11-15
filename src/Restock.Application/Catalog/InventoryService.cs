using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;

namespace Restock.Application.Catalog;

/// <summary>Warehouses and the stock in them, as the distributor manages them.</summary>
public interface IInventoryService
{
    /// <summary>Lists the caller's warehouses, active ones first.</summary>
    Task<IReadOnlyList<WarehouseDto>> ListWarehousesAsync(CancellationToken ct = default);

    /// <summary>Creates a warehouse.</summary>
    Task<Result<WarehouseDto>> CreateWarehouseAsync(WarehouseCommand command, CancellationToken ct = default);

    /// <summary>Updates a warehouse.</summary>
    Task<Result<WarehouseDto>> UpdateWarehouseAsync(Guid id, WarehouseCommand command, CancellationToken ct = default);

    /// <summary>Deactivates a warehouse that holds no reserved stock.</summary>
    Task<Result> DeactivateWarehouseAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists stock rows of the caller's active warehouses.</summary>
    Task<PagedResult<StockRow>> ListStockAsync(StockFilter filter, PageRequest page, CancellationToken ct = default);

    /// <summary>Sets the on-hand quantity of a product in a warehouse, under a row lock.</summary>
    Task<Result<StockRow>> AdjustAsync(Guid warehouseId, Guid productId, StockAdjustCommand command, CancellationToken ct = default);
}

/// <inheritdoc cref="IInventoryService"/>
internal sealed class InventoryService(
    IApplicationDbContext db,
    ICurrentUser user,
    IInventoryLocking locking,
    IValidator<WarehouseCommand> warehouseValidator,
    IValidator<StockAdjustCommand> adjustValidator,
    CatalogCache catalogCache,
    TimeProvider clock) : IInventoryService
{
    // -------------------------------------------------------------- warehouses
    public async Task<IReadOnlyList<WarehouseDto>> ListWarehousesAsync(CancellationToken ct = default) =>
        await Warehouses().AsNoTracking().OrderByDescending(w => w.IsActive).ThenBy(w => w.Name)
            .Select(w => new WarehouseDto(w.Id, w.Name, w.Address, w.City, w.ErpExternalId, w.IsActive)).ToListAsync(ct);

    public async Task<Result<WarehouseDto>> CreateWarehouseAsync(WarehouseCommand command, CancellationToken ct = default)
    {
        if (await warehouseValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var warehouse = new Warehouse { Id = Guid.CreateVersion7(), DistributorId = user.CompanyId };
        Apply(warehouse, command);
        db.Warehouses.Add(warehouse);
        db.Audit(user, clock, "create", "warehouse", warehouse.Id, command);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CatalogErrors.WarehouseNameTaken; }
        return ToDto(warehouse);
    }

    public async Task<Result<WarehouseDto>> UpdateWarehouseAsync(Guid id, WarehouseCommand command, CancellationToken ct = default)
    {
        if (await warehouseValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var warehouse = await Warehouses().SingleOrDefaultAsync(w => w.Id == id, ct);
        if (warehouse is null) return CatalogErrors.WarehouseNotFound;
        Apply(warehouse, command);
        db.Audit(user, clock, "update", "warehouse", warehouse.Id, command);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CatalogErrors.WarehouseNameTaken; }
        return ToDto(warehouse);
    }

    /// <summary>Deactivates rather than deletes: past orders reference the warehouse they shipped from.</summary>
    public async Task<Result> DeactivateWarehouseAsync(Guid id, CancellationToken ct = default)
    {
        var warehouse = await Warehouses().SingleOrDefaultAsync(w => w.Id == id, ct);
        if (warehouse is null) return CatalogErrors.WarehouseNotFound;
        if (await db.Inventories.AnyAsync(i => i.WarehouseId == id && i.QuantityReserved > 0, ct))
            return CatalogErrors.WarehouseHasReservations;
        warehouse.IsActive = false;
        db.Audit(user, clock, "deactivate", "warehouse", id);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return Result.Success();
    }

    // ------------------------------------------------------------------- stock
    public Task<PagedResult<StockRow>> ListStockAsync(StockFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var query = db.Inventories.AsNoTracking()
            .Where(i => i.Warehouse.DistributorId == user.CompanyId && i.Warehouse.IsActive && i.Product.DeletedAt == null);
        if (filter.WarehouseId is { } w) query = query.Where(i => i.WarehouseId == w);
        if (filter.ProductId is { } p) query = query.Where(i => i.ProductId == p);
        if (filter.LowStock == true) query = query.Where(i => i.ReorderLevel != null && i.QuantityAvailable <= i.ReorderLevel);
        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var term = filter.Q.Trim().ToLower();
            query = query.Where(i => i.Product.Name.ToLower().Contains(term) || i.Product.Sku.ToLower().Contains(term));
        }

        return query.OrderBy(i => i.Product.Name).ThenBy(i => i.Warehouse.Name)
            .Select(Projection)
            .ToPagedAsync(page, ct);
    }

    public async Task<Result<StockRow>> AdjustAsync(Guid warehouseId, Guid productId, StockAdjustCommand command, CancellationToken ct = default)
    {
        if (await adjustValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        if (!await Warehouses().AnyAsync(w => w.Id == warehouseId && w.IsActive, ct)) return CatalogErrors.WarehouseNotFound;
        if (!await db.Products.AnyAsync(x => x.Id == productId && x.DistributorId == user.CompanyId && x.DeletedAt == null, ct))
            return CatalogErrors.ProductNotFound;

        // Lock the row: a checkout reserving stock at this moment must not be overwritten.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = (await locking.LockAsync(user.CompanyId, [productId], warehouseId, ct)).SingleOrDefault();
        var now = clock.GetUtcNow().UtcDateTime;

        if (row is null)
        {
            row = new Inventory { Id = Guid.CreateVersion7(), WarehouseId = warehouseId, ProductId = productId };
            db.Inventories.Add(row);
        }
        else if (command.QuantityOnHand < row.QuantityReserved)
        {
            return CatalogErrors.BelowReserved(row.QuantityReserved);
        }

        var before = row.QuantityOnHand;
        row.QuantityOnHand = command.QuantityOnHand;
        row.ReorderLevel = command.ReorderLevel;
        row.UpdatedAt = now;
        db.Audit(user, clock, "adjust", "inventory", row.Id, new { warehouseId, productId, before, after = command.QuantityOnHand, command.Reason });
        // A missing row cannot be locked, so two first-ever adjustments can race to insert it.
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CommonErrors.ConcurrentUpdate; }
        await tx.CommitAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);

        return await db.Inventories.AsNoTracking().Where(i => i.Id == row.Id).Select(Projection).SingleAsync(ct);
    }

    // ----------------------------------------------------------------- helpers
    private IQueryable<Warehouse> Warehouses() => db.Warehouses.Where(w => w.DistributorId == user.CompanyId);

    private static void Apply(Warehouse w, WarehouseCommand c)
    {
        w.Name = c.Name.Trim();
        w.Address = c.Address;
        w.City = c.City;
        w.ErpExternalId = c.ErpExternalId;
    }

    private static WarehouseDto ToDto(Warehouse w) => new(w.Id, w.Name, w.Address, w.City, w.ErpExternalId, w.IsActive);

    private static readonly System.Linq.Expressions.Expression<Func<Inventory, StockRow>> Projection = i => new StockRow(
        i.WarehouseId, i.Warehouse.Name, i.ProductId, i.Product.Sku, i.Product.Name,
        i.QuantityOnHand, i.QuantityReserved, i.QuantityAvailable ?? 0, i.ReorderLevel,
        i.ReorderLevel != null && i.QuantityAvailable <= i.ReorderLevel,
        i.LastSyncedAt == null ? null : new DateTimeOffset(i.LastSyncedAt.Value, TimeSpan.Zero));
}
