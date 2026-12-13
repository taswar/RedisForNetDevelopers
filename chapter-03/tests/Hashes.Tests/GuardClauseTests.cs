namespace Hashes.Tests;

// These tests need no Redis server: they check that bad arguments are rejected before any command is sent.
public class GuardClauseTests
{
    [Fact]
    public void Shopping_cart_rejects_an_idle_timeout_of_zero() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShoppingCart(null!, TimeSpan.Zero));

    [Fact]
    public async Task Seat_holds_reject_a_hold_time_of_zero() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => new SeatHolds(null!).TryHoldAsync("show", "A1", "ana", TimeSpan.Zero));

    [Fact]
    public async Task Seat_holds_reject_a_blank_seat() =>
        await Assert.ThrowsAsync<ArgumentException>(
            () => new SeatHolds(null!).TryHoldAsync("show", " ", "ana", TimeSpan.FromMinutes(1)));

    [Fact]
    public async Task User_profile_store_rejects_a_blank_user_id() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new UserProfileStore(null!).GetAsync(""));

    [Fact]
    public async Task Flash_messages_reject_a_negative_time_to_live() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => new FlashMessages(null!).SetAsync("session", "saved", "Saved", TimeSpan.FromSeconds(-1)));
}
