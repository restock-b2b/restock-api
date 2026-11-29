using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;

namespace Restock.Application.Catalog;

/// <summary>The shared taxonomy every distributor's products are filed under: categories and brands.</summary>
public interface ICategoryService
{
    /// <summary>Gets the category tree. Cached; the cache is cleared by every change.</summary>
    /// <param name="includeInactive">Include deactivated categories.</param>
    /// <param name="ct">A cancellation token.</param>
    Task<IReadOnlyList<CategoryNode>> GetTreeAsync(bool includeInactive, CancellationToken ct = default);

    /// <summary>Creates a category, generating its slug from the name when none is given.</summary>
    Task<Result<CategoryNode>> CreateAsync(CategoryCommand command, CancellationToken ct = default);

    /// <summary>Updates a category. Moving it rewrites the paths of its whole subtree.</summary>
    Task<Result<CategoryNode>> UpdateAsync(Guid id, CategoryCommand command, CancellationToken ct = default);

    /// <summary>Deletes a category that has no subcategories and no products.</summary>
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists up to 200 brands by name, optionally filtered.</summary>
    Task<IReadOnlyList<BrandDto>> ListBrandsAsync(string? q, CancellationToken ct = default);

    /// <summary>Returns the existing brand when one with the same slug exists, so imports can call it blindly.</summary>
    Task<Result<(BrandDto Brand, bool Created)>> GetOrCreateBrandAsync(BrandCommand command, CancellationToken ct = default);
}

