using RedisTestSupport;
using StackExchange.Redis;

namespace Geospatial.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class GeoCommandTests(RedisServers servers)
{
    private static readonly Store Hill = OttawaSampleData.ParliamentHill;

    private static async Task<(IDatabase Db, string Key)> SampleAsync(ConnectionMultiplexer redis)
    {
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:geo");
        await db.GeoAddAsync(key, OttawaSampleData.Stores.Select(s => new GeoEntry(s.Longitude, s.Latitude, s.Id)).ToArray());
        return (db, key);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Positions_come_back_close_to_what_was_stored(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        var position = await db.GeoPositionAsync(key, "byward-market");

        // Positions are stored as a 52-bit geohash, so they come back off by well under a metre.
        Assert.NotNull(position);
        Assert.Equal(-75.6920, position.Value.Longitude, 0.00001);
        Assert.Equal(45.4289, position.Value.Latitude, 0.00001);
        Assert.Null(await db.GeoPositionAsync(key, "nowhere"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Distance_matches_the_haversine_formula_in_every_unit(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);
        var expectedKm = Haversine.Km(-75.6920, 45.4289, -75.9000, 45.3090);

        AssertClose(expectedKm, await db.GeoDistanceAsync(key, "byward-market", "kanata", GeoUnit.Kilometers));
        AssertClose(expectedKm * 1000, await db.GeoDistanceAsync(key, "byward-market", "kanata", GeoUnit.Meters));
        AssertClose(expectedKm / 1.609344, await db.GeoDistanceAsync(key, "byward-market", "kanata", GeoUnit.Miles));
        Assert.Null(await db.GeoDistanceAsync(key, "byward-market", "nowhere"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Search_by_radius_returns_members_nearest_first_with_distances(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        var results = await db.GeoSearchAsync(key, Hill.Longitude, Hill.Latitude, new GeoSearchCircle(3, GeoUnit.Kilometers),
            order: Order.Ascending, options: GeoRadiusOptions.WithDistance);

        Assert.Equal(["centretown", "byward-market", "hull", "the-glebe"], results.Select(r => r.Member.ToString()));
        AssertClose(Haversine.Km(Hill.Longitude, Hill.Latitude, -75.6980, 45.4160), results[0].Distance);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Search_with_count_returns_the_closest_and_can_start_from_a_member(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        var closest = await db.GeoSearchAsync(key, Hill.Longitude, Hill.Latitude, new GeoSearchCircle(100, GeoUnit.Kilometers), count: 2, order: Order.Ascending);
        var fromMember = await db.GeoSearchAsync(key, "kanata", new GeoSearchCircle(100, GeoUnit.Kilometers), count: 2, order: Order.Ascending);

        Assert.Equal(["centretown", "byward-market"], closest.Select(r => r.Member.ToString()));
        Assert.Equal(["kanata", "barrhaven"], fromMember.Select(r => r.Member.ToString()));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Search_by_box_uses_width_east_west_and_height_north_south(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        // A box 30 km wide and 10 km tall reaches Westboro (4 km west, 3.5 km south) but not Barrhaven (17 km south)
        // or Orleans (14 km east, but 5.2 km north).
        var results = await db.GeoSearchAsync(key, Hill.Longitude, Hill.Latitude, new GeoSearchBox(height: 10, width: 30, GeoUnit.Kilometers), order: Order.Ascending);

        var names = results.Select(r => r.Member.ToString()).ToArray();
        Assert.Contains("westboro", names);
        Assert.DoesNotContain("barrhaven", names);
        Assert.DoesNotContain("orleans", names);
        Assert.DoesNotContain("kanata", names);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Search_and_store_writes_the_distances_as_scores(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);
        var destination = TestConnection.UniqueKey("test:near");

        var stored = await db.GeoSearchAndStoreAsync(key, destination, Hill.Longitude, Hill.Latitude,
            new GeoSearchCircle(3, GeoUnit.Kilometers), order: Order.Ascending, storeDistances: true);

        Assert.Equal(4, stored);
        var entries = await db.SortedSetRangeByRankWithScoresAsync(destination);
        Assert.Equal("centretown", entries[0].Element);
        AssertClose(Haversine.Km(Hill.Longitude, Hill.Latitude, -75.6980, 45.4160), entries[0].Score);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_geo_set_is_a_sorted_set(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.Equal(RedisType.SortedSet, await db.KeyTypeAsync(key));
        Assert.Equal(8, await db.SortedSetLengthAsync(key));
        Assert.True(await db.SortedSetRemoveAsync(key, "kanata"));
        Assert.Null(await db.GeoPositionAsync(key, "kanata"));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Adding_again_moves_the_member(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var (db, key) = await SampleAsync(redis);

        Assert.False(await db.GeoAddAsync(key, -75.7000, 45.4230, "byward-market"));   // not new, but moved

        var results = await db.GeoSearchAsync(key, Hill.Longitude, Hill.Latitude, new GeoSearchCircle(0.5, GeoUnit.Kilometers));
        Assert.Equal(["byward-market"], results.Select(r => r.Member.ToString()));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Positions_outside_the_valid_range_are_rejected(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();

        await Assert.ThrowsAsync<RedisServerException>(() => db.GeoAddAsync(TestConnection.UniqueKey("test:geo"), 200, 100, "nowhere"));
    }

    // Garnet's distances differ from Redis and Valkey in the fourth significant digit, so compare within 0.5%.
    private static void AssertClose(double expected, double? actual)
    {
        Assert.NotNull(actual);
        Assert.InRange(actual.Value, expected * 0.995, expected * 1.005);
    }
}

internal static class Haversine
{
    // The earth radius Redis uses for its distance calculations, in kilometres.
    private const double EarthRadiusKm = 6372.797560856;

    public static double Km(double lon1, double lat1, double lon2, double lat2)
    {
        static double Rad(double degrees) => degrees * Math.PI / 180;

        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Sqrt(a));
    }
}
