namespace Sets.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Tag_index_rejects_a_blank_name(string name) =>
        Assert.Throws<ArgumentException>(() => new TagIndex(null!, name));

    [Fact]
    public void Tag_index_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new TagIndex(null!, "posts"));

    [Fact]
    public async Task Tag_index_rejects_an_empty_tag_list() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new TagIndex(FakeDatabase(), "posts").ItemsWithAllAsync());

    [Fact]
    public async Task Tag_index_rejects_a_blank_tag() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new TagIndex(FakeDatabase(), "posts").TagAsync("post-1", "redis", " "));

    [Fact]
    public async Task Tag_count_rejects_a_negative_limit() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new TagIndex(FakeDatabase(), "posts").CountWithAllAsync(["redis"], -1));

    [Fact]
    public void Unique_visitors_rejects_a_retention_of_zero() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniqueVisitors(null!, TimeSpan.Zero));

    [Fact]
    public async Task Unique_visitors_rejects_a_range_that_ends_before_it_starts() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new UniqueVisitors(FakeDatabase(), TimeSpan.FromDays(1)).CountAcrossAsync("home", new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 4)));

    [Fact]
    public void Friend_graph_needs_a_database() =>
        Assert.Throws<ArgumentNullException>(() => new FriendGraph(null!, "people"));

    [Fact]
    public async Task A_user_cannot_befriend_themselves() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new FriendGraph(FakeDatabase(), "people").AddFriendshipAsync("ana", "ana"));

    [Fact]
    public async Task Suggestions_need_a_max_above_zero() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new FriendGraph(FakeDatabase(), "people").SuggestAsync("ana", 0));

    // A database that is never called: the guards throw first. DispatchProxy gives one without a mocking library.
    private static StackExchange.Redis.IDatabase FakeDatabase() =>
        System.Reflection.DispatchProxy.Create<StackExchange.Redis.IDatabase, NeverCalled>();

    public class NeverCalled : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"{targetMethod?.Name} should not be called.");
    }
}
