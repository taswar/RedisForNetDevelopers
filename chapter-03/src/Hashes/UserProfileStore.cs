using StackExchange.Redis;

namespace Hashes;

public sealed record UserProfile(string Name, string Email, string Plan, long LoginCount, DateTimeOffset CreatedAt);

/// <summary>
/// Stores one user as one Redis hash: the key is the user, each field is a property.
/// Single properties can be read or changed without loading or rewriting the rest.
/// </summary>
public sealed class UserProfileStore(IDatabase db)
{
    private const string NameField = "name";
    private const string EmailField = "email";
    private const string PlanField = "plan";
    private const string LoginsField = "logins";
    private const string CreatedField = "createdAt";

    /// <summary>
    /// Creates the user, or updates their name, email and plan. The login count and creation
    /// time are never overwritten.
    /// </summary>
    public async Task SaveAsync(string userId, string name, string email, string plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan);

        var key = Key(userId);

        // HSET changes the three fields in one command. HSETNX writes the creation time only
        // if it is missing, so saving again later does not reset it.
        var fields = db.HashSetAsync(key,
        [
            new HashEntry(NameField, name),
            new HashEntry(EmailField, email),
            new HashEntry(PlanField, plan),
        ]);
        var created = db.HashSetAsync(key, CreatedField, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), When.NotExists);
        await Task.WhenAll(fields, created);
    }

    /// <summary>Reads every field with HGETALL. Returns null when the user does not exist.</summary>
    public async Task<UserProfile?> GetAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var entries = await db.HashGetAllAsync(Key(userId));
        if (entries.Length == 0)
        {
            return null;
        }

        var fields = entries.ToDictionary(e => e.Name.ToString(), e => e.Value);
        return new UserProfile(
            Name: fields.GetValueOrDefault(NameField).ToString(),
            Email: fields.GetValueOrDefault(EmailField).ToString(),
            Plan: fields.GetValueOrDefault(PlanField).ToString(),
            LoginCount: fields.TryGetValue(LoginsField, out var logins) ? (long)logins : 0,
            CreatedAt: DateTimeOffset.FromUnixTimeSeconds(fields.TryGetValue(CreatedField, out var created) ? (long)created : 0));
    }

    /// <summary>Reads one field with HGET. Cheaper than loading the whole profile.</summary>
    public async Task<string?> GetEmailAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var email = await db.HashGetAsync(Key(userId), EmailField);
        return email.HasValue ? email.ToString() : null;
    }

    /// <summary>Changes one field. The rest of the profile is not touched.</summary>
    public Task<bool> ChangePlanAsync(string userId, string plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan);

        return db.HashSetAsync(Key(userId), PlanField, plan);
    }

    /// <summary>Adds one to the login count with HINCRBY and returns the new count.</summary>
    public Task<long> RecordLoginAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return db.HashIncrementAsync(Key(userId), LoginsField);
    }

    public Task<bool> DeleteAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return db.KeyDeleteAsync(Key(userId));
    }

    private static string Key(string userId) => $"user:{userId}";
}
