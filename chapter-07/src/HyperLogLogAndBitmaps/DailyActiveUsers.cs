using StackExchange.Redis;

namespace HyperLogLogAndBitmaps;

/// <summary>
/// Tracks which users were active on which day with one bitmap per day: bit N is user N.
/// A day for ten million users is about 1.2 MB, and counting, "active every day" and "active on any day"
/// are bit operations inside Redis. User ids must be whole numbers from 0 up, with no big gaps.
/// </summary>
public sealed class DailyActiveUsers
{
    /// <summary>The largest bit offset Redis accepts is 2^32 - 1, so that's the largest user id.</summary>
    public const long MaxUserId = uint.MaxValue;

    private readonly IDatabase _db;
    private readonly string _name;
    private readonly TimeSpan _retention;

    public DailyActiveUsers(IDatabase db, string name, TimeSpan retention)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _name = name;
        _retention = retention;
    }

    /// <summary>Marks a user active on a day. Returns true if they were already marked.</summary>
    public async Task<bool> MarkActiveAsync(long userId, DateOnly day)
    {
        CheckUserId(userId);

        var key = Key(day);

        // SETBIT returns the bit's old value. EXPIRE NX sets the day's expiry once, as in Chapter 5.
        var set = _db.StringSetBitAsync(key, userId, true);
        var expire = _db.KeyExpireAsync(key, _retention, ExpireWhen.HasNoExpiry);
        await Task.WhenAll(set, expire);
        return set.Result;
    }

    public Task<bool> WasActiveAsync(long userId, DateOnly day)
    {
        CheckUserId(userId);

        return _db.StringGetBitAsync(Key(day), userId);
    }

    /// <summary>How many users were active on a day (BITCOUNT).</summary>
    public Task<long> CountAsync(DateOnly day) => _db.StringBitCountAsync(Key(day));

    /// <summary>Users active on every day in the range: a bitwise AND of the days.</summary>
    public async Task<long> CountActiveEveryDayAsync(DateOnly from, DateOnly to)
    {
        var keys = DayKeys(from, to);

        // A day with no key means nobody was active, so nobody was active every day. Redis and Valkey
        // treat a missing key in BITOP AND as all zeros and get 0 anyway, but Garnet 2.2 skips missing
        // keys and would count the other days. Checking EXISTS in the same round trip gives the right
        // answer everywhere.
        var existing = _db.KeyExistsAsync(keys);
        var count = CombineAndCountAsync(Bitwise.And, keys);
        await Task.WhenAll(existing, count);
        return existing.Result < keys.Length ? 0 : count.Result;
    }

    /// <summary>Users active on at least one day in the range: a bitwise OR, for example weekly actives.</summary>
    public Task<long> CountActiveAnyDayAsync(DateOnly from, DateOnly to) =>
        CombineAndCountAsync(Bitwise.Or, DayKeys(from, to));

    /// <summary>The lowest user id active on a day, or null if nobody was (BITPOS).</summary>
    public async Task<long?> FirstActiveUserAsync(DateOnly day)
    {
        var position = await _db.StringBitPositionAsync(Key(day), true);
        return position < 0 ? null : position;
    }

    // BITOP writes its result to a key, so use a temporary one: BITOP, BITCOUNT and DEL go out in one
    // round trip and Redis runs them in order.
    private async Task<long> CombineAndCountAsync(Bitwise operation, RedisKey[] keys)
    {
        var temp = $"dau:{_name}:tmp:{Guid.NewGuid():N}";
        var combine = _db.StringBitOperationAsync(operation, temp, keys);
        var count = _db.StringBitCountAsync(temp);
        var delete = _db.KeyDeleteAsync(temp);
        await Task.WhenAll(combine, count, delete);
        return count.Result;
    }

    private RedisKey[] DayKeys(DateOnly from, DateOnly to)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);

        return Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .Select(offset => (RedisKey)Key(from.AddDays(offset)))
            .ToArray();
    }

    private static void CheckUserId(long userId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(userId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(userId, MaxUserId);
    }

    private string Key(DateOnly day) => $"dau:{_name}:{day:yyyy-MM-dd}";
}
