# Chapter 4 — Lists

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** how Redis lists work, how to keep a "latest N" feed with two commands, and how to build a work queue that **doesn't lose a job when a worker crashes**. We'll also look honestly at when a list is the right tool for a queue and when a stream (Chapter 10) is better.

---

## 4.1 What a List Is

A Redis **list** is an ordered sequence of strings. You add and remove items at either end, and that's what it's good at: adding or removing at the **left** (the front) or the **right** (the back) is fast no matter how long the list is.

```text
feed:demo      left (newest) → event 8 | event 7 | event 6 | event 5 | event 4 ← right (oldest)
```

Three things follow from that, and most of this chapter is about using them:

- Add at one end and take from the other, and you have a **queue**.
- Add and take at the same end, and you have a **stack**.
- Add at the front and cut the list to a fixed length, and you have a **"latest N" feed**.

Lists keep duplicates and the order you inserted in, and a Redis list can hold over four billion items. A list that becomes empty is deleted, just like a hash with no fields.

The code for this chapter is in [`chapter-04/src/Lists`](src/Lists):

```bash
docker compose up -d
cd chapter-04/src/Lists
dotnet run
```

---

## 4.2 The Basic Commands

```csharp
await db.ListRightPushAsync(letters, ["c", "d", "e"]);   // RPUSH: add to the right (the end)
await db.ListLeftPushAsync(letters, ["b", "a"]);          // LPUSH: add to the left (the front), one by one

Console.WriteLine($"LRANGE 0 -1  -> {Show(await db.ListRangeAsync(letters, 0, -1))}");
Console.WriteLine($"LRANGE -2 -1 -> {Show(await db.ListRangeAsync(letters, -2, -1))}");
Console.WriteLine($"LLEN         -> {await db.ListLengthAsync(letters)}");
Console.WriteLine($"LINDEX 2     -> {await db.ListGetByIndexAsync(letters, 2)}");
Console.WriteLine($"LPOP         -> {await db.ListLeftPopAsync(letters)}");
Console.WriteLine($"RPOP         -> {await db.ListRightPopAsync(letters)}");
```

```text
LRANGE 0 -1  -> a b c d e
LRANGE -2 -1 -> d e   (negative numbers count from the end)
LLEN         -> 5
LINDEX 2     -> c
LPOP         -> a
RPOP         -> e
```

Two things trip people up:

- **Pushing several values to the left reverses them.** `LPUSH` adds the values one at a time, each at the front, so `["b", "a"]` ends up as `a, b`. That's why the list above reads `a b c d e`.
- **`LRANGE 0 -1` means "everything".** Both ends are included, and `-1` is the last item. Use it for small lists only; on a list with a million items it returns a million items.

You can also change the middle of a list:

```csharp
await db.ListInsertBeforeAsync(letters, "d", "c2");   // LINSERT
await db.ListSetByIndexAsync(letters, 0, "B");        // LSET
await db.ListRemoveAsync(letters, "c2");              // LREM: remove matching values
var position = await db.ListPositionAsync(letters, "d");   // LPOS: where is it?
```

```text
insert and set -> B c c2 d
LREM c2      -> removed 1
LPOS d       -> 2
```

These work, but be careful: Redis has to walk the list to find the spot, so they get slower as the list grows. If you find yourself using them a lot, you probably want a different type (a sorted set, Chapter 6, keeps items in order by a score).

---

## 4.3 The Latest N Items

An activity feed shows the last few things that happened: "Ana commented", "Ben joined". You never want more than the newest handful, and you never want to clean old entries up by hand. A list with `LPUSH` and `LTRIM` does both:

```csharp
public async Task AddAsync(string userId, string message)
{
    var key = Key(userId);

    var push = _db.ListLeftPushAsync(key, message);
    var trim = _db.ListTrimAsync(key, 0, _maxItems - 1);
    await Task.WhenAll(push, trim);
}

public async Task<IReadOnlyList<string>> LatestAsync(string userId, int count)
{
    var items = await _db.ListRangeAsync(Key(userId), 0, count - 1);
    return items.Select(item => item.ToString()).ToList();
}
```

`LPUSH` puts the new event at the front. `LTRIM 0 4` keeps positions 0 to 4, which are the five newest, and throws the rest away. Eight events later, the feed still holds five:

```text
stored       -> 5 items
latest 3     -> event 8, event 7, event 6
latest 10    -> event 8, event 7, event 6, event 5, event 4
```

