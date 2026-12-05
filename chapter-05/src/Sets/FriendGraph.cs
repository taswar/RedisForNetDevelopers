using StackExchange.Redis;

namespace Sets;

/// <summary>A suggested friend and how many friends the two people already share.</summary>
public sealed record Suggestion(string User, long MutualFriends);

/// <summary>
/// Friendships stored as one set of friends per user. Mutual friends are an intersection, and
/// "people you may know" is a union (friends of my friends) minus a difference (people I already know).
/// </summary>
public sealed class FriendGraph
{
    private readonly IDatabase _db;
    private readonly string _name;

    public FriendGraph(IDatabase db, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _name = name;
    }

    /// <summary>Makes two users friends. A friendship goes both ways, so it is written to both sets.</summary>
    public async Task AddFriendshipAsync(string user, string other)
    {
        CheckPair(user, other);

        await Task.WhenAll(_db.SetAddAsync(Key(user), other), _db.SetAddAsync(Key(other), user));
    }

    public async Task RemoveFriendshipAsync(string user, string other)
    {
        CheckPair(user, other);

        await Task.WhenAll(_db.SetRemoveAsync(Key(user), other), _db.SetRemoveAsync(Key(other), user));
    }

    public Task<bool> AreFriendsAsync(string user, string other)
    {
        CheckPair(user, other);

        return _db.SetContainsAsync(Key(user), other);
    }

    public async Task<IReadOnlyList<string>> FriendsOfAsync(string user)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);

        return Sorted(await _db.SetMembersAsync(Key(user)));
    }

    /// <summary>Friends the two users have in common (SINTER).</summary>
    public async Task<IReadOnlyList<string>> MutualFriendsAsync(string user, string other)
    {
        CheckPair(user, other);

        return Sorted(await _db.SetCombineAsync(SetOperation.Intersect, Key(user), Key(other)));
    }

    /// <summary>
    /// People you may know: friends of your friends who are not already your friends, ranked by how many
    /// friends you share. Ties are broken by name so the order is stable.
    /// </summary>
    public async Task<IReadOnlyList<Suggestion>> SuggestAsync(string user, int max)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);

        var friends = await _db.SetMembersAsync(Key(user));
        if (friends.Length == 0)
        {
            return [];
        }

        // Step 1, in one round trip: put the union of all my friends' friend sets in a temporary key,
        // subtract my own friend set from it (SDIFF), and delete the temporary key. Redis runs the three
        // commands in the order they were sent, so the SDIFF sees the stored union.
        var temp = $"friends:{_name}:tmp:{Guid.NewGuid():N}";
        var friendKeys = friends.Select(f => (RedisKey)Key(f.ToString())).ToArray();
        var store = _db.SetCombineAndStoreAsync(SetOperation.Union, temp, friendKeys);
        var diff = _db.SetCombineAsync(SetOperation.Difference, temp, Key(user));
        var delete = _db.KeyDeleteAsync(temp);
        await Task.WhenAll(store, diff, delete);

        // The union includes me (I am in each of my friends' sets), so drop myself.
        var candidates = diff.Result.Select(v => v.ToString()).Where(c => c != user).ToList();

        // Step 2, in one more round trip: count the mutual friends of each candidate with SINTERCARD.
        var counts = candidates
            .Select(c => _db.SetIntersectionLengthAsync([Key(user), Key(c)]))
            .ToArray();
        await Task.WhenAll(counts);

        return candidates
            .Select((c, i) => new Suggestion(c, counts[i].Result))
            .OrderByDescending(s => s.MutualFriends)
            .ThenBy(s => s.User, StringComparer.Ordinal)
            .Take(max)
            .ToList();
    }

    private static void CheckPair(string user, string other)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(other);
        if (user == other)
        {
            throw new ArgumentException("A user cannot be their own friend.", nameof(other));
        }
    }

    private static List<string> Sorted(RedisValue[] values) => values.Select(v => v.ToString()).Order(StringComparer.Ordinal).ToList();

    private string Key(string user) => $"friends:{_name}:{user}";
}
