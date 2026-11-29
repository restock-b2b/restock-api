using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;

namespace Restock.Application.Catalog;

/// <summary>A distributor managing its own products. Every query is scoped to the caller's company.</summary>
public interface IProductService
{
    /// <summary>Lists the caller's products, including inactive ones.</summary>
    Task<PagedResult<ProductRow>> ListAsync(ProductFilter filter, PageRequest page, CancellationToken ct = default);

    /// <summary>Gets one of the caller's products with images and stock.</summary>
    Task<Result<ProductDetail>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Creates a product.</summary>
    Task<Result<ProductDetail>> CreateAsync(ProductCommand command, CancellationToken ct = default);

    /// <summary>Updates a product. Existing order lines keep their snapshot.</summary>
    Task<Result<ProductDetail>> UpdateAsync(Guid id, ProductCommand command, CancellationToken ct = default);

    /// <summary>Activates or deactivates a product.</summary>
    Task<Result<ProductDetail>> SetActiveAsync(Guid id, bool isActive, CancellationToken ct = default);

    /// <summary>Soft-deletes a product.</summary>
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Creates or updates up to 2,000 products, matched by SKU. Invalid rows are reported and
    /// skipped; all valid rows are saved in one transaction.
    /// </summary>
    Task<Result<ImportReport>> ImportAsync(IReadOnlyList<ProductCommand> rows, CancellationToken ct = default);

    /// <summary>Adds an image by URL. The first image of a product becomes its primary image.</summary>
    Task<Result<ProductImageDto>> AddImageAsync(Guid productId, ProductImageCommand command, CancellationToken ct = default);

    /// <summary>Stores an uploaded image file and adds it to the product.</summary>
    Task<Result<ProductImageDto>> UploadImageAsync(Guid productId, Stream content, string? altText, bool isPrimary, CancellationToken ct = default);

    /// <summary>Removes an image, deleting the stored file if Restock stored it.</summary>
    Task<Result> DeleteImageAsync(Guid productId, Guid imageId, CancellationToken ct = default);
}

