using StackExchange.Redis;

namespace StringsAndCounters;

/// <summary>
/// Counts page views with INCR. Redis runs commands one at a time, so the count stays exact
/// no matter how many app instances call <see cref="HitAsync"/> at once.
/// </summary>
public sealed class PageViewCounter(IDatabase db)
{
    /// <summary>Adds one view and returns the new total.</summary>
    public Task<long> HitAsync(string page)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        return db.StringIncrementAsync(Key(page));
    }

    /// <summary>The current total. A page nobody has viewed yet counts as zero.</summary>
    public async Task<long> GetAsync(string page)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        return (long?)await db.StringGetAsync(Key(page)) ?? 0;
    }

    private static string Key(string page) => $"pageviews:{page}";
}
