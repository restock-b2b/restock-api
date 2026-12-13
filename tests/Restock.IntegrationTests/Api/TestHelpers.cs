using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Restock.Application.Abstractions;

namespace Restock.IntegrationTests.Api;

/// <summary>The real HTTP pipeline (routing, versioning, auth, cookies, error mapping) against the test database.</summary>
/// <param name="database">The shared test database.</param>
/// <param name="settings">Extra configuration for this factory only, for example a feature switch.</param>
public sealed class RestockApiFactory(TestDatabase database, IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    public CapturingEmailSender Emails { get; } = new();
    public InMemoryFileStorage Files { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");   // not Development: no user-secrets, no Swagger
        foreach (var (key, value) in database.Settings) builder.UseSetting(key, value);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>()) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IEmailSender>(Emails);
            services.AddSingleton<IFileStorage>(Files);
        });
    }
}

/// <summary>Keeps emails instead of sending them, so tests can follow the links inside.</summary>
public sealed class CapturingEmailSender : IEmailSender
{
    public ConcurrentQueue<(string To, string Subject, string Body)> Sent { get; } = new();

    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        Sent.Enqueue((to, subject, body));
        return Task.CompletedTask;
    }

    public string InvitationTokenFor(string email)
    {
        var mail = Sent.Last(m => m.To.Equals(email, StringComparison.OrdinalIgnoreCase));
        return Uri.UnescapeDataString(Regex.Match(mail.Body, @"token=(\S+)").Groups[1].Value);
    }
}

/// <summary>Object storage held in memory, so upload tests need no RustFS.</summary>
public sealed class InMemoryFileStorage : IFileStorage
{
    public const string BaseUrl = "https://files.test/restock-media/";
    public ConcurrentDictionary<string, (byte[] Data, string ContentType)> Objects { get; } = new();

    public bool IsConfigured => true;

    public async Task<string> UploadAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, ct);
        Objects[key] = (copy.ToArray(), contentType);
        return BaseUrl + key;
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        Objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public string? KeyFromUrl(string url) => url.StartsWith(BaseUrl, StringComparison.Ordinal) ? url[BaseUrl.Length..] : null;
}

/// <summary>A signed-in user of some company, with an HttpClient that carries their token and cookie.</summary>
public sealed record Actor(HttpClient Http, Guid CompanyId, Guid UserId, string Email);

public sealed record DistributorSetup(Actor Company, Guid WarehouseId, Guid ProductId, Guid PriceListId);

/// <summary>Builds realistic scenarios through the public API only - the same calls the React app will make.</summary>
public sealed class Marketplace(RestockApiFactory factory)
{
    public const string Password = "Correct-Horse-9";
    private Actor? _admin;

