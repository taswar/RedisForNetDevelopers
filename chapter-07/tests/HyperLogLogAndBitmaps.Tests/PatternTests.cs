using RedisTestSupport;
using StackExchange.Redis;

namespace HyperLogLogAndBitmaps.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    private static readonly DateOnly Monday = new(2027, 1, 4);

    // --- VisitorEstimator ----------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Repeat_visits_on_a_day_count_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var visitors = new VisitorEstimator(redis.GetDatabase(), TimeSpan.FromDays(30));
        var page = TestConnection.UniqueKey("page");

        Assert.True(await visitors.RecordAsync(page, "ana", Monday));
        Assert.False(await visitors.RecordAsync(page, "ana", Monday));
        await visitors.RecordAsync(page, "ben", Monday);

        Assert.Equal(2, await visitors.CountAsync(page, Monday));
        Assert.Equal(0, await visitors.CountAsync(page, Monday.AddDays(1)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Visitors_across_days_count_each_person_once_without_storing_anything(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var visitors = new VisitorEstimator(db, TimeSpan.FromDays(30));
        var page = TestConnection.UniqueKey("page");
        await visitors.RecordManyAsync(page, ["ana", "ben", "cy"], Monday);
        await visitors.RecordManyAsync(page, ["ben", "dee"], Monday.AddDays(1));

        Assert.Equal(4, await visitors.CountAcrossAsync(page, Monday, Monday.AddDays(6)));

        var keys = new List<RedisKey>();
        await foreach (var key in redis.GetServers().First().KeysAsync(pattern: $"hll:visitors:{page}:*"))
        {
            keys.Add(key);
        }
        Assert.Equal(2, keys.Count);   // only the two days that had visits
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_roll_up_is_stored_with_an_expiry(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var visitors = new VisitorEstimator(db, TimeSpan.FromDays(30));
        var page = TestConnection.UniqueKey("page");
        await visitors.RecordManyAsync(page, ["ana", "ben"], Monday);
        await visitors.RecordManyAsync(page, ["ben", "cy"], Monday.AddDays(2));

        var key = await visitors.RollUpAsync(page, Monday, Monday.AddDays(6), "week-1", TimeSpan.FromDays(400));

        Assert.Equal(3, await db.HyperLogLogLengthAsync(key));
        Assert.NotNull(await db.KeyTimeToLiveAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Daily_keys_expire_after_the_retention(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var visitors = new VisitorEstimator(db, TimeSpan.FromMinutes(10));
        var page = TestConnection.UniqueKey("page");

        await visitors.RecordAsync(page, "ana", Monday);

        var ttl = await db.KeyTimeToLiveAsync($"hll:visitors:{page}:{Monday:yyyy-MM-dd}");
        Assert.InRange(ttl!.Value, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));
    }

    // --- DailyActiveUsers ----------------------------------------------------

    private static async Task<DailyActiveUsers> SampleActivityAsync(IDatabase db)
    {
        var dau = new DailyActiveUsers(db, TestConnection.UniqueKey("app"), TimeSpan.FromDays(30));
        long[][] days = [[1, 2, 3, 5, 8], [1, 2, 5, 13], [1, 2, 8, 13, 21]];
        for (var d = 0; d < days.Length; d++)
        {
            foreach (var user in days[d])
            {
                await dau.MarkActiveAsync(user, Monday.AddDays(d));
            }
        }
        return dau;
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Each_day_counts_its_active_users(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var dau = await SampleActivityAsync(redis.GetDatabase());

        Assert.Equal(5, await dau.CountAsync(Monday));
        Assert.Equal(4, await dau.CountAsync(Monday.AddDays(1)));
        Assert.Equal(0, await dau.CountAsync(Monday.AddDays(10)));
        Assert.True(await dau.WasActiveAsync(5, Monday.AddDays(1)));
        Assert.False(await dau.WasActiveAsync(3, Monday.AddDays(1)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Marking_twice_reports_that_the_user_was_already_active(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var dau = new DailyActiveUsers(redis.GetDatabase(), TestConnection.UniqueKey("app"), TimeSpan.FromDays(1));

        Assert.False(await dau.MarkActiveAsync(42, Monday));
        Assert.True(await dau.MarkActiveAsync(42, Monday));
        Assert.Equal(1, await dau.CountAsync(Monday));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Every_day_is_an_and_and_any_day_is_an_or(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var dau = await SampleActivityAsync(redis.GetDatabase());

        Assert.Equal(2, await dau.CountActiveEveryDayAsync(Monday, Monday.AddDays(2)));    // users 1 and 2
        Assert.Equal(3, await dau.CountActiveEveryDayAsync(Monday, Monday.AddDays(1)));    // users 1, 2 and 5
        Assert.Equal(7, await dau.CountActiveAnyDayAsync(Monday, Monday.AddDays(2)));      // 1 2 3 5 8 13 21
        Assert.Equal(0, await dau.CountActiveEveryDayAsync(Monday, Monday.AddDays(3)));    // nobody on day 4
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task First_active_user_is_the_lowest_set_bit(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var dau = await SampleActivityAsync(redis.GetDatabase());

        Assert.Equal(1, await dau.FirstActiveUserAsync(Monday));
        Assert.Null(await dau.FirstActiveUserAsync(Monday.AddDays(10)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_day_with_a_high_user_id_takes_one_bit_per_id_below_it(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var name = TestConnection.UniqueKey("app");
        var dau = new DailyActiveUsers(db, name, TimeSpan.FromDays(1));

        await dau.MarkActiveAsync(10_000_000, Monday);

        Assert.Equal(1_250_001, await db.StringLengthAsync($"dau:{name}:{Monday:yyyy-MM-dd}"));
    }
}
