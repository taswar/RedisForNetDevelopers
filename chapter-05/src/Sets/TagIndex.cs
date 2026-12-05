using StackExchange.Redis;

namespace Sets;

/// <summary>
/// Tags items (articles, products, photos) and finds items by tag. It keeps two kinds of set:
/// one per item holding its tags, and one per tag holding its items. The second kind is the index:
/// "items tagged redis AND dotnet" is the intersection of two sets, worked out inside Redis.
/// </summary>
public sealed class TagIndex
{
    private readonly IDatabase _db;
    private readonly string _name;

    public TagIndex(IDatabase db, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _name = name;
    }

    /// <summary>Adds tags to an item. Tags it already has are ignored, because a set never holds a value twice.</summary>
    public async Task TagAsync(string itemId, params string[] tags)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var clean = Clean(tags);

        // One SADD for the item's own set, then one SADD per tag set. They all go out together in one round trip.
        var writes = new List<Task> { _db.SetAddAsync(ItemKey(itemId), clean.Select(t => (RedisValue)t).ToArray()) };
        writes.AddRange(clean.Select(tag => _db.SetAddAsync(TagKey(tag), itemId)));
        await Task.WhenAll(writes);
    }

    /// <summary>Removes tags from an item, on both sides of the index.</summary>
    public async Task UntagAsync(string itemId, params string[] tags)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var clean = Clean(tags);

        var writes = new List<Task> { _db.SetRemoveAsync(ItemKey(itemId), clean.Select(t => (RedisValue)t).ToArray()) };
        writes.AddRange(clean.Select(tag => _db.SetRemoveAsync(TagKey(tag), itemId)));
        await Task.WhenAll(writes);
    }

    public async Task<IReadOnlyList<string>> TagsOfAsync(string itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);

        return Sorted(await _db.SetMembersAsync(ItemKey(itemId)));
    }

    public Task<bool> HasTagAsync(string itemId, string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        return _db.SetContainsAsync(ItemKey(itemId), Normalize(tag));
    }

    /// <summary>Items that have every one of the tags (SINTER).</summary>
    public async Task<IReadOnlyList<string>> ItemsWithAllAsync(params string[] tags) =>
        Sorted(await _db.SetCombineAsync(SetOperation.Intersect, TagKeys(tags)));

    /// <summary>Items that have at least one of the tags (SUNION).</summary>
    public async Task<IReadOnlyList<string>> ItemsWithAnyAsync(params string[] tags) =>
        Sorted(await _db.SetCombineAsync(SetOperation.Union, TagKeys(tags)));

    /// <summary>Items that have the first tag but none of the others (SDIFF).</summary>
    public async Task<IReadOnlyList<string>> ItemsWithButNotAsync(string tag, params string[] excluded)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        return Sorted(await _db.SetCombineAsync(SetOperation.Difference, TagKeys([tag, .. excluded])));
    }

    /// <summary>
    /// How many items have every one of the tags (SINTERCARD). With a limit, Redis stops counting once it gets
    /// there, which is all a "100+ results" label needs.
    /// </summary>
    public Task<long> CountWithAllAsync(string[] tags, long limit = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        return _db.SetIntersectionLengthAsync(TagKeys(tags), limit);
    }

    private RedisKey[] TagKeys(string[] tags) => Clean(tags).Select(tag => (RedisKey)TagKey(tag)).ToArray();

    private static string[] Clean(string[] tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Length == 0)
        {
            throw new ArgumentException("Give at least one tag.", nameof(tags));
        }

        foreach (var tag in tags)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tag, nameof(tags));
        }

        return tags.Select(Normalize).Distinct().ToArray();
    }

    // "Redis", " redis " and "REDIS" are the same tag.
    private static string Normalize(string tag) => tag.Trim().ToLowerInvariant();

    // Sets have no order, so sort before showing or comparing.
    private static List<string> Sorted(RedisValue[] values) => values.Select(v => v.ToString()).Order(StringComparer.Ordinal).ToList();

    private string ItemKey(string itemId) => $"tags:{_name}:item:{itemId}";

    private string TagKey(string tag) => $"tags:{_name}:tag:{tag}";
}
