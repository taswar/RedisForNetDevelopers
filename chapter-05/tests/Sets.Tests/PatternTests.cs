using RedisTestSupport;

namespace Sets.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    private static readonly DateOnly Monday = new(2027, 1, 4);

    // --- TagIndex ------------------------------------------------------------

    private static async Task<TagIndex> SampleTagsAsync(StackExchange.Redis.IDatabase db)
    {
        var tags = new TagIndex(db, TestConnection.UniqueKey("tags"));
        await tags.TagAsync("post-1", "redis", "dotnet", "caching");
        await tags.TagAsync("post-2", "redis", "docker");
        await tags.TagAsync("post-3", "dotnet", "aspire");
        await tags.TagAsync("post-4", "redis", "dotnet", "ai");
        return tags;
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Tags_find_items_with_all_any_or_excluded_tags(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tags = await SampleTagsAsync(redis.GetDatabase());

        Assert.Equal(["post-1", "post-4"], await tags.ItemsWithAllAsync("redis", "dotnet"));
        Assert.Equal(["post-2", "post-3"], await tags.ItemsWithAnyAsync("docker", "aspire"));
        Assert.Equal(["post-2"], await tags.ItemsWithButNotAsync("redis", "dotnet"));
        Assert.Equal(["post-3"], await tags.ItemsWithButNotAsync("dotnet", "redis", "ai"));
        Assert.Empty(await tags.ItemsWithAllAsync("redis", "no-such-tag"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Tags_are_normalized_and_never_stored_twice(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tags = new TagIndex(redis.GetDatabase(), TestConnection.UniqueKey("tags"));

        await tags.TagAsync("post-1", "Redis", " redis ", "DotNet");
        await tags.TagAsync("post-1", "REDIS");

        Assert.Equal(["dotnet", "redis"], await tags.TagsOfAsync("post-1"));
        Assert.True(await tags.HasTagAsync("post-1", "ReDiS"));
        Assert.Equal(["post-1"], await tags.ItemsWithAllAsync("redis"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Untagging_updates_both_sides_of_the_index(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tags = await SampleTagsAsync(redis.GetDatabase());

        await tags.UntagAsync("post-4", "dotnet");

        Assert.Equal(["ai", "redis"], await tags.TagsOfAsync("post-4"));
        Assert.False(await tags.HasTagAsync("post-4", "dotnet"));
        Assert.Equal(["post-1"], await tags.ItemsWithAllAsync("redis", "dotnet"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Tag_count_can_stop_at_a_limit(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tags = new TagIndex(redis.GetDatabase(), TestConnection.UniqueKey("tags"));
        await Task.WhenAll(Enumerable.Range(1, 150).Select(i => tags.TagAsync($"post-{i}", "redis", "dotnet")));

        Assert.Equal(150, await tags.CountWithAllAsync(["redis", "dotnet"]));
        Assert.Equal(100, await tags.CountWithAllAsync(["redis", "dotnet"], limit: 100));
    }

    // --- UniqueVisitors ------------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_visitor_counts_once_per_day(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var visitors = new UniqueVisitors(redis.GetDatabase(), TimeSpan.FromDays(30));
        var page = TestConnection.UniqueKey("page");

        Assert.True(await visitors.RecordAsync(page, "ana", Monday));
        Assert.False(await visitors.RecordAsync(page, "ana", Monday));
        Assert.True(await visitors.RecordAsync(page, "ben", Monday));
        Assert.True(await visitors.RecordAsync(page, "ana", Monday.AddDays(1)));   // a new day, a new set

        Assert.Equal(2, await visitors.CountAsync(page, Monday));
        Assert.Equal(1, await visitors.CountAsync(page, Monday.AddDays(1)));
        Assert.Equal(0, await visitors.CountAsync(page, Monday.AddDays(2)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Visitors_across_days_count_each_person_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var visitors = new UniqueVisitors(db, TimeSpan.FromDays(30));
        var page = TestConnection.UniqueKey("page");
        foreach (var v in new[] { "ana", "ben", "cy" })
        {
            await visitors.RecordAsync(page, v, Monday);
        }
        foreach (var v in new[] { "ben", "dee" })
        {
            await visitors.RecordAsync(page, v, Monday.AddDays(1));
        }

        // Wednesday has no visitors and no key; the union ignores it.
        Assert.Equal(4, await visitors.CountAcrossAsync(page, Monday, Monday.AddDays(2)));
        Assert.Equal(1, await visitors.ReturningAsync(page, Monday, Monday.AddDays(1)));

        // The temporary union key is gone.
        var server0 = redis.GetServers().First();
        var leftovers = new List<StackExchange.Redis.RedisKey>();
        await foreach (var key in server0.KeysAsync(pattern: $"visitors:{page}:tmp:*"))
        {
            leftovers.Add(key);
        }
        Assert.Empty(leftovers);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Daily_sets_expire_after_the_retention_and_later_visits_keep_the_first_expiry(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var visitors = new UniqueVisitors(db, TimeSpan.FromMinutes(10));
        var page = TestConnection.UniqueKey("page");
        var key = $"visitors:{page}:{Monday:yyyy-MM-dd}";

        await visitors.RecordAsync(page, "ana", Monday);
        await db.KeyExpireAsync(key, TimeSpan.FromMinutes(5));   // pretend five minutes have passed
        await visitors.RecordAsync(page, "ben", Monday);

        var ttl = await db.KeyTimeToLiveAsync(key);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
    }

    // --- FriendGraph ---------------------------------------------------------

    private static async Task<FriendGraph> SampleGraphAsync(StackExchange.Redis.IDatabase db)
    {
        var graph = new FriendGraph(db, TestConnection.UniqueKey("friends"));
        foreach (var (a, b) in new[]
        {
            ("ana", "ben"), ("ana", "cy"), ("ana", "dee"),
            ("ben", "cy"), ("ben", "eve"), ("cy", "eve"), ("cy", "fay"), ("dee", "gus"),
        })
        {
            await graph.AddFriendshipAsync(a, b);
        }
        return graph;
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Friendship_goes_both_ways(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var graph = await SampleGraphAsync(redis.GetDatabase());

        Assert.True(await graph.AreFriendsAsync("ana", "ben"));
        Assert.True(await graph.AreFriendsAsync("ben", "ana"));
        Assert.False(await graph.AreFriendsAsync("ana", "eve"));

        await graph.RemoveFriendshipAsync("ben", "ana");

        Assert.False(await graph.AreFriendsAsync("ana", "ben"));
        Assert.Equal(["cy", "dee"], await graph.FriendsOfAsync("ana"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Mutual_friends_are_the_intersection(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var graph = await SampleGraphAsync(redis.GetDatabase());

        Assert.Equal(["ben", "cy"], await graph.MutualFriendsAsync("ana", "eve"));
        Assert.Equal(["cy"], await graph.MutualFriendsAsync("ana", "ben"));
        Assert.Empty(await graph.MutualFriendsAsync("ana", "nobody"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Suggestions_are_friends_of_friends_ranked_by_mutual_friends(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var graph = await SampleGraphAsync(redis.GetDatabase());

        var suggestions = await graph.SuggestAsync("ana", max: 10);

        // eve knows ben and cy; fay knows cy; gus knows dee. ana's own friends, and ana, are left out.
        Assert.Equal(
            [new Suggestion("eve", 2), new Suggestion("fay", 1), new Suggestion("gus", 1)],
            suggestions);
        Assert.Equal([new Suggestion("eve", 2)], await graph.SuggestAsync("ana", max: 1));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_user_with_no_friends_gets_no_suggestions(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var graph = await SampleGraphAsync(redis.GetDatabase());

        Assert.Empty(await graph.SuggestAsync("loner", max: 5));
    }
}
