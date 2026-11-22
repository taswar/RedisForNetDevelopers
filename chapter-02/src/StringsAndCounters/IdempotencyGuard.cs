using StackExchange.Redis;

namespace StringsAndCounters;

/// <summary>
/// Lets only the first caller through for a given key, for example to process a webhook
/// once even if the sender delivers it twice. Uses SET ... NX with an expiry.
/// </summary>
public sealed class IdempotencyGuard(IDatabase db)
{
    /// <summary>
    /// Returns true for the first caller and false for everyone else until the key expires.
    /// </summary>
    public Task<bool> TryClaimAsync(string key, TimeSpan timeToLive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);

        return db.StringSetAsync($"claim:{key}", "1", timeToLive, When.NotExists);
    }
}
