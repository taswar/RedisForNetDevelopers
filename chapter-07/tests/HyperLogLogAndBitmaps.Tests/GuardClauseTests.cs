namespace HyperLogLogAndBitmaps.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Fact]
    public void Visitor_estimator_rejects_a_retention_of_zero() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new VisitorEstimator(null!, TimeSpan.Zero));

    [Fact]
    public void Visitor_estimator_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new VisitorEstimator(null!, TimeSpan.FromDays(1)));

    [Fact]
    public async Task Visitor_range_must_not_end_before_it_starts() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new VisitorEstimator(FakeDatabase(), TimeSpan.FromDays(1)).CountAcrossAsync("home", new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 4)));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Daily_active_users_rejects_a_blank_name(string name) =>
        Assert.Throws<ArgumentException>(() => new DailyActiveUsers(null!, name, TimeSpan.FromDays(1)));

    [Theory]
    [InlineData(-1)]
    [InlineData(4_294_967_296)]
    public async Task User_ids_must_fit_in_a_bitmap(long userId) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new DailyActiveUsers(FakeDatabase(), "app", TimeSpan.FromDays(1)).MarkActiveAsync(userId, new DateOnly(2027, 1, 4)));

    // A database that is never called: the guards throw first. DispatchProxy gives one without a mocking library.
    private static StackExchange.Redis.IDatabase FakeDatabase() =>
        System.Reflection.DispatchProxy.Create<StackExchange.Redis.IDatabase, NeverCalled>();

    public class NeverCalled : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"{targetMethod?.Name} should not be called.");
    }
}
