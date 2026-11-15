using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Caching;

/// <summary>JSON over IDistributedCache: Redis when configured, process memory otherwise.</summary>
internal sealed class AppCache(IDistributedCache cache, ILogger<AppCache> log) : IAppCache
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan ttl, CancellationToken ct = default)
    {
        try
        {
            if (await cache.GetAsync(key, ct) is { } bytes)
                return JsonSerializer.Deserialize<T>(bytes, Json)!;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Cache read failed for {Key}; using the database", key);
            return await factory(ct);   // cache is down: do not try to write either
        }

        var value = await factory(ct);
        try
        {
            await cache.SetAsync(key, JsonSerializer.SerializeToUtf8Bytes(value, Json),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Cache write failed for {Key}", key);
        }
        return value;
    }

    public async Task RemoveAsync(string key, CancellationToken ct = default)
    {
        try { await cache.RemoveAsync(key, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Cache remove failed for {Key}", key); }
    }

    public async Task<string> GetVersionAsync(string scope, CancellationToken ct = default)
    {
        try
        {
            if (await cache.GetStringAsync(VersionKey(scope), ct) is { } version) return version;
            var fresh = NewVersion();
            await cache.SetStringAsync(VersionKey(scope), fresh, ct);
            return fresh;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Cache version read failed for {Scope}", scope);
            return NewVersion();   // a unique version guarantees a miss: correct, just uncached
        }
    }

    public async Task BumpVersionAsync(string scope, CancellationToken ct = default)
    {
        try { await cache.SetStringAsync(VersionKey(scope), NewVersion(), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Entries of this scope may now be served until their TTL (at most a minute for the catalog).
            log.LogWarning(ex, "Cache version bump failed for {Scope}", scope);
        }
    }

    private static string VersionKey(string scope) => $"v:{scope}";
    private static string NewVersion() => Guid.CreateVersion7().ToString("N");
}

/// <summary>Round-trips a value through the cache: reports Redis being unreachable on /health.</summary>
internal sealed class CacheHealthCheck(IDistributedCache cache) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await cache.SetStringAsync("health:ping", "pong",
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) }, timeout.Token);
            return await cache.GetStringAsync("health:ping", timeout.Token) == "pong"
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded("Cache returned an unexpected value.");
        }
        catch (Exception ex)
        {
            // Degraded, not Unhealthy: the app keeps working on the database alone.
            return HealthCheckResult.Degraded("Cache unreachable; serving from the database.", ex);
        }
    }
}
