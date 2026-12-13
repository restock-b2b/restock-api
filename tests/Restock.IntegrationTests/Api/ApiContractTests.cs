using System.Net;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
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
    public async Task Page_and_page_size_work_together()
    {
        // Regression: with the paging parameter named "page", a request carrying ?page= made model
        // binding look for "page.pageSize", so pageSize silently fell back to 50.
        var shop = await new Marketplace(_factory).CompanyAsync("retailer");
        var result = await shop.Http.GetAsync("/api/v1/notifications?page=2&pageSize=3").Expect(HttpStatusCode.OK);

        Assert.Equal(2, result.GetProperty("page").GetInt32());
        Assert.Equal(3, result.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public void No_action_parameter_shares_its_name_with_a_query_key()
    {
        // A [FromQuery] object bound under a name that is also a query key ("PageRequest page" next
        // to ?page=) is bound with that name as a prefix, and its other properties are lost.
        var actions = _factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(g => g.Items);

        var clashes = actions.SelectMany(action =>
        {
            var query = action.ParameterDescriptions.Where(p => p.Source == BindingSource.Query).ToList();
            var keys = query.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return query
                .Where(p => p.ModelMetadata?.ContainerType is not null)   // a property of a bound object
                .Select(p => p.ParameterDescriptor.Name)
                .Distinct()
                .Where(keys.Contains)
                .Select(name => $"{action.HttpMethod} {action.RelativePath}: parameter '{name}'");
        }).ToList();

        Assert.Empty(clashes);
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

    [Fact]
    public void Header_parameters_keep_their_http_names()
    {
        // Camel-casing is for query parameters; a header is documented as clients must send it.
        var checkout = Operations().Single(o => o.Method == "POST" && o.Path == "/api/v1/carts/{distributorId}/checkout");
        var headers = (checkout.Operation.Parameters ?? []).Where(p => p.In == Microsoft.OpenApi.ParameterLocation.Header).Select(p => p.Name);

        Assert.Equal(["Idempotency-Key"], headers);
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
