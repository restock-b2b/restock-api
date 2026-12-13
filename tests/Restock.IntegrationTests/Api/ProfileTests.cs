using System.Net;
using System.Net.Http.Json;

namespace Restock.IntegrationTests.Api;

/// <summary>Every user can change their own name and phone; the sign-in email is not changed this way.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class ProfileTests : IDisposable
{
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public ProfileTests(TestDatabase database)
    {
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task A_user_changes_their_own_name_and_phone()
    {
        var shop = await _m.CompanyAsync("retailer");

        var updated = await shop.Http.PutAsJsonAsync("/api/v1/auth/me",
            new { firstName = "  Mariam ", lastName = "Beridze", phone = "+995 555 12 34 56", email = "other@test.ge" })
            .Expect(HttpStatusCode.OK);
        Assert.Equal(("Mariam", "Beridze", "+995 555 12 34 56"), (updated.Str("firstName"), updated.Str("lastName"), updated.Str("phone")));

        var me = await shop.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);
        Assert.Equal("Mariam", me.Str("firstName"));
        Assert.Equal(shop.Email, me.Str("email"));   // an email in the body is ignored

        // An empty phone removes it.
        var cleared = await shop.Http.PutAsJsonAsync("/api/v1/auth/me", new { firstName = "Mariam", lastName = "Beridze", phone = "" })
            .Expect(HttpStatusCode.OK);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, cleared.GetProperty("phone").ValueKind);
    }

    [Fact]
    public async Task A_name_cannot_be_emptied()
    {
        var shop = await _m.CompanyAsync("retailer");
        var problem = await shop.Http.PutAsJsonAsync("/api/v1/auth/me", new { firstName = " ", lastName = "Beridze" })
            .Expect(HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("firstName", out _));
    }

    [Fact]
    public async Task Signed_out_callers_cannot_change_a_profile()
    {
        await _m.NewClient().PutAsJsonAsync("/api/v1/auth/me", new { firstName = "A", lastName = "B" }).Expect(HttpStatusCode.Unauthorized);
    }
}
