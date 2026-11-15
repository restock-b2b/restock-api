using Microsoft.Extensions.Caching.Distributed;
using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Messaging;

/// <summary>
/// Idempotency keys on IDistributedCache: in-memory today, Redis by changing one registration
/// (AddStackExchangeRedisCache) with no code change here.
/// </summary>
internal sealed class DistributedIdempotencyStore(IDistributedCache cache) : IIdempotencyStore
{
    public async Task<Guid?> GetAsync(string key, CancellationToken ct = default) =>
        await cache.GetStringAsync(key, ct) is { } value && Guid.TryParse(value, out var id) ? id : null;

    public Task SetAsync(string key, Guid resultId, TimeSpan ttl, CancellationToken ct = default) =>
        cache.SetStringAsync(key, resultId.ToString(),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, ct);
}
