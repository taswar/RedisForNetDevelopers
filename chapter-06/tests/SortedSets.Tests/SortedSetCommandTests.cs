using RedisTestSupport;
using StackExchange.Redis;

namespace SortedSets.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class SortedSetCommandTests(RedisServers servers)
{
    private static string[] Names(IEnumerable<RedisValue> values) => values.Select(v => v.ToString()).ToArray();

    private static string[] Pairs(IEnumerable<SortedSetEntry> entries) => entries.Select(e => $"{e.Element}={e.Score}").ToArray();

    private static async Task<(IDatabase Db, string Key)> SampleAsync(ConnectionMultiplexer redis)
    {
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:zset");
        await db.SortedSetAddAsync(key, [new("ana", 10), new("ben", 20), new("cy", 30), new("dee", 5)]);
        return (db, key);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Members_are_kept_in_score_order_and_adding_again_updates_the_score(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.False(await db.SortedSetAddAsync(key, "dee", 25));   // not new, but the score changes

        Assert.Equal(["ana=10", "ben=20", "dee=25", "cy=30"], Pairs(await db.SortedSetRangeByRankWithScoresAsync(key)));
        Assert.Equal(["cy", "dee"], Names(await db.SortedSetRangeByRankAsync(key, 0, 1, Order.Descending)));
        Assert.Equal(4, await db.SortedSetLengthAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Rank_and_score_are_null_for_a_missing_member(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.Equal(0, await db.SortedSetRankAsync(key, "dee"));
        Assert.Equal(0, await db.SortedSetRankAsync(key, "cy", Order.Descending));
        Assert.Equal(20, await db.SortedSetScoreAsync(key, "ben"));
        Assert.Null(await db.SortedSetRankAsync(key, "nobody"));
        Assert.Null(await db.SortedSetScoreAsync(key, "nobody"));
        Assert.Equal(new double?[] { 10, null }, await db.SortedSetScoresAsync(key, ["ana", "nobody"]));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Increment_adds_to_the_score_and_starts_a_new_member_at_zero(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.Equal(15, await db.SortedSetIncrementAsync(key, "ana", 5));
        Assert.Equal(-3, await db.SortedSetDecrementAsync(key, "new", 3));
        Assert.Equal("new", (await db.SortedSetRangeByRankAsync(key, 0, 0))[0]);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Equal_scores_are_ordered_by_member_name(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:zset");
        await db.SortedSetAddAsync(key, [new("cy", 1), new("ana", 1), new("ben", 1)]);

        Assert.Equal(["ana", "ben", "cy"], Names(await db.SortedSetRangeByRankAsync(key)));
        Assert.Equal(["cy", "ben", "ana"], Names(await db.SortedSetRangeByRankAsync(key, order: Order.Descending)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Range_by_score_supports_exclusive_bounds_infinity_and_paging(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.Equal(["ana", "ben"], Names(await db.SortedSetRangeByScoreAsync(key, 10, 20)));
        Assert.Equal(["ben", "cy"], Names(await db.SortedSetRangeByScoreAsync(key, 10, double.PositiveInfinity, Exclude.Start)));
        Assert.Equal(["cy", "ben"], Names(await db.SortedSetRangeByScoreAsync(key, double.NegativeInfinity, double.PositiveInfinity, order: Order.Descending, take: 2)));
        Assert.Equal(["ben"], Names(await db.SortedSetRangeByScoreAsync(key, double.NegativeInfinity, double.PositiveInfinity, skip: 2, take: 1)));
        Assert.Equal(2, await db.SortedSetLengthAsync(key, 10, 20));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Members_with_the_same_score_can_be_ranged_by_name(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:words");
        await db.SortedSetAddAsync(key, new[] { "apple", "apricot", "banana", "cherry" }.Select(w => new SortedSetEntry(w, 0)).ToArray());

        // An autocomplete for "ap": everything from "ap" up to, but not including, "aq".
        Assert.Equal(["apple", "apricot"], Names(await db.SortedSetRangeByValueAsync(key, "ap", "aq", Exclude.Stop)));
        Assert.Equal(4, await db.SortedSetLengthByValueAsync(key, RedisValue.Null, RedisValue.Null));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Conditional_adds_only_change_what_the_condition_allows(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.False(await db.SortedSetAddAsync(key, "ana", 99, SortedSetWhen.NotExists));
        Assert.False(await db.SortedSetAddAsync(key, "zed", 99, SortedSetWhen.Exists));
        Assert.False(await db.SortedSetUpdateAsync(key, "ben", 15, SortedSetWhen.GreaterThan));
        Assert.True(await db.SortedSetUpdateAsync(key, "ben", 25, SortedSetWhen.GreaterThan));
        Assert.True(await db.SortedSetUpdateAsync(key, "cy", 1, SortedSetWhen.LessThan));

        Assert.Equal(["cy=1", "dee=5", "ana=10", "ben=25"], Pairs(await db.SortedSetRangeByRankWithScoresAsync(key)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Pop_takes_the_lowest_or_highest_and_removing_the_last_member_deletes_the_key(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.Equal(["dee=5", "ana=10"], Pairs(await db.SortedSetPopAsync(key, 2)));
        Assert.Equal("cy", (await db.SortedSetPopAsync(key, Order.Descending))?.Element);
        Assert.Equal(1, await db.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, double.PositiveInfinity));

        Assert.False(await db.KeyExistsAsync(key));
        Assert.Null(await db.SortedSetPopAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Remove_range_by_rank_counts_negative_ranks_from_the_top(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        // Keep only the two highest scores: remove ranks 0 up to the third from the top.
        Assert.Equal(2, await db.SortedSetRemoveRangeByRankAsync(key, 0, -3));

        Assert.Equal(["ben", "cy"], Names(await db.SortedSetRangeByRankAsync(key)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Union_and_intersection_combine_scores(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var w1 = TestConnection.UniqueKey("test:w1");
        var w2 = TestConnection.UniqueKey("test:w2");
        var total = TestConnection.UniqueKey("test:total");
        await db.SortedSetAddAsync(w1, [new("ana", 10), new("ben", 5)]);
        await db.SortedSetAddAsync(w2, [new("ana", 3), new("cy", 7)]);

        Assert.Equal(3, await db.SortedSetCombineAndStoreAsync(SetOperation.Union, total, w1, w2));
        Assert.Equal(["ben=5", "cy=7", "ana=13"], Pairs(await db.SortedSetRangeByRankWithScoresAsync(total)));

        Assert.Equal(["ben=5", "ana=10", "cy=14"],
            Pairs(await db.SortedSetCombineWithScoresAsync(SetOperation.Union, [w1, w2], [1, 2], Aggregate.Max)));
        Assert.Equal(["ana=3"], Pairs(await db.SortedSetCombineWithScoresAsync(SetOperation.Intersect, [w1, w2], aggregate: Aggregate.Min)));
        Assert.Equal(["ben=5"], Pairs(await db.SortedSetCombineWithScoresAsync(SetOperation.Difference, [w1, w2])));
        Assert.Equal(1, await db.SortedSetIntersectionLengthAsync([w1, w2]));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Aggregate_count_needs_Redis(string server)
    {
        Assert.SkipWhen(server != "redis", "AGGREGATE COUNT is Redis only. Valkey 9.2 and Garnet 2.2 return a syntax error.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var w1 = TestConnection.UniqueKey("test:w1");
        var w2 = TestConnection.UniqueKey("test:w2");
        await db.SortedSetAddAsync(w1, [new("ana", 10), new("ben", 5)]);
        await db.SortedSetAddAsync(w2, [new("ana", 3), new("cy", 7)]);

        // The score becomes the number of sets the member is in: here, the weeks each player played.
        Assert.Equal(["ben=1", "cy=1", "ana=2"],
            Pairs(await db.SortedSetCombineWithScoresAsync(SetOperation.Union, [w1, w2], aggregate: Aggregate.Count)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Aggregate_count_is_a_syntax_error_on_Valkey_and_Garnet(string server)
    {
        Assert.SkipWhen(server == "redis", "Redis supports AGGREGATE COUNT.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();

        var error = await Assert.ThrowsAsync<RedisServerException>(() => db.SortedSetCombineWithScoresAsync(
            SetOperation.Union, [TestConnection.UniqueKey("test:a"), TestConnection.UniqueKey("test:b")], aggregate: Aggregate.Count));
        Assert.Contains("syntax error", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Scores_are_doubles_so_decimals_are_not_exact(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:zset");
        await db.SortedSetAddAsync(key, "x", 0.1);

        Assert.NotEqual(0.3, await db.SortedSetIncrementAsync(key, "x", 0.2));

        // Whole numbers up to 2^53 are exact.
        await db.SortedSetAddAsync(key, "big", 9_007_199_254_740_992);
        Assert.Equal(9_007_199_254_740_992, await db.SortedSetScoreAsync(key, "big"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Scan_returns_members_with_their_scores(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:zset");
        await db.SortedSetAddAsync(key, Enumerable.Range(1, 300).Select(i => new SortedSetEntry($"item-{i}", i)).ToArray());

        var found = new List<SortedSetEntry>();
        await foreach (var entry in db.SortedSetScanAsync(key, "item-2?"))
        {
            found.Add(entry);
        }

        Assert.Equal(Enumerable.Range(20, 10).Select(i => $"item-{i}={i}"), Pairs(found).Order(StringComparer.Ordinal));
    }
}
