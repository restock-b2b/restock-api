using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Restock.IntegrationTests.Api;

/// <summary>
/// Georgian and English: every user has a language, and what the server writes for them while
/// they are away (emails, notifications) is in it. Categories carry an English name like products.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class LanguageTests : IDisposable
{
    private readonly RestockApiFactory _factory;
    private readonly Marketplace _m;

    public LanguageTests(TestDatabase database)
    {
        _factory = new RestockApiFactory(database);
        _m = new Marketplace(_factory);
    }

    public void Dispose() => _factory.Dispose();

    // ================================================================ choosing the language

    [Fact]
    public async Task Registration_takes_the_browser_language_and_writes_the_confirmation_email_in_it()
    {
        var english = await RegisterAsync(acceptLanguage: "en-GB,en;q=0.9,ka;q=0.5");
        var georgian = await RegisterAsync(acceptLanguage: null);
        var unsupported = await RegisterAsync(acceptLanguage: "de-DE");

        Assert.Equal("en", (await ProfileAsync(english)).Str("language"));
        Assert.Equal("ka", (await ProfileAsync(georgian)).Str("language"));
        Assert.Equal("ka", (await ProfileAsync(unsupported)).Str("language"));   // not offered: Georgian

        Assert.Equal("Confirm your email for Restock", LastEmailTo(english).Subject);
        Assert.Equal("დაადასტურეთ ელ-ფოსტა Restock-ზე", LastEmailTo(georgian).Subject);
    }

    [Fact]
    public async Task An_explicit_language_in_the_registration_wins_over_the_browser()
    {
        var email = await RegisterAsync(acceptLanguage: "en", language: "ka");
        Assert.Equal("ka", (await ProfileAsync(email)).Str("language"));
    }

    [Fact]
    public async Task A_user_can_change_their_language_and_the_next_email_follows_it()
    {
        var shop = await _m.CompanyAsync("retailer");
        await shop.Http.PutAsJsonAsync("/api/v1/auth/me/language", new { language = "en" }).Expect(HttpStatusCode.NoContent);
        Assert.Equal("en", (await shop.Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK)).Str("language"));

        await _m.NewClient().PostAsJsonAsync("/api/v1/auth/password/forgot", new { email = shop.Email }).Expect(HttpStatusCode.NoContent);
        Assert.Equal("Reset your Restock password", LastEmailTo(shop.Email).Subject);

        await shop.Http.PutAsJsonAsync("/api/v1/auth/me/language", new { language = "fr" }).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_invitation_is_written_in_the_language_the_inviter_is_using()
    {
        var admin = await _m.CompanyAsync("distributor");   // registered without Accept-Language: Georgian
        var english = $"colleague-{Guid.NewGuid():N}@test.ge";
        var georgian = $"colleague-{Guid.NewGuid():N}@test.ge";

        using (var request = Invite(english))
        {
            request.Headers.AcceptLanguage.ParseAdd("en");
            await admin.Http.SendAsync(request).Expect(HttpStatusCode.Created);
        }
        await admin.Http.SendAsync(Invite(georgian)).Expect(HttpStatusCode.Created);   // falls back to the inviter's own language

        Assert.StartsWith("You're invited to", LastEmailTo(english).Subject);
        Assert.StartsWith("მოწვევა", LastEmailTo(georgian).Subject);
    }

    // ================================================================ notifications

    [Fact]
    public async Task Each_recipient_reads_a_notification_in_their_own_language()
    {
        var d = await _m.DistributorWithStockAsync();   // Georgian
        var shop = await _m.PartnerAsync(d);
        await shop.Http.PutAsJsonAsync("/api/v1/auth/me/language", new { language = "en" }).Expect(HttpStatusCode.NoContent);

        var order = await _m.OrderAsync(shop, d, 24);
        var number = order.Str("orderNumber");
        await d.Company.Http.PostAsJsonAsync($"/api/v1/orders/{order.Guid("id")}/confirm", new { note = "Tomorrow 9:00" })
            .Expect(HttpStatusCode.OK);

        var placed = await NotificationAsync(d.Company, "order.placed");
        Assert.Equal($"ახალი შეკვეთა {number} — Test retailer LLC", placed.Str("title"));   // Marketplace names shops so
        Assert.EndsWith("₾, 1 პოზიცია", placed.Str("body"));

        var confirmed = await NotificationAsync(shop, "order.status_changed");
        Assert.Equal($"Order {number} is confirmed", confirmed.Str("title"));
        Assert.Equal("Tomorrow 9:00", confirmed.Str("body"));   // a person's note is passed through as written
    }

    // ================================================================ categories

    [Fact]
    public async Task Categories_require_an_english_name_that_products_carry_too()
    {
        var admin = await _m.AdminAsync();
        var created = await admin.Http.PostAsJsonAsync("/api/v1/categories",
            new { name = "წყალი", nameEn = "Water", slug = $"water-{Guid.NewGuid():N}" }).Expect(HttpStatusCode.Created);
        var id = created.Guid("id");
        Assert.Equal("Water", created.Str("nameEn"));

        var d = await _m.CompanyAsync("distributor");
        await d.Http.PostAsJsonAsync("/api/v1/products",
            new { sku = "W-1", name = "წყალი 1ლ", categoryId = id, unit = "pcs", unitsPerCase = 6, minOrderQty = 6 })
            .Expect(HttpStatusCode.Created);
        var row = (await d.Http.GetAsync("/api/v1/products").Expect(HttpStatusCode.OK)).GetProperty("items")[0];
        Assert.Equal(("წყალი", "Water"), (row.Str("category"), row.Str("categoryEn")));

        // Both names are required, on create and on update.
        var problem = await admin.Http.PutAsJsonAsync($"/api/v1/categories/{id}", new { name = "წყალი", nameEn = " " })
            .Expect(HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("nameEn", out _));
        await admin.Http.PostAsJsonAsync("/api/v1/categories", new { name = "ხილი" }).Expect(HttpStatusCode.BadRequest);
    }

    // ================================================================ helpers

    /// <summary>Registers a retailer, optionally with an Accept-Language header; returns its email.</summary>
    private async Task<string> RegisterAsync(string? acceptLanguage, string? language = null)
    {
        var email = $"lang-{Guid.NewGuid():N}@test.ge";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register")
        {
            Content = JsonContent.Create(new
            {
                legalName = "Language Test LLC",
                taxId = Random.Shared.NextInt64(10_000_000_000, 99_999_999_999).ToString(),
                companyType = "retailer",
                firstName = "Test",
                lastName = "User",
                email,
                password = Marketplace.Password,
                language,
            }),
        };
        if (acceptLanguage is not null) request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        await _m.NewClient().SendAsync(request).Expect(HttpStatusCode.Accepted);
        return email;
    }

    private async Task<JsonElement> ProfileAsync(string email) =>
        await (await _m.LoginAsync(email)).Http.GetAsync("/api/v1/auth/me").Expect(HttpStatusCode.OK);

    private (string To, string Subject, string Body) LastEmailTo(string email) =>
        _factory.Emails.Sent.Last(m => m.To.Equals(email, StringComparison.OrdinalIgnoreCase));

    private static HttpRequestMessage Invite(string email) => new(HttpMethod.Post, "/api/v1/users")
    {
        Content = JsonContent.Create(new { email, firstName = "Nino", lastName = "Beridze", roles = new[] { "distributor_manager" } }),
    };

    private static async Task<JsonElement> NotificationAsync(Actor actor, string type)
    {
        var list = await actor.Http.GetAsync("/api/v1/notifications").Expect(HttpStatusCode.OK);
        return list.GetProperty("items").EnumerateArray().First(n => n.Str("type") == type);
    }
}