Asking for more than the feed holds just returns what's there.

The two commands are sent together in one round trip, but they aren't one atomic step. If the app stopped between them, the feed would be one item too long until the next `AddAsync`, which does no harm. Chapter 12 shows how to make a pair of commands truly all-or-nothing when it does matter.

---

## 4.4 A Work Queue

Lists are the classic way to build a queue: one side adds jobs, the other side takes them.

```csharp
await db.ListRightPushAsync("jobs", "send-welcome-email:42");   // producer: add to the back
var job = await db.ListLeftPopAsync("jobs");                    // worker: take from the front
```

That's a working queue in two lines, and for work you can afford to lose it's good enough. But there's a gap. The moment `LPOP` returns, the job exists **only in your worker's memory**. If the worker crashes, loses power or is stopped by a deployment before it finishes, the job is gone from Redis and nobody knows.

### Don't lose the job: move it, don't pop it

The fix is to move the job to a second list, "in progress", in the same step that takes it off the queue. Redis has a command for exactly that, `LMOVE`:

```csharp
public async Task<Job?> TryDequeueAsync()
{
    var raw = await _db.ListMoveAsync(_pending, _processing, ListSide.Left, ListSide.Right);
    if (!raw.HasValue)
    {
        return null;
    }
    // ... turn the stored text back into a Job
}
```

`LMOVE` takes the item from the left of `queue:orders` and adds it to the right of `queue:orders:processing`, as one command. At every moment the job is in exactly one of the two lists, so it can't vanish and it can't be handed to two workers. When the worker finishes, it removes the job from the in-progress list:

```csharp
public async Task<bool> CompleteAsync(Job job) =>
    await _db.ListRemoveAsync(_processing, job.Raw, count: 1) == 1;
```

If the worker crashes instead, the job stays in `processing`, and when the app restarts it can put those jobs back:

```csharp
public async Task<int> RequeueUnfinishedAsync()
{
    var moved = 0;
    while ((await _db.ListMoveAsync(_processing, _pending, ListSide.Right, ListSide.Left)).HasValue)
    {
        moved++;
    }

    return moved;
}
```

Here is the demo: three orders, a worker that finishes one and crashes on the second.

```text
worker takes order-1 and finishes it -> True
worker takes order-2 and crashes before finishing
pending 1, in progress 1
on restart, requeued -> 1 job
processed order-2
processed order-3
```

`order-2` wasn't lost. It went back to the **front** of the queue, ahead of `order-3`, so it's retried first.

### Several workers

Because `LMOVE` is one atomic command, you can run as many workers as you like against the same queue. In the demo, four workers share 200 jobs:

```text
worker 3 processed 50 jobs
worker 4 processed 49 jobs
worker 1 processed 51 jobs
worker 2 processed 50 jobs
total 200, unique 200, left over 0
```

Every job was processed exactly once. The tests run this same experiment on Redis, Valkey and Garnet.

### The design choices that matter

- **Every job gets a unique id.** `LREM` removes by value, so if two jobs had the same text, completing one could remove the other. The queue wraps each payload in JSON with a `Guid`, and `CompleteAsync` removes the exact text that was stored (`Job.Raw`). There's a test for two jobs with the same payload.
- **`RequeueUnfinishedAsync` is for startup only.** It puts back *every* job in `processing`, including ones another healthy worker is working on right now, and those would then run twice. It's the right tool for "a single worker app just restarted". With several workers, you need to know *which* jobs have been stuck for too long, and a list can't tell you that: it doesn't record when each job was taken. That's the point where you move to a stream (section 4.5).
- **Workers poll.** The loop calls `TryDequeueAsync`, and when it gets `null` it waits a moment and tries again. Redis has blocking versions (`BLPOP`, `BLMOVE`) that wait for you, and I checked that Redis, Valkey and Garnet all support them. But StackExchange.Redis has no methods for them: it sends every caller's commands over one shared connection, and a command that blocks would hold everyone up. For a queue, a delay of a fraction of a second between polls is usually fine.

---

## 4.5 Lists or Streams?

This chapter builds a queue out of lists, and it works. But Redis 5 added a type made for this job, the **stream** (Chapter 10), and for anything beyond a simple queue it's usually the better choice:

