using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Abstractions;
using Restock.Application.Catalog;
using Restock.Application.Common;

namespace Restock.Api.Controllers.V1;

/// <summary>The shared taxonomy: categories (platform-managed) and brands.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Authorize]
public sealed class CategoriesController(ICategoryService taxonomy, ICurrentUser user) : ApiControllerBase
{
    /// <summary>Gets the category tree.</summary>
    /// <param name="includeInactive">Include deactivated categories. Honored only for callers with the <c>catalog.manage</c> permission.</param>
    [HttpGet("categories")]
    public async Task<ActionResult<IReadOnlyList<CategoryNode>>> Tree([FromQuery] bool includeInactive, CancellationToken ct) =>
        Ok(await taxonomy.GetTreeAsync(includeInactive && user.HasPermission("catalog.manage"), ct));

    /// <summary>Creates a category.</summary>
    /// <remarks>When no slug is given, one is generated from the name; Georgian names are transliterated to Latin.</remarks>
    /// <response code="201">The category was created.</response>
    /// <response code="409">Another category already uses this slug.</response>
    [HttpPost("categories")]
    [HasPermission("catalog.manage")]
    [ProducesResponseType<CategoryNode>(StatusCodes.Status201Created)]
    public async Task<ActionResult<CategoryNode>> Create(CategoryCommand command, CancellationToken ct)
    {
        var result = await taxonomy.CreateAsync(command, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : Problem(result.Error);
    }

    /// <summary>Renames, re-slugs, moves or deactivates a category.</summary>
    /// <remarks>Moving a category updates the paths of all of its subcategories in the same transaction.</remarks>
    /// <response code="400">The move would place the category under itself or one of its descendants.</response>
    [HttpPut("categories/{id:guid}")]
    [HasPermission("catalog.manage")]
    public async Task<ActionResult<CategoryNode>> Update(Guid id, CategoryCommand command, CancellationToken ct) =>
        OkOrProblem(await taxonomy.UpdateAsync(id, command, ct));

    /// <summary>Deletes a category.</summary>
    /// <response code="204">The category was deleted.</response>
    /// <response code="409">The category still has subcategories or products.</response>
    [HttpDelete("categories/{id:guid}")]
    [HasPermission("catalog.manage")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => NoContentOrProblem(await taxonomy.DeleteAsync(id, ct));

    /// <summary>Lists brands.</summary>
    /// <param name="q">Optional case-insensitive filter on the name or slug. At most 200 brands are returned.</param>
    [HttpGet("brands")]
    public async Task<ActionResult<IReadOnlyList<BrandDto>>> Brands([FromQuery] string? q, CancellationToken ct) =>
        Ok(await taxonomy.ListBrandsAsync(q, ct));

    /// <summary>Creates a brand, or returns the existing brand with the same name.</summary>
    /// <remarks>Brands are shared by all distributors and matched by slug, so the same brand is never created twice.</remarks>
    /// <response code="201">A new brand was created.</response>
    /// <response code="200">A brand with this name already existed and is returned.</response>
    [HttpPost("brands")]
    [HasPermission("products.write")]
    [ProducesResponseType<BrandDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<BrandDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<BrandDto>> CreateBrand(BrandCommand command, CancellationToken ct)
    {
        var result = await taxonomy.GetOrCreateBrandAsync(command, ct);
        if (!result.IsSuccess) return Problem(result.Error);
        return result.Value.Created ? StatusCode(StatusCodes.Status201Created, result.Value.Brand) : Ok(result.Value.Brand);
    }
}

/// <summary>Your products, as a distributor.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/products")]
[HasPermission("products.read")]
public sealed class ProductsController(IProductService products) : ApiControllerBase
{
    /// <summary>Lists the caller's products, including inactive ones.</summary>
    /// <remarks>The <c>q</c> filter is a prefix full-text search over the Georgian and English names, or an exact SKU or barcode.</remarks>
    [HttpGet]
    public async Task<ActionResult<PagedResult<ProductRow>>> List([FromQuery] ProductFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await products.ListAsync(filter, paging, ct));

    /// <summary>Gets one of the caller's products, with images and stock per warehouse.</summary>
    /// <response code="404">No such product in the caller's catalog.</response>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProductDetail>> Get(Guid id, CancellationToken ct) => OkOrProblem(await products.GetAsync(id, ct));

    /// <summary>Creates a product.</summary>
    /// <response code="201">The product was created.</response>
    /// <response code="409">The SKU or ERP ID is already used by another of the caller's products.</response>
    [HttpPost]
    [HasPermission("products.write")]
    [ProducesResponseType<ProductDetail>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ProductDetail>> Create(ProductCommand command, CancellationToken ct)
    {
        var result = await products.CreateAsync(command, ct);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { id = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }

    /// <summary>Updates a product.</summary>
    /// <remarks>Existing orders are unaffected: order lines store a snapshot of the product.</remarks>
    /// <response code="409">The SKU or ERP ID is already used by another of the caller's products.</response>
    [HttpPut("{id:guid}")]
    [HasPermission("products.write")]
    public async Task<ActionResult<ProductDetail>> Update(Guid id, ProductCommand command, CancellationToken ct) =>
        OkOrProblem(await products.UpdateAsync(id, command, ct));

    /// <summary>The request body of <c>PATCH /products/{id}/status</c>.</summary>
    /// <param name="IsActive">Whether the product is offered in the catalog.</param>
    public sealed record ActiveCommand(bool IsActive);

    /// <summary>Activates or deactivates a product.</summary>
    /// <remarks>Inactive products disappear from the catalog and cannot be ordered; they remain editable.</remarks>
    [HttpPatch("{id:guid}/status")]
    [HasPermission("products.write")]
    public async Task<ActionResult<ProductDetail>> SetStatus(Guid id, ActiveCommand body, CancellationToken ct) =>
        OkOrProblem(await products.SetActiveAsync(id, body.IsActive, ct));

    /// <summary>Deletes a product.</summary>
    /// <remarks>A soft delete: past order lines keep their snapshot and their link to the product.</remarks>
    /// <response code="204">The product was deleted.</response>
    [HttpDelete("{id:guid}")]
    [HasPermission("products.write")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => NoContentOrProblem(await products.DeleteAsync(id, ct));

    /// <summary>Creates or updates up to 2,000 products in one request, matched by SKU.</summary>
    /// <remarks>
    /// The client parses the CSV or Excel file and sends the rows as JSON. Each row is validated
    /// independently: invalid rows are reported and skipped, and all valid rows are saved together.
    /// The response reports the outcome of every row.
    /// </remarks>
    /// <response code="400">The request contains more than 2,000 rows.</response>
    [HttpPost("import")]
    [HasPermission("products.write")]
    public async Task<ActionResult<ImportReport>> Import(IReadOnlyList<ProductCommand> rows, CancellationToken ct) =>
        OkOrProblem(await products.ImportAsync(rows, ct));

    /// <summary>Adds an image to a product by URL.</summary>
    /// <remarks>The first image of a product becomes its primary (cover) image.</remarks>
    /// <response code="201">The image was added.</response>
    [HttpPost("{id:guid}/images")]
    [HasPermission("products.write")]
    [ProducesResponseType<ProductImageDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ProductImageDto>> AddImage(Guid id, ProductImageCommand command, CancellationToken ct)
    {
        var result = await products.AddImageAsync(id, command, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : Problem(result.Error);
    }

    /// <summary>The <c>multipart/form-data</c> body of an image upload.</summary>
    public sealed class ImageUpload
    {
        /// <summary>The image file: JPEG, PNG or WebP, up to 5 MB.</summary>
        public required IFormFile File { get; init; }

        /// <summary>Alternative text for accessibility and search.</summary>
        public string? AltText { get; init; }

        /// <summary>Make this the product's cover image. The first image of a product always is.</summary>
        public bool IsPrimary { get; init; }
    }

    /// <summary>Uploads an image file and adds it to a product.</summary>
    /// <remarks>
    /// Accepts JPEG, PNG or WebP up to 5 MB. The format is detected from the file content, not its name
    /// or declared type; SVG is refused because it can carry scripts. The file is stored under a
    /// generated name and served publicly with a long cache lifetime.
    /// </remarks>
    /// <response code="201">The image was stored; the response contains its public URL.</response>
    /// <response code="400">The file is empty, too large, or not a supported image format.</response>
    /// <response code="502">File storage is not configured.</response>
    [HttpPost("{id:guid}/images/upload")]
    [HasPermission("products.write")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadLimits.RequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.RequestBytes)]
    [ProducesResponseType<ProductImageDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ProductImageDto>> UploadImage(Guid id, [FromForm] ImageUpload upload, CancellationToken ct)
    {
        await using var stream = upload.File.OpenReadStream();
        var result = await products.UploadImageAsync(id, stream, upload.AltText, upload.IsPrimary, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : Problem(result.Error);
    }

    /// <summary>Removes an image from a product.</summary>
    /// <remarks>Uploaded files are also deleted from storage; external URLs are left alone.</remarks>
    /// <response code="204">The image was removed.</response>
    [HttpDelete("{id:guid}/images/{imageId:guid}")]
    [HasPermission("products.write")]
    public async Task<IActionResult> DeleteImage(Guid id, Guid imageId, CancellationToken ct) =>
        NoContentOrProblem(await products.DeleteImageAsync(id, imageId, ct));
}

/// <summary>Your price lists and their tiers, as a distributor.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/price-lists")]
[HasPermission("prices.read")]
public sealed class PriceListsController(IPriceListService lists) : ApiControllerBase
{
    /// <summary>Lists the caller's price lists.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PriceListDto>>> List(CancellationToken ct) => Ok(await lists.ListAsync(ct));

    /// <summary>Gets a price list.</summary>
    /// <response code="404">No such price list belongs to the caller.</response>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PriceListDto>> Get(Guid id, CancellationToken ct) => OkOrProblem(await lists.GetAsync(id, ct));

    /// <summary>Creates a price list.</summary>
    /// <remarks>
    /// The caller's first active price list always becomes the default. Making a list the default
    /// clears the flag on the previous default.
    /// </remarks>
    /// <response code="201">The price list was created.</response>
    [HttpPost]
    [HasPermission("prices.write")]
    [ProducesResponseType<PriceListDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<PriceListDto>> Create(PriceListCommand command, CancellationToken ct)
    {
        var result = await lists.CreateAsync(command, ct);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { id = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }

    /// <summary>Updates a price list's name, validity window, active flag or default flag.</summary>
    /// <remarks>The default list cannot be deactivated or lose its default flag directly; make another list the default instead.</remarks>
    /// <response code="409">The change would leave the caller without a default price list.</response>
    [HttpPut("{id:guid}")]
    [HasPermission("prices.write")]
    public async Task<ActionResult<PriceListDto>> Update(Guid id, PriceListCommand command, CancellationToken ct) =>
        OkOrProblem(await lists.UpdateAsync(id, command, ct));

    /// <summary>Deletes a price list.</summary>
    /// <response code="204">The price list was deleted.</response>
    /// <response code="409">The list is the default, or a partnership is still assigned to it.</response>
    [HttpDelete("{id:guid}")]
    [HasPermission("prices.write")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => NoContentOrProblem(await lists.DeleteAsync(id, ct));

    /// <summary>Lists the price tiers of a price list.</summary>
    /// <param name="id">The price list ID.</param>
    /// <param name="q">Optional filter on product name or SKU.</param>
    [HttpGet("{id:guid}/items")]
    public async Task<ActionResult<PagedResult<PriceItemDto>>> Items(Guid id, [FromQuery] string? q, [FromQuery] PageRequest paging, CancellationToken ct) =>
        OkOrProblem(await lists.ListItemsAsync(id, q, paging, ct));

    /// <summary>Creates or updates price tiers in bulk.</summary>
    /// <remarks>
    /// A tier is identified by product and minimum quantity. Tiers that are not in the request are left
    /// unchanged; use <c>DELETE</c> to remove them. Returns the number of tiers written.
    /// </remarks>
    [HttpPut("{id:guid}/items")]
    [HasPermission("prices.write")]
    public async Task<ActionResult<int>> UpsertItems(Guid id, IReadOnlyList<PriceItemCommand> items, CancellationToken ct) =>
        OkOrProblem(await lists.UpsertItemsAsync(id, items, ct));

    /// <summary>Removes price tiers of a product from a price list.</summary>
    /// <param name="id">The price list ID.</param>
    /// <param name="productId">The product ID.</param>
    /// <param name="minQuantity">Remove only the tier with this minimum quantity. When omitted, every tier of the product is removed.</param>
    /// <response code="204">The tiers were removed.</response>
    [HttpDelete("{id:guid}/items/{productId:guid}")]
    [HasPermission("prices.write")]
    public async Task<IActionResult> DeleteItems(Guid id, Guid productId, [FromQuery] decimal? minQuantity, CancellationToken ct) =>
        NoContentOrProblem(await lists.DeleteItemsAsync(id, productId, minQuantity, ct));
}

/// <summary>Your warehouses and the stock in them, as a distributor.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[HasPermission("inventory.read")]
public sealed class InventoryController(IInventoryService inventory) : ApiControllerBase
{
    /// <summary>Lists the caller's warehouses.</summary>
    /// <remarks>Active warehouses come first.</remarks>
    [HttpGet("warehouses")]
    public async Task<ActionResult<IReadOnlyList<WarehouseDto>>> Warehouses(CancellationToken ct) => Ok(await inventory.ListWarehousesAsync(ct));

    /// <summary>Creates a warehouse.</summary>
    /// <response code="201">The warehouse was created.</response>
    /// <response code="409">Another of the caller's warehouses has this name.</response>
    [HttpPost("warehouses")]
    [HasPermission("inventory.write")]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<WarehouseDto>> CreateWarehouse(WarehouseCommand command, CancellationToken ct)
    {
        var result = await inventory.CreateWarehouseAsync(command, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : Problem(result.Error);
    }

    /// <summary>Updates a warehouse.</summary>
    /// <response code="409">Another of the caller's warehouses has this name.</response>
    [HttpPut("warehouses/{id:guid}")]
    [HasPermission("inventory.write")]
    public async Task<ActionResult<WarehouseDto>> UpdateWarehouse(Guid id, WarehouseCommand command, CancellationToken ct) =>
        OkOrProblem(await inventory.UpdateWarehouseAsync(id, command, ct));

    /// <summary>Deactivates a warehouse.</summary>
    /// <remarks>
    /// Past orders reference the warehouse they shipped from, so it is deactivated rather than deleted.
    /// Its stock no longer counts as available.
    /// </remarks>
    /// <response code="204">The warehouse was deactivated.</response>
    /// <response code="409">Open orders still hold reserved stock in this warehouse.</response>
    [HttpDelete("warehouses/{id:guid}")]
    [HasPermission("inventory.write")]
    public async Task<IActionResult> DeactivateWarehouse(Guid id, CancellationToken ct) =>
        NoContentOrProblem(await inventory.DeactivateWarehouseAsync(id, ct));

    /// <summary>Lists stock levels across the caller's active warehouses.</summary>
    /// <remarks>Each row is one product in one warehouse: on hand, reserved by open orders, and available.</remarks>
    [HttpGet("inventory")]
    public async Task<ActionResult<PagedResult<StockRow>>> Stock([FromQuery] StockFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await inventory.ListStockAsync(filter, paging, ct));

    /// <summary>Lists stock rows at or below their reorder level.</summary>
    /// <remarks>Rows without a reorder level are never included.</remarks>
    [HttpGet("inventory/low-stock")]
    public async Task<ActionResult<PagedResult<StockRow>>> LowStock([FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await inventory.ListStockAsync(new StockFilter(null, null, true, null), paging, ct));

    /// <summary>Sets the counted on-hand quantity of a product in a warehouse.</summary>
    /// <remarks>
    /// Creates the stock row if it does not exist. The row is locked for the duration of the update, so
    /// a concurrent checkout cannot be overwritten. Every adjustment is written to the audit log.
    /// </remarks>
    /// <response code="409">The new quantity is below what open orders have reserved.</response>
    [HttpPut("inventory/{warehouseId:guid}/{productId:guid}")]
    [HasPermission("inventory.write")]
    public async Task<ActionResult<StockRow>> Adjust(Guid warehouseId, Guid productId, StockAdjustCommand command, CancellationToken ct) =>
        OkOrProblem(await inventory.AdjustAsync(warehouseId, productId, command, ct));
}
