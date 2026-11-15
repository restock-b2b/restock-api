using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Restock.Application.Platform;

namespace Restock.IntegrationTests.Api;

[Collection(DatabaseCollection.Name)]
public sealed class AccountAndPlatformTests : IDisposable
{
    private readonly TestDatabase _database;
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public AccountAndPlatformTests(TestDatabase database)
    {
        _database = database;
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    // ================================================================ passwords and email

    [Fact]
    public async Task A_forgotten_password_is_reset_by_email_and_every_session_ends()
    {
        var user = await _m.CompanyAsync("retailer");
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/forgot", new { email = user.Email }).Expect(HttpStatusCode.NoContent);
        var token = TokenFromLastEmail(user.Email, "reset-password");

        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/reset", new { token, password = "Brand-New-Pass-1" }).Expect(HttpStatusCode.NoContent);

        await user.Http.PostAsync("/api/v1/auth/refresh", null).Expect(HttpStatusCode.Unauthorized);   // the old session is gone
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = Marketplace.Password }).Expect(HttpStatusCode.Unauthorized);
        await _m.LoginAsync(user.Email, "Brand-New-Pass-1");
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/reset", new { token, password = "Another-Pass-2" })
            .ExpectProblem(HttpStatusCode.BadRequest, "account.token_invalid");   // the link works once
    }

    [Fact]
    public async Task A_reset_link_sent_by_two_requests_at_once_works_exactly_once()
    {
        var user = await _m.CompanyAsync("retailer");
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/forgot", new { email = user.Email }).Expect(HttpStatusCode.NoContent);
        var token = TokenFromLastEmail(user.Email, "reset-password");

        var responses = await Task.WhenAll(
            _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/reset", new { token, password = "First-Choice-11" }),
            _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/reset", new { token, password = "Second-Choice-22" }));

        // Consumption is a conditional UPDATE, so whichever way the two interleave, one wins.
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Asking_to_reset_an_unknown_email_looks_exactly_the_same_but_sends_nothing()
    {
        var before = _factory.Emails.Sent.Count;
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/forgot", new { email = "nobody-at-all@test.ge" }).Expect(HttpStatusCode.NoContent);
        Assert.Equal(before, _factory.Emails.Sent.Count);
    }

    [Fact]
    public async Task Changing_the_password_keeps_this_device_and_signs_out_the_others()
    {
        var pc = await _m.CompanyAsync("distributor");
        var phone = await _m.LoginAsync(pc.Email);

        await pc.Http.PostAsJsonAsync("/api/v1/auth/password/change", new { currentPassword = "wrong-one-1", newPassword = "Changed-Pass-9" })
            .ExpectProblem(HttpStatusCode.BadRequest, "account.wrong_password");
        await pc.Http.PostAsJsonAsync("/api/v1/auth/password/change", new { currentPassword = Marketplace.Password, newPassword = "Changed-Pass-9" })
            .Expect(HttpStatusCode.NoContent);

        await pc.Http.PostAsync("/api/v1/auth/refresh", null).Expect(HttpStatusCode.OK);
        await phone.Http.PostAsync("/api/v1/auth/refresh", null).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Registration_sends_a_confirmation_link_that_verifies_the_email()
    {
        var user = await _m.CompanyAsync("retailer");
        Assert.False((await user.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK)).GetProperty("emailVerified").GetBoolean());

        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/email/verify", new { token = TokenFromLastEmail(user.Email, "verify-email") })
            .Expect(HttpStatusCode.NoContent);

        Assert.True((await user.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK)).GetProperty("emailVerified").GetBoolean());
    }

    // ================================================================ notifications

    [Fact]
    public async Task Each_side_is_notified_of_what_the_other_side_did()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);
        var order = await _m.OrderAsync(shop, d, 24);

        var forDistributor = await d.Company.Http.GetAsync("/api/v1/notifications?unreadOnly=true").Expect(HttpStatusCode.OK);
        var types = forDistributor.GetProperty("items").EnumerateArray().Select(n => n.Str("type")).ToList();
        Assert.Contains("partnership.requested", types);
        Assert.Contains("order.placed", types);
        var placed = forDistributor.GetProperty("items").EnumerateArray().First(n => n.Str("type") == "order.placed");
        Assert.Equal(order.Guid("id"), placed.GetProperty("payload").Guid("orderId"));   // the UI links straight to the order

        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{order.Guid("id")}/confirm", new { }).Expect(HttpStatusCode.OK);
        var forShop = await shop.Http.GetAsync("/api/v1/notifications").Expect(HttpStatusCode.OK);
        Assert.Contains(forShop.GetProperty("items").EnumerateArray(), n => n.Str("type") == "order.status_changed");

        await shop.Http.PostAsync("/api/v1/notifications/read-all", null).Expect(HttpStatusCode.OK);
        var count = await shop.Http.GetAsync("/api/v1/notifications/unread-count").Expect(HttpStatusCode.OK);
        Assert.Equal(0, count.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Stored_json_uses_the_same_enum_labels_as_the_api()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);
        var order = await _m.OrderAsync(shop, d, 24);
        var id = order.Guid("id");
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/confirm", new { }).Expect(HttpStatusCode.OK);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/payments", new { amount = 10, method = "bank_transfer" })
            .Expect(HttpStatusCode.OK);

        // Notification payloads: "confirmed", not the enum's position in the C# declaration.
        var forShop = await shop.Http.GetAsync("/api/v1/notifications").Expect(HttpStatusCode.OK);
        var statusChanged = forShop.GetProperty("items").EnumerateArray().First(n => n.Str("type") == "order.status_changed");
        Assert.Equal("confirmed", statusChanged.GetProperty("payload").Str("status"));

        // Audit-log changes: the payment method as sent, and the order transition by name.
        var audit = (await d.Company.Http.GetAsync("/api/v1/audit-logs?pageSize=50").Expect(HttpStatusCode.OK))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.Equal("bank_transfer", audit.First(a => a.Str("action") == "record_payment").GetProperty("changes").Str("method"));
        var confirmed = audit.First(a => a.Str("action") == "confirmed").GetProperty("changes");
        Assert.Equal(("placed", "confirmed"), (confirmed.Str("from"), confirmed.Str("to")));
    }

    // ================================================================ reports and receivables

    [Fact]
    public async Task Reports_show_turnover_best_sellers_and_who_owes_what()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d, termDays: 30, credit: 10_000);
        var order = await _m.OrderAsync(shop, d, 120);                 // 120 x 1.85 = 222.00 net, 261.96 gross
        await DeliverAsync(d, order.Guid("id"));
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{order.Guid("id")}/payments", new { amount = 100, method = "cash" }).Expect(HttpStatusCode.OK);

        var sales = await d.Company.Http.GetAsync("/api/v1/reports/sales-summary").Expect(HttpStatusCode.OK);
        Assert.Equal(1, sales.GetProperty("orders").GetInt32());
        Assert.Equal(222.00m, sales.Dec("net"));
        Assert.Equal(261.96m, sales.Dec("gross"));

        var top = await d.Company.Http.GetAsync("/api/v1/reports/top-products").Expect(HttpStatusCode.OK);
        Assert.Equal(120m, top[0].Dec("quantity"));

        var receivables = await d.Company.Http.GetAsync("/api/v1/reports/receivables").Expect(HttpStatusCode.OK);
        var row = receivables.GetProperty("rows")[0];
        Assert.Equal(161.96m, row.Dec("outstanding"));
        Assert.Equal(161.96m, row.Dec("notDue"));                       // due in 30 days, not late yet

        // A shop's view of its own purchases is the mirror image.
        var purchases = await shop.Http.GetAsync("/api/v1/reports/sales-summary?role=buyer").Expect(HttpStatusCode.OK);
        Assert.Equal(261.96m, purchases.Dec("gross"));
    }

    [Fact]
    public async Task An_unpaid_delivered_order_becomes_overdue_and_stays_so_until_fully_paid()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d, termDays: 7, credit: 10_000);
        var order = await _m.OrderAsync(shop, d, 12);
        var id = order.Guid("id");
        await DeliverAsync(d, id);

        // Run the job as if 8 days had passed.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(8));
        await using (var services = _database.BuildServices(clock))
        await using (var scope = services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IOverdueInvoices>().MarkOverdueAsync() >= 1);

        var overdue = await d.Company.Http.GetAsync($"/api/v1/orders/{id}").Expect(HttpStatusCode.OK);
        Assert.Equal("overdue", overdue.Str("paymentStatus"));
        var partly = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/payments", new { amount = 10, method = "cash" }).Expect(HttpStatusCode.OK);
        Assert.Equal("overdue", partly.Str("paymentStatus"));
        var rest = partly.Dec("balanceDue");
        var paid = await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{id}/payments", new { amount = rest, method = "cash" }).Expect(HttpStatusCode.OK);
        Assert.Equal("paid", paid.Str("paymentStatus"));
        var shopNotices = await shop.Http.GetAsync("/api/v1/notifications").Expect(HttpStatusCode.OK);
        Assert.Contains(shopNotices.GetProperty("items").EnumerateArray(), n => n.Str("type") == "payment.overdue");
    }

    // ================================================================ audit

    [Fact]
    public async Task Company_admins_read_their_own_audit_trail_only()
    {
        var d = await _m.DistributorWithStockAsync();
        var shop = await _m.PartnerAsync(d);

        var distributorTrail = await d.Company.Http.GetAsync("/api/v1/audit-logs?entityType=product").Expect(HttpStatusCode.OK);
        Assert.Contains(distributorTrail.GetProperty("items").EnumerateArray(), a => a.Str("action") == "create");
        var shopTrail = await shop.Http.GetAsync("/api/v1/audit-logs?entityType=product").Expect(HttpStatusCode.OK);
        Assert.Equal(0, shopTrail.GetProperty("total").GetInt32());

        var platformTrail = await (await _m.AdminAsync()).Http.GetAsync($"/api/v1/audit-logs?entityId={d.ProductId}").Expect(HttpStatusCode.OK);
        Assert.True(platformTrail.GetProperty("total").GetInt32() >= 1);
    }

    [Fact]
    public async Task Address_and_warehouse_changes_are_audited()
    {
        var d = await _m.DistributorWithStockAsync();
        await d.Company.Http.PostAsJsonAsync("/api/v1/addresses",   // the first address becomes the default by itself
            new { label = "Office", line1 = "10 Chavchavadze Ave", city = "Tbilisi", isDefault = false }).Expect(HttpStatusCode.Created);
        var address = await d.Company.Http.PostAsJsonAsync("/api/v1/addresses",
            new { label = "Depot", line1 = "1 Rustaveli Ave", city = "Tbilisi", isDefault = false }).Expect(HttpStatusCode.Created);
        await d.Company.Http.PutAsync($"/api/v1/addresses/{address.Guid("id")}/default", null).Expect(HttpStatusCode.OK);
        await d.Company.Http.PutAsJsonAsync($"/api/v1/warehouses/{d.WarehouseId}", new { name = "Renamed depot" }).Expect(HttpStatusCode.OK);

        var addressTrail = await d.Company.Http.GetAsync($"/api/v1/audit-logs?entityId={address.Guid("id")}").Expect(HttpStatusCode.OK);
        var actions = addressTrail.GetProperty("items").EnumerateArray().Select(a => a.Str("action")).ToList();
        Assert.Contains("create", actions);
        Assert.Contains("make_default", actions);

        var warehouseTrail = await d.Company.Http.GetAsync($"/api/v1/audit-logs?entityId={d.WarehouseId}").Expect(HttpStatusCode.OK);
        Assert.Contains(warehouseTrail.GetProperty("items").EnumerateArray(), a => a.Str("action") == "update");
    }

    // ================================================================ helpers

    private string TokenFromLastEmail(string email, string page)
    {
        var mail = _factory.Emails.Sent.Last(m => m.To.Equals(email, StringComparison.OrdinalIgnoreCase) && m.Body.Contains($"/{page}?"));
        return Uri.UnescapeDataString(Regex.Match(mail.Body, @"token=(\S+)").Groups[1].Value);
    }

    private static async Task DeliverAsync(DistributorSetup d, Guid orderId)
    {
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/confirm", new { }).Expect(HttpStatusCode.OK);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/status", new { status = "shipped" }).Expect(HttpStatusCode.OK);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{orderId}/status", new { status = "delivered" }).Expect(HttpStatusCode.OK);
    }
}
