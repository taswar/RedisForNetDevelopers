using RedisTestSupport;
using StackExchange.Redis;

namespace Sets.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class SetCommandTests(RedisServers servers)
{
    private static string[] Sorted(IEnumerable<RedisValue> values) => values.Select(v => v.ToString()).Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_set_holds_each_value_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:set");

        Assert.Equal(3, await db.SetAddAsync(key, ["a", "b", "c"]));
        Assert.Equal(1, await db.SetAddAsync(key, ["a", "d"]));   // only "d" is new
        Assert.False(await db.SetAddAsync(key, "b"));

        Assert.Equal(4, await db.SetLengthAsync(key));
        Assert.Equal(["a", "b", "c", "d"], Sorted(await db.SetMembersAsync(key)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Contains_checks_one_or_many_values(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:set");
        await db.SetAddAsync(key, ["a", "b"]);

        Assert.True(await db.SetContainsAsync(key, "a"));
        Assert.False(await db.SetContainsAsync(key, "z"));
        var many = await db.SetContainsAsync(key, ["a", "z", "b"]);   // SMISMEMBER
        Assert.Equal(new[] { true, false, true }, many);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Removing_the_last_member_deletes_the_set(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:set");
        await db.SetAddAsync(key, ["a", "b"]);

        Assert.Equal(1, await db.SetRemoveAsync(key, ["a", "missing"]));
        Assert.True(await db.SetRemoveAsync(key, "b"));

        Assert.False(await db.KeyExistsAsync(key));
        Assert.Equal(0, await db.SetLengthAsync(key));
        Assert.Empty(await db.SetMembersAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Intersect_union_and_difference_combine_sets(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var a = TestConnection.UniqueKey("test:a");
        var b = TestConnection.UniqueKey("test:b");
        var c = TestConnection.UniqueKey("test:c");
        await db.SetAddAsync(a, ["1", "2", "3", "4", "5"]);
        await db.SetAddAsync(b, ["4", "5", "6"]);
        await db.SetAddAsync(c, ["5", "6", "7"]);

        Assert.Equal(["4", "5"], Sorted(await db.SetCombineAsync(SetOperation.Intersect, a, b)));
        Assert.Equal(["5"], Sorted(await db.SetCombineAsync(SetOperation.Intersect, [a, b, c])));
        Assert.Equal(["1", "2", "3", "4", "5", "6"], Sorted(await db.SetCombineAsync(SetOperation.Union, a, b)));
        Assert.Equal(["1", "2", "3"], Sorted(await db.SetCombineAsync(SetOperation.Difference, a, b)));
        // The difference is the first set minus all the others, so the order of the keys matters.
        Assert.Equal(["6"], Sorted(await db.SetCombineAsync(SetOperation.Difference, b, a)));
        Assert.Empty(await db.SetCombineAsync(SetOperation.Difference, [b, a, c]));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_missing_key_acts_as_an_empty_set(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var a = TestConnection.UniqueKey("test:a");
        var missing = TestConnection.UniqueKey("test:missing");
        await db.SetAddAsync(a, ["1", "2"]);

        Assert.Empty(await db.SetCombineAsync(SetOperation.Intersect, a, missing));
        Assert.Equal(["1", "2"], Sorted(await db.SetCombineAsync(SetOperation.Union, a, missing)));
        Assert.Equal(["1", "2"], Sorted(await db.SetCombineAsync(SetOperation.Difference, a, missing)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Store_writes_the_result_to_a_key_and_an_empty_result_deletes_it(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var a = TestConnection.UniqueKey("test:a");
        var b = TestConnection.UniqueKey("test:b");
        var destination = TestConnection.UniqueKey("test:dest");
        await db.SetAddAsync(a, ["1", "2", "3"]);
        await db.SetAddAsync(b, ["2", "3", "4"]);

        Assert.Equal(2, await db.SetCombineAndStoreAsync(SetOperation.Intersect, destination, a, b));
        Assert.Equal(["2", "3"], Sorted(await db.SetMembersAsync(destination)));

        // The destination is overwritten, and an empty result leaves no key behind.
        Assert.Equal(0, await db.SetCombineAndStoreAsync(SetOperation.Intersect, destination, a, TestConnection.UniqueKey("test:missing")));
        Assert.False(await db.KeyExistsAsync(destination));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Intersection_length_counts_without_returning_members_and_can_stop_early(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var a = TestConnection.UniqueKey("test:a");
        var b = TestConnection.UniqueKey("test:b");
        await db.SetAddAsync(a, Enumerable.Range(1, 100).Select(i => (RedisValue)i).ToArray());
        await db.SetAddAsync(b, Enumerable.Range(51, 100).Select(i => (RedisValue)i).ToArray());

        Assert.Equal(50, await db.SetIntersectionLengthAsync([a, b]));
        Assert.Equal(10, await db.SetIntersectionLengthAsync([a, b], limit: 10));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Union_and_difference_length_need_Redis_8_10(string server)
    {
        Assert.SkipWhen(server != "redis", "SUNIONCARD and SDIFFCARD are new in Redis 8.10. Valkey 9.2 and Garnet 2.2 don't have them.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var a = TestConnection.UniqueKey("test:a");
        var b = TestConnection.UniqueKey("test:b");
        await db.SetAddAsync(a, ["1", "2", "3", "4", "5"]);
        await db.SetAddAsync(b, ["4", "5", "6"]);

        Assert.Equal(6, await db.SetCombineLengthAsync(SetOperation.Union, [a, b]));
        Assert.Equal(3, await db.SetCombineLengthAsync(SetOperation.Difference, [a, b]));
        Assert.Equal(4, await db.SetCombineLengthAsync(SetOperation.Union, [a, b], limit: 4));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Union_length_is_an_unknown_command_on_Valkey_and_Garnet(string server)
    {
        Assert.SkipWhen(server == "redis", "Redis 8.10 has SUNIONCARD.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();

        var error = await Assert.ThrowsAsync<RedisServerException>(() =>
            db.SetCombineLengthAsync(SetOperation.Union, [TestConnection.UniqueKey("test:a"), TestConnection.UniqueKey("test:b")]));
        Assert.Contains("unknown command", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Move_takes_a_member_from_one_set_to_another(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var from = TestConnection.UniqueKey("test:from");
        var to = TestConnection.UniqueKey("test:to");
        await db.SetAddAsync(from, ["a", "b"]);

        Assert.True(await db.SetMoveAsync(from, to, "a"));
        Assert.False(await db.SetMoveAsync(from, to, "a"));   // already moved

        Assert.Equal(["b"], Sorted(await db.SetMembersAsync(from)));
        Assert.Equal(["a"], Sorted(await db.SetMembersAsync(to)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Pop_removes_random_members_and_random_member_leaves_them(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:set");
        string[] all = ["a", "b", "c", "d", "e"];
        await db.SetAddAsync(key, all.Select(v => (RedisValue)v).ToArray());

        var peeked = Sorted(await db.SetRandomMembersAsync(key, 3));
        Assert.Equal(3, peeked.Distinct().Count());   // a positive count never repeats a member
        Assert.Equal(5, await db.SetLengthAsync(key));

        var repeated = await db.SetRandomMembersAsync(key, -8);
        Assert.Equal(8, repeated.Length);               // a negative count may repeat members
        Assert.All(repeated, v => Assert.Contains(v.ToString(), all));

        var popped = Sorted(await db.SetPopAsync(key, 2));
        Assert.Equal(2, popped.Distinct().Count());
        var left = Sorted(await db.SetMembersAsync(key));
        Assert.Equal(3, left.Length);
        Assert.Empty(left.Intersect(popped));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Scan_walks_a_set_and_can_filter_by_pattern(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:set");
        await db.SetAddAsync(key, Enumerable.Range(1, 500).Select(i => (RedisValue)$"item-{i}").ToArray());

        var all = new List<RedisValue>();
        await foreach (var value in db.SetScanAsync(key, pageSize: 50))
        {
            all.Add(value);
        }

        var matching = new List<RedisValue>();
        await foreach (var value in db.SetScanAsync(key, "item-1?"))
        {
            matching.Add(value);
        }

        Assert.Equal(500, all.Select(v => v.ToString()).Distinct().Count());
        Assert.Equal(Enumerable.Range(10, 10).Select(i => $"item-{i}").Order(StringComparer.Ordinal), Sorted(matching));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_commands_on_a_string_key_fail_with_wrongtype(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:string");
        await db.StringSetAsync(key, "x");

        var error = await Assert.ThrowsAsync<RedisServerException>(() => db.SetAddAsync(key, "a"));
        Assert.StartsWith("WRONGTYPE", error.Message);
    }
}
