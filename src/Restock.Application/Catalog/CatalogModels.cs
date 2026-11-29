using FluentValidation;
using Restock.Application.Common;
using Restock.Domain.Enums;

namespace Restock.Application.Catalog;

// ======================================================= categories & brands

/// <summary>A category and its subcategories.</summary>
/// <param name="Id">The category ID.</param>
/// <param name="Name">The display name, in Georgian.</param>
/// <param name="NameEn">The display name, in English.</param>
/// <param name="Slug">The URL-safe identifier, unique across all categories.</param>
/// <param name="Path">The materialized path of slugs from the root, for example <c>drinks/water</c>.</param>
/// <param name="SortOrder">The position among siblings, ascending.</param>
/// <param name="IsActive">Whether the category is offered in the catalog.</param>
/// <param name="Children">The subcategories, in sort order.</param>
public sealed record CategoryNode(
    Guid Id, string Name, string NameEn, string Slug, string Path, short SortOrder, bool IsActive, IReadOnlyList<CategoryNode> Children);

/// <summary>Creates or updates a category.</summary>
/// <param name="Name">The display name in Georgian, up to 150 characters.</param>
/// <param name="NameEn">The display name in English, up to 150 characters.</param>
/// <param name="Slug">The URL-safe identifier. Generated from the name when omitted; Georgian names are transliterated.</param>
/// <param name="ParentId">The parent category, or <see langword="null"/> for a top-level category.</param>
/// <param name="SortOrder">The position among siblings, ascending.</param>
/// <param name="IsActive">Whether the category is offered in the catalog.</param>
public sealed record CategoryCommand(string Name, string NameEn, string? Slug, Guid? ParentId, short SortOrder, bool IsActive = true);

/// <summary>A brand. Brands are shared by all distributors.</summary>
/// <param name="Id">The brand ID.</param>
/// <param name="Name">The display name.</param>
/// <param name="Slug">The URL-safe identifier, unique across all brands.</param>
/// <param name="LogoUrl">The brand logo, if any.</param>
public sealed record BrandDto(Guid Id, string Name, string Slug, string? LogoUrl);

/// <summary>Creates a brand.</summary>
/// <param name="Name">The display name, up to 150 characters.</param>
/// <param name="LogoUrl">An optional absolute HTTP(S) URL of the logo.</param>
public sealed record BrandCommand(string Name, string? LogoUrl);

/// <summary>Validates <see cref="CategoryCommand"/>.</summary>
public sealed class CategoryValidator : AbstractValidator<CategoryCommand>
{
    public CategoryValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Slug).Must(s => s is null || Common.Slug.IsValid(s))
            .WithMessage("Slug may contain only lowercase latin letters, digits and dashes.");
    }
}

/// <summary>Validates <see cref="BrandCommand"/>.</summary>
public sealed class BrandValidator : AbstractValidator<BrandCommand>
{
    public BrandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.LogoUrl).HttpUrl();
    }
}

// ======================================================= products (distributor)

/// <summary>Creates or updates a product. Also one row of a bulk import.</summary>
/// <param name="Sku">The distributor's stock-keeping unit, unique per distributor. Letters, digits and <c>. _ / -</c>, up to 64 characters.</param>
/// <param name="Name">The product name, usually in Georgian, up to 255 characters.</param>
/// <param name="NameEn">An optional English name; included in search.</param>
/// <param name="Description">An optional long description.</param>
/// <param name="CategoryId">An active category.</param>
/// <param name="BrandId">An optional brand.</param>
/// <param name="Barcode">An optional barcode of 8 to 14 digits (EAN-8, EAN-13, GTIN-14).</param>
/// <param name="Unit">The unit the product is sold in.</param>
/// <param name="UnitsPerCase">How many units one case holds, from 1 to 100,000.</param>
/// <param name="MinOrderQty">The smallest quantity a retailer may order. A whole number for countable units.</param>
/// <param name="VatRate">The VAT rate in percent. Defaults to 18, the Georgian standard rate.</param>
/// <param name="WeightGrams">An optional unit weight in grams.</param>
/// <param name="ErpExternalId">The product's ID in the distributor's ERP, if it is synchronized.</param>
/// <param name="ImageUrl">An optional absolute HTTP(S) URL; becomes the primary image when the product is created.</param>
public sealed record ProductCommand(
    string Sku, string Name, string? NameEn, string? Description, Guid CategoryId, Guid? BrandId, string? Barcode,
    UnitOfMeasure Unit, int UnitsPerCase, decimal MinOrderQty, decimal? VatRate, int? WeightGrams,
    string? ErpExternalId, string? ImageUrl);

