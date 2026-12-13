using StackExchange.Redis;

namespace HyperLogLogAndBitmaps;

/// <summary>
/// Estimates unique visitors per page per day with HyperLogLog. Each day is one key of at most 12 KB,
/// however many visitors there are, and the count is off by about 1% on average.
/// Compare Chapter 5's <c>UniqueVisitors</c>, which is exact but stores every visitor id.
/// </summary>
public sealed class VisitorEstimator
{
    private readonly IDatabase _db;
    private readonly TimeSpan _retention;

    public VisitorEstimator(IDatabase db, TimeSpan retention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _retention = retention;
    }

    /// <summary>
    /// Records a visit. Returns true if the estimate changed, which almost always means a new visitor.
    /// HyperLogLog can't tell you for sure whether it has seen a value before: use a set for that.
    /// </summary>
    public async Task<bool> RecordAsync(string page, string visitorId, DateOnly day)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(visitorId);

        var key = Key(page, day);

        // PFADD and EXPIRE NX in one round trip, as in Chapter 5.
        var add = _db.HyperLogLogAddAsync(key, visitorId);
        var expire = _db.KeyExpireAsync(key, _retention, ExpireWhen.HasNoExpiry);
        await Task.WhenAll(add, expire);
        return add.Result;
    }

    /// <summary>Records many visits in one command, for example a batch read from a log.</summary>
    public async Task RecordManyAsync(string page, IReadOnlyCollection<string> visitorIds, DateOnly day)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentNullException.ThrowIfNull(visitorIds);
        if (visitorIds.Count == 0)
        {
            return;
        }

        var key = Key(page, day);
        var add = _db.HyperLogLogAddAsync(key, visitorIds.Select(v => (RedisValue)v).ToArray());
        var expire = _db.KeyExpireAsync(key, _retention, ExpireWhen.HasNoExpiry);
        await Task.WhenAll(add, expire);
    }

    /// <summary>Estimated unique visitors on one day (PFCOUNT).</summary>
    public Task<long> CountAsync(string page, DateOnly day)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);

        return _db.HyperLogLogLengthAsync(Key(page, day));
    }

    /// <summary>
    /// Estimated unique visitors over a range of days. PFCOUNT with several keys merges them on the fly,
    /// so a visitor who came every day counts once, and nothing is stored. Compare Chapter 5, which needed
    /// a temporary key for the same question.
    /// </summary>
    public Task<long> CountAcrossAsync(string page, DateOnly from, DateOnly to)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);

        return _db.HyperLogLogLengthAsync(DayKeys(page, from, to));
    }

    /// <summary>
    /// Merges a range of days into one stored key (PFMERGE), for example a month you'll ask about often.
    /// Returns the name of the merged key.
    /// </summary>
    public async Task<string> RollUpAsync(string page, DateOnly from, DateOnly to, string periodName, TimeSpan keepFor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(periodName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(keepFor, TimeSpan.Zero);

        var key = $"hll:visitors:{page}:{periodName}";
        var merge = _db.HyperLogLogMergeAsync(key, DayKeys(page, from, to));
        var expire = _db.KeyExpireAsync(key, keepFor);
        await Task.WhenAll(merge, expire);
        return key;
    }

    private static RedisKey[] DayKeys(string page, DateOnly from, DateOnly to) =>
        Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .Select(offset => (RedisKey)Key(page, from.AddDays(offset)))
            .ToArray();

    private static string Key(string page, DateOnly day) => $"hll:visitors:{page}:{day:yyyy-MM-dd}";
}
