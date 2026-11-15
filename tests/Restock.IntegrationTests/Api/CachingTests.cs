using System.Net;
using System.Net.Http.Json;

namespace Restock.IntegrationTests.Api;

/// <summary>
/// The catalog is cached per shop. These tests pin down the one thing a cache must never do:
/// show something stale after a change. Every change below is followed by a read that must
/// already reflect it.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class CachingTests : IDisposable
{
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public CachingTests(TestDatabase database)
    {
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task The_catalog_reflects_stock_price_and_terms_changes_immediately()
    {
        var d = await _m.DistributorWithStockAsync(stock: 1000);
        var shop = await _m.PartnerAsync(d);
        var url = $"/api/v1/catalog/products?distributorId={d.Company.CompanyId}";

        Assert.Equal(1000m, (await Product(shop, url)).Dec("availableQty"));   // now cached

        // Stock counted again by the distributor.
        await d.Company.Http.PutAsJsonAsync($"/api/v1/inventory/{d.WarehouseId}/{d.ProductId}", new { quantityOnHand = 400 }).Expect(HttpStatusCode.OK);
        Assert.Equal(400m, (await Product(shop, url)).Dec("availableQty"));

        // Another shop's order reserves stock.
        var other = await _m.PartnerAsync(d);
        await _m.OrderAsync(other, d, 100);
        Assert.Equal(300m, (await Product(shop, url)).Dec("availableQty"));

        // New price.
        await d.Company.Http.PutAsJsonAsync($"/api/v1/price-lists/{d.PriceListId}/items",
            new[] { new { productId = d.ProductId, minQuantity = 1, unitPrice = 2.10 } }).Expect(HttpStatusCode.OK);
        Assert.Equal(2.10m, (await Product(shop, url)).Dec("listPrice"));

        // New discount for this shop.
        var partnership = (await shop.Http.GetAsync("/api/v1/partnerships").Expect(HttpStatusCode.OK)).GetProperty("items")[0];
        await d.Company.Http.PutAsJsonAsync($"/api/v1/partnerships/{partnership.Guid("id")}/terms",
            new { creditLimit = 0, paymentTermDays = 0, discountPercent = 10 }).Expect(HttpStatusCode.OK);
        Assert.Equal(1.89m, (await Product(shop, url)).Dec("yourPrice"));

        // Product withdrawn.
        await d.Company.Http.PatchAsJsonAsync($"/api/v1/products/{d.ProductId}/status", new { isActive = false }).Expect(HttpStatusCode.OK);
        var listing = await shop.Http.GetAsync(url).Expect(HttpStatusCode.OK);
        Assert.Equal(0, listing.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Two_shops_see_their_own_prices_for_the_same_product()
    {
        var d = await _m.DistributorWithStockAsync();
        var regular = await _m.PartnerAsync(d);
        var vip = await _m.PartnerAsync(d, discount: 20);
        var url = $"/api/v1/catalog/products?distributorId={d.Company.CompanyId}";

        // Same URL, both cached: a key shared between companies would leak the VIP price.
        Assert.Equal(1.90m, (await Product(regular, url)).Dec("yourPrice"));
        Assert.Equal(1.52m, (await Product(vip, url)).Dec("yourPrice"));
        Assert.Equal(1.90m, (await Product(regular, url)).Dec("yourPrice"));
    }

    [Fact]
    public async Task A_new_category_appears_in_the_cached_tree_at_once()
    {
        var admin = await _m.AdminAsync();
        await admin.Http.GetAsync("/api/v1/categories").Expect(HttpStatusCode.OK);   // warm the cache

        var id = await _m.CategoryAsync($"Fresh {Guid.NewGuid():N}"[..16]);

        var tree = await admin.Http.GetAsync("/api/v1/categories").Expect(HttpStatusCode.OK);
        Assert.Contains(tree.EnumerateArray(), c => c.Guid("id") == id);
    }

    private static async Task<System.Text.Json.JsonElement> Product(Actor shop, string url) =>
        (await shop.Http.GetAsync(url).Expect(HttpStatusCode.OK)).GetProperty("items")[0];
}
