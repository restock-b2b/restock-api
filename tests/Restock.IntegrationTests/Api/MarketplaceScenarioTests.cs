using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Restock.IntegrationTests.Api;

/// <summary>
/// End-to-end scenarios through the HTTP API: the same calls the React app makes, against a real
/// PostgreSQL with the real schema. Each test builds its own companies, so tests never interfere.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MarketplaceScenarioTests : IDisposable
{
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public MarketplaceScenarioTests(TestDatabase database)
    {
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    // ================================================================ the happy path

    [Fact]
    public async Task A_shop_orders_and_the_distributor_delivers_and_gets_paid()
    {
        var d = await _m.DistributorWithStockAsync(stock: 1000);
        var shop = await _m.PartnerAsync(d, discount: 5, termDays: 30, credit: 50_000);

        // The catalog shows the distributor's price and this shop's discounted price.
        var listing = await shop.Http.GetAsync($"/api/v1/catalog/products?distributorId={d.Company.CompanyId}").Expect(HttpStatusCode.OK);
        var product = listing.GetProperty("items")[0];
        Assert.Equal(1.90m, product.Dec("listPrice"));     // the price for the 12-piece minimum
        Assert.Equal(1.805m, product.Dec("yourPrice"));    // minus the 5% partnership discount
        Assert.True(product.GetProperty("inStock").GetBoolean());
        var detail = await shop.Http.GetAsync($"/api/v1/catalog/products/{d.ProductId}").Expect(HttpStatusCode.OK);
        Assert.Equal(3, detail.GetProperty("tiers").GetArrayLength());

        // 588 pieces reach the 120+ tier: 1.85 each.
        var cart = await shop.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/items", new { productId = d.ProductId, quantity = 588 })
            .Expect(HttpStatusCode.OK);
        var line = cart.GetProperty("lines")[0];
        Assert.Equal(1.85m, line.Dec("unitPrice"));
        Assert.Equal(1219.42m, cart.Dec("total"));          // 1087.80 - 5% = 1033.41 + 18% VAT 186.01
        Assert.True(cart.GetProperty("canCheckout").GetBoolean());

        // Checkout twice with the same idempotency key: one order, returned both times.
        var key = Guid.NewGuid().ToString();
        var order = await Checkout(shop, d, key).Expect(HttpStatusCode.Created);
        var replay = await Checkout(shop, d, key).Expect(HttpStatusCode.Created);
        Assert.Equal(order.Guid("id"), replay.Guid("id"));
        Assert.StartsWith("RS-", order.Str("orderNumber"));
        Assert.Equal("placed", order.Str("status"));
        Assert.Equal(1219.42m, order.Dec("total"));
        Assert.Equal("buyer", order.Str("side"));
        Assert.Equal(["cancelled"], order.GetProperty("availableActions").EnumerateArray().Select(a => a.GetString()));

        // Placing reserved the stock and emptied the cart.
        var stock = await _m.StockAsync(d);
        Assert.Equal(588m, stock.Dec("reserved"));
        Assert.Equal(412m, stock.Dec("available"));
        var emptyCart = await shop.Http.GetAsync($"/api/v1/carts/{d.Company.CompanyId}").Expect(HttpStatusCode.OK);
        Assert.Equal(0, emptyCart.GetProperty("lines").GetArrayLength());

        // Only the distributor can confirm.
        var id = order.Guid("id");
        await shop.Http.PostAsJsonAsync($"/api/v1/orders/{id}/confirm", new { }).ExpectProblem(HttpStatusCode.Forbidden, "forbidden");
        var confirmed = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/confirm", new { note = "OK" }).Expect(HttpStatusCode.OK);
        Assert.Equal("seller", confirmed.Str("side"));

        // Shipping takes the goods out of stock; delivery starts the 30-day payment term.
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/status", new { status = "shipped" }).Expect(HttpStatusCode.OK);
        stock = await _m.StockAsync(d);
        Assert.Equal(412m, stock.Dec("onHand"));
        Assert.Equal(0m, stock.Dec("reserved"));
        var delivered = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/status", new { status = "delivered" }).Expect(HttpStatusCode.OK);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30).ToString("yyyy-MM-dd"), delivered.Str("dueDate"));

        // Partial payment, an overpayment attempt, then the rest.
        var partial = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/payments", new { amount = 500, method = "bank_transfer" })
            .Expect(HttpStatusCode.OK);
        Assert.Equal("partially_paid", partial.Str("paymentStatus"));
        Assert.Equal(719.42m, partial.Dec("balanceDue"));
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/payments", new { amount = 800, method = "cash" })
            .ExpectProblem(HttpStatusCode.Conflict, "payment.exceeds_balance");
        var paid = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/payments", new { amount = "719.42", method = "bank_transfer" })
            .Expect(HttpStatusCode.OK);
        Assert.Equal("paid", paid.Str("paymentStatus"));

        var history = await shop.Http.GetAsync($"/api/v1/orders/{id}/history").Expect(HttpStatusCode.OK);
        Assert.Equal(["placed", "confirmed", "shipped", "delivered"], history.EnumerateArray().Select(h => h.Str("to")));
    }

    // ================================================================ money and stock rules

    [Fact]
    public async Task Two_shops_racing_for_the_last_stock_cannot_both_get_it()
    {
        var d = await _m.DistributorWithStockAsync(stock: 120);
        var shopA = await _m.PartnerAsync(d);
        var shopB = await _m.PartnerAsync(d);
        foreach (var shop in new[] { shopA, shopB })
            await shop.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/items", new { productId = d.ProductId, quantity = 120 })
                .Expect(HttpStatusCode.OK);
        var addressA = await _m.AddressOf(shopA);
        var addressB = await _m.AddressOf(shopB);

        var results = await Task.WhenAll(
            shopA.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/checkout", new { deliveryAddressId = addressA }),
            shopB.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/checkout", new { deliveryAddressId = addressB }));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains("order.insufficient_stock", await loser.Content.ReadAsStringAsync());
        Assert.Equal(120m, (await _m.StockAsync(d)).Dec("reserved"));   // reserved once, not twice
    }

    [Fact]
    public async Task An_order_beyond_the_credit_limit_is_refused()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d, termDays: 14, credit: 100);   // 100 GEL of credit
        await shop.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/items", new { productId = d.ProductId, quantity = 120 })
            .Expect(HttpStatusCode.OK);   // about 262 GEL

        await Checkout(shop, d).ExpectProblem(HttpStatusCode.Conflict, "order.credit_limit_exceeded");
        Assert.Equal(0m, (await _m.StockAsync(d)).Dec("reserved"));   // the failed checkout left nothing behind
        var cart = await shop.Http.GetAsync($"/api/v1/carts/{d.Company.CompanyId}").Expect(HttpStatusCode.OK);
        Assert.Equal(1, cart.GetProperty("lines").GetArrayLength());   // and the cart is still there to fix
    }

    [Fact]
    public async Task Cancelling_releases_stock_but_a_shop_cannot_cancel_once_confirmed()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);

        var first = await _m.OrderAsync(shop, d, 24);
        await shop.Http.PostAsJsonAsync($"/api/v1/orders/{first.Guid("id")}/cancel", new { note = "Ordered twice" }).Expect(HttpStatusCode.OK);
        Assert.Equal(0m, (await _m.StockAsync(d)).Dec("reserved"));

        var second = await _m.OrderAsync(shop, d, 24);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{second.Guid("id")}/confirm", new { }).Expect(HttpStatusCode.OK);
        await shop.Http.PostAsJsonAsync($"/api/v1/orders/{second.Guid("id")}/cancel", new { })
            .ExpectProblem(HttpStatusCode.Conflict, "order.invalid_transition");
        Assert.Equal(24m, (await _m.StockAsync(d)).Dec("reserved"));
    }

    [Fact]
    public async Task Quantities_below_the_minimum_or_in_fractions_are_refused()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);
        var url = $"/api/v1/carts/{d.Company.CompanyId}/items";

        await shop.Http.PostAsJsonAsync(url, new { productId = d.ProductId, quantity = 6 }).ExpectProblem(HttpStatusCode.BadRequest, "cart.invalid_quantity");
        await shop.Http.PostAsJsonAsync(url, new { productId = d.ProductId, quantity = 12.5 }).ExpectProblem(HttpStatusCode.BadRequest, "cart.invalid_quantity");
    }

    [Fact]
    public async Task A_second_product_can_be_added_to_an_existing_cart()
    {
        // Regression: new rows added through a tracked parent's collection were once mistaken
        // for existing rows (EF issued UPDATE instead of INSERT) because keys looked store-generated.
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);
        var categoryId = await _m.CategoryAsync();
        var second = await d.Company.Http.PostAsJsonAsync("/api/v1/products",
            new { sku = "NAB-1", name = "Nabeglavi 1L", categoryId, unit = "pcs", unitsPerCase = 6, minOrderQty = 6 }).Expect(HttpStatusCode.Created);
        await d.Company.Http.PutAsJsonAsync($"/api/v1/price-lists/{d.PriceListId}/items",
            new[] { new { productId = second.Guid("id"), minQuantity = 1, unitPrice = 2.40 } }).Expect(HttpStatusCode.OK);
        await d.Company.Http.PutAsJsonAsync($"/api/v1/inventory/{d.WarehouseId}/{second.Guid("id")}", new { quantityOnHand = 100 }).Expect(HttpStatusCode.OK);

        var url = $"/api/v1/carts/{d.Company.CompanyId}/items";
        await shop.Http.PostAsJsonAsync(url, new { productId = d.ProductId, quantity = 12 }).Expect(HttpStatusCode.OK);
        var cart = await shop.Http.PostAsJsonAsync(url, new { productId = second.Guid("id"), quantity = 6 }).Expect(HttpStatusCode.OK);

        Assert.Equal(2, cart.GetProperty("lines").GetArrayLength());
        var order = await shop.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/checkout",
            new { deliveryAddressId = await _m.AddressOf(shop) }).Expect(HttpStatusCode.Created);
        Assert.Equal(2, order.GetProperty("items").GetArrayLength());
    }

    // ================================================================ tenancy and access

    [Fact]
    public async Task Companies_cannot_see_or_touch_each_others_data()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);
        var order = await _m.OrderAsync(shop, d, 12);
        var stranger = await _m.CompanyAsync("retailer");
        var otherDistributor = await _m.CompanyAsync("distributor");

        // Someone else's order does not exist, as far as an outsider can tell.
        await stranger.Http.GetAsync($"/api/v1/orders/{order.Guid("id")}").ExpectProblem(HttpStatusCode.NotFound, "order.not_found");
        await otherDistributor.Http.PostAsJsonAsync($"/api/v1/orders/{order.Guid("id")}/confirm", new { })
            .ExpectProblem(HttpStatusCode.NotFound, "order.not_found");
        // No partnership, no prices and no cart.
        var catalog = await stranger.Http.GetAsync("/api/v1/catalog/products").Expect(HttpStatusCode.OK);
        Assert.Equal(0, catalog.GetProperty("total").GetInt32());
        await stranger.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/items", new { productId = d.ProductId, quantity = 12 })
            .ExpectProblem(HttpStatusCode.Forbidden, "cart.partnership_not_active");
        // Another distributor's product is invisible in product management.
        await otherDistributor.Http.GetAsync($"/api/v1/products/{d.ProductId}").ExpectProblem(HttpStatusCode.NotFound, "product.not_found");
    }

    [Fact]
    public async Task A_pending_company_can_set_up_but_not_trade_until_approved()
    {
        var pending = await _m.CompanyAsync("retailer", approve: false);
        var d = await _m.DistributorWithStockAsync();

        await pending.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.Company.CompanyId }).Expect(HttpStatusCode.Forbidden);
        await pending.Http.PostAsJsonAsync("/api/v1/addresses", new { label = "Shop", line1 = "Main st 1", city = "Batumi" })
            .Expect(HttpStatusCode.Created);   // preparing is allowed

        var admin = await _m.AdminAsync();
        await admin.Http.PostAsync($"/api/v1/admin/companies/{pending.CompanyId}/approve", null).Expect(HttpStatusCode.OK);
        // The old token still says "pending"; a refresh issues one that says "active".
        var refreshed = await pending.Http.PostAsync("/api/v1/auth/refresh", null).Expect(HttpStatusCode.OK);
        pending.Http.DefaultRequestHeaders.Authorization = new("Bearer", refreshed.Str("accessToken"));
        await pending.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.Company.CompanyId }).Expect(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Nobody_can_register_as_the_platform()
    {
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/register", new
        {
            legalName = "Fake Platform", taxId = "123456789", companyType = "platform",
            firstName = "A", lastName = "B", email = $"x-{Guid.NewGuid():N}@test.ge", password = "Correct-Horse-9",
        }).ExpectProblem(HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task A_rejected_partnership_request_can_be_made_again()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.CompanyAsync("retailer");
        var request = await shop.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.Company.CompanyId }).Expect(HttpStatusCode.Created);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/partnerships/{request.Guid("id")}/reject", new { reason = "Outside our area" }).Expect(HttpStatusCode.OK);

        await shop.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.Company.CompanyId }).Expect(HttpStatusCode.Created);
        await shop.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.Company.CompanyId })
            .ExpectProblem(HttpStatusCode.Conflict, "partnership.already_exists");
    }

    // ================================================================ staff

    [Fact]
    public async Task An_invited_colleague_sets_a_password_and_gets_only_their_role()
    {
        var d = await _m.CompanyAsync("distributor");
        var email = $"manager-{Guid.NewGuid():N}@test.ge";
        var invited = await d.Http.PostAsJsonAsync("/api/v1/users",
            new { email, firstName = "Gio", lastName = "Beridze", roles = new[] { "distributor_manager" } }).Expect(HttpStatusCode.Created);
        Assert.Equal("invited", invited.Str("status"));

        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password = "anything-1" }).Expect(HttpStatusCode.Unauthorized);
        var token = _factory.Emails.InvitationTokenFor(email);
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/invitations/accept", new { token, password = "Manager-Pass-1" }).Expect(HttpStatusCode.NoContent);
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/invitations/accept", new { token, password = "Manager-Pass-2" })
            .ExpectProblem(HttpStatusCode.BadRequest, "staff.invitation_invalid");   // single use

        var manager = await _m.LoginAsync(email, "Manager-Pass-1");
        await manager.Http.GetAsync("/api/v1/users").Expect(HttpStatusCode.Forbidden);   // managers do not manage staff
        await manager.Http.GetAsync("/api/v1/products").Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Staff_rules_prevent_locking_the_company_out()
    {
        var d = await _m.CompanyAsync("distributor");

        await d.Http.PutAsJsonAsync($"/api/v1/users/{d.UserId}", new { firstName = "T", lastName = "U", isActive = false })
            .ExpectProblem(HttpStatusCode.Conflict, "staff.cannot_change_self");
        await d.Http.PutAsJsonAsync($"/api/v1/users/{d.UserId}/roles", new { roles = new[] { "distributor_manager" } })
            .ExpectProblem(HttpStatusCode.Conflict, "staff.cannot_change_self");
        await d.Http.PostAsJsonAsync("/api/v1/users", new { email = $"x-{Guid.NewGuid():N}@test.ge", firstName = "A", lastName = "B", roles = new[] { "retailer_buyer" } })
            .ExpectProblem(HttpStatusCode.BadRequest, "staff.role_not_assignable");
        await d.Http.PostAsJsonAsync("/api/v1/users", new { email = $"x-{Guid.NewGuid():N}@test.ge", firstName = "A", lastName = "B", roles = new[] { "platform_admin" } })
            .ExpectProblem(HttpStatusCode.BadRequest, "staff.role_not_assignable");
    }

    // ================================================================ catalog management

    [Fact]
    public async Task Moving_a_category_moves_its_whole_subtree_and_cycles_are_refused()
    {
        var admin = await _m.AdminAsync();
        var drinks = await _m.CategoryAsync("Drinks");
        var water = await _m.CategoryAsync("Water", drinks);
        var sparkling = await _m.CategoryAsync("Sparkling", water);
        var grocery = await _m.CategoryAsync("Grocery");

        var moved = await admin.Http.PutAsJsonAsync($"/api/v1/categories/{water}", new { name = "Water", nameEn = "Water", parentId = grocery })
            .Expect(HttpStatusCode.OK);
        var tree = await admin.Http.GetAsync("/api/v1/categories").Expect(HttpStatusCode.OK);
        var sparklingPath = Flatten(tree).Single(c => c.Guid("id") == sparkling).Str("path");
        Assert.StartsWith(Flatten(tree).Single(c => c.Guid("id") == grocery).Str("path") + "/", moved.Str("path"));
        Assert.StartsWith(moved.Str("path") + "/", sparklingPath);   // the grandchild followed

        await admin.Http.PutAsJsonAsync($"/api/v1/categories/{grocery}", new { name = "Grocery", nameEn = "Grocery", parentId = sparkling })
            .ExpectProblem(HttpStatusCode.BadRequest, "category.cycle");
    }

    [Fact]
    public async Task Product_search_matches_georgian_names_by_prefix()
    {
        var d = await _m.CompanyAsync("distributor");
        var categoryId = await _m.CategoryAsync();
        await d.Http.PostAsJsonAsync("/api/v1/products",
            new { sku = "BRJ-1", name = "ბორჯომი 0.5ლ", nameEn = "Borjomi", categoryId, unit = "pcs", unitsPerCase = 12, minOrderQty = 12 })
            .Expect(HttpStatusCode.Created);
        await d.Http.PostAsJsonAsync("/api/v1/products",
            new { sku = "NAB-1", name = "ნაბეღლავი 1ლ", categoryId, unit = "pcs", unitsPerCase = 6, minOrderQty = 6 })
            .Expect(HttpStatusCode.Created);

        var georgian = await d.Http.GetAsync("/api/v1/products?q=ბორჯ").Expect(HttpStatusCode.OK);
        var latin = await d.Http.GetAsync("/api/v1/products?q=borj").Expect(HttpStatusCode.OK);
        var sku = await d.Http.GetAsync("/api/v1/products?q=NAB-1").Expect(HttpStatusCode.OK);

        Assert.Equal("BRJ-1", Assert.Single(georgian.GetProperty("items").EnumerateArray()).Str("sku"));
        Assert.Equal("BRJ-1", Assert.Single(latin.GetProperty("items").EnumerateArray()).Str("sku"));
        Assert.Equal("NAB-1", Assert.Single(sku.GetProperty("items").EnumerateArray()).Str("sku"));
    }

    [Fact]
    public async Task Import_saves_valid_rows_and_reports_the_bad_ones()
    {
        var d = await _m.CompanyAsync("distributor");
        var categoryId = await _m.CategoryAsync();
        var report = await d.Http.PostAsJsonAsync("/api/v1/products/import", new object[]
        {
            new { sku = "A-1", name = "Good one", categoryId, unit = "pcs", unitsPerCase = 1, minOrderQty = 1 },
            new { sku = "A-2", name = "", categoryId, unit = "pcs", unitsPerCase = 1, minOrderQty = 1 },             // no name
            new { sku = "A-3", name = "Bad category", categoryId = Guid.NewGuid(), unit = "pcs", unitsPerCase = 1, minOrderQty = 1 },
            new { sku = "A-1", name = "Duplicate SKU", categoryId, unit = "pcs", unitsPerCase = 1, minOrderQty = 1 },
        }).Expect(HttpStatusCode.OK);

        Assert.Equal(1, report.GetProperty("created").GetInt32());
        Assert.Equal(3, report.GetProperty("failed").GetInt32());
        // Importing again updates instead of duplicating.
        var again = await d.Http.PostAsJsonAsync("/api/v1/products/import", new object[]
        {
            new { sku = "A-1", name = "Good one, renamed", categoryId, unit = "pcs", unitsPerCase = 1, minOrderQty = 1 },
        }).Expect(HttpStatusCode.OK);
        Assert.Equal(1, again.GetProperty("updated").GetInt32());
    }

    // ================================================================ helpers

    private Task<HttpResponseMessage> Checkout(Actor shop, DistributorSetup d, string? idempotencyKey = null) =>
        Task.Run(async () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/carts/{d.Company.CompanyId}/checkout")
            {
                Content = JsonContent.Create(new { deliveryAddressId = await _m.AddressOf(shop) }),
            };
            if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
            return await shop.Http.SendAsync(request);
        });

    private static IEnumerable<JsonElement> Flatten(JsonElement nodes) =>
        nodes.EnumerateArray().SelectMany(n => new[] { n }.Concat(Flatten(n.GetProperty("children"))));
}
