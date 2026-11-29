using Microsoft.Extensions.DependencyInjection;
using Swashbuckle.AspNetCore.Swagger;

namespace Restock.IntegrationTests.Api;

/// <summary>
/// Checks the generated OpenAPI document: the contract the frontend and any other client build
/// against. Generating it needs no database, but the factory boots the full application.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ApiContractTests(TestDatabase database) : IDisposable
{
    private readonly RestockApiFactory _factory = new(database);

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void Every_operation_has_a_summary()
    {
        var undocumented = Operations()
            .Where(o => string.IsNullOrWhiteSpace(o.Operation.Summary))
            .Select(o => $"{o.Method} {o.Path}")
            .ToList();

        Assert.Empty(undocumented);
    }

    [Fact]
    public void Paged_endpoints_accept_exactly_page_and_page_size()
    {
        var products = Operations().Single(o => o.Method == "GET" && o.Path == "/api/v1/products");
        var names = (products.Operation.Parameters ?? []).Select(p => p.Name!.ToLowerInvariant()).ToList();

        Assert.Contains("page", names);
        Assert.Contains("pagesize", names);
        Assert.DoesNotContain(names, n => n.StartsWith("safe", StringComparison.Ordinal));
    }

    [Fact]
    public void Fields_the_api_always_sends_are_required_and_optional_ones_are_not()
    {
        // Responses: every non-nullable field, reference or value type, is always present.
        var profile = Required("UserProfile");
        Assert.Superset(new HashSet<string> { "id", "email", "emailVerified", "roles", "permissions", "company" }, profile);

        var order = Required("OrderSummary");
        Assert.Superset(new HashSet<string> { "id", "orderNumber", "status", "total", "itemCount", "isOverdue" }, order);
        Assert.DoesNotContain("dueDate", order);          // DateOnly? : null until delivered

        // Requests: nullable fields and parameters with a default value may be left out.
        var register = Required("RegisterCommand");
        Assert.Contains("legalName", register);
        Assert.DoesNotContain("brandName", register);     // string?
        Assert.DoesNotContain("companyType", register);   // CompanyType?, validated instead
        Assert.DoesNotContain("isActive", Required("PriceListCommand"));   // bool IsActive = true
    }

    [Fact]
    public void Query_parameters_are_camel_case_like_the_json_bodies()
    {
        var orders = Operations().Single(o => o.Method == "GET" && o.Path == "/api/v1/orders");
        var names = (orders.Operation.Parameters ?? []).Select(p => p.Name).ToList();

        Assert.Equal(["role", "status", "from", "to", "q", "page", "pageSize"], names);
    }

    private ISet<string> Required(string schema) =>
        Document().Components!.Schemas![schema].Required ?? new HashSet<string>();

    private Microsoft.OpenApi.OpenApiDocument Document() =>
        _factory.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");

    private IEnumerable<(string Method, string Path, Microsoft.OpenApi.OpenApiOperation Operation)> Operations()
    {
        var document = Document();
        foreach (var (path, item) in document.Paths)
            foreach (var (method, operation) in item.Operations ?? [])
                yield return (method.Method.ToUpperInvariant(), path, operation);
    }
}
