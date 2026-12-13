using StackExchange.Redis;

namespace SortedSets;

/// <summary>
/// The last N items a user looked at, newest first, each item once. The score is the time of the view,
/// so viewing an item again moves it to the top instead of adding a second copy, which a list
/// (Chapter 4) can't do without searching itself first.
/// </summary>
public sealed class RecentlyViewed
{
    private readonly IDatabase _db;
    private readonly int _maxItems;
    private readonly TimeSpan _keepFor;

    public RecentlyViewed(IDatabase db, int maxItems, TimeSpan keepFor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(keepFor, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _maxItems = maxItems;
        _keepFor = keepFor;
    }

    public async Task ViewAsync(string userId, string itemId, DateTimeOffset viewedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);

        var key = Key(userId);

        // Three commands in one round trip:
        // ZADD sets the item's score to the view time, adding it or moving it.
        // ZREMRANGEBYRANK removes everything below the newest maxItems (rank 0 is the oldest).
        // EXPIRE drops the whole history if the user doesn't come back. Each view pushes it out again.
        var add = _db.SortedSetAddAsync(key, itemId, viewedAt.ToUnixTimeMilliseconds());
        var trim = _db.SortedSetRemoveRangeByRankAsync(key, 0, -(_maxItems + 1));
        var expire = _db.KeyExpireAsync(key, _keepFor);
        await Task.WhenAll(add, trim, expire);
    }

    /// <summary>The newest items first.</summary>
    public async Task<IReadOnlyList<string>> LatestAsync(string userId, int count)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var items = await _db.SortedSetRangeByRankAsync(Key(userId), 0, count - 1, Order.Descending);
        return items.Select(i => i.ToString()).ToList();
    }

    /// <summary>Items viewed at or after a point in time, newest first (ZRANGE BYSCORE REV).</summary>
    public async Task<IReadOnlyList<string>> ViewedSinceAsync(string userId, DateTimeOffset since)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var items = await _db.SortedSetRangeByScoreAsync(
            Key(userId), since.ToUnixTimeMilliseconds(), double.PositiveInfinity, order: Order.Descending);
        return items.Select(i => i.ToString()).ToList();
    }

    private static string Key(string userId) => $"viewed:{userId}";
}
