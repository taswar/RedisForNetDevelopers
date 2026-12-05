using System.Text.Json;
using StackExchange.Redis;

namespace Lists;

/// <param name="Id">A unique id, so two jobs with the same payload are never confused.</param>
/// <param name="Payload">What the job is about, for example an order number.</param>
/// <param name="Raw">The exact text stored in Redis. Pass the job back to <see cref="ReliableQueue.CompleteAsync"/>.</param>
public sealed record Job(string Id, string Payload, string Raw);

/// <summary>
/// A work queue on two lists that does not lose a job when a worker crashes.
/// Jobs wait in <c>queue</c>. A worker moves one to <c>processing</c> in a single step,
/// and removes it from there when it is done. Anything left in <c>processing</c> was not finished.
/// </summary>
public sealed class ReliableQueue
{
    private readonly IDatabase _db;
    private readonly string _pending;
    private readonly string _processing;

    public ReliableQueue(IDatabase db, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _pending = $"queue:{name}";
        _processing = $"queue:{name}:processing";
    }

    private sealed record StoredJob(string Id, string Payload);

    /// <summary>Adds a job at the back of the queue.</summary>
    public async Task<Job> EnqueueAsync(string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        var id = Guid.NewGuid().ToString("N");
        var raw = JsonSerializer.Serialize(new StoredJob(id, payload));
        await _db.ListRightPushAsync(_pending, raw);
        return new Job(id, payload, raw);
    }

    /// <summary>
    /// Takes the oldest job and marks it in progress, or returns null if the queue is empty.
    /// LMOVE does both in one step, so a job is never in neither list and never given to two workers.
    /// </summary>
    public async Task<Job?> TryDequeueAsync()
    {
        var raw = await _db.ListMoveAsync(_pending, _processing, ListSide.Left, ListSide.Right);
        if (!raw.HasValue)
        {
            return null;
        }

        var stored = JsonSerializer.Deserialize<StoredJob>(raw.ToString())
            ?? throw new InvalidOperationException("A job in the queue was JSON null.");
        return new Job(stored.Id, stored.Payload, raw.ToString());
    }

    /// <summary>Marks a job as done. Returns false if it was not in progress, for example if it was already requeued.</summary>
    public async Task<bool> CompleteAsync(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);

        return await _db.ListRemoveAsync(_processing, job.Raw, count: 1) == 1;
    }

    /// <summary>
    /// Puts every unfinished job back at the front of the queue, oldest first, and returns how many.
    /// Only call this when no worker is running, for example at startup after a crash: a job that is
    /// still being worked on would be handed out twice.
    /// </summary>
    public async Task<int> RequeueUnfinishedAsync()
    {
        var moved = 0;
        while ((await _db.ListMoveAsync(_processing, _pending, ListSide.Right, ListSide.Left)).HasValue)
        {
            moved++;
        }

        return moved;
    }

    public Task<long> PendingCountAsync() => _db.ListLengthAsync(_pending);

    public Task<long> InProgressCountAsync() => _db.ListLengthAsync(_processing);
}
