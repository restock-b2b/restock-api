using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Restock.IntegrationTests.Api;

[Collection(DatabaseCollection.Name)]
public sealed class AuthEndpointTests(TestDatabase database) : IDisposable
{
    private const string Password = "Correct-Horse-9";
    private readonly RestockApiFactory _factory = new(database);

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Invalid_registration_returns_a_validation_problem_with_json_field_names()
    {
        var response = await Client().PostAsJsonAsync("/api/v1/auth/register", new
        {
            legalName = "X", taxId = "12", firstName = "A", lastName = "B", email = "bad", password = "short",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await Json(response);
        Assert.Equal("validation_failed", body.GetProperty("code").GetString());
        var fields = body.GetProperty("errors").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(["companyType", "email", "password", "taxId"], fields.Order());
    }

    [Fact]
    public async Task Login_sets_a_hardened_refresh_cookie_and_keeps_the_token_out_of_the_body()
    {
        var email = await RegisterAsync();

        var response = await Client(cookies: false).PostAsJsonAsync("/api/v1/auth/login", new { email, password = Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("restock_rt="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api", cookie, StringComparison.OrdinalIgnoreCase);

        var body = await Json(response);
        Assert.False(body.TryGetProperty("refreshToken", out _), "the refresh token must never be readable by JavaScript");
        Assert.Equal("Bearer", body.GetProperty("tokenType").GetString());
    }

    [Fact]
    public async Task A_failed_login_returns_problem_details_with_a_stable_code_and_trace_id()
    {
        var response = await Client().PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@test.ge", password = "whatever-1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await Json(response);
        Assert.Equal("auth.invalid_credentials", body.GetProperty("code").GetString());
        Assert.True(body.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Me_requires_a_valid_access_token()
    {
        var client = Client();
        var anonymous = await client.GetAsync("/api/v1/auth/me");

        var token = await LoginAsync(client, await RegisterAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var authenticated = await client.GetAsync("/api/v1/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, authenticated.StatusCode);
        Assert.Equal("retailer", (await Json(authenticated)).GetProperty("company").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Refresh_reads_the_cookie_and_rotates_it_on_every_call()
    {
        var client = Client();   // keeps cookies between requests, like a browser
        await LoginAsync(client, await RegisterAsync());

        var first = await client.PostAsync("/api/v1/auth/refresh", null);
        var second = await client.PostAsync("/api/v1/auth/refresh", null);   // only works if the cookie was replaced

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session_so_refresh_fails()
    {
        var client = Client();
        await LoginAsync(client, await RegisterAsync());

        var logout = await client.PostAsync("/api/v1/auth/logout", null);
        var refresh = await client.PostAsync("/api/v1/auth/refresh", null);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Responses_advertise_supported_api_versions_and_health_is_public()
    {
        var client = Client();
        var versioned = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "x@test.ge", password = "whatever-1" });
        var health = await client.GetAsync("/health");

        Assert.Equal("1.0", Assert.Single(versioned.Headers.GetValues("api-supported-versions")));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private HttpClient Client(bool cookies = true) => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),   // the refresh cookie is Secure
        HandleCookies = cookies,
    });

    private async Task<string> RegisterAsync()
    {
        var email = $"api-{Guid.NewGuid():N}@test.ge";
        var response = await Client().PostAsJsonAsync("/api/v1/auth/register", new
        {
            legalName = "Api Test LLC",
            taxId = Random.Shared.NextInt64(10_000_000_000, 99_999_999_999).ToString(),
            companyType = "retailer",
            firstName = "Api",
            lastName = "Test",
            email,
            password = Password,
        });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return email;
    }

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Json(response)).GetProperty("accessToken").GetString()!;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
}
