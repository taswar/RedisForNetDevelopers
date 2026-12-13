using RedisTestSupport;
using StackExchange.Redis;

namespace Lists.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class ListCommandTests(RedisServers servers)
{
    private static string[] Strings(RedisValue[] values) => values.Select(v => v.ToString()).ToArray();

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Pushing_to_the_right_appends_and_pushing_to_the_left_prepends(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");

        await db.ListRightPushAsync(key, ["c", "d", "e"]);
        // Each value goes to the front in turn, so "b" then "a" ends up as a, b.
        await db.ListLeftPushAsync(key, ["b", "a"]);

        Assert.Equal(["a", "b", "c", "d", "e"], Strings(await db.ListRangeAsync(key, 0, -1)));
        Assert.Equal(5, await db.ListLengthAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Range_and_index_accept_negative_positions_counted_from_the_end(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");
        await db.ListRightPushAsync(key, ["a", "b", "c", "d", "e"]);

        Assert.Equal(["d", "e"], Strings(await db.ListRangeAsync(key, -2, -1)));
        Assert.Equal(["a", "b"], Strings(await db.ListRangeAsync(key, 0, 1)));
        Assert.Equal("c", await db.ListGetByIndexAsync(key, 2));
        Assert.Equal("e", await db.ListGetByIndexAsync(key, -1));
        Assert.False((await db.ListGetByIndexAsync(key, 99)).HasValue);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Pop_takes_from_either_end_and_can_take_several_at_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");
        await db.ListRightPushAsync(key, ["a", "b", "c", "d", "e"]);

        Assert.Equal("a", await db.ListLeftPopAsync(key));
        Assert.Equal("e", await db.ListRightPopAsync(key));
        Assert.Equal(["b", "c"], Strings(await db.ListLeftPopAsync(key, 2)));
        Assert.Equal(["d"], Strings(await db.ListRangeAsync(key, 0, -1)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Popping_the_last_item_deletes_the_list(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");
        await db.ListRightPushAsync(key, "only");

        await db.ListLeftPopAsync(key);

        Assert.False(await db.KeyExistsAsync(key));
        Assert.False((await db.ListLeftPopAsync(key)).HasValue);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Trim_keeps_only_the_range_you_give(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");
        await db.ListRightPushAsync(key, ["a", "b", "c", "d", "e"]);

        await db.ListTrimAsync(key, 0, 2);

        Assert.Equal(["a", "b", "c"], Strings(await db.ListRangeAsync(key, 0, -1)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Insert_set_remove_and_position_work_on_the_middle_of_a_list(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");
        await db.ListRightPushAsync(key, ["a", "b", "c", "b"]);

        Assert.Equal(5, await db.ListInsertBeforeAsync(key, "c", "x"));
        await db.ListSetByIndexAsync(key, 0, "A");
        Assert.Equal(1, await db.ListRemoveAsync(key, "b", count: 1));   // removes the first "b" only
        Assert.Equal(2, await db.ListPositionAsync(key, "c"));

        Assert.Equal(["A", "x", "c", "b"], Strings(await db.ListRangeAsync(key, 0, -1)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Push_when_exists_does_not_create_a_list(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:list");

        Assert.Equal(0, await db.ListLeftPushAsync(key, "a", When.Exists));
        Assert.False(await db.KeyExistsAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Move_takes_an_item_from_one_list_and_adds_it_to_another_in_one_step(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var from = TestConnection.UniqueKey("test:from");
        var to = TestConnection.UniqueKey("test:to");
        await db.ListRightPushAsync(from, ["job1", "job2"]);

        var moved = await db.ListMoveAsync(from, to, ListSide.Left, ListSide.Right);

        Assert.Equal("job1", moved);
        Assert.Equal(["job2"], Strings(await db.ListRangeAsync(from, 0, -1)));
        Assert.Equal(["job1"], Strings(await db.ListRangeAsync(to, 0, -1)));
        Assert.False((await db.ListMoveAsync(TestConnection.UniqueKey("test:empty"), to, ListSide.Left, ListSide.Right)).HasValue);
    }
}
