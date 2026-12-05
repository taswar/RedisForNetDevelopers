using System.Collections.Concurrent;
using RedisTestSupport;

namespace Lists.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Activity_feed_keeps_only_the_newest_items_newest_first(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var feed = new ActivityFeed(redis.GetDatabase(), maxItems: 3);
        var user = TestConnection.UniqueKey("user");

        for (var i = 1; i <= 5; i++)
        {
            await feed.AddAsync(user, $"event {i}");
        }

        Assert.Equal(3, await feed.CountAsync(user));
        Assert.Equal(["event 5", "event 4", "event 3"], await feed.LatestAsync(user, 3));
        Assert.Equal(["event 5", "event 4"], await feed.LatestAsync(user, 2));
        Assert.Equal(["event 5", "event 4", "event 3"], await feed.LatestAsync(user, 10));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Activity_feed_for_a_new_user_is_empty(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var feed = new ActivityFeed(redis.GetDatabase(), maxItems: 3);
        var user = TestConnection.UniqueKey("user");

        Assert.Empty(await feed.LatestAsync(user, 5));
        Assert.Equal(0, await feed.CountAsync(user));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Queue_hands_out_jobs_oldest_first_and_then_reports_empty(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var queue = new ReliableQueue(redis.GetDatabase(), TestConnection.UniqueKey("q"));
        foreach (var payload in new[] { "a", "b", "c" })
        {
            await queue.EnqueueAsync(payload);
        }

        Assert.Equal("a", (await queue.TryDequeueAsync())?.Payload);
        Assert.Equal("b", (await queue.TryDequeueAsync())?.Payload);
        Assert.Equal("c", (await queue.TryDequeueAsync())?.Payload);
        Assert.Null(await queue.TryDequeueAsync());
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_job_is_in_progress_until_it_is_completed(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var queue = new ReliableQueue(redis.GetDatabase(), TestConnection.UniqueKey("q"));
        await queue.EnqueueAsync("work");

        var job = await queue.TryDequeueAsync();

        Assert.NotNull(job);
        Assert.Equal(0, await queue.PendingCountAsync());
        Assert.Equal(1, await queue.InProgressCountAsync());

        Assert.True(await queue.CompleteAsync(job));
        Assert.Equal(0, await queue.InProgressCountAsync());
        Assert.False(await queue.CompleteAsync(job));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Two_jobs_with_the_same_payload_are_not_confused(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var queue = new ReliableQueue(redis.GetDatabase(), TestConnection.UniqueKey("q"));
        await queue.EnqueueAsync("same");
        await queue.EnqueueAsync("same");
        var first = await queue.TryDequeueAsync();
        await queue.TryDequeueAsync();

        Assert.True(await queue.CompleteAsync(first!));

        Assert.Equal(1, await queue.InProgressCountAsync());
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Jobs_left_unfinished_by_a_crash_go_back_to_the_front_in_order(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var queue = new ReliableQueue(redis.GetDatabase(), TestConnection.UniqueKey("q"));
        foreach (var payload in new[] { "job1", "job2", "job3" })
        {
            await queue.EnqueueAsync(payload);
        }

        await queue.TryDequeueAsync();   // job1 and job2 are taken ...
        await queue.TryDequeueAsync();   // ... and the worker "crashes" without completing them

        Assert.Equal(2, await queue.RequeueUnfinishedAsync());
        Assert.Equal(0, await queue.InProgressCountAsync());

        Assert.Equal("job1", (await queue.TryDequeueAsync())?.Payload);
        Assert.Equal("job2", (await queue.TryDequeueAsync())?.Payload);
        Assert.Equal("job3", (await queue.TryDequeueAsync())?.Payload);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Several_workers_never_receive_the_same_job_and_never_lose_one(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var queue = new ReliableQueue(redis.GetDatabase(), TestConnection.UniqueKey("q"));
        var expected = await Task.WhenAll(Enumerable.Range(1, 100).Select(i => queue.EnqueueAsync($"job-{i}")));

        var received = new ConcurrentBag<string>();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            while (await queue.TryDequeueAsync() is { } job)
            {
                received.Add(job.Id);
                await queue.CompleteAsync(job);
            }
        }));

        Assert.Equal(100, received.Count);
        Assert.Equal(expected.Select(j => j.Id).Order(), received.Order());
        Assert.Equal(0, await queue.PendingCountAsync() + await queue.InProgressCountAsync());
    }
}
