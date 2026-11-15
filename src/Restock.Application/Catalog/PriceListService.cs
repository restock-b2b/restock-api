using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;

namespace Restock.Application.Catalog;

/// <summary>
/// The caller's price lists and their quantity-break tiers. Exactly one active list is the
/// default; it applies to partnerships without an assigned list.
/// </summary>
public interface IPriceListService
{
    /// <summary>Lists the caller's price lists, default first.</summary>
    Task<IReadOnlyList<PriceListDto>> ListAsync(CancellationToken ct = default);

    /// <summary>Gets one of the caller's price lists.</summary>
    Task<Result<PriceListDto>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Creates a price list. The first active list becomes the default.</summary>
    Task<Result<PriceListDto>> CreateAsync(PriceListCommand command, CancellationToken ct = default);

    /// <summary>Updates a price list. The default list cannot be deactivated or un-defaulted directly.</summary>
    Task<Result<PriceListDto>> UpdateAsync(Guid id, PriceListCommand command, CancellationToken ct = default);

    /// <summary>Deletes a price list that is neither the default nor assigned to a partnership.</summary>
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists the tiers of a price list.</summary>
    Task<Result<PagedResult<PriceItemDto>>> ListItemsAsync(Guid id, string? q, PageRequest page, CancellationToken ct = default);

    /// <summary>Creates or updates tiers, leaving other tiers unchanged. Returns the number written.</summary>
    Task<Result<int>> UpsertItemsAsync(Guid id, IReadOnlyList<PriceItemCommand> items, CancellationToken ct = default);

    /// <summary>Removes one tier of a product, or all of them when <paramref name="minQuantity"/> is <see langword="null"/>.</summary>
    Task<Result> DeleteItemsAsync(Guid id, Guid productId, decimal? minQuantity, CancellationToken ct = default);
}