    public HttpClient NewClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = true,
    });

    public async Task<Actor> LoginAsync(string email, string password = Password)
    {
        var http = NewClient();
        var body = await http.PostAsJsonAsync("/api/v1/auth/login", new { email, password }).Expect(HttpStatusCode.OK);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.Str("accessToken"));
        var user = body.GetProperty("user");
        return new Actor(http, user.GetProperty("company").Guid("id"), user.Guid("id"), email);
    }

    public async Task<Actor> AdminAsync() =>
        _admin ??= await LoginAsync(TestDatabase.PlatformAdminEmail, TestDatabase.PlatformAdminPassword);

    /// <summary>Registers a company; unless told otherwise, a platform admin approves it before its user signs in.</summary>
    public async Task<Actor> CompanyAsync(string type, bool approve = true)
    {
        var email = $"{type}-{Guid.NewGuid():N}@test.ge";
        var registered = await NewClient().PostAsJsonAsync("/api/v1/auth/register", new
        {
            legalName = $"Test {type} LLC",
            taxId = Random.Shared.NextInt64(10_000_000_000, 99_999_999_999).ToString(),
            companyType = type,
            firstName = "Test",
            lastName = "User",
            email,
            password = Password,
        }).Expect(HttpStatusCode.Accepted);

        if (approve)
        {
            var admin = await AdminAsync();
            await admin.Http.PostAsync($"/api/v1/admin/companies/{registered.Guid("companyId")}/approve", null).Expect(HttpStatusCode.OK);
        }
        return await LoginAsync(email);
    }

    public async Task<Guid> CategoryAsync(string? name = null, Guid? parentId = null)
    {
        var admin = await AdminAsync();
        name ??= $"Category {Guid.NewGuid():N}"[..20];
        var created = await admin.Http.PostAsJsonAsync("/api/v1/categories", new { name, nameEn = name, slug = $"c-{Guid.NewGuid():N}", parentId })
            .Expect(HttpStatusCode.Created);
        return created.Guid("id");
    }

    /// <summary>A distributor with one warehouse, one product (pieces, minimum 12), a tiered price list and stock.</summary>
    public async Task<DistributorSetup> DistributorWithStockAsync(decimal stock = 1000, (decimal MinQty, decimal Price)[]? tiers = null)
    {
        var d = await CompanyAsync("distributor");
        var categoryId = await CategoryAsync();
        var warehouse = await d.Http.PostAsJsonAsync("/api/v1/warehouses", new { name = "Main depot", city = "Tbilisi" }).Expect(HttpStatusCode.Created);
        var product = await d.Http.PostAsJsonAsync("/api/v1/products", new
        {
            sku = "BRJ-050", name = "Borjomi 0.5L", categoryId, unit = "pcs", unitsPerCase = 12, minOrderQty = 12,
        }).Expect(HttpStatusCode.Created);
        var list = await d.Http.PostAsJsonAsync("/api/v1/price-lists", new { name = "Standard", isDefault = true }).Expect(HttpStatusCode.Created);

        tiers ??= [(1, 1.90m), (120, 1.85m), (600, 1.78m)];
        await d.Http.PutAsJsonAsync($"/api/v1/price-lists/{list.Guid("id")}/items",
            tiers.Select(t => new { productId = product.Guid("id"), minQuantity = t.MinQty, unitPrice = t.Price })).Expect(HttpStatusCode.OK);
        await d.Http.PutAsJsonAsync($"/api/v1/inventory/{warehouse.Guid("id")}/{product.Guid("id")}",
            new { quantityOnHand = stock, reorderLevel = 50 }).Expect(HttpStatusCode.OK);

        return new DistributorSetup(d, warehouse.Guid("id"), product.Guid("id"), list.Guid("id"));
    }

    /// <summary>A retailer with an approved partnership with the distributor, and a default delivery address.</summary>
    public async Task<Actor> PartnerAsync(DistributorSetup d, decimal discount = 0, short termDays = 0, decimal credit = 0)
    {
        var r = await CompanyAsync("retailer");
        var request = await r.Http.PostAsJsonAsync("/api/v1/partnerships", new { distributorId = d.Company.CompanyId }).Expect(HttpStatusCode.Created);
        await d.Company.Http.PostAsJsonAsync($"/api/v1/partnerships/{request.Guid("id")}/approve",
            new { creditLimit = credit, paymentTermDays = termDays, discountPercent = discount }).Expect(HttpStatusCode.OK);
        await r.Http.PostAsJsonAsync("/api/v1/addresses", new { label = "Main shop", line1 = "Rustaveli Ave 1", city = "Tbilisi", isDefault = true })
            .Expect(HttpStatusCode.Created);
        return r;
    }

    public async Task<Guid> AddressOf(Actor retailer) =>
        (await retailer.Http.GetAsync("/api/v1/addresses").Expect(HttpStatusCode.OK))[0].Guid("id");

    /// <summary>Cart with one line, checked out. Returns the order.</summary>
    public async Task<JsonElement> OrderAsync(Actor retailer, DistributorSetup d, decimal quantity)
    {
        await retailer.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/items", new { productId = d.ProductId, quantity })
            .Expect(HttpStatusCode.OK);
        return await retailer.Http.PostAsJsonAsync($"/api/v1/carts/{d.Company.CompanyId}/checkout",
            new { deliveryAddressId = await AddressOf(retailer) }).Expect(HttpStatusCode.Created);
    }

    public async Task<JsonElement> StockAsync(DistributorSetup d) =>
        (await d.Company.Http.GetAsync($"/api/v1/inventory?productId={d.ProductId}").Expect(HttpStatusCode.OK))
            .GetProperty("items")[0];
}

public static class HttpAssertions
{
    /// <summary>Asserts the status (showing the body on failure) and returns the parsed JSON body.</summary>
    public static async Task<JsonElement> Expect(this Task<HttpResponseMessage> call, HttpStatusCode status)
    {
        var response = await call;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status,
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery}: expected {(int)status}, got {(int)response.StatusCode}\n{body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>Asserts an error response with this status and stable error code.</summary>
    public static async Task ExpectProblem(this Task<HttpResponseMessage> call, HttpStatusCode status, string code)
    {
        var body = await call.Expect(status);
        Assert.Equal(code, body.Str("code"));
    }

    public static string Str(this JsonElement e, string property) => e.GetProperty(property).GetString()!;
    public static Guid Guid(this JsonElement e, string property) => e.GetProperty(property).GetGuid();
    public static decimal Dec(this JsonElement e, string property) =>
        decimal.Parse(e.GetProperty(property).GetString()!, NumberStyles.Number, CultureInfo.InvariantCulture);
}
