using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Restock.Application;
using Restock.Application.Abstractions;
using Restock.Infrastructure;

namespace Restock.IntegrationTests;

/// <summary>
/// Builds a throwaway <c>restock_test</c> database from the numbered scripts in db/ once per
/// test run, so tests exercise the real schema (constraints, enums, triggers) and never touch
/// the development database. Point it at another server with RESTOCK_TEST_PG.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private const string DatabaseName = "restock_test";

    // Local Docker defaults; CI or teammates override with RESTOCK_TEST_PG.
    private static readonly string Server =
        Environment.GetEnvironmentVariable("RESTOCK_TEST_PG")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=mysecretpassword";

    public string ConnectionString { get; } = $"{Server};Database={DatabaseName}";

    public const string SigningKey = "integration-test-signing-key-0123456789abcdef";

    /// <summary>Configuration shared by service-level and HTTP-level tests.</summary>
    public Dictionary<string, string?> Settings => new()
    {
        ["ConnectionStrings:Restock"] = ConnectionString,
        ["Jwt:Issuer"] = "restock-api",
        ["Jwt:Audience"] = "restock-web",
        ["Jwt:SigningKey"] = SigningKey,
        ["Auth:RefreshReuseGraceSeconds"] = "10",
        ["RateLimiting:CredentialsPerMinute"] = "10000",   // tests log in far more than 10 times a minute
        ["RateLimiting:RefreshPerMinute"] = "10000",
        ["Bootstrap:PlatformAdmin:Email"] = PlatformAdminEmail,
        ["Bootstrap:PlatformAdmin:Password"] = PlatformAdminPassword,
        ["Integrations:EncryptionKey"] = "cmVzdG9jay1pbnRlZ3JhdGlvbi10ZXN0LWtleS0zMmI=",   // test-only
        ["Integrations:UseSimulators"] = "true",
    };

    public const string PlatformAdminEmail = "admin@restock.test";
    public const string PlatformAdminPassword = "Platform-Admin-2026!";

    public async Task InitializeAsync()
    {
        await using (var admin = new NpgsqlConnection($"{Server};Database=postgres"))
        {
            await admin.OpenAsync();
            await Execute(admin, $"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE)");
            await Execute(admin, $"CREATE DATABASE {DatabaseName}");
        }

        // Every numbered migration, in order: 01_schema.sql, 02_seed.sql, 03_..., exactly as deployed.
        var migrations = Directory.GetFiles(FindDbDirectory(), "*.sql")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{2}_.+\.sql$"))
            .Order(StringComparer.Ordinal)
            .ToList();
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        foreach (var migration in migrations)
            await Execute(conn, await File.ReadAllTextAsync(migration));
    }

    public Task DisposeAsync() => Task.CompletedTask;   // left in place to inspect after a failing run

    /// <summary>The real Application + Infrastructure wiring, pointed at the test database.</summary>
    public ServiceProvider BuildServices(TimeProvider clock)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(clock);   // registered first, so AddInfrastructure's TryAdd keeps it
        services.AddScoped<ICurrentUser, NoCurrentUser>();   // service-level tests run outside any request
        services.AddApplication(config).AddInfrastructure(config);
        return services.BuildServiceProvider();
    }

    private static async Task Execute(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string FindDbDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "db", "01_schema.sql");
            if (File.Exists(candidate)) return Path.GetDirectoryName(candidate)!;
        }
        throw new DirectoryNotFoundException("Could not find db/01_schema.sql above the test output folder.");
    }
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "database";
}

/// <summary>Stands in for "nobody is signed in", like the API outside a request: throws if a service needs the caller.</summary>
internal sealed class NoCurrentUser : ICurrentUser
{
    private static InvalidOperationException None() => new("This code path needs a signed-in user.");
    public Guid UserId => throw None();
    public Guid CompanyId => throw None();
    public Restock.Domain.Enums.CompanyType CompanyType => throw None();
    public bool HasPermission(string permission) => throw None();
    public System.Net.IPAddress? IpAddress => null;
    public string? UserAgent => null;
    public Restock.Domain.Enums.Language? RequestLanguage => null;
}
