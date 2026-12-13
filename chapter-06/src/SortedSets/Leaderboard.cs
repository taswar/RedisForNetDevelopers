using StackExchange.Redis;

namespace SortedSets;

/// <param name="Rank">1 for the top player. Players with equal scores get different ranks, ordered by name.</param>
public sealed record LeaderboardEntry(long Rank, string Player, double Score);

/// <summary>
/// A leaderboard on one sorted set: the member is the player and the score is their points.
/// Redis keeps the set ordered, so "top 10", "my rank" and "the players around me" are each one command.
/// </summary>
public sealed class Leaderboard
{
    private readonly IDatabase _db;

    public Leaderboard(IDatabase db, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        Name = name;
    }

    public string Name { get; }

    private string Key => KeyFor(Name);

    /// <summary>Adds points to a player's total (ZINCRBY) and returns the new total. A new player starts at 0.</summary>
    public Task<double> AddPointsAsync(string player, long points)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player);

        return _db.SortedSetIncrementAsync(Key, player, points);
    }

    /// <summary>
    /// Records a game score and keeps only the player's best (ZADD GT CH). Returns true if this is a new
    /// player or a new best, and false if the player has scored higher before.
    /// </summary>
    public async Task<bool> SubmitScoreAsync(string player, long score)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player);

        // GT only updates when the new score is greater; new members are always added.
        // SortedSetUpdateAsync sends CH, so it returns true for an update as well as for an add.
        return await _db.SortedSetUpdateAsync(Key, player, score, SortedSetWhen.GreaterThan);
    }

    /// <summary>The top players, highest score first.</summary>
    public async Task<IReadOnlyList<LeaderboardEntry>> TopAsync(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var entries = await _db.SortedSetRangeByRankWithScoresAsync(Key, 0, count - 1, Order.Descending);
        return ToEntries(entries, firstRank: 1);
    }

    /// <summary>A player's rank and score, or null if they are not on the board.</summary>
    public async Task<LeaderboardEntry?> EntryOfAsync(string player)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player);

        // ZREVRANK and ZSCORE go out together in one round trip.
        var rank = _db.SortedSetRankAsync(Key, player, Order.Descending);
        var score = _db.SortedSetScoreAsync(Key, player);
        await Task.WhenAll(rank, score);

        return rank.Result is { } r && score.Result is { } s ? new LeaderboardEntry(r + 1, player, s) : null;
    }

    /// <summary>The player and up to <paramref name="neighbours"/> players above and below them.</summary>
    public async Task<IReadOnlyList<LeaderboardEntry>> AroundAsync(string player, int neighbours)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player);
        ArgumentOutOfRangeException.ThrowIfNegative(neighbours);

        if (await _db.SortedSetRankAsync(Key, player, Order.Descending) is not { } rank)
        {
            return [];
        }

        var start = Math.Max(0, rank - neighbours);
        var entries = await _db.SortedSetRangeByRankWithScoresAsync(Key, start, rank + neighbours, Order.Descending);
        return ToEntries(entries, firstRank: start + 1);
    }

    /// <summary>
    /// The rank as sports tables show it: players with equal scores share a rank, and the next rank skips
    /// ("1, 2, 2, 4"). It is one plus the number of players with a strictly higher score (ZCOUNT).
    /// </summary>
    public async Task<long?> SharedRankOfAsync(string player)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player);

        if (await _db.SortedSetScoreAsync(Key, player) is not { } score)
        {
            return null;
        }

        return await _db.SortedSetLengthAsync(Key, score, double.PositiveInfinity, Exclude.Start) + 1;
    }

    public Task<long> CountAsync() => _db.SortedSetLengthAsync(Key);

    public Task<bool> RemoveAsync(string player)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(player);

        return _db.SortedSetRemoveAsync(Key, player);
    }

    /// <summary>
    /// Builds a board whose scores are the sum of the source boards (ZUNIONSTORE), for example a month
    /// from four weeks. The result is a normal leaderboard, kept until <paramref name="keepFor"/> runs out.
    /// </summary>
    public static async Task<Leaderboard> CombineAsync(IDatabase db, string name, IReadOnlyList<Leaderboard> sources, TimeSpan keepFor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
        {
            throw new ArgumentException("Give at least one source board.", nameof(sources));
        }
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(keepFor, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        var key = KeyFor(name);
        var keys = sources.Select(s => (RedisKey)s.Key).ToArray();

        var store = db.SortedSetCombineAndStoreAsync(SetOperation.Union, key, keys, weights: null, Aggregate.Sum);
        var expire = db.KeyExpireAsync(key, keepFor);
        await Task.WhenAll(store, expire);
        return new Leaderboard(db, name);
    }

    private static List<LeaderboardEntry> ToEntries(SortedSetEntry[] entries, long firstRank) =>
        entries.Select((e, i) => new LeaderboardEntry(firstRank + i, e.Element.ToString(), e.Score)).ToList();

    private static string KeyFor(string name) => $"leaderboard:{name}";
}