/// <summary>Filters for the distributor's product list.</summary>
/// <param name="Q">Prefix full-text search over the names, or an exact SKU or barcode.</param>
/// <param name="CategoryId">Only products in this category (not its subcategories).</param>
/// <param name="IsActive">Only active, or only inactive, products.</param>
public sealed record ProductFilter(string? Q, Guid? CategoryId, bool? IsActive);

/// <summary>A product in the distributor's product list.</summary>
/// <param name="Id">The product ID.</param>
/// <param name="Sku">The stock-keeping unit.</param>
/// <param name="Name">The product name.</param>
/// <param name="Brand">The brand name, if any.</param>
/// <param name="Category">The category name, in Georgian.</param>
/// <param name="CategoryEn">The category name, in English.</param>
/// <param name="Unit">The unit the product is sold in.</param>
/// <param name="UnitsPerCase">How many units one case holds.</param>
/// <param name="MinOrderQty">The smallest quantity a retailer may order.</param>
/// <param name="VatRate">The VAT rate in percent.</param>
/// <param name="IsActive">Whether the product is offered in the catalog.</param>
/// <param name="StockAvailable">Available stock (on hand minus reserved) across active warehouses.</param>
/// <param name="ImageUrl">The primary image, if any.</param>
public sealed record ProductRow(
    Guid Id, string Sku, string Name, string? Brand, string Category, string CategoryEn, UnitOfMeasure Unit, int UnitsPerCase,
    decimal MinOrderQty, decimal VatRate, bool IsActive, decimal StockAvailable, string? ImageUrl);

/// <summary>A product image.</summary>
/// <param name="Id">The image ID.</param>
/// <param name="Url">The public URL of the image.</param>
/// <param name="AltText">Alternative text, if any.</param>
/// <param name="SortOrder">The position among the product's images, ascending.</param>
/// <param name="IsPrimary">Whether this is the cover image. Each product has at most one.</param>
public sealed record ProductImageDto(Guid Id, string Url, string? AltText, short SortOrder, bool IsPrimary);

/// <summary>Stock of one product in one warehouse.</summary>
/// <param name="WarehouseId">The warehouse ID.</param>
/// <param name="Warehouse">The warehouse name.</param>
/// <param name="OnHand">Units physically in the warehouse.</param>
/// <param name="Reserved">Units held by open orders that have not shipped.</param>
/// <param name="Available">Units that can still be ordered: on hand minus reserved.</param>
public sealed record WarehouseStock(Guid WarehouseId, string Warehouse, decimal OnHand, decimal Reserved, decimal Available);

/// <summary>A product with everything the distributor manages about it.</summary>
/// <param name="Id">The product ID.</param>
/// <param name="Sku">The stock-keeping unit.</param>
/// <param name="Name">The product name.</param>
/// <param name="NameEn">The English name, if any.</param>
/// <param name="Description">The long description, if any.</param>
/// <param name="CategoryId">The category ID.</param>
/// <param name="Category">The category name, in Georgian.</param>
/// <param name="CategoryEn">The category name, in English.</param>
/// <param name="BrandId">The brand ID, if any.</param>
/// <param name="Brand">The brand name, if any.</param>
/// <param name="Barcode">The barcode, if any.</param>
/// <param name="Unit">The unit the product is sold in.</param>
/// <param name="UnitsPerCase">How many units one case holds.</param>
/// <param name="MinOrderQty">The smallest quantity a retailer may order.</param>
/// <param name="VatRate">The VAT rate in percent.</param>
/// <param name="WeightGrams">The unit weight in grams, if known.</param>
/// <param name="ErpExternalId">The product's ID in the distributor's ERP, if synchronized.</param>
/// <param name="IsActive">Whether the product is offered in the catalog.</param>
/// <param name="Images">The images, primary first.</param>
/// <param name="Stock">Stock per active warehouse.</param>
public sealed record ProductDetail(
    Guid Id, string Sku, string Name, string? NameEn, string? Description, Guid CategoryId, string Category, string CategoryEn,
    Guid? BrandId, string? Brand, string? Barcode, UnitOfMeasure Unit, int UnitsPerCase, decimal MinOrderQty,
    decimal VatRate, int? WeightGrams, string? ErpExternalId, bool IsActive,
    IReadOnlyList<ProductImageDto> Images, IReadOnlyList<WarehouseStock> Stock);

