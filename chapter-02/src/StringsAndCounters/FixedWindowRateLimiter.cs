using StackExchange.Redis;

namespace StringsAndCounters;

/// <param name="Allowed">Whether this request is within the limit.</param>
/// <param name="Count">How many requests the client has made in the current window, including this one.</param>
/// <param name="Remaining">How many more requests the client can make in the current window.</param>
public readonly record struct RateLimitResult(bool Allowed, long Count, long Remaining);

/// <summary>
/// Allows each client <c>limit</c> requests per <c>window</c>. The window starts at the client's
/// first request and the counter disappears on its own when the window ends.
/// </summary>
public sealed class FixedWindowRateLimiter
{
    private readonly IDatabase _db;
    private readonly int _limit;
    private readonly TimeSpan _window;

    public FixedWindowRateLimiter(IDatabase db, int limit, TimeSpan window)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _limit = limit;
        _window = window;
    }

    public async Task<RateLimitResult> TryAcquireAsync(string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

        var key = $"ratelimit:{clientId}";

        // Both commands go out together. EXPIRE ... NX sets the expiry only when the key has none,
        // so the counter can never be left behind without a time limit, even if the app
        // crashes between the two commands or a later request arrives first.
        var increment = _db.StringIncrementAsync(key);
        var expire = _db.KeyExpireAsync(key, _window, ExpireWhen.HasNoExpiry);
        await Task.WhenAll(increment, expire);

        var count = await increment;
        return new RateLimitResult(count <= _limit, count, Math.Max(0, _limit - count));
    }
}