/// <inheritdoc cref="IPriceListService"/>
internal sealed class PriceListService(
    IApplicationDbContext db,
    ICurrentUser user,
    IValidator<PriceListCommand> validator,
    IValidator<PriceItemCommand> itemValidator,
    CatalogCache catalogCache,
    TimeProvider clock) : IPriceListService
{
    private const string Currency = "GEL";   // single-currency marketplace for now

    public async Task<IReadOnlyList<PriceListDto>> ListAsync(CancellationToken ct = default) =>
        await Mine().AsNoTracking().OrderByDescending(l => l.IsDefault).ThenBy(l => l.Name).Select(Projection).ToListAsync(ct);

    public async Task<Result<PriceListDto>> GetAsync(Guid id, CancellationToken ct = default) =>
        await Mine().AsNoTracking().Where(l => l.Id == id).Select(Projection).SingleOrDefaultAsync(ct) is { } dto
            ? dto
            : CatalogErrors.PriceListNotFound;

    public async Task<Result<PriceListDto>> CreateAsync(PriceListCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        var list = new PriceList { Id = Guid.CreateVersion7(), DistributorId = user.CompanyId, Currency = Currency };
        Apply(list, command);
        // A distributor's first list is the default: without one, approved partners see no prices.
        var makeDefault = command.IsDefault || !await Mine().AnyAsync(l => l.IsActive, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (makeDefault) await ClearDefaultAsync(ct);
        list.IsDefault = makeDefault;
        db.PriceLists.Add(list);
        db.Audit(user, clock, "create", "price_list", list.Id, command);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CatalogErrors.PriceListNameTaken; }
        await tx.CommitAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return (await GetAsync(list.Id, ct)).Value;
    }

    public async Task<Result<PriceListDto>> UpdateAsync(Guid id, PriceListCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        var list = await Mine().SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null) return CatalogErrors.PriceListNotFound;
        if (list.IsDefault && (!command.IsDefault || !command.IsActive)) return CatalogErrors.DefaultPriceList;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (command.IsDefault && !list.IsDefault) await ClearDefaultAsync(ct);
        Apply(list, command);
        list.IsDefault = command.IsDefault;
        db.Audit(user, clock, "update", "price_list", list.Id, command);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CatalogErrors.PriceListNameTaken; }
        await tx.CommitAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return (await GetAsync(id, ct)).Value;
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var list = await Mine().SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null) return CatalogErrors.PriceListNotFound;
        if (list.IsDefault) return CatalogErrors.DefaultPriceList;
        // The FK would silently null these partnerships out (ON DELETE SET NULL); ask instead.
        if (await db.Partnerships.AnyAsync(p => p.PriceListId == id, ct)) return CatalogErrors.PriceListInUse;

        db.PriceLists.Remove(list);   // items cascade
        db.Audit(user, clock, "delete", "price_list", id);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return Result.Success();
    }

    // ------------------------------------------------------------------- items
    public async Task<Result<PagedResult<PriceItemDto>>> ListItemsAsync(Guid id, string? q, PageRequest page, CancellationToken ct = default)
    {
        if (!await Mine().AnyAsync(l => l.Id == id, ct)) return CatalogErrors.PriceListNotFound;
        var query = db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == id);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(i => i.Product.Name.ToLower().Contains(term) || i.Product.Sku.ToLower().Contains(term));
        }
        return await query.OrderBy(i => i.Product.Name).ThenBy(i => i.MinQuantity)
            .Select(i => new PriceItemDto(i.ProductId, i.Product.Sku, i.Product.Name, i.MinQuantity, i.UnitPrice))
            .ToPagedAsync(page, ct);
    }

    /// <summary>Creates or updates tiers keyed by (product, min quantity). Tiers not mentioned are left alone.</summary>
    public async Task<Result<int>> UpsertItemsAsync(Guid id, IReadOnlyList<PriceItemCommand> items, CancellationToken ct = default)
    {
        if (!await Mine().AnyAsync(l => l.Id == id, ct)) return CatalogErrors.PriceListNotFound;

        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < items.Count; i++)
            foreach (var (key, messages) in (await itemValidator.ValidateAsync(items[i], ct)).ToError().Errors)
                errors[$"[{i}].{key}"] = messages;
        if (errors.Count > 0) return new ValidationError(errors);

        var productIds = items.Select(i => i.ProductId).Distinct().ToList();
        var mine = await db.Products.Where(p => productIds.Contains(p.Id) && p.DistributorId == user.CompanyId && p.DeletedAt == null)
            .Select(p => p.Id).ToHashSetAsync(ct);
        if (productIds.Any(p => !mine.Contains(p))) return CatalogErrors.ProductNotFound;

        var existing = await db.PriceListItems.Where(i => i.PriceListId == id && productIds.Contains(i.ProductId))
            .ToDictionaryAsync(i => (i.ProductId, i.MinQuantity), ct);
        var now = clock.GetUtcNow().UtcDateTime;

        // Last occurrence wins if the same tier appears twice in the request.
        foreach (var item in items.GroupBy(i => (i.ProductId, i.MinQuantity)).Select(g => g.Last()))
        {
            if (existing.TryGetValue((item.ProductId, item.MinQuantity), out var row))
            {
                row.UnitPrice = item.UnitPrice;
                row.UpdatedAt = now;
            }
            else
            {
                db.PriceListItems.Add(new PriceListItem
                {
                    Id = Guid.CreateVersion7(), PriceListId = id, ProductId = item.ProductId,
                    MinQuantity = item.MinQuantity, UnitPrice = item.UnitPrice, UpdatedAt = now,
                });
            }
        }
        db.Audit(user, clock, "upsert_items", "price_list", id, new { count = items.Count });
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return items.Count;
    }

    public async Task<Result> DeleteItemsAsync(Guid id, Guid productId, decimal? minQuantity, CancellationToken ct = default)
    {
        if (!await Mine().AnyAsync(l => l.Id == id, ct)) return CatalogErrors.PriceListNotFound;
        var deleted = await db.PriceListItems
            .Where(i => i.PriceListId == id && i.ProductId == productId && (minQuantity == null || i.MinQuantity == minQuantity))
            .ExecuteDeleteAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return deleted > 0 ? Result.Success() : CatalogErrors.ProductNotFound;
    }

    // ----------------------------------------------------------------- helpers
    private IQueryable<PriceList> Mine() => db.PriceLists.Where(l => l.DistributorId == user.CompanyId);

    private Task<int> ClearDefaultAsync(CancellationToken ct) =>
        Mine().Where(l => l.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDefault, false), ct);

    private static void Apply(PriceList l, PriceListCommand c)
    {
        l.Name = c.Name.Trim();
        l.ValidFrom = c.ValidFrom;
        l.ValidTo = c.ValidTo;
        l.IsActive = c.IsActive;
    }

    private static readonly System.Linq.Expressions.Expression<Func<PriceList, PriceListDto>> Projection = l => new PriceListDto(
        l.Id, l.Name, l.Currency, l.IsDefault, l.ValidFrom, l.ValidTo, l.IsActive,
        l.PriceListItems.Count, l.Partnerships.Count);
}
