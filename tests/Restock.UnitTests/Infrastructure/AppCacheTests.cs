using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Restock.Infrastructure.Caching;

namespace Restock.UnitTests.Infrastructure;

public sealed class AppCacheTests
{
    [Fact]
    public async Task A_cached_value_is_served_without_calling_the_factory_again()
    {
        var cache = new AppCache(Memory(), NullLogger<AppCache>.Instance);
        var calls = 0;
        Task<int> Factory(CancellationToken _) => Task.FromResult(++calls);

        await cache.GetOrCreateAsync("k", Factory, TimeSpan.FromMinutes(1));
        var second = await cache.GetOrCreateAsync("k", Factory, TimeSpan.FromMinutes(1));

        Assert.Equal(1, second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Bumping_a_version_changes_it_so_versioned_keys_miss()
    {
        var cache = new AppCache(Memory(), NullLogger<AppCache>.Instance);
        var before = await cache.GetVersionAsync("catalog:x");
        Assert.Equal(before, await cache.GetVersionAsync("catalog:x"));   // stable until bumped

        await cache.BumpVersionAsync("catalog:x");

        Assert.NotEqual(before, await cache.GetVersionAsync("catalog:x"));
    }

    [Fact]
    public async Task When_the_cache_is_down_requests_still_succeed_from_the_source()
    {
        var cache = new AppCache(new BrokenCache(), NullLogger<AppCache>.Instance);

        var value = await cache.GetOrCreateAsync("k", _ => Task.FromResult("from database"), TimeSpan.FromMinutes(1));
        var v1 = await cache.GetVersionAsync("s");
        var v2 = await cache.GetVersionAsync("s");
        await cache.BumpVersionAsync("s");   // must not throw

        Assert.Equal("from database", value);
        Assert.NotEqual(v1, v2);   // unknown version -> always a miss: correct, just uncached
    }

    private static MemoryDistributedCache Memory() => new(Options.Create(new MemoryDistributedCacheOptions()));

    /// <summary>Behaves like Redis being unreachable.</summary>
    private sealed class BrokenCache : IDistributedCache
    {
        private static Exception Down() => new InvalidOperationException("Redis is unreachable");
        public byte[]? Get(string key) => throw Down();
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Down();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Down();
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Down();
        public void Refresh(string key) => throw Down();
        public Task RefreshAsync(string key, CancellationToken token = default) => throw Down();
        public void Remove(string key) => throw Down();
        public Task RemoveAsync(string key, CancellationToken token = default) => throw Down();
    }
}
