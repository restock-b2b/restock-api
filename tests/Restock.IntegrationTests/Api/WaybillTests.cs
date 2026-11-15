using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Restock.IntegrationTests.Api;

/// <summary>RS.ge waybills end to end, against the RS.ge simulator.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class WaybillTests : IDisposable
{
    private readonly TestDatabase _database;
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public WaybillTests(TestDatabase database)
    {
        _database = database;
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    private static readonly object Truck = new { driverName = "Giorgi Beridze", driverTaxId = "01001012345", carNumber = "TB-123-AA", transportCost = 0 };

    [Fact]
    public async Task A_waybill_is_issued_activated_and_closed_and_the_shop_is_told()
    {
        var (d, shop, orderId) = await ConfirmedOrderAsync();

        var created = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/waybill", Truck).Expect(HttpStatusCode.Created);
        Assert.Equal("created", created.Str("status"));
        Assert.True(created.GetProperty("rsWaybillId").GetInt64() > 0);
        Assert.Equal(1, created.GetProperty("items").GetArrayLength());
        Assert.Equal("Tbilisi", created.Str("endAddress").Split(", ")[^1]);   // taken from the delivery address

        var id = created.Guid("id");
        var active = await d.Company.Http.PostAsync($"/api/v1/waybills/{id}/activate", null).Expect(HttpStatusCode.OK);
        Assert.Equal("activated", active.Str("status"));
        Assert.Matches("^[0-9]{10}$", active.Str("waybillNumber"));

        var notices = await shop.Http.GetAsync("/api/v1/notifications").Expect(HttpStatusCode.OK);
        Assert.Contains(notices.GetProperty("items").EnumerateArray(),
            n => n.Str("type") == "waybill.activated" && n.Str("title").Contains(active.Str("waybillNumber")));

        var closed = await d.Company.Http.PostAsync($"/api/v1/waybills/{id}/close", null).Expect(HttpStatusCode.OK);
        Assert.Equal("closed", closed.Str("status"));

        // Every exchange with RS.ge is kept on the waybill for audit and disputes.
        var payloads = await Payloads(id);
        // jsonb normalises formatting, so compare parsed JSON rather than raw text.
        Assert.Equal("close_waybill", JsonDocument.Parse(payloads.Request).RootElement.Str("operation"));
        Assert.True(JsonDocument.Parse(payloads.Response).RootElement.GetProperty("simulated").GetBoolean());
    }

    [Fact]
    public async Task Two_simultaneous_requests_issue_exactly_one_waybill()
    {
        var (d, _, orderId) = await ConfirmedOrderAsync();

        var results = await Task.WhenAll(
            d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/waybill", Truck),
            d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/waybill", Truck));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        var all = await d.Company.Http.GetAsync($"/api/v1/waybills?orderId={orderId}").Expect(HttpStatusCode.OK);
        Assert.Equal(1, all.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task When_rs_ge_refuses_the_reason_is_shown_kept_and_a_corrected_retry_works()
    {
        var (d, _, orderId) = await ConfirmedOrderAsync(rsPassword: "wrong");

        var refused = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/waybill", Truck).Expect(HttpStatusCode.BadGateway);
        Assert.Equal("waybill.rs_rejected", refused.Str("code"));
        Assert.Contains("authentication failed", refused.Str("title"));
        var failed = (await d.Company.Http.GetAsync($"/api/v1/waybills?orderId={orderId}").Expect(HttpStatusCode.OK)).GetProperty("items")[0];
        Assert.Equal("failed", failed.Str("status"));
        Assert.StartsWith("-100:", failed.Str("errorMessage"));

        // Fix the credentials; a failed waybill does not block a new attempt.
        var rs = (await d.Company.Http.GetAsync("/api/v1/integrations").Expect(HttpStatusCode.OK)).EnumerateArray().Single(c => c.Str("provider") == "rs_ge");
        await d.Company.Http.PutAsJsonAsync($"/api/v1/integrations/{rs.Guid("id")}",
            new { provider = "rs_ge", credentials = new { serviceUser = "restock", servicePassword = "correct" } }).Expect(HttpStatusCode.OK);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/waybill", Truck).Expect(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Waybill_rules()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);
        var placed = await _m.OrderAsync(shop, d, 12);
        var url = $"/api/v1/orders/{placed.Guid("id")}/waybill";

        // Not confirmed yet.
        await d.Company.Http.PostAsJsonAsync(url, Truck).ExpectProblem(HttpStatusCode.Conflict, "waybill.order_not_ready");
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{placed.Guid("id")}/confirm", new { }).Expect(HttpStatusCode.OK);
        // No RS.ge connection yet.
        await d.Company.Http.PostAsJsonAsync(url, Truck).ExpectProblem(HttpStatusCode.Conflict, "waybill.no_rs_connection");
        await ConnectRsAsync(d.Company);
        // Delivery by vehicle needs a driver and a car.
        await d.Company.Http.PostAsJsonAsync(url, new { type = 2, transportCost = 0 }).ExpectProblem(HttpStatusCode.BadRequest, "validation_failed");
        // Buyer pick-up does not.
        var pickup = await d.Company.Http.PostAsJsonAsync(url, new { type = 3, transportCost = 0 }).Expect(HttpStatusCode.Created);
        await d.Company.Http.PostAsJsonAsync(url, Truck).ExpectProblem(HttpStatusCode.Conflict, "waybill.already_exists");
        // Cancelling frees the order for a new waybill.
        await d.Company.Http.PostAsync($"/api/v1/waybills/{pickup.Guid("id")}/cancel", null).Expect(HttpStatusCode.OK);
        await d.Company.Http.PostAsJsonAsync(url, Truck).Expect(HttpStatusCode.Created);

        // Only the order's distributor issues waybills.
        var other = await _m.CompanyAsync("distributor");
        await ConnectRsAsync(other);
        await other.Http.PostAsJsonAsync(url, Truck).ExpectProblem(HttpStatusCode.NotFound, "order.not_found");
        await shop.Http.PostAsJsonAsync(url, Truck).Expect(HttpStatusCode.Forbidden);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(DistributorSetup D, Actor Shop, Guid OrderId)> ConfirmedOrderAsync(string rsPassword = "correct")
    {
        var d = await _m.DistributorWithStockAsync();
        await ConnectRsAsync(d.Company, rsPassword);
        var shop = await _m.PartnerAsync(d);
        var order = await _m.OrderAsync(shop, d, 24);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{order.Guid("id")}/confirm", new { }).Expect(HttpStatusCode.OK);
        return (d, shop, order.Guid("id"));
    }

    private static Task<JsonElement> ConnectRsAsync(Actor distributor, string password = "correct") =>
        distributor.Http.PostAsJsonAsync("/api/v1/integrations", new
        {
            provider = "rs_ge",
            credentials = new { serviceUser = "restock", servicePassword = password },
        }).Expect(HttpStatusCode.Created);

    private async Task<(string Request, string Response)> Payloads(Guid waybillId)
    {
        await using var conn = new NpgsqlConnection(_database.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT request_payload::text, response_payload::text FROM waybills WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", waybillId);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetString(0), reader.GetString(1));
    }
}
