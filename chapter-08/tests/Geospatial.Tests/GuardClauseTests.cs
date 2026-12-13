namespace Geospatial.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Store_locator_rejects_a_blank_name(string name) =>
        Assert.Throws<ArgumentException>(() => new StoreLocator(null!, name));

    [Fact]
    public void Store_locator_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new StoreLocator(null!, "chain"));

    [Theory]
    [InlineData(-181, 45)]
    [InlineData(181, 45)]
    [InlineData(-75, 86)]
    [InlineData(-75, -86)]
    public async Task Positions_outside_what_Redis_accepts_are_rejected(double longitude, double latitude) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new StoreLocator(FakeDatabase(), "chain").NearestAsync(longitude, latitude, 5, 5));

    [Fact]
    public async Task A_store_with_a_bad_position_is_rejected_before_anything_is_added() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new StoreLocator(FakeDatabase(), "chain").AddAsync([new Store("ok", -75, 45), new Store("bad", 200, 45)]));

    [Fact]
    public async Task Radius_must_be_above_zero() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new StoreLocator(FakeDatabase(), "chain").NearestAsync(-75, 45, 0, 5));

    [Fact]
    public void Driver_tracker_rejects_a_max_age_of_zero() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DriverTracker(null!, "fleet", TimeSpan.Zero));

    [Fact]
    public async Task Driver_search_needs_a_count_above_zero() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new DriverTracker(FakeDatabase(), "fleet", TimeSpan.FromMinutes(1)).FindNearbyAsync(-75, 45, 5, 0, DateTimeOffset.UtcNow));

    // A database that is never called: the guards throw first. DispatchProxy gives one without a mocking library.
    private static StackExchange.Redis.IDatabase FakeDatabase() =>
        System.Reflection.DispatchProxy.Create<StackExchange.Redis.IDatabase, NeverCalled>();

    public class NeverCalled : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"{targetMethod?.Name} should not be called.");
    }
}
