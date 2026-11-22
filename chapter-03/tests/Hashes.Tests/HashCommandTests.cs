using RedisTestSupport;
using StackExchange.Redis;

namespace Hashes.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class HashCommandTests(RedisServers servers)
{
    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_get_exists_length_and_delete(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hash");

        await db.HashSetAsync(key, [new HashEntry("title", "Redis"), new HashEntry("year", 2016)]);

        Assert.Equal("Redis", await db.HashGetAsync(key, "title"));
        Assert.True(await db.HashExistsAsync(key, "year"));
        Assert.False(await db.HashExistsAsync(key, "missing"));
        Assert.Equal(2, await db.HashLengthAsync(key));

        var all = (await db.HashGetAllAsync(key)).ToDictionary(e => e.Name.ToString(), e => e.Value.ToString());
        Assert.Equal(new Dictionary<string, string> { ["title"] = "Redis", ["year"] = "2016" }, all);

        Assert.True(await db.HashDeleteAsync(key, "year"));
        Assert.False(await db.HashDeleteAsync(key, "year"));
        Assert.Equal(1, await db.HashLengthAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_when_not_exists_only_writes_a_missing_field(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hash");

        Assert.True(await db.HashSetAsync(key, "created", "first", When.NotExists));
        Assert.False(await db.HashSetAsync(key, "created", "second", When.NotExists));
        Assert.Equal("first", await db.HashGetAsync(key, "created"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Increment_works_on_whole_numbers_and_decimals(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hash");

        Assert.Equal(1, await db.HashIncrementAsync(key, "count"));
        Assert.Equal(6, await db.HashIncrementAsync(key, "count", 5));
        Assert.Equal(4, await db.HashDecrementAsync(key, "count", 2));
        Assert.Equal(1.5, await db.HashIncrementAsync(key, "price", 1.5), precision: 6);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_field_expires_on_its_own_while_the_others_stay(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hash");
        await db.HashSetAsync(key, [new HashEntry("short", "gone soon"), new HashEntry("long", "stays")]);

        var result = await db.HashFieldExpireAsync(key, ["short"], TimeSpan.FromSeconds(1));
        Assert.Equal(ExpireResult.Success, result[0]);

        // -1 means "no expiry", -2 means "no such field".
        var timers = await db.HashFieldGetTimeToLiveAsync(key, ["short", "long", "missing"]);
        Assert.InRange(timers[0], 1, 1000);
        Assert.Equal(-1, timers[1]);
        Assert.Equal(-2, timers[2]);

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);

        Assert.False(await db.HashExistsAsync(key, "short"));
        Assert.True(await db.HashExistsAsync(key, "long"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Expire_only_when_there_is_no_expiry_and_persist_removes_it(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hash");
        await db.HashSetAsync(key, "token", "abc");

        var first = await db.HashFieldExpireAsync(key, ["token"], TimeSpan.FromMinutes(5), ExpireWhen.HasNoExpiry);
        var second = await db.HashFieldExpireAsync(key, ["token"], TimeSpan.FromMinutes(10), ExpireWhen.HasNoExpiry);
        Assert.Equal(ExpireResult.Success, first[0]);
        Assert.Equal(ExpireResult.ConditionNotMet, second[0]);

        var persisted = await db.HashFieldPersistAsync(key, ["token"]);
        Assert.Equal(PersistResult.Success, persisted[0]);
        Assert.Equal(-1, (await db.HashFieldGetTimeToLiveAsync(key, ["token"]))[0]);
    }
}
