using System.Text.Json;
using StackExchange.Redis;

namespace SortedSets;

/// <param name="Id">A unique id, so two jobs with the same payload are never confused.</param>
/// <param name="Payload">What the job is about, for example "send reminder for order 42".</param>
/// <param name="Raw">The exact member stored in Redis. Pass the job back to <see cref="DelayedJobs.CancelAsync"/>.</param>
public sealed record ScheduledJob(string Id, string Payload, string Raw);

/// <summary>
/// Jobs that should run at a given time: "send the reminder in 24 hours", "retry in 30 seconds".
/// The score is the due time, so the jobs that are due are a range by score from minus infinity to now.
/// </summary>
public sealed class DelayedJobs
{
    private readonly IDatabase _db;
    private readonly string _key;

    public DelayedJobs(IDatabase db, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _key = $"delayed:{name}";
    }

    private sealed record StoredJob(string Id, string Payload);

    public async Task<ScheduledJob> ScheduleAsync(string payload, DateTimeOffset runAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        var id = Guid.NewGuid().ToString("N");
        var raw = JsonSerializer.Serialize(new StoredJob(id, payload));
        await _db.SortedSetAddAsync(_key, raw, runAt.ToUnixTimeMilliseconds());
        return new ScheduledJob(id, payload, raw);
    }

    /// <summary>
    /// Takes up to <paramref name="max"/> jobs that are due at <paramref name="now"/>, oldest due time first.
    /// Several workers can call this at once and each job goes to exactly one of them.
    /// </summary>
    public async Task<IReadOnlyList<ScheduledJob>> ClaimDueAsync(DateTimeOffset now, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);

        // Step 1: which jobs are due? ZRANGE BYSCORE -inf now LIMIT 0 max.
        var due = await _db.SortedSetRangeByScoreAsync(
            _key, double.NegativeInfinity, now.ToUnixTimeMilliseconds(), take: max);
        if (due.Length == 0)
        {
            return [];
        }

        // Step 2: claim them. Two workers may both see the same job in step 1, but only one ZREM can
        // remove it, and only that worker gets true back. The removes go out in one round trip.
        var removes = due.Select(raw => _db.SortedSetRemoveAsync(_key, raw)).ToArray();
        await Task.WhenAll(removes);

        return due
            .Where((_, i) => removes[i].Result)
            .Select(raw => ToJob(raw.ToString()))
            .ToList();
    }

    /// <summary>Cancels a job that has not run yet. Returns false if it already ran or was cancelled.</summary>
    public Task<bool> CancelAsync(ScheduledJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return _db.SortedSetRemoveAsync(_key, job.Raw);
    }

    /// <summary>When the next job is due, or null if nothing is scheduled. Useful for deciding how long to sleep.</summary>
    public async Task<DateTimeOffset?> NextDueAtAsync()
    {
        var first = await _db.SortedSetRangeByRankWithScoresAsync(_key, 0, 0);
        return first.Length == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds((long)first[0].Score);
    }

    public Task<long> PendingCountAsync() => _db.SortedSetLengthAsync(_key);

    private static ScheduledJob ToJob(string raw)
    {
        var stored = JsonSerializer.Deserialize<StoredJob>(raw)
            ?? throw new InvalidOperationException("A scheduled job was JSON null.");
        return new ScheduledJob(stored.Id, stored.Payload, raw);
    }
}
