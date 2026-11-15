namespace Restock.Application.Abstractions;

/// <summary>
/// Cache-aside over Redis (or memory in development). The cache is an optimisation, never a
/// source of truth: if it fails, implementations fall through to the factory and log, so an
/// outage makes the app slower, not broken.
/// </summary>
public interface IAppCache
{
    Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan ttl, CancellationToken ct = default);
    Task RemoveAsync(string key, CancellationToken ct = default);

    /// <summary>
    /// Current generation of a scope (e.g. one distributor's catalog). Put it in cache keys;
    /// <see cref="BumpVersionAsync"/> then invalidates every key of that scope at once, without
    /// having to find them.
    /// </summary>
    Task<string> GetVersionAsync(string scope, CancellationToken ct = default);
    Task BumpVersionAsync(string scope, CancellationToken ct = default);
}