/// <summary>Adds an image to a product by URL.</summary>
/// <param name="Url">An absolute HTTP(S) URL of the image.</param>
/// <param name="AltText">Optional alternative text, up to 255 characters.</param>
/// <param name="IsPrimary">Make this the cover image. The first image of a product always is.</param>
public sealed record ProductImageCommand(string Url, string? AltText, bool IsPrimary);

/// <summary>The outcome of one row of a bulk import.</summary>
/// <param name="Index">The 0-based position of the row in the request.</param>
/// <param name="Sku">The row's SKU, as sent.</param>
/// <param name="Outcome"><c>created</c>, <c>updated</c> or <c>failed</c>.</param>
/// <param name="Errors">For failed rows, the validation errors keyed by field name; otherwise <see langword="null"/>.</param>
public sealed record ImportRow(int Index, string Sku, string Outcome, IReadOnlyDictionary<string, string[]>? Errors);

/// <summary>The result of a bulk import.</summary>
/// <param name="Created">The number of products created.</param>
/// <param name="Updated">The number of existing products updated (matched by SKU).</param>
/// <param name="Failed">The number of rows rejected by validation.</param>
/// <param name="Rows">The outcome of every row, in request order.</param>
public sealed record ImportReport(int Created, int Updated, int Failed, IReadOnlyList<ImportRow> Rows);

/// <summary>Validates <see cref="ProductCommand"/>.</summary>
public sealed class ProductValidator : AbstractValidator<ProductCommand>
{
    public ProductValidator()
    {
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9._/-]+$")
            .WithMessage("SKU may contain letters, digits and . _ / -");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(255);
        RuleFor(x => x.NameEn).MaximumLength(255);
        RuleFor(x => x.Barcode).Barcode().When(x => !string.IsNullOrEmpty(x.Barcode));
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.Unit).IsInEnum();
        RuleFor(x => x.UnitsPerCase).InclusiveBetween(1, 100_000);
        RuleFor(x => x.MinOrderQty).Quantity();
        RuleFor(x => x.MinOrderQty).Must(q => q == decimal.Truncate(q))
            .When(x => Domain.Pricing.PriceMath.IsCountable(x.Unit))
            .WithMessage("Pieces, packs and cases are ordered in whole numbers.");
        RuleFor(x => x.VatRate).InclusiveBetween(0, 100);
        RuleFor(x => x.WeightGrams).GreaterThanOrEqualTo(0);
        RuleFor(x => x.ErpExternalId).MaximumLength(64);
        RuleFor(x => x.ImageUrl).HttpUrl();
    }
}

/// <summary>Validates <see cref="ProductImageCommand"/>.</summary>
public sealed class ProductImageValidator : AbstractValidator<ProductImageCommand>
{
    public ProductImageValidator()
    {
        RuleFor(x => x.Url).NotEmpty().HttpUrl();
        RuleFor(x => x.AltText).MaximumLength(255);
    }
}

// ======================================================= price lists

/// <summary>A price list.</summary>
/// <param name="Id">The price list ID.</param>
/// <param name="Name">The name, unique per distributor.</param>
/// <param name="Currency">The ISO 4217 currency code; currently always <c>GEL</c>.</param>
/// <param name="IsDefault">Whether this list applies to partnerships without an assigned list. Exactly one list is the default.</param>
/// <param name="ValidFrom">The first day the list applies, or <see langword="null"/> for no start date.</param>
/// <param name="ValidTo">The last day the list applies, or <see langword="null"/> for no end date.</param>
/// <param name="IsActive">Whether the list can be used.</param>
/// <param name="ItemCount">The number of price tiers in the list.</param>
/// <param name="PartnershipCount">The number of partnerships assigned to the list.</param>
public sealed record PriceListDto(
    Guid Id, string Name, string Currency, bool IsDefault, DateOnly? ValidFrom, DateOnly? ValidTo,
    bool IsActive, int ItemCount, int PartnershipCount);

/// <summary>Creates or updates a price list.</summary>
/// <param name="Name">The name, unique per distributor, up to 150 characters.</param>
/// <param name="IsDefault">Make this the default list.</param>
/// <param name="ValidFrom">The first day the list applies (inclusive).</param>
/// <param name="ValidTo">The last day the list applies (inclusive); not before <paramref name="ValidFrom"/>.</param>
/// <param name="IsActive">Whether the list can be used.</param>
public sealed record PriceListCommand(string Name, bool IsDefault, DateOnly? ValidFrom, DateOnly? ValidTo, bool IsActive = true);

