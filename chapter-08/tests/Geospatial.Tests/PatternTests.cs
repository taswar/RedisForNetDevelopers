using RedisTestSupport;
using StackExchange.Redis;

namespace Geospatial.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    private static readonly Store Hill = OttawaSampleData.ParliamentHill;
    private static readonly DateTimeOffset Now = new(2027, 1, 4, 18, 0, 0, TimeSpan.Zero);

    // --- StoreLocator --------------------------------------------------------

    private static async Task<StoreLocator> SampleLocatorAsync(IDatabase db)
    {
        var locator = new StoreLocator(db, TestConnection.UniqueKey("chain"));
        await locator.AddAsync(OttawaSampleData.Stores);
        return locator;
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Nearest_stores_come_first_and_respect_the_radius_and_count(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var locator = await SampleLocatorAsync(redis.GetDatabase());

        var nearest = await locator.NearestAsync(Hill.Longitude, Hill.Latitude, radiusKm: 10, count: 3);

        Assert.Equal(["centretown", "byward-market", "hull"], nearest.Select(s => s.Id));
        Assert.True(nearest.Zip(nearest.Skip(1)).All(pair => pair.First.DistanceKm <= pair.Second.DistanceKm));
        Assert.Equal(8, (await locator.NearestAsync(Hill.Longitude, Hill.Latitude, 50, 100)).Count);
        Assert.Empty(await locator.NearestAsync(0, 0, 10, 5));   // nothing near null island
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Near_a_store_leaves_the_store_itself_out(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var locator = await SampleLocatorAsync(redis.GetDatabase());

        var alternatives = await locator.NearStoreAsync("the-glebe", radiusKm: 5, count: 2);

        Assert.Equal(2, alternatives.Count);
        Assert.DoesNotContain(alternatives, s => s.Id == "the-glebe");
        Assert.Equal("centretown", alternatives[0].Id);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Distance_position_and_remove(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var locator = await SampleLocatorAsync(redis.GetDatabase());

        Assert.InRange((await locator.DistanceKmAsync("byward-market", "kanata"))!.Value, 20.5, 21.5);
        Assert.Equal(-75.9, (await locator.PositionOfAsync("kanata"))!.Value.Longitude, 0.00001);

        Assert.True(await locator.RemoveAsync("kanata"));
        Assert.False(await locator.RemoveAsync("kanata"));
        Assert.Null(await locator.DistanceKmAsync("byward-market", "kanata"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_box_finds_what_a_map_would_show(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var locator = await SampleLocatorAsync(redis.GetDatabase());

        var onMap = await locator.WithinBoxAsync(Hill.Longitude, Hill.Latitude, widthKm: 4, heightKm: 4);

        Assert.Equal(["byward-market", "centretown", "hull"], onMap.Select(s => s.Id).Order());
    }

    // --- DriverTracker -------------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Nearby_drivers_skip_the_ones_that_stopped_reporting(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tracker = new DriverTracker(redis.GetDatabase(), TestConnection.UniqueKey("fleet"), TimeSpan.FromMinutes(2));
        await tracker.UpdateAsync("near-but-stale", -75.7010, 45.4240, Now.AddMinutes(-10));
        await tracker.UpdateAsync("close", -75.6950, 45.4260, Now.AddSeconds(-10));
        await tracker.UpdateAsync("further", -75.7100, 45.4200, Now.AddSeconds(-30));
        await tracker.UpdateAsync("far-away", -75.9000, 45.3100, Now);

        var drivers = await tracker.FindNearbyAsync(Hill.Longitude, Hill.Latitude, radiusKm: 5, count: 5, Now);

        Assert.Equal(["close", "further"], drivers.Select(d => d.DriverId));
        Assert.Equal(["close"], (await tracker.FindNearbyAsync(Hill.Longitude, Hill.Latitude, 5, 1, Now)).Select(d => d.DriverId));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task An_update_moves_the_driver_and_refreshes_their_time(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tracker = new DriverTracker(redis.GetDatabase(), TestConnection.UniqueKey("fleet"), TimeSpan.FromMinutes(2));
        await tracker.UpdateAsync("driver", -75.9000, 45.3100, Now.AddMinutes(-10));

        Assert.Empty(await tracker.FindNearbyAsync(Hill.Longitude, Hill.Latitude, 5, 5, Now));

        await tracker.UpdateAsync("driver", -75.7012, 45.4238, Now);

        var found = Assert.Single(await tracker.FindNearbyAsync(Hill.Longitude, Hill.Latitude, 5, 5, Now));
        Assert.InRange(found.DistanceKm, 0, 0.1);
        Assert.Equal(1, await tracker.CountAsync());
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Stale_drivers_are_removed_from_both_sets(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var name = TestConnection.UniqueKey("fleet");
        var tracker = new DriverTracker(db, name, TimeSpan.FromMinutes(2));
        await tracker.UpdateAsync("stale-1", -75.70, 45.42, Now.AddMinutes(-5));
        await tracker.UpdateAsync("stale-2", -75.70, 45.42, Now.AddMinutes(-3));
        await tracker.UpdateAsync("fresh", -75.70, 45.42, Now.AddSeconds(-1));

        Assert.Equal(2, await tracker.RemoveStaleAsync(Now));
        Assert.Equal(0, await tracker.RemoveStaleAsync(Now));

        Assert.Equal(1, await tracker.CountAsync());
        Assert.Equal(1, await db.SortedSetLengthAsync($"drivers:{name}:last-seen"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_driver_who_goes_offline_is_gone_at_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var tracker = new DriverTracker(redis.GetDatabase(), TestConnection.UniqueKey("fleet"), TimeSpan.FromMinutes(2));
        await tracker.UpdateAsync("driver", -75.70, 45.42, Now);

        Assert.True(await tracker.GoOfflineAsync("driver"));
        Assert.False(await tracker.GoOfflineAsync("driver"));
        Assert.Empty(await tracker.FindNearbyAsync(Hill.Longitude, Hill.Latitude, 5, 5, Now));
    }
}
