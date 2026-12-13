namespace SortedSets.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Leaderboard_rejects_a_blank_name(string name) =>
        Assert.Throws<ArgumentException>(() => new Leaderboard(null!, name));

    [Fact]
    public void Leaderboard_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new Leaderboard(null!, "weekly"));

    [Fact]
    public async Task Top_needs_a_count_above_zero() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new Leaderboard(FakeDatabase(), "weekly").TopAsync(0));

    [Fact]
    public async Task Around_rejects_negative_neighbours() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new Leaderboard(FakeDatabase(), "weekly").AroundAsync("ana", -1));

    [Fact]
    public async Task Combine_needs_at_least_one_source() =>
        await Assert.ThrowsAsync<ArgumentException>(() => Leaderboard.CombineAsync(FakeDatabase(), "month", [], TimeSpan.FromDays(1)));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Recently_viewed_rejects_a_limit_below_one(int maxItems) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecentlyViewed(null!, maxItems, TimeSpan.FromDays(1)));

    [Fact]
    public void Recently_viewed_rejects_a_keep_time_of_zero() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecentlyViewed(null!, 10, TimeSpan.Zero));

    [Fact]
    public void Delayed_jobs_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new DelayedJobs(null!, "emails"));

    [Fact]
    public async Task Claim_needs_a_max_above_zero() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new DelayedJobs(FakeDatabase(), "emails").ClaimDueAsync(DateTimeOffset.UtcNow, 0));

    // A database that is never called: the guards throw first. DispatchProxy gives one without a mocking library.
    private static StackExchange.Redis.IDatabase FakeDatabase() =>
        System.Reflection.DispatchProxy.Create<StackExchange.Redis.IDatabase, NeverCalled>();

    public class NeverCalled : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"{targetMethod?.Name} should not be called.");
    }
}
