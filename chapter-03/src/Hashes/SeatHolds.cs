using StackExchange.Redis;

namespace Hashes;

/// <param name="Holder">The user holding the seat, or null if it is free.</param>
/// <param name="TimeLeft">How long the hold lasts, or null if the seat is free or the hold is permanent.</param>
public readonly record struct HoldStatus(string? Holder, TimeSpan? TimeLeft);

/// <summary>
/// Holds seats for a few minutes while a customer pays. Each seat is a field in one hash per event,
/// and each field has its own expiry, so every hold disappears on its own timer without a cleanup job.
/// </summary>
public sealed class SeatHolds(IDatabase db)
{
    /// <summary>
    /// Holds the seat for <paramref name="holdFor"/> if nobody else has it.
    /// Returns true for the first caller and false for everyone else.
    /// </summary>
    public async Task<bool> TryHoldAsync(string eventId, string seat, string userId, TimeSpan holdFor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(seat);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(holdFor, TimeSpan.Zero);

        var key = Key(eventId);

        // HSETNX claims the seat. HEXPIRE ... NX then puts a timer on that field only if it has none.
        // Both go out together. If the app crashes between them, the next call still adds the timer,
        // so a hold can never be left behind with no time limit.
        var claimed = db.HashSetAsync(key, seat, userId, When.NotExists);
        var timer = db.HashFieldExpireAsync(key, [seat], holdFor, ExpireWhen.HasNoExpiry);
        await Task.WhenAll(claimed, timer);

        return await claimed;
    }

    public async Task<HoldStatus> GetStatusAsync(string eventId, string seat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(seat);

        var key = Key(eventId);
        var holder = db.HashGetAsync(key, seat);
        var timeToLive = db.HashFieldGetTimeToLiveAsync(key, [seat]);
        await Task.WhenAll(holder, timeToLive);

        // HPTTL answers in milliseconds: -2 means the field does not exist, -1 means it has no expiry.
        var milliseconds = (await timeToLive)[0];
        return new HoldStatus(
            Holder: (await holder) is { HasValue: true } user ? user.ToString() : null,
            TimeLeft: milliseconds >= 0 ? TimeSpan.FromMilliseconds(milliseconds) : null);
    }

    /// <summary>Turns a hold into a permanent booking by removing its timer (HPERSIST).</summary>
    public async Task<bool> ConfirmAsync(string eventId, string seat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(seat);

        var results = await db.HashFieldPersistAsync(Key(eventId), [seat]);
        return results[0] == PersistResult.Success;
    }

    /// <summary>Every seat that is currently held or booked, with its user. Expired holds are not included.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ListAsync(string eventId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);

        var entries = await db.HashGetAllAsync(Key(eventId));
        return entries.ToDictionary(e => e.Name.ToString(), e => e.Value.ToString());
    }

    private static string Key(string eventId) => $"holds:{eventId}";
}
