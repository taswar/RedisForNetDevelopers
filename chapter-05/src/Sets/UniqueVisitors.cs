using StackExchange.Redis;

namespace Sets;

/// <summary>
/// Counts unique visitors per page per day, exactly. Each day is one set of visitor ids, so a visitor who
/// comes back ten times is still one member. The sets expire after the retention period on their own.
/// For very large sites, chapter 7 swaps the sets for HyperLogLog: about 12 KB per key, with a small error.
/// </summary>
public sealed class UniqueVisitors
{
    private readonly IDatabase _db;
    private readonly TimeSpan _retention;

    public UniqueVisitors(IDatabase db, TimeSpan retention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _retention = retention;
    }

    /// <summary>Records a visit. Returns true for the visitor's first visit to the page that day.</summary>
    public async Task<bool> RecordAsync(string page, string visitorId, DateOnly day)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(visitorId);

        var key = Key(page, day);

        // SADD returns true only if the visitor was not in the set yet. The expiry is set once, when the
        // day's set gets its first member (EXPIRE NX), and later visits leave it alone. Both commands go
        // out in one round trip.
        var add = _db.SetAddAsync(key, visitorId);
        var expire = _db.KeyExpireAsync(key, _retention, ExpireWhen.HasNoExpiry);
        await Task.WhenAll(add, expire);
        return add.Result;
    }

    /// <summary>Unique visitors on one day (SCARD).</summary>
    public Task<long> CountAsync(string page, DateOnly day)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);

        return _db.SetLengthAsync(Key(page, day));
    }

    /// <summary>
    /// Unique visitors over a range of days. Someone who came on Monday and Tuesday counts once, so this is
    /// the size of the union of the daily sets, not the sum of the daily counts.
    /// </summary>
    public async Task<long> CountAcrossAsync(string page, DateOnly from, DateOnly to)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);

        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .Select(offset => (RedisKey)Key(page, from.AddDays(offset)))
            .ToArray();

        // SUNIONSTORE builds the union inside Redis and returns its size, so the visitor ids never travel
        // to the app. The temporary key is deleted in the same round trip. On Redis 8.10 and later,
        // SUNIONCARD gives the size without storing anything (see the chapter text).
        var temp = $"visitors:{page}:tmp:{Guid.NewGuid():N}";
        var union = _db.SetCombineAndStoreAsync(SetOperation.Union, temp, days);
        var delete = _db.KeyDeleteAsync(temp);
        await Task.WhenAll(union, delete);
        return union.Result;
    }

    /// <summary>Visitors who came on both days (SINTERCARD).</summary>
    public Task<long> ReturningAsync(string page, DateOnly firstDay, DateOnly secondDay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);

        return _db.SetIntersectionLengthAsync([Key(page, firstDay), Key(page, secondDay)]);
    }

    private static string Key(string page, DateOnly day) => $"visitors:{page}:{day:yyyy-MM-dd}";
}
