using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace Restock.IntegrationTests.Api;

/// <summary>ERP connections and syncs, end to end, against the built-in ERP simulator.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class IntegrationTests : IDisposable
{
    private readonly TestDatabase _database;
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public IntegrationTests(TestDatabase database)
    {
        _database = database;
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Credentials_are_write_only_and_encrypted_in_the_database()
    {
        var d = await _m.CompanyAsync("distributor");
        var created = await Connect(d, "fina", password: "S3cret-ERP-pass");

        Assert.Equal(["password", "username"], created.GetProperty("credentialFields").EnumerateArray().Select(f => f.GetString()));
        Assert.DoesNotContain("S3cret", created.GetRawText());

        await using var conn = new NpgsqlConnection(_database.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT credentials_encrypted FROM integration_connections WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", created.Guid("id"));
        var stored = (byte[])(await cmd.ExecuteScalarAsync())!;
        Assert.DoesNotContain("S3cret", Encoding.UTF8.GetString(stored));

        var test = await d.Http.PostAsync($"/api/v1/integrations/{created.Guid("id")}/test", null).Expect(HttpStatusCode.OK);
        Assert.True(test.GetProperty("ok").GetBoolean());   // ...yet the server can still use them
    }

    [Fact]
    public async Task A_full_sync_brings_products_prices_and_stock_into_the_catalog()
    {
        var d = await _m.CompanyAsync("distributor");
        var categoryId = await _m.CategoryAsync();
        var erp = await Connect(d, "optimo", settings: new { defaultCategoryId = categoryId });
        var id = erp.Guid("id");

        var products = await SyncAndWait(d, id, "products");
        Assert.Equal("success", products.Str("status"));
        Assert.Equal(10, products.GetProperty("recordsProcessed").GetInt32());

        Assert.Equal("success", (await SyncAndWait(d, id, "prices")).Str("status"));
        var stock = await SyncAndWait(d, id, "stock");
        Assert.Equal("success", stock.Str("status"));
        Assert.Equal(20, stock.GetProperty("recordsProcessed").GetInt32());   // 10 products x 2 depots

        // The ERP's warehouses were created, and a shop sees the synced product with price and stock.
        var warehouses = await d.Http.GetAsync("/api/v1/warehouses").Expect(HttpStatusCode.OK);
        Assert.Equal(["Batumi depot", "Tbilisi depot"], warehouses.EnumerateArray().Select(w => w.Str("name")).Order());

        var shop = await _m.CompanyAsync("retailer");
        var request = await shop.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.CompanyId }).Expect(HttpStatusCode.Created);
        await d.Http.PostAsJsonAsync($"/api/v1/partnerships/{request.Guid("id")}/approve",
            new { creditLimit = 0, paymentTermDays = 0, discountPercent = 0 }).Expect(HttpStatusCode.OK);
        var catalog = await shop.Http.GetAsync("/api/v1/catalog/products?q=borjomi").Expect(HttpStatusCode.OK);
        var borjomi = Assert.Single(catalog.GetProperty("items").EnumerateArray());
        Assert.Equal(1.85m, borjomi.Dec("listPrice"));
        Assert.Equal(55m, borjomi.Dec("availableQty"));   // 40 in Tbilisi + 15 in Batumi
    }

    [Fact]
    public async Task Syncing_again_updates_instead_of_duplicating()
    {
        var d = await _m.CompanyAsync("distributor");
        var categoryId = await _m.CategoryAsync();
        var id = (await Connect(d, "fina", settings: new { defaultCategoryId = categoryId })).Guid("id");

        await SyncAndWait(d, id, "products");
        await SyncAndWait(d, id, "products");

        var list = await d.Http.GetAsync("/api/v1/products").Expect(HttpStatusCode.OK);
        Assert.Equal(10, list.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_sync_that_breaks_halfway_is_reported_and_the_distributor_is_told()
    {
        var d = await _m.CompanyAsync("distributor");
        var categoryId = await _m.CategoryAsync();
        var id = (await Connect(d, "fina", password: "fail-sync", settings: new { defaultCategoryId = categoryId })).Guid("id");
        await SyncAndWait(d, id, "products");

        var run = await SyncAndWait(d, id, "stock");

        Assert.Equal("failed", run.Str("status"));
        Assert.Contains("stopped responding", run.Str("errorMessage"));
        var notices = await d.Http.GetAsync("/api/v1/notifications").Expect(HttpStatusCode.OK);
        Assert.Contains(notices.GetProperty("items").EnumerateArray(), n => n.Str("type") == "integration.sync_failed");
    }

    [Fact]
    public async Task New_products_without_a_target_category_fail_with_an_explanation()
    {
        var d = await _m.CompanyAsync("distributor");
        var id = (await Connect(d, "fina")).Guid("id");   // no defaultCategoryId in settings

        var run = await SyncAndWait(d, id, "products");

        Assert.Equal("failed", run.Str("status"));
        Assert.Equal(10, run.GetProperty("recordsFailed").GetInt32());
        Assert.Contains("defaultCategoryId", run.Str("errorMessage"));
    }

    [Fact]
    public async Task Connection_rules()
    {
        var d = await _m.CompanyAsync("distributor");
        await Connect(d, "fina");
        await d.Http.PostAsJsonAsync("/api/v1/integrations", new { provider = "fina", credentials = new { username = "a", password = "b" } })
            .ExpectProblem(HttpStatusCode.Conflict, "integration.already_connected");

        var wrong = await Connect(d, "optimo", password: "wrong");
        var test = await d.Http.PostAsync($"/api/v1/integrations/{wrong.Guid("id")}/test", null).Expect(HttpStatusCode.OK);
        Assert.False(test.GetProperty("ok").GetBoolean());

        var rs = await Connect(d, "rs_ge");
        await d.Http.PostAsJsonAsync($"/api/v1/integrations/{rs.Guid("id")}/sync", new { entity = "stock" })
            .ExpectProblem(HttpStatusCode.BadRequest, "integration.not_an_erp");

        var shop = await _m.CompanyAsync("retailer");
        await shop.Http.GetAsync("/api/v1/integrations").Expect(HttpStatusCode.Forbidden);
    }

    // ---------------------------------------------------------------- helpers

    private static Task<JsonElement> Connect(Actor d, string provider, string password = "erp-password", object? settings = null) =>
        d.Http.PostAsJsonAsync("/api/v1/integrations", new
        {
            provider,
            baseUrl = "https://erp.example.ge",
            credentials = new Dictionary<string, string> { ["username"] = "restock", ["password"] = password },
            settings = settings ?? new { },
        }).Expect(HttpStatusCode.Created);

    /// <summary>Starts a sync (202) and polls the run until the background worker finishes it.</summary>
    private static async Task<JsonElement> SyncAndWait(Actor d, Guid connectionId, string entity)
    {
        var run = await d.Http.PostAsJsonAsync($"/api/v1/integrations/{connectionId}/sync", new { entity }).Expect(HttpStatusCode.Accepted);
        for (var i = 0; i < 100; i++)
        {
            var state = await d.Http.GetAsync($"/api/v1/integrations/runs/{run.Guid("id")}").Expect(HttpStatusCode.OK);
            if (state.Str("status") != "running") return state;
            await Task.Delay(100);
        }
        throw new TimeoutException($"Sync run {run.Guid("id")} did not finish within 10 seconds.");
    }
}