| | List queue (this chapter) | Stream with a consumer group |
|---|---|---|
| Add a job | `RPUSH` | `XADD` |
| Take a job | `LMOVE` to a second list | `XREADGROUP` |
| Mark it done | `LREM` from the second list | `XACK` |
| Which jobs are in progress, and for whom | Not recorded | Tracked per consumer |
| How long has a job been stuck | Not recorded | Recorded, and can be claimed by another worker |
| Retry safely with several workers | No: you can only requeue all | Yes |
| Keep history after a job is done | No, it's removed | Yes, you choose how long |
| Several different services reading the same messages | No: each job goes to one worker | Yes, with one group per service |
| Complexity | Very low | Higher |

So use a **list** when it's a simple queue with one app (or a few identical workers), you don't mind restarting jobs after a crash, and you want the least code. Use a **stream** when you need to know who is working on what, retry stuck jobs automatically, or have more than one kind of reader.

Lists are still the right tool for feeds, "recently viewed" lists, short buffers and stacks, which don't need acknowledgements at all.

---

## 4.6 Things to Watch For

- **The ends are fast, the middle is slow.** `LPUSH`, `RPUSH`, `LPOP` and `RPOP` take the same time at any size. `LINDEX`, `LSET`, `LINSERT`, `LREM` and `LPOS` walk the list, so their time grows with its length.
- **Don't `LRANGE` a huge list.** `LRANGE 0 -1` on a long list sends every item and holds up other commands while it does. Page through with small ranges, or keep the list short with `LTRIM`.
- **One list is one key.** In a cluster a key lives on one shard. A single queue can't be spread over many servers, though you can run many queues (`queue:orders:1`, `queue:orders:2`) and spread them yourself.
- **Redis is not a durable queue by default.** Redis keeps data in memory, and whether it survives a restart depends on how persistence is set up on your server. If losing queued jobs on a server crash would hurt, check your persistence settings, or use a service built for that. Chapter 21 covers durability in the cloud.

---

## 4.7 Does It Work on Valkey and Garnet?

Yes, and this is the first chapter where I found **no difference at all**. I ran every command in this chapter against Redis 8.10.3, Valkey 9.2.0 and Garnet 2.2.13, including `LMOVE`, `LMPOP`, `LPOS` and all the blocking commands. They behave the same.

The chapter's 50 tests run on all three servers.

---

## 4.8 Running the Tests

```bash
dotnet test chapter-04/tests/Lists.Tests
```

With Docker running, all of them pass. The most interesting ones are:

- a feed that keeps only the newest items, newest first;
- a job that stays "in progress" until it is completed;
- jobs left by a crash that come back in their original order;
- four workers and 100 jobs, where every job is received exactly once and none is lost.

---

## 4.9 What Changed Since the First Edition

| Then | Now |
|---|---|
| `RPOPLPUSH` (`ListRightPopLeftPush`) to move an item between lists | `LMOVE` (`ListMoveAsync`): the same idea, with a choice of side at both ends. `RPOPLPUSH` is deprecated |
| A list as a plain queue | A queue that survives a crash, and a clear pointer to streams for more |
| `ListRemove`, `ListSetByIndex` with blocking calls | The same commands as `async` methods |
| `Console.ReadKey()` and a static `RedisStore` | One shared connection, as in Chapter 1 |

The classic sample is still in [`classic/5.RedisList`](../classic/5.RedisList).

---

## 4.10 Chapter Summary

- A list is an ordered sequence you add to and take from at either end, and both ends are fast at any size.
- `LPUSH` plus `LTRIM` keeps a "latest N" feed with no cleanup job.
- `RPUSH` plus `LPOP` is a queue, but a worker that crashes after `LPOP` loses its job.
- `LMOVE` takes a job and marks it in progress in one atomic step, so a crash leaves the job in the in-progress list to be requeued, and many workers can share a queue safely.
- Give every job a unique id, because `LREM` works by value.
- Requeueing everything is only safe at startup. For several workers, stuck-job detection, or history, use a stream.
- StackExchange.Redis has no methods for blocking commands, so workers poll.
- Lists behave the same on Redis 8, Valkey 9 and Garnet 2.x.

## Up Next: Chapter 5 — Sets

A list keeps order and duplicates. A **set** keeps neither: it holds each value at most once, and Redis can work out what two sets have in common, what's in one but not the other, and whether a value is a member, all in one command. Chapter 5 uses sets for tags, unique visitors and "people you may know".
