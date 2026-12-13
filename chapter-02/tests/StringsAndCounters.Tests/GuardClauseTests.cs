namespace StringsAndCounters.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Rate_limiter_rejects_a_limit_below_one(int limit) =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new FixedWindowRateLimiter(null!, limit, TimeSpan.FromSeconds(1)));

    [Fact]
    public void Rate_limiter_rejects_an_empty_window() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new FixedWindowRateLimiter(null!, 5, TimeSpan.Zero));

    [Fact]
    public async Task Json_cache_rejects_a_zero_time_to_live() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => new JsonCache(null!).GetOrCreateAsync("key", () => Task.FromResult(1), TimeSpan.Zero));

    [Fact]
    public async Task Page_view_counter_rejects_a_blank_page() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new PageViewCounter(null!).HitAsync(" "));

    [Fact]
    public async Task Idempotency_guard_rejects_a_negative_time_to_live() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => new IdempotencyGuard(null!).TryClaimAsync("id", TimeSpan.FromSeconds(-1)));
}