/// <inheritdoc cref="ICategoryService"/>
internal sealed class CategoryService(
    IApplicationDbContext db,
    ICurrentUser user,
    IValidator<CategoryCommand> categoryValidator,
    IValidator<BrandCommand> brandValidator,
    IAppCache cache,
    CatalogCache catalogCache,
    TimeProvider clock) : ICategoryService
{
    public async Task<IReadOnlyList<CategoryNode>> GetTreeAsync(bool includeInactive, CancellationToken ct = default) =>
        await cache.GetOrCreateAsync(CatalogCache.CategoryTreeKey(includeInactive), c => LoadTreeAsync(includeInactive, c), CatalogCache.TaxonomyTtl, ct);

    private async Task<List<CategoryNode>> LoadTreeAsync(bool includeInactive, CancellationToken ct)
    {
        var all = await db.Categories.AsNoTracking()
            .Where(c => includeInactive || c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .ToListAsync(ct);

        // One query, then assemble the tree in memory - the whole taxonomy is a few hundred rows.
        var byParent = all.ToLookup(c => c.ParentId);
        List<CategoryNode> Build(Guid? parentId) =>
            byParent[parentId].Select(c => new CategoryNode(c.Id, c.Name, c.NameEn, c.Slug, c.Path, c.SortOrder, c.IsActive, Build(c.Id))).ToList();

        // Children of an inactive category are hidden with it.
        return Build(null);
    }

    public async Task<Result<CategoryNode>> CreateAsync(CategoryCommand command, CancellationToken ct = default)
    {
        if (await categoryValidator.CheckAsync(command, ct) is { } invalid) return invalid;

        var slug = command.Slug ?? Slug.Create(command.Name);
        if (slug.Length == 0) return InvalidSlug();
        string parentPath = "";
        if (command.ParentId is { } parentId)
        {
            var parent = await db.Categories.AsNoTracking().SingleOrDefaultAsync(c => c.Id == parentId, ct);
            if (parent is null) return CatalogErrors.CategoryNotFound;
            parentPath = parent.Path;
        }

        var category = new Category
        {
            Id = Guid.CreateVersion7(),
            ParentId = command.ParentId,
            Name = command.Name.Trim(),
            NameEn = command.NameEn.Trim(),
            Slug = slug,
            Path = $"{parentPath}/{slug}",
            SortOrder = command.SortOrder,
            IsActive = command.IsActive,
        };
        db.Categories.Add(category);
        db.Audit(user, clock, "create", "category", category.Id, command);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CatalogErrors.SlugTaken; }
        await catalogCache.InvalidateCategoriesAsync(ct);
        return ToNode(category);
    }

    public async Task<Result<CategoryNode>> UpdateAsync(Guid id, CategoryCommand command, CancellationToken ct = default)
    {
        if (await categoryValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return CatalogErrors.CategoryNotFound;

        var slug = command.Slug ?? category.Slug;
        string parentPath = "";
        if (command.ParentId is { } parentId)
        {
            var parent = await db.Categories.AsNoTracking().SingleOrDefaultAsync(c => c.Id == parentId, ct);
            if (parent is null) return CatalogErrors.CategoryNotFound;
            // Moving under itself or a descendant would detach a loop from the tree.
            if (parent.Id == id || parent.Path.StartsWith(category.Path + "/", StringComparison.Ordinal))
                return CatalogErrors.CategoryCycle;
            parentPath = parent.Path;
        }

        var oldPath = category.Path;
        var newPath = $"{parentPath}/{slug}";

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        category.Name = command.Name.Trim();
        category.NameEn = command.NameEn.Trim();
        category.Slug = slug;
        category.ParentId = command.ParentId;
        category.Path = newPath;
        category.SortOrder = command.SortOrder;
        category.IsActive = command.IsActive;
        db.Audit(user, clock, "update", "category", category.Id, command);
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return CatalogErrors.SlugTaken; }

        if (oldPath != newPath)
        {
            // Rewrite the materialized path of every descendant in one statement.
            var prefix = oldPath + "/";
            await db.Categories
                .Where(c => c.Path.StartsWith(prefix))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Path, c => newPath + c.Path.Substring(oldPath.Length)), ct);
        }
        await tx.CommitAsync(ct);
        await catalogCache.InvalidateCategoriesAsync(ct);
        return ToNode(category);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return CatalogErrors.CategoryNotFound;
        if (await db.Categories.AnyAsync(c => c.ParentId == id, ct) || await db.Products.AnyAsync(p => p.CategoryId == id, ct))
            return CatalogErrors.CategoryInUse;

        db.Categories.Remove(category);
        db.Audit(user, clock, "delete", "category", id);
        await db.SaveChangesAsync(ct);
        await catalogCache.InvalidateCategoriesAsync(ct);
        return Result.Success();
    }

    // ------------------------------------------------------------------ brands
    public async Task<IReadOnlyList<BrandDto>> ListBrandsAsync(string? q, CancellationToken ct = default)
    {
        var query = db.Brands.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(b => b.Name.ToLower().Contains(term) || b.Slug.Contains(term));
        }
        return await query.OrderBy(b => b.Name).Take(200)
            .Select(b => new BrandDto(b.Id, b.Name, b.Slug, b.LogoUrl)).ToListAsync(ct);
    }

    public async Task<Result<(BrandDto Brand, bool Created)>> GetOrCreateBrandAsync(BrandCommand command, CancellationToken ct = default)
    {
        if (await brandValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var slug = Slug.Create(command.Name);
        if (slug.Length == 0) return InvalidSlug();

        var existing = await db.Brands.AsNoTracking().SingleOrDefaultAsync(b => b.Slug == slug, ct);
        if (existing is not null) return (ToDto(existing), false);

        var brand = new Brand { Id = Guid.CreateVersion7(), Name = command.Name.Trim(), Slug = slug, LogoUrl = command.LogoUrl };
        db.Brands.Add(brand);
        db.Audit(user, clock, "create", "brand", brand.Id, new { brand.Name, brand.Slug });
        try
        {
            await db.SaveChangesAsync(ct);
            return (ToDto(brand), true);
        }
        catch (UniqueConstraintViolationException)
        {
            // Another request created it a moment ago: return that one.
            db.ChangeTracker.Clear();
            return (ToDto(await db.Brands.AsNoTracking().SingleAsync(b => b.Slug == slug, ct)), false);
        }
    }

    private static ValidationError InvalidSlug() =>
        new(new Dictionary<string, string[]> { ["Slug"] = ["Could not build a slug from the name; provide one."] });

    private static CategoryNode ToNode(Category c) => new(c.Id, c.Name, c.NameEn, c.Slug, c.Path, c.SortOrder, c.IsActive, []);

    private static BrandDto ToDto(Brand b) => new(b.Id, b.Name, b.Slug, b.LogoUrl);
}
