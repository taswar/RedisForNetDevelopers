using RedisTestSupport;
using StackExchange.Redis;

namespace StringsAndCounters.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class StringCommandTests(RedisServers servers)
{
    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_then_get_returns_the_value_and_keeps_the_expiry(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:set");

        await db.StringSetAsync(key, "Redis", TimeSpan.FromMinutes(5));

        Assert.Equal("Redis", await db.StringGetAsync(key));
        Assert.NotNull(await db.KeyTimeToLiveAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_and_get_returns_the_old_value(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:setget");
        await db.StringSetAsync(key, "old");

        var previous = await db.StringSetAndGetAsync(key, "new");

        Assert.Equal("old", previous);
        Assert.Equal("new", await db.StringGetAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_when_not_exists_only_succeeds_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:nx");

        Assert.True(await db.StringSetAsync(key, "first", TimeSpan.FromMinutes(1), When.NotExists));
        Assert.False(await db.StringSetAsync(key, "second", TimeSpan.FromMinutes(1), When.NotExists));
        Assert.Equal("first", await db.StringGetAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Mset_and_mget_round_trip_and_report_missing_keys(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        RedisKey a = TestConnection.UniqueKey("test:a");
        RedisKey b = TestConnection.UniqueKey("test:b");
        RedisKey missing = TestConnection.UniqueKey("test:missing");

        await db.StringSetAsync([new(a, "x"), new(b, "y")]);
        var values = await db.StringGetAsync([b, a, missing]);

        Assert.Equal("y", values[0]);
        Assert.Equal("x", values[1]);
        Assert.False(values[2].HasValue);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Counters_increment_decrement_and_handle_decimals(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var counter = TestConnection.UniqueKey("test:counter");
        var price = TestConnection.UniqueKey("test:price");

        Assert.Equal(1, await db.StringIncrementAsync(counter));
        Assert.Equal(11, await db.StringIncrementAsync(counter, 10));
        Assert.Equal(10, await db.StringDecrementAsync(counter));

        Assert.Equal(1.5, await db.StringIncrementAsync(price, 1.5), precision: 6);
        Assert.Equal(1.75, await db.StringIncrementAsync(price, 0.25), precision: 6);
    }
}
