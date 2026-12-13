using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Restock.IntegrationTests.Api;

/// <summary>
/// Behind the reverse proxy the client's address comes from <c>X-Forwarded-For</c>, but only when
/// <c>ForwardedHeaders:Enabled</c> says a proxy is in front; otherwise a client could pick its own.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ForwardedHeadersTests(TestDatabase database)
{
    private const string ClientAddress = "203.0.113.7";   // TEST-NET-3, never a real client

    [Fact]
    public async Task Behind_a_proxy_the_session_records_the_forwarded_client_address()
    {
        using var factory = new RestockApiFactory(database, new Dictionary<string, string> { ["ForwardedHeaders:Enabled"] = "true" });

        Assert.Equal(ClientAddress, await SignInAndReadSessionAddressAsync(factory));
    }

    [Fact]
    public async Task Without_a_proxy_the_header_is_ignored()
    {
        using var factory = new RestockApiFactory(database);

        Assert.NotEqual(ClientAddress, await SignInAndReadSessionAddressAsync(factory));
    }

    /// <summary>Signs in through a client that sends <c>X-Forwarded-For</c>, and returns the address its session shows.</summary>
    private static async Task<string?> SignInAndReadSessionAddressAsync(RestockApiFactory factory)
    {
        var shop = await new Marketplace(factory).CompanyAsync("retailer");

        var http = new Marketplace(factory).NewClient();
        http.DefaultRequestHeaders.Add("X-Forwarded-For", ClientAddress);
        var login = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = shop.Email, password = Marketplace.Password })
            .Expect(HttpStatusCode.OK);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Str("accessToken"));

        var sessions = await http.GetAsync("/api/v1/auth/sessions").Expect(HttpStatusCode.OK);
        var current = sessions.EnumerateArray().Single(s => s.GetProperty("isCurrent").GetBoolean());
        var address = current.GetProperty("ipAddress");
        return address.ValueKind == JsonValueKind.Null ? null : address.GetString();
    }
}
