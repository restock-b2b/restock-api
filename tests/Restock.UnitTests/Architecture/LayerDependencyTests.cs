using System.Reflection;

namespace Restock.UnitTests.Architecture;

/// <summary>
/// Enforces the Clean Architecture dependency rule: dependencies point inwards only.
///
///   Api  ->  Infrastructure  ->  Application  ->  Domain
///
/// Project references already prevent most violations at compile time; these tests also catch
/// the subtler ones, like a NuGet package leaking a database driver into the Application layer.
/// </summary>
public sealed class LayerDependencyTests
{
    private static readonly Assembly Domain = typeof(Restock.Domain.Entities.Company).Assembly;
    private static readonly Assembly Application = typeof(Restock.Application.DependencyInjection).Assembly;
    private static readonly Assembly Infrastructure = typeof(Restock.Infrastructure.DependencyInjection).Assembly;

    [Fact]
    public void Domain_depends_on_nothing_but_the_runtime() =>
        Assert.All(References(Domain), name =>
            Assert.True(name.StartsWith("System") || name == "netstandard", $"Domain references {name}"));

    [Fact]
    public void Application_does_not_depend_on_outer_layers_or_the_database_driver() =>
        AssertDoesNotReference(Application,
            "Restock.Infrastructure", "Restock.Api",
            "Npgsql",                     // database driver belongs in Infrastructure
            "Microsoft.AspNetCore",       // no HTTP in business logic
            "Microsoft.IdentityModel",    // JWT is an infrastructure detail
            "BCrypt");

    [Fact]
    public void Infrastructure_does_not_depend_on_the_api() =>
        AssertDoesNotReference(Infrastructure, "Restock.Api", "Microsoft.AspNetCore");

    [Fact]
    public void Infrastructure_implementations_are_internal()
    {
        // Callers depend on Application interfaces; only the DI extension is public.
        var publicServices = Infrastructure.GetExportedTypes()
            .Where(t => t.GetInterfaces().Any(i => i.Assembly == Application) && t.Name != "RestockDbContext");
        Assert.Empty(publicServices);
    }

    private static IEnumerable<string> References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name!);

    private static void AssertDoesNotReference(Assembly assembly, params string[] forbiddenPrefixes)
    {
        var violations = References(assembly)
            .Where(name => forbiddenPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();
        Assert.True(violations.Count == 0,
            $"{assembly.GetName().Name} must not reference: {string.Join(", ", violations)}");
    }
}