/// <inheritdoc cref="IProductService"/>
internal sealed class ProductService(
    IApplicationDbContext db,
    ICurrentUser user,
    IProductSearch search,
    IValidator<ProductCommand> validator,
    IValidator<ProductImageCommand> imageValidator,
    CatalogCache catalogCache,
    IFileStorage storage,
    ILogger<ProductService> log,
    TimeProvider clock) : IProductService
{
    private const int MaxImportRows = 2000;

    public Task<PagedResult<ProductRow>> ListAsync(ProductFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var query = Mine().AsNoTracking();
        if (filter.IsActive is { } active) query = query.Where(p => p.IsActive == active);
        if (filter.CategoryId is { } categoryId) query = query.Where(p => p.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(filter.Q)) query = search.Apply(query, filter.Q);

        return query.OrderBy(p => p.Name)
            .Select(p => new ProductRow(
                p.Id, p.Sku, p.Name, p.Brand == null ? null : p.Brand.Name, p.Category.Name, p.Category.NameEn, p.Unit, p.UnitsPerCase,
                p.MinOrderQty, p.VatRate, p.IsActive,
                p.Inventories.Where(i => i.Warehouse.IsActive).Sum(i => i.QuantityAvailable) ?? 0,
                p.ProductImages.Where(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault()))
            .ToPagedAsync(page, ct);
    }

    public async Task<Result<ProductDetail>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var detail = await Mine().AsNoTracking().Where(p => p.Id == id)
            .Select(p => new ProductDetail(
                p.Id, p.Sku, p.Name, p.NameEn, p.Description, p.CategoryId, p.Category.Name, p.Category.NameEn,
                p.BrandId, p.Brand == null ? null : p.Brand.Name, p.Barcode, p.Unit, p.UnitsPerCase, p.MinOrderQty,
                p.VatRate, p.WeightGrams, p.ErpExternalId, p.IsActive,
                p.ProductImages.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.SortOrder)
                    .Select(i => new ProductImageDto(i.Id, i.Url, i.AltText, i.SortOrder, i.IsPrimary)).ToList(),
                p.Inventories.Where(i => i.Warehouse.IsActive).OrderBy(i => i.Warehouse.Name)
                    .Select(i => new WarehouseStock(i.WarehouseId, i.Warehouse.Name, i.QuantityOnHand, i.QuantityReserved, i.QuantityAvailable ?? 0))
                    .ToList()))
            .SingleOrDefaultAsync(ct);
        return detail is null ? CatalogErrors.ProductNotFound : detail;
    }

    public async Task<Result<ProductDetail>> CreateAsync(ProductCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        if (await CheckReferencesAsync(command, ct) is { } missing) return missing;

        var product = new Product { Id = Guid.CreateVersion7(), DistributorId = user.CompanyId };
        Apply(product, command);
        db.Products.Add(product);
        AddPrimaryImage(product, command.ImageUrl);
        db.Audit(user, clock, "create", "product", product.Id, new { command.Sku, command.Name });

        if (await SaveAsync(ct) is { } conflict) return conflict;
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return (await GetAsync(product.Id, ct)).Value;
    }

    public async Task<Result<ProductDetail>> UpdateAsync(Guid id, ProductCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        var product = await Mine().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return CatalogErrors.ProductNotFound;
        if (await CheckReferencesAsync(command, ct) is { } missing) return missing;

        Apply(product, command);
        db.Audit(user, clock, "update", "product", product.Id, new { command.Sku, command.Name });
        if (await SaveAsync(ct) is { } conflict) return conflict;
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return (await GetAsync(product.Id, ct)).Value;
    }

    public async Task<Result<ProductDetail>> SetActiveAsync(Guid id, bool isActive, CancellationToken ct = default)
    {
        var product = await Mine().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return CatalogErrors.ProductNotFound;
        product.IsActive = isActive;
        db.Audit(user, clock, isActive ? "activate" : "deactivate", "product", id);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return (await GetAsync(id, ct)).Value;
    }

    /// <summary>Soft delete: order lines keep their snapshot and their link to the product.</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var product = await Mine().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return CatalogErrors.ProductNotFound;
        product.DeletedAt = clock.GetUtcNow().UtcDateTime;
        product.IsActive = false;
        db.Audit(user, clock, "delete", "product", id);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return Result.Success();
    }

    // ------------------------------------------------------------------ import
    /// <summary>
    /// Creates or updates products by SKU. Each row is validated on its own; bad rows are reported
    /// and skipped, the rest are saved together.
    /// </summary>
    public async Task<Result<ImportReport>> ImportAsync(IReadOnlyList<ProductCommand> rows, CancellationToken ct = default)
    {
        if (rows.Count > MaxImportRows) return CatalogErrors.ImportTooLarge;

        var skus = rows.Select(r => r.Sku).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
        var existing = await Mine().Where(p => skus.Contains(p.Sku)).ToDictionaryAsync(p => p.Sku, ct);
        var categoryIds = await db.Categories.Where(c => c.IsActive).Select(c => c.Id).ToHashSetAsync(ct);
        var brandIds = await db.Brands.Select(b => b.Id).ToHashSetAsync(ct);

        var report = new List<ImportRow>(rows.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int created = 0, updated = 0;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var errors = (await validator.ValidateAsync(row, ct)).ToError().Errors.ToDictionary(e => e.Key, e => e.Value);
            if (!categoryIds.Contains(row.CategoryId)) errors.TryAdd("CategoryId", ["Category not found."]);
            if (row.BrandId is { } b && !brandIds.Contains(b)) errors.TryAdd("BrandId", ["Brand not found."]);
            if (!string.IsNullOrEmpty(row.Sku) && !seen.Add(row.Sku)) errors.TryAdd("Sku", ["Duplicate SKU in this import."]);

            if (errors.Count > 0)
            {
                report.Add(new ImportRow(i, row.Sku, "failed", errors));
                continue;
            }

            if (existing.TryGetValue(row.Sku, out var product))
            {
                Apply(product, row);
                updated++;
                report.Add(new ImportRow(i, row.Sku, "updated", null));
            }
            else
            {
                product = new Product { Id = Guid.CreateVersion7(), DistributorId = user.CompanyId };
                Apply(product, row);
                db.Products.Add(product);
                AddPrimaryImage(product, row.ImageUrl);
                created++;
                report.Add(new ImportRow(i, row.Sku, "created", null));
            }
        }

        db.Audit(user, clock, "import", "product", user.CompanyId, new { created, updated, failed = report.Count - created - updated });
        if (await SaveAsync(ct) is { } conflict) return conflict;
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return new ImportReport(created, updated, report.Count - created - updated, report);
    }

    // ------------------------------------------------------------------ images
    public async Task<Result<ProductImageDto>> AddImageAsync(Guid productId, ProductImageCommand command, CancellationToken ct = default)
    {
        if (await imageValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        if (!await Mine().AnyAsync(p => p.Id == productId, ct)) return CatalogErrors.ProductNotFound;

        var images = db.ProductImages.Where(i => i.ProductId == productId);
        var isPrimary = command.IsPrimary || !await images.AnyAsync(ct);   // the first image is the cover
        var image = new ProductImage
        {
            Id = Guid.CreateVersion7(),
            ProductId = productId,
            Url = command.Url,
            AltText = command.AltText,
            SortOrder = (short)(await images.CountAsync(ct)),
            IsPrimary = isPrimary,
        };

        // Two steps in one transaction: ux_product_images_primary allows one primary per product.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (isPrimary) await images.Where(i => i.IsPrimary).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsPrimary, false), ct);
        db.ProductImages.Add(image);
        db.Audit(user, clock, "add_image", "product", productId, new { image.Id, image.Url, image.IsPrimary });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        return new ProductImageDto(image.Id, image.Url, image.AltText, image.SortOrder, image.IsPrimary);
    }

    public async Task<Result<ProductImageDto>> UploadImageAsync(Guid productId, Stream content, string? altText, bool isPrimary, CancellationToken ct = default)
    {
        if (!storage.IsConfigured) return FileErrors.StorageNotConfigured;
        if (!await Mine().AnyAsync(p => p.Id == productId, ct)) return CatalogErrors.ProductNotFound;

        var (data, error) = await ImageFiles.ReadAsync(content, ct);
        if (error is not null) return error;
        await using var _ = data;
        if (ImageFiles.Detect(data!.GetBuffer().AsSpan(0, (int)Math.Min(16, data.Length))) is not { } kind)
            return FileErrors.UnsupportedImage;

        // Our own name, never the uploaded one: no path tricks, no collisions, cacheable forever.
        var key = $"products/{user.CompanyId:N}/{productId:N}/{Guid.CreateVersion7():N}.{kind.Extension}";
        var url = await storage.UploadAsync(key, data, kind.ContentType, ct);

        var added = await AddImageAsync(productId, new ProductImageCommand(url, altText, isPrimary), ct);
        if (!added.IsSuccess) await DeleteObjectAsync(key, ct);   // do not leave an orphaned file behind
        return added;
    }

    public async Task<Result> DeleteImageAsync(Guid productId, Guid imageId, CancellationToken ct = default)
    {
        var image = await db.ProductImages
            .SingleOrDefaultAsync(i => i.Id == imageId && i.ProductId == productId && i.Product.DistributorId == user.CompanyId, ct);
        if (image is null) return CatalogErrors.ImageNotFound;
        db.ProductImages.Remove(image);
        db.Audit(user, clock, "delete_image", "product", productId, new { image.Id, image.Url });
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateDistributorAsync(user.CompanyId, ct);
        if (storage.KeyFromUrl(image.Url) is { } key) await DeleteObjectAsync(key, ct);   // external URLs are left alone
        return Result.Success();
    }

    // ------------------------------------------------------------------ helpers
    private IQueryable<Product> Mine() => db.Products.Where(p => p.DistributorId == user.CompanyId && p.DeletedAt == null);

    /// <summary>Best effort: a file that cannot be deleted now is only wasted space, never a broken page.</summary>
    private async Task DeleteObjectAsync(string key, CancellationToken ct)
    {
        try { await storage.DeleteAsync(key, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not delete stored file {Key}", key); }
    }

    private async Task<Error?> CheckReferencesAsync(ProductCommand c, CancellationToken ct)
    {
        if (!await db.Categories.AnyAsync(x => x.Id == c.CategoryId && x.IsActive, ct)) return CatalogErrors.CategoryNotFound;
        if (c.BrandId is { } brandId && !await db.Brands.AnyAsync(x => x.Id == brandId, ct)) return CatalogErrors.BrandNotFound;
        return null;
    }

    private async Task<Error?> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (UniqueConstraintViolationException ex)
        {
            return ex.ConstraintName == "ux_products_erp_id" ? CatalogErrors.ErpIdTaken : CatalogErrors.SkuTaken;
        }
    }

    private void AddPrimaryImage(Product product, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        db.ProductImages.Add(new ProductImage { Id = Guid.CreateVersion7(), ProductId = product.Id, Url = url, IsPrimary = true });
    }

    private static void Apply(Product p, ProductCommand c)
    {
        p.Sku = c.Sku.Trim();
        p.Name = c.Name.Trim();
        p.NameEn = c.NameEn;
        p.Description = c.Description;
        p.CategoryId = c.CategoryId;
        p.BrandId = c.BrandId;
        p.Barcode = string.IsNullOrWhiteSpace(c.Barcode) ? null : c.Barcode;
        p.Unit = c.Unit;
        p.UnitsPerCase = c.UnitsPerCase;
        p.MinOrderQty = c.MinOrderQty;
        p.VatRate = c.VatRate ?? 18m;   // Georgian standard VAT rate
        p.WeightGrams = c.WeightGrams;
        p.ErpExternalId = string.IsNullOrWhiteSpace(c.ErpExternalId) ? null : c.ErpExternalId;
    }
}
