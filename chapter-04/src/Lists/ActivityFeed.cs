using StackExchange.Redis;

namespace Lists;

/// <summary>
/// Keeps the latest N events per user, newest first. Each user's feed is one Redis list that
/// never grows past <c>maxItems</c>, so reading it is always cheap.
/// </summary>
public sealed class ActivityFeed
{
    private readonly IDatabase _db;
    private readonly int _maxItems;

    public ActivityFeed(IDatabase db, int maxItems)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _maxItems = maxItems;
    }

    /// <summary>Adds an event at the front of the feed and drops the oldest ones beyond the limit.</summary>
    public async Task AddAsync(string userId, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        var key = Key(userId);

        // LPUSH adds to the left (the front). LTRIM keeps only positions 0 to maxItems - 1, which are the newest.
        // The two commands go out together in one round trip. If the app stopped between them the feed
        // would be one item too long until the next add, which is harmless.
        var push = _db.ListLeftPushAsync(key, message);
        var trim = _db.ListTrimAsync(key, 0, _maxItems - 1);
        await Task.WhenAll(push, trim);
    }

    /// <summary>The newest events first. Asking for more than the feed holds returns what is there.</summary>
    public async Task<IReadOnlyList<string>> LatestAsync(string userId, int count)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var items = await _db.ListRangeAsync(Key(userId), 0, count - 1);
        return items.Select(item => item.ToString()).ToList();
    }

    public Task<long> CountAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return _db.ListLengthAsync(Key(userId));
    }

    private static string Key(string userId) => $"feed:{userId}";
}
