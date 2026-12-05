namespace Lists.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Activity_feed_rejects_a_limit_below_one(int maxItems) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActivityFeed(null!, maxItems));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Reliable_queue_rejects_a_blank_name(string name) =>
        Assert.Throws<ArgumentException>(() => new ReliableQueue(null!, name));

    [Fact]
    public void Reliable_queue_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new ReliableQueue(null!, "orders"));
}