/// <summary>A price tier of a product in a price list.</summary>
/// <param name="ProductId">The product ID.</param>
/// <param name="Sku">The product's SKU.</param>
/// <param name="ProductName">The product name.</param>
/// <param name="MinQuantity">The tier applies to orders of at least this quantity.</param>
/// <param name="UnitPrice">The unit price, net of VAT.</param>
public sealed record PriceItemDto(Guid ProductId, string Sku, string ProductName, decimal MinQuantity, decimal UnitPrice);

/// <summary>
/// One price tier: from <paramref name="MinQuantity"/> upwards, the product costs <paramref name="UnitPrice"/>.
/// </summary>
/// <param name="ProductId">One of the distributor's products.</param>
/// <param name="MinQuantity">The smallest quantity the tier applies to. Together with the product, identifies the tier.</param>
/// <param name="UnitPrice">The unit price, net of VAT, with up to 4 decimal places.</param>
public sealed record PriceItemCommand(Guid ProductId, decimal MinQuantity, decimal UnitPrice);

/// <summary>Validates <see cref="PriceListCommand"/>.</summary>
public sealed class PriceListValidator : AbstractValidator<PriceListCommand>
{
    public PriceListValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.ValidTo).GreaterThanOrEqualTo(x => x.ValidFrom)
            .When(x => x.ValidFrom is not null && x.ValidTo is not null)
            .WithMessage("The list cannot end before it starts.");
    }
}

/// <summary>Validates <see cref="PriceItemCommand"/>.</summary>
public sealed class PriceItemValidator : AbstractValidator<PriceItemCommand>
{
    public PriceItemValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.MinQuantity).Quantity();
        RuleFor(x => x.UnitPrice).Money();
    }
}

// ======================================================= warehouses & stock

/// <summary>A warehouse.</summary>
/// <param name="Id">The warehouse ID.</param>
/// <param name="Name">The name, unique per distributor.</param>
/// <param name="Address">The street address, if any.</param>
/// <param name="City">The city, if any.</param>
/// <param name="ErpExternalId">The warehouse's ID in the distributor's ERP, if synchronized.</param>
/// <param name="IsActive">Whether stock in this warehouse can be ordered.</param>
public sealed record WarehouseDto(Guid Id, string Name, string? Address, string? City, string? ErpExternalId, bool IsActive);

/// <summary>Creates or updates a warehouse.</summary>
/// <param name="Name">The name, unique per distributor, up to 150 characters.</param>
/// <param name="Address">The street address. Used as the default start address of waybills.</param>
/// <param name="City">The city, up to 100 characters.</param>
/// <param name="ErpExternalId">The warehouse's ID in the distributor's ERP, used to match synchronized stock.</param>
public sealed record WarehouseCommand(string Name, string? Address, string? City, string? ErpExternalId);

/// <summary>Filters for the stock list.</summary>
/// <param name="WarehouseId">Only this warehouse.</param>
/// <param name="ProductId">Only this product.</param>
/// <param name="LowStock">Only rows at or below their reorder level.</param>
/// <param name="Q">Case-insensitive filter on product name or SKU.</param>
public sealed record StockFilter(Guid? WarehouseId, Guid? ProductId, bool? LowStock, string? Q);

/// <summary>Stock of one product in one warehouse.</summary>
/// <param name="WarehouseId">The warehouse ID.</param>
/// <param name="Warehouse">The warehouse name.</param>
/// <param name="ProductId">The product ID.</param>
/// <param name="Sku">The product's SKU.</param>
/// <param name="Product">The product name.</param>
/// <param name="OnHand">Units physically in the warehouse.</param>
/// <param name="Reserved">Units held by open orders that have not shipped.</param>
/// <param name="Available">Units that can still be ordered: on hand minus reserved.</param>
/// <param name="ReorderLevel">The level at or below which the row counts as low stock, if set.</param>
/// <param name="IsLow">Whether available stock is at or below the reorder level.</param>
/// <param name="LastSyncedAt">When the row was last written by an ERP sync, if ever.</param>
public sealed record StockRow(
    Guid WarehouseId, string Warehouse, Guid ProductId, string Sku, string Product,
    decimal OnHand, decimal Reserved, decimal Available, decimal? ReorderLevel, bool IsLow, DateTimeOffset? LastSyncedAt);

