using RedisTestSupport;

namespace StringsAndCounters.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    private sealed record Product(int Id, string Name);

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Json_cache_only_calls_the_source_on_a_miss(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var cache = new JsonCache(db);
        var key = TestConnection.UniqueKey("test:product");
        var calls = 0;

        Task<Product> Load()
        {
            calls++;
            return Task.FromResult(new Product(7, "Widget"));
        }

        var first = await cache.GetOrCreateAsync(key, Load, TimeSpan.FromMinutes(5));
        var second = await cache.GetOrCreateAsync(key, Load, TimeSpan.FromMinutes(5));

        Assert.Equal(1, calls);
        Assert.Equal(first, second);
        Assert.NotNull(await db.KeyTimeToLiveAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Page_view_counter_stays_exact_under_concurrent_hits(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var counter = new PageViewCounter(redis.GetDatabase());
        var page = TestConnection.UniqueKey("/page");

        Assert.Equal(0, await counter.GetAsync(page));

        await Task.WhenAll(Enumerable.Range(0, 500).Select(_ => counter.HitAsync(page)));

        Assert.Equal(500, await counter.GetAsync(page));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Rate_limiter_allows_the_limit_then_blocks_and_sets_an_expiry(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var limiter = new FixedWindowRateLimiter(db, limit: 3, window: TimeSpan.FromSeconds(30));
        var client = TestConnection.UniqueKey("client");

        var results = new List<RateLimitResult>();
        for (var i = 0; i < 5; i++)
        {
            results.Add(await limiter.TryAcquireAsync(client));
        }

        Assert.Equal([true, true, true, false, false], results.Select(r => r.Allowed));
        Assert.Equal([2L, 1L, 0L, 0L, 0L], results.Select(r => r.Remaining));

        var ttl = await db.KeyTimeToLiveAsync($"ratelimit:{client}");
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Rate_limiter_lets_a_client_back_in_when_the_window_ends(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var limiter = new FixedWindowRateLimiter(redis.GetDatabase(), limit: 1, window: TimeSpan.FromSeconds(1));
        var client = TestConnection.UniqueKey("client");

        Assert.True((await limiter.TryAcquireAsync(client)).Allowed);
        Assert.False((await limiter.TryAcquireAsync(client)).Allowed);

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);

        Assert.True((await limiter.TryAcquireAsync(client)).Allowed);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Idempotency_guard_lets_only_the_first_caller_through(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var guard = new IdempotencyGuard(redis.GetDatabase());
        var id = TestConnection.UniqueKey("webhook");

        Assert.True(await guard.TryClaimAsync(id, TimeSpan.FromMinutes(1)));
        Assert.False(await guard.TryClaimAsync(id, TimeSpan.FromMinutes(1)));
    }
}
