using RedisTestSupport;

namespace Hashes.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class PatternTests(RedisServers servers)
{
    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task User_profile_round_trips_and_single_fields_can_change(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var store = new UserProfileStore(redis.GetDatabase());
        var id = TestConnection.UniqueKey("user");

        Assert.Null(await store.GetAsync(id));
        Assert.Null(await store.GetEmailAsync(id));

        await store.SaveAsync(id, "Taswar", "taswar@example.com", "free");
        Assert.Equal(1, await store.RecordLoginAsync(id));
        Assert.Equal(2, await store.RecordLoginAsync(id));
        await store.ChangePlanAsync(id, "pro");

        var profile = await store.GetAsync(id);
        Assert.NotNull(profile);
        Assert.Equal("Taswar", profile.Name);
        Assert.Equal("taswar@example.com", profile.Email);
        Assert.Equal("pro", profile.Plan);
        Assert.Equal(2, profile.LoginCount);
        Assert.Equal("taswar@example.com", await store.GetEmailAsync(id));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Saving_a_user_again_keeps_the_login_count_and_creation_time(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var store = new UserProfileStore(redis.GetDatabase());
        var id = TestConnection.UniqueKey("user");

        await store.SaveAsync(id, "Taswar", "taswar@example.com", "free");
        await store.RecordLoginAsync(id);
        var before = await store.GetAsync(id);

        // Creation time is stored in whole seconds, so wait long enough for it to differ if it were overwritten.
        await Task.Delay(TimeSpan.FromSeconds(1.1), TestContext.Current.CancellationToken);
        await store.SaveAsync(id, "Taswar B.", "taswar@example.com", "pro");
        var after = await store.GetAsync(id);

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equal("Taswar B.", after.Name);
        Assert.Equal(before.CreatedAt, after.CreatedAt);
        Assert.Equal(1, after.LoginCount);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Cart_adds_up_quantities_removes_products_and_has_an_idle_timeout(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var cart = new ShoppingCart(db, TimeSpan.FromHours(1));
        var id = TestConnection.UniqueKey("cart");

        Assert.Empty(await cart.GetAsync(id));

        Assert.Equal(1, await cart.AddAsync(id, "keyboard"));
        Assert.Equal(2, await cart.AddAsync(id, "mouse", 2));
        Assert.Equal(3, await cart.AddAsync(id, "mouse"));
        Assert.Equal(2, await cart.CountProductsAsync(id));

        Assert.True(await cart.RemoveAsync(id, "keyboard"));
        Assert.False(await cart.RemoveAsync(id, "keyboard"));

        var contents = await cart.GetAsync(id);
        Assert.Equal(new Dictionary<string, long> { ["mouse"] = 3 }, contents);

        var timeLeft = await db.KeyTimeToLiveAsync($"cart:{id}");
        Assert.NotNull(timeLeft);
        Assert.InRange(timeLeft.Value, TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Only_the_first_caller_gets_a_seat_and_the_hold_has_a_timer(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var holds = new SeatHolds(redis.GetDatabase());
        var show = TestConnection.UniqueKey("show");

        Assert.True(await holds.TryHoldAsync(show, "A1", "ana", TimeSpan.FromMinutes(10)));
        Assert.False(await holds.TryHoldAsync(show, "A1", "ben", TimeSpan.FromMinutes(10)));

        var status = await holds.GetStatusAsync(show, "A1");
        Assert.Equal("ana", status.Holder);
        Assert.NotNull(status.TimeLeft);
        Assert.InRange(status.TimeLeft.Value, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));

        var free = await holds.GetStatusAsync(show, "A2");
        Assert.Null(free.Holder);
        Assert.Null(free.TimeLeft);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_hold_frees_the_seat_when_its_timer_ends(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var holds = new SeatHolds(redis.GetDatabase());
        var show = TestConnection.UniqueKey("show");

        Assert.True(await holds.TryHoldAsync(show, "A1", "ana", TimeSpan.FromSeconds(1)));
        Assert.True(await holds.TryHoldAsync(show, "A2", "ana", TimeSpan.FromHours(1)));

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);

        var seats = await holds.ListAsync(show);
        Assert.Equal(new Dictionary<string, string> { ["A2"] = "ana" }, seats);
        Assert.True(await holds.TryHoldAsync(show, "A1", "ben", TimeSpan.FromMinutes(10)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_confirmed_seat_has_no_timer_and_stays_booked(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var holds = new SeatHolds(redis.GetDatabase());
        var show = TestConnection.UniqueKey("show");

        Assert.False(await holds.ConfirmAsync(show, "A1"));
        await holds.TryHoldAsync(show, "A1", "ana", TimeSpan.FromSeconds(1));

        Assert.True(await holds.ConfirmAsync(show, "A1"));
        Assert.Null((await holds.GetStatusAsync(show, "A1")).TimeLeft);

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);

        Assert.Equal("ana", (await holds.GetStatusAsync(show, "A1")).Holder);
        Assert.False(await holds.TryHoldAsync(show, "A1", "ben", TimeSpan.FromMinutes(10)));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Flash_messages_can_be_read_only_once(string server)
    {
        // HSETEX and HGETDEL exist in Redis 8 and Valkey 9, but not in Garnet 2.x.
        // If a newer Garnet adds them, remove this line and the test will cover Garnet too.
        Assert.SkipWhen(server == "garnet", "Garnet 2.x does not support HSETEX or HGETDEL.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var flash = new FlashMessages(redis.GetDatabase());
        var session = TestConnection.UniqueKey("session");

        Assert.Null(await flash.TakeAsync(session, "saved"));

        await flash.SetAsync(session, "saved", "Profile saved", TimeSpan.FromMinutes(1));

        Assert.Equal("Profile saved", await flash.TakeAsync(session, "saved"));
        Assert.Null(await flash.TakeAsync(session, "saved"));
    }
}
