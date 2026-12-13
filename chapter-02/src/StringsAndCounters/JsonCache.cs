using System.Text.Json;
using StackExchange.Redis;

namespace StringsAndCounters;

/// <summary>
/// Cache-aside on top of Redis strings: look in Redis first, and only call the slow
/// source on a miss. Values are stored as JSON text with an expiry.
/// </summary>
public sealed class JsonCache(IDatabase db)
{
    public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan timeToLive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);

        var cached = await db.StringGetAsync(key);
        if (cached.HasValue)
        {
            return JsonSerializer.Deserialize<T>(cached.ToString())
                ?? throw new InvalidOperationException($"The value in '{key}' is JSON null.");
        }

        var value = await factory();
        await db.StringSetAsync(key, JsonSerializer.Serialize(value), timeToLive);
        return value;
    }
}