/// <summary>
/// Sets the counted quantity of a product in a warehouse. Reserved stock is managed by orders and
/// is never set by hand.
/// </summary>
/// <param name="QuantityOnHand">The counted quantity; not below what open orders have reserved.</param>
/// <param name="ReorderLevel">The low-stock threshold, or <see langword="null"/> for none.</param>
/// <param name="Reason">An optional explanation for the audit log, up to 500 characters.</param>
public sealed record StockAdjustCommand(decimal QuantityOnHand, decimal? ReorderLevel, string? Reason);

/// <summary>Validates <see cref="WarehouseCommand"/>.</summary>
public sealed class WarehouseValidator : AbstractValidator<WarehouseCommand>
{
    public WarehouseValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.ErpExternalId).MaximumLength(64);
    }
}

/// <summary>Validates <see cref="StockAdjustCommand"/>.</summary>
public sealed class StockAdjustValidator : AbstractValidator<StockAdjustCommand>
{
    public StockAdjustValidator()
    {
        RuleFor(x => x.QuantityOnHand).GreaterThanOrEqualTo(0).PrecisionScale(14, 3, ignoreTrailingZeros: true);
        RuleFor(x => x.ReorderLevel).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

// ======================================================= catalog (retailer)

/// <summary>A distributor the caller may order from, with the caller's terms.</summary>
/// <param name="Id">The distributor's company ID.</param>
/// <param name="Name">The distributor's display name.</param>
/// <param name="LogoUrl">The distributor's logo, if any.</param>
/// <param name="DiscountPercent">The caller's discount on every price, in percent.</param>
/// <param name="PaymentTermDays">Days to pay after delivery; 0 means payment on delivery.</param>
/// <param name="CreditLimit">The most the caller may owe this distributor at any time.</param>
public sealed record CatalogDistributor(Guid Id, string Name, string? LogoUrl, decimal DiscountPercent, short PaymentTermDays, decimal CreditLimit);

/// <summary>Filters and sorting for the catalog search.</summary>
/// <param name="DistributorId">Only this distributor's products.</param>
/// <param name="CategoryId">Only products in this category or its subcategories.</param>
/// <param name="BrandId">Only this brand.</param>
/// <param name="Q">Prefix full-text search over the Georgian and English names, or an exact SKU or barcode.</param>
/// <param name="InStock">Only products with available stock.</param>
/// <param name="Sort"><c>name</c> (default), <c>name_desc</c> or <c>newest</c>.</param>
public sealed record CatalogQuery(Guid? DistributorId, Guid? CategoryId, Guid? BrandId, string? Q, bool? InStock, string? Sort);

/// <summary>A product as a retailer sees it, priced for that retailer.</summary>
/// <remarks>
/// <see cref="ListPrice"/> is the distributor's price for the minimum order quantity, and
/// <see cref="YourPrice"/> is that price after the retailer's partnership discount. Both are
/// <see langword="null"/> when the distributor has not priced the product.
/// </remarks>
/// <param name="Id">The product ID.</param>
/// <param name="Distributor">The distributor selling the product.</param>
/// <param name="Sku">The distributor's SKU.</param>
/// <param name="Barcode">The barcode, if any.</param>
/// <param name="Name">The product name.</param>
/// <param name="NameEn">The English name, if any.</param>
/// <param name="Brand">The brand name, if any.</param>
/// <param name="Category">The category name, in Georgian.</param>
/// <param name="CategoryEn">The category name, in English.</param>
/// <param name="ImageUrl">The primary image, if any.</param>
/// <param name="Unit">The unit the product is sold in.</param>
/// <param name="UnitsPerCase">How many units one case holds.</param>
/// <param name="MinOrderQty">The smallest quantity that may be ordered.</param>
/// <param name="VatRate">The VAT rate that applies, in percent; 0 when the distributor is not VAT-registered.</param>
/// <param name="ListPrice">The unit price, net of VAT, before the discount.</param>
/// <param name="DiscountPercent">The caller's partnership discount, in percent.</param>
/// <param name="YourPrice">The unit price, net of VAT, after the discount.</param>
/// <param name="AvailableQty">Available stock across the distributor's active warehouses.</param>
/// <param name="InStock">Whether at least the minimum order quantity is available.</param>
public sealed record CatalogProduct(
    Guid Id, CompanyRef Distributor, string Sku, string? Barcode, string Name, string? NameEn, string? Brand,
    string Category, string CategoryEn, string? ImageUrl, UnitOfMeasure Unit, int UnitsPerCase, decimal MinOrderQty, decimal VatRate,
    decimal? ListPrice, decimal DiscountPercent, decimal? YourPrice, decimal AvailableQty, bool InStock);

/// <summary>A quantity break of a catalog product's price.</summary>
/// <param name="MinQuantity">The tier applies to orders of at least this quantity.</param>
/// <param name="ListPrice">The unit price, net of VAT, before the discount.</param>
/// <param name="YourPrice">The unit price, net of VAT, after the caller's discount.</param>
public sealed record CatalogTier(decimal MinQuantity, decimal ListPrice, decimal YourPrice);

/// <summary>A catalog product with its description, images and every price tier.</summary>
/// <param name="Product">The product, priced for the caller.</param>
/// <param name="Description">The long description, if any.</param>
/// <param name="Images">Image URLs, primary first.</param>
/// <param name="Tiers">The price tiers, by ascending minimum quantity.</param>
public sealed record CatalogProductDetail(
    CatalogProduct Product, string? Description, IReadOnlyList<string> Images, IReadOnlyList<CatalogTier> Tiers);

/// <summary>The exact price of a quantity of a product.</summary>
/// <param name="ProductId">The product ID.</param>
/// <param name="Quantity">The quantity that was priced.</param>
/// <param name="UnitPrice">The tier's unit price, net of VAT, before the discount.</param>
/// <param name="DiscountPercent">The caller's partnership discount, in percent.</param>
/// <param name="VatRate">The VAT rate that applies, in percent.</param>
/// <param name="Net">The line amount after the discount, net of VAT.</param>
/// <param name="Vat">The VAT on <paramref name="Net"/>.</param>
/// <param name="Total">The amount payable: net plus VAT.</param>
public sealed record PriceQuote(
    Guid ProductId, decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal VatRate,
    decimal Net, decimal Vat, decimal Total);

// ======================================================= errors

/// <summary>Errors of categories, brands, products, price lists, warehouses, stock and the catalog.</summary>
public static class CatalogErrors
{
    public static readonly Error CategoryNotFound = CommonErrors.NotFound("category");
    public static readonly Error BrandNotFound = CommonErrors.NotFound("brand");
    public static readonly Error ProductNotFound = CommonErrors.NotFound("product");
    public static readonly Error ImageNotFound = CommonErrors.NotFound("image");
    public static readonly Error PriceListNotFound = CommonErrors.NotFound("price_list");
    public static readonly Error WarehouseNotFound = CommonErrors.NotFound("warehouse");

    public static readonly Error SlugTaken =
        new("category.slug_taken", "Another category already uses this slug.", ErrorType.Conflict);
    public static readonly Error CategoryCycle =
        new("category.cycle", "A category cannot be moved under itself or one of its children.", ErrorType.Validation);
    public static readonly Error CategoryInUse =
        new("category.in_use", "The category still has subcategories or products.", ErrorType.Conflict);

    public static readonly Error SkuTaken =
        new("product.sku_taken", "Another of your products (possibly a deleted one) already uses this SKU.", ErrorType.Conflict);
    public static readonly Error ErpIdTaken =
        new("product.erp_id_taken", "Another of your products already uses this ERP id.", ErrorType.Conflict);
    public static readonly Error ImportTooLarge =
        new("product.import_too_large", "Import at most 2000 products at a time.", ErrorType.Validation);

    public static readonly Error PriceListNameTaken =
        new("price_list.name_taken", "You already have a price list with this name.", ErrorType.Conflict);
    public static readonly Error PriceListInUse =
        new("price_list.in_use", "Partnerships still use this price list. Assign them another one first.", ErrorType.Conflict);
    public static readonly Error DefaultPriceList =
        new("price_list.is_default", "Make another list the default before deleting or deactivating this one.", ErrorType.Conflict);

    public static readonly Error WarehouseNameTaken =
        new("warehouse.name_taken", "You already have a warehouse with this name.", ErrorType.Conflict);
    public static readonly Error WarehouseHasReservations =
        new("warehouse.has_reservations", "Stock in this warehouse is reserved by open orders.", ErrorType.Conflict);

    public static Error BelowReserved(decimal reserved) =>
        new("stock.below_reserved", $"{reserved} units are reserved by open orders; on-hand stock cannot go below that.", ErrorType.Conflict);

    public static readonly Error NotAPartner =
        new("catalog.not_a_partner", "You have no approved partnership with this distributor.", ErrorType.Forbidden);
    public static readonly Error NoPrice =
        new("catalog.no_price", "This product has no price for that quantity.", ErrorType.Conflict);
}
