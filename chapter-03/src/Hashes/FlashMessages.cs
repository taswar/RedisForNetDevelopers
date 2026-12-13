using StackExchange.Redis;

namespace Hashes;

/// <summary>
/// Short messages that are shown once, such as "Profile saved" after a redirect.
/// Each message is a hash field that expires, and reading it also deletes it.
/// </summary>
/// <remarks>
/// This class uses HSETEX and HGETDEL, which Redis 8 and Valkey 9 support but Garnet 2.x does not.
/// </remarks>
public sealed class FlashMessages(IDatabase db)
{
    public Task<RedisValue> SetAsync(string sessionId, string name, string message, TimeSpan timeToLive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);

        // HSETEX: set the field and its expiry in one command.
        return db.HashFieldSetAndSetExpiryAsync(Key(sessionId), name, message, timeToLive);
    }

    /// <summary>Returns the message and removes it in one command (HGETDEL), or null if there is none.</summary>
    public async Task<string?> TakeAsync(string sessionId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var message = await db.HashFieldGetAndDeleteAsync(Key(sessionId), name);
        return message.HasValue ? message.ToString() : null;
    }

    private static string Key(string sessionId) => $"flash:{sessionId}";
}
