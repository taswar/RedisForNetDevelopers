using System.Collections.Concurrent;
using RedisTestSupport;
using StackExchange.Redis;

namespace SortedSets.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    private static readonly DateTimeOffset Noon = new(2027, 1, 4, 12, 0, 0, TimeSpan.Zero);

    // --- Leaderboard ---------------------------------------------------------

    private static async Task<Leaderboard> SampleBoardAsync(IDatabase db)
    {
        var board = new Leaderboard(db, TestConnection.UniqueKey("board"));
        foreach (var (player, points) in new[] { ("ana", 160L), ("ben", 90L), ("cy", 150L), ("dee", 90L), ("eve", 60L), ("fay", 30L) })
        {
            await board.AddPointsAsync(player, points);
        }
        return board;
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Points_add_up_and_the_top_is_highest_first(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var board = await SampleBoardAsync(redis.GetDatabase());

        Assert.Equal(100, await board.AddPointsAsync("ben", 10));

        Assert.Equal(
            [new LeaderboardEntry(1, "ana", 160), new LeaderboardEntry(2, "cy", 150), new LeaderboardEntry(3, "ben", 100)],
            await board.TopAsync(3));
        Assert.Equal(6, (await board.TopAsync(50)).Count);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_players_entry_has_their_rank_and_score(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var board = await SampleBoardAsync(redis.GetDatabase());

        Assert.Equal(new LeaderboardEntry(2, "cy", 150), await board.EntryOfAsync("cy"));
        Assert.Null(await board.EntryOfAsync("nobody"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Around_shows_the_neighbours_and_stops_at_the_top_and_bottom(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var board = await SampleBoardAsync(redis.GetDatabase());

        // Order: ana 160, cy 150, dee 90, ben 90, eve 60, fay 30. Equal scores in reverse order sort by name descending.
        Assert.Equal(["dee", "ben", "eve"], (await board.AroundAsync("ben", 1)).Select(e => e.Player));
        Assert.Equal([3L, 4L, 5L], (await board.AroundAsync("ben", 1)).Select(e => e.Rank));
        Assert.Equal(["ana", "cy", "dee"], (await board.AroundAsync("ana", 2)).Select(e => e.Player));
        Assert.Equal(["eve", "fay"], (await board.AroundAsync("fay", 1)).Select(e => e.Player));
        Assert.Empty(await board.AroundAsync("nobody", 1));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Players_with_equal_scores_share_a_rank(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var board = await SampleBoardAsync(redis.GetDatabase());

        Assert.Equal(3, await board.SharedRankOfAsync("dee"));
        Assert.Equal(3, await board.SharedRankOfAsync("ben"));
        Assert.Equal(5, await board.SharedRankOfAsync("eve"));   // 1, 2, 3, 3, 5
        Assert.Null(await board.SharedRankOfAsync("nobody"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Submitting_a_score_keeps_only_the_best(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var board = new Leaderboard(redis.GetDatabase(), TestConnection.UniqueKey("board"));

        Assert.True(await board.SubmitScoreAsync("ana", 500));
        Assert.False(await board.SubmitScoreAsync("ana", 300));
        Assert.False(await board.SubmitScoreAsync("ana", 500));
        Assert.True(await board.SubmitScoreAsync("ana", 700));

        Assert.Equal(700, (await board.EntryOfAsync("ana"))?.Score);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Combined_boards_sum_the_scores_and_expire(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var week1 = new Leaderboard(db, TestConnection.UniqueKey("week"));
        var week2 = new Leaderboard(db, TestConnection.UniqueKey("week"));
        await week1.AddPointsAsync("ana", 10);
        await week1.AddPointsAsync("ben", 50);
        await week2.AddPointsAsync("ana", 45);
        await week2.AddPointsAsync("cy", 5);

        var month = await Leaderboard.CombineAsync(db, TestConnection.UniqueKey("month"), [week1, week2], TimeSpan.FromHours(1));

        Assert.Equal(["ana 55", "ben 50", "cy 5"], (await month.TopAsync(5)).Select(e => $"{e.Player} {e.Score}"));
        var ttl = await db.KeyTimeToLiveAsync($"leaderboard:{month.Name}");
        Assert.InRange(ttl!.Value, TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));
    }

    // --- RecentlyViewed ------------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Viewing_again_moves_an_item_to_the_top_without_a_duplicate(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var viewed = new RecentlyViewed(redis.GetDatabase(), maxItems: 3, keepFor: TimeSpan.FromDays(1));
        var user = TestConnection.UniqueKey("user");

        var at = Noon;
        foreach (var item in new[] { "laptop", "mouse", "laptop" })
        {
            at = at.AddMinutes(1);
            await viewed.ViewAsync(user, item, at);
        }

        Assert.Equal(["laptop", "mouse"], await viewed.LatestAsync(user, 10));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Only_the_newest_items_are_kept(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var viewed = new RecentlyViewed(db, maxItems: 3, keepFor: TimeSpan.FromDays(1));
        var user = TestConnection.UniqueKey("user");

        for (var i = 1; i <= 6; i++)
        {
            await viewed.ViewAsync(user, $"item-{i}", Noon.AddMinutes(i));
        }

        Assert.Equal(["item-6", "item-5", "item-4"], await viewed.LatestAsync(user, 10));
        Assert.Equal(["item-6", "item-5"], await viewed.LatestAsync(user, 2));
        Assert.Equal(3, await db.SortedSetLengthAsync($"viewed:{user}"));
        Assert.Equal(["item-6", "item-5"], await viewed.ViewedSinceAsync(user, Noon.AddMinutes(5)));
        Assert.NotNull(await db.KeyTimeToLiveAsync($"viewed:{user}"));
    }

    // --- DelayedJobs ---------------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Jobs_are_claimed_only_when_due_earliest_first(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var jobs = new DelayedJobs(redis.GetDatabase(), TestConnection.UniqueKey("jobs"));
        await jobs.ScheduleAsync("later", Noon.AddMinutes(30));
        await jobs.ScheduleAsync("soon", Noon.AddSeconds(30));
        await jobs.ScheduleAsync("sooner", Noon.AddSeconds(10));

        Assert.Equal(Noon.AddSeconds(10), await jobs.NextDueAtAsync());
        Assert.Empty(await jobs.ClaimDueAsync(Noon, 10));
        Assert.Equal(["sooner", "soon"], (await jobs.ClaimDueAsync(Noon.AddMinutes(1), 10)).Select(j => j.Payload));
        Assert.Equal(1, await jobs.PendingCountAsync());
        Assert.Equal(["later"], (await jobs.ClaimDueAsync(Noon.AddHours(1), 10)).Select(j => j.Payload));
        Assert.Null(await jobs.NextDueAtAsync());
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Claim_takes_at_most_max_jobs(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var jobs = new DelayedJobs(redis.GetDatabase(), TestConnection.UniqueKey("jobs"));
        for (var i = 0; i < 5; i++)
        {
            await jobs.ScheduleAsync($"job-{i}", Noon.AddSeconds(i));
        }

        Assert.Equal(["job-0", "job-1"], (await jobs.ClaimDueAsync(Noon.AddMinutes(1), 2)).Select(j => j.Payload));
        Assert.Equal(3, await jobs.PendingCountAsync());
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_cancelled_job_never_runs(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var jobs = new DelayedJobs(redis.GetDatabase(), TestConnection.UniqueKey("jobs"));
        var job = await jobs.ScheduleAsync("close account", Noon);
        await jobs.ScheduleAsync("close account", Noon);   // same payload, different job

        Assert.True(await jobs.CancelAsync(job));
        Assert.False(await jobs.CancelAsync(job));

        var claimed = Assert.Single(await jobs.ClaimDueAsync(Noon, 10));
        Assert.NotEqual(job.Id, claimed.Id);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Several_workers_claim_each_due_job_exactly_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var jobs = new DelayedJobs(redis.GetDatabase(), TestConnection.UniqueKey("jobs"));
        var scheduled = await Task.WhenAll(Enumerable.Range(1, 200).Select(i => jobs.ScheduleAsync($"job-{i}", Noon)));

        var claimed = new ConcurrentBag<string>();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            while (await jobs.ClaimDueAsync(Noon, 25) is { Count: > 0 } batch)
            {
                foreach (var job in batch)
                {
                    claimed.Add(job.Id);
                }
            }
        }));

        Assert.Equal(scheduled.Select(j => j.Id).Order(), claimed.Order());
        Assert.Equal(0, await jobs.PendingCountAsync());
    }
}
