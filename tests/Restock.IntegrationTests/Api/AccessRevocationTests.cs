using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Restock.IntegrationTests.Api;

/// <summary>
/// Revoking access takes effect on the very next request: the security stamp in the access token is
/// checked against the user's current one, instead of the token staying usable until it expires.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AccessRevocationTests : IDisposable
{
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public AccessRevocationTests(TestDatabase database)
    {
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Signing_out_everywhere_rejects_the_access_token_immediately()
    {
        var user = await _m.CompanyAsync("retailer");
        await user.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);

        await user.Http.PostAsync("/api/v1/auth/logout-all", null).Expect(HttpStatusCode.NoContent);

        await user.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task After_a_password_change_this_device_refreshes_and_continues()
    {
        var user = await _m.CompanyAsync("distributor");

        await user.Http.PostAsJsonAsync("/api/v1/auth/password/change",
            new { currentPassword = Marketplace.Password, newPassword = "Changed-Pass-9" }).Expect(HttpStatusCode.NoContent);

        // The old access token is rejected; this device's session was kept, so a refresh succeeds.
        await user.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.Unauthorized);
        var refreshed = await user.Http.PostAsync("/api/v1/auth/refresh", null).Expect(HttpStatusCode.OK);
        user.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.Str("accessToken"));
        await user.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Suspending_a_company_rejects_its_users_access_tokens_immediately()
    {
        var shop = await _m.CompanyAsync("retailer");
        var admin = await _m.AdminAsync();

        await admin.Http.PostAsJsonAsync($"/api/v1/admin/companies/{shop.CompanyId}/suspend", new { reason = "Unpaid fees" })
            .Expect(HttpStatusCode.OK);

        await shop.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.Unauthorized);
        await admin.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);   // nobody else is affected
    }

    [Fact]
    public async Task A_deactivated_colleague_loses_access_immediately_and_the_admin_keeps_it()
    {
        var admin = await _m.CompanyAsync("distributor");
        var email = $"colleague-{Guid.NewGuid():N}@test.ge";
        var invited = await admin.Http.PostAsJsonAsync("/api/v1/users",
            new { email, firstName = "Nino", lastName = "Beridze", roles = new[] { "distributor_manager" } }).Expect(HttpStatusCode.Created);
        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new { token = _factory.Emails.InvitationTokenFor(email), password = "Colleague-Pass-1" }).Expect(HttpStatusCode.NoContent);
        var colleague = await _m.LoginAsync(email, "Colleague-Pass-1");
        await colleague.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);

        await admin.Http.PutAsJsonAsync($"/api/v1/users/{invited.Guid("id")}",
            new { firstName = "Nino", lastName = "Beridze", isActive = false }).Expect(HttpStatusCode.OK);

        await colleague.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.Unauthorized);
        await admin.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Signing_out_one_device_leaves_the_others_working()
    {
        var laptop = await _m.CompanyAsync("retailer");
        var phone = await _m.LoginAsync(laptop.Email);

        await laptop.Http.PostAsync("/api/v1/auth/logout", null).Expect(HttpStatusCode.NoContent);

        await phone.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);
    }
}
