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

    private IEnumerable<(string Method, string Path, Microsoft.OpenApi.OpenApiOperation Operation)> Operations()
    {
        var document = _factory.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        foreach (var (path, item) in document.Paths)
            foreach (var (method, operation) in item.Operations ?? [])
                yield return (method.Method.ToUpperInvariant(), path, operation);
    }
}
