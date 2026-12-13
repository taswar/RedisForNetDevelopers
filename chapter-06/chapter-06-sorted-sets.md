# Chapter 6 — Sorted Sets and Leaderboards

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** how sorted sets keep members ordered by a score, and three patterns that need exactly that: a **leaderboard** with "top 10", "my rank" and "the players around me", a **recently viewed** list that never holds an item twice, and **delayed jobs** that run at a set time and go to exactly one worker.

---

## 6.1 What a Sorted Set Is

A **sorted set** is a set (Chapter 5) where every member also has a **score**, a number. Members are still unique, but Redis keeps them in score order at all times:

```text
chapter06:scores    dee=5 | ana=10 | ben=20 | cy=20        (lowest score first)
```

Because the order is always kept, the questions that are slow on a plain set or a list are fast here:

- **By position:** the top 10, or the 50 players around position 1,000. This is a **rank**.
- **By score:** everything between two scores, or between two points in time if the score is a timestamp.
- **For one member:** its score, or its rank.

Adding a member, changing its score, and finding its rank all take time that grows with the *logarithm* of the size. A sorted set of a million members needs about 20 steps, not a million.

Two rules make the order predictable. Members with the **same score** are ordered by the member name, byte by byte. And adding a member that's already there **updates its score** and moves it, rather than adding a second copy.

The code for this chapter is in [`chapter-06/src/SortedSets`](src/SortedSets):

```bash
docker compose up -d
cd chapter-06/src/SortedSets
dotnet run
```

---

## 6.2 The Basic Commands

```csharp
await db.SortedSetAddAsync(scores, [new("ana", 10), new("ben", 20), new("cy", 20), new("dee", 5)]);   // ZADD
await db.SortedSetRangeByRankWithScoresAsync(scores);                          // ZRANGE 0 -1 WITHSCORES
await db.SortedSetRangeByRankWithScoresAsync(scores, 0, 1, Order.Descending);  // ZRANGE 0 1 REV
await db.SortedSetIncrementAsync(scores, "ana", 15);                           // ZINCRBY
await db.SortedSetScoreAsync(scores, "ben");                                   // ZSCORE
await db.SortedSetScoresAsync(scores, ["ana", "nobody"]);                      // ZMSCORE
await db.SortedSetRankAsync(scores, "dee");                                    // ZRANK
await db.SortedSetRankAsync(scores, "ana", Order.Descending);                  // ZREVRANK
await db.SortedSetLengthAsync(scores);                                         // ZCARD
```

```text
ZRANGE 0 -1        -> dee=5 ana=10 ben=20 cy=20
ZRANGE 0 1 REV     -> cy=20 ben=20
ZINCRBY ana 15     -> 25
ZSCORE ben         -> 20
ZMSCORE ana nobody -> 25 (nil)
ZRANK dee          -> 0   (0 = lowest score)
ZREVRANK ana       -> 0   (0 = highest score)
ZCARD              -> 4
```

Ranks start at **0**. `ZRANK` counts from the lowest score and `ZREVRANK` from the highest. For a leaderboard you almost always want the second one, and you add 1 before showing it. A member that isn't there has no rank and no score, so those methods return `null`.

### Ranges by score

```csharp
await db.SortedSetRangeByScoreAsync(scores, 10, 20);                                        // 10 <= score <= 20
await db.SortedSetRangeByScoreAsync(scores, 20, double.PositiveInfinity, Exclude.Start);    // score > 20
await db.SortedSetLengthAsync(scores, 10, 20);                                              // ZCOUNT
await db.SortedSetPopAsync(scores, 1);                                                      // ZPOPMIN
await db.SortedSetRemoveRangeByScoreAsync(scores, double.NegativeInfinity, 20);             // ZREMRANGEBYSCORE
```

```text
score 10 to 20      -> ben cy
score above 20      -> ana
ZCOUNT 10 to 20     -> 2
ZPOPMIN             -> dee=5
ZREMRANGEBYSCORE <=20 -> removed 2
now                 -> ana=25
```

Both ends of a score range are included unless you exclude them with `Exclude.Start`, `Exclude.Stop` or `Exclude.Both`. `double.PositiveInfinity` and `double.NegativeInfinity` become `+inf` and `-inf`, so "everything above 20" needs no made-up upper limit. `skip` and `take` page through a range, like `LIMIT` in SQL.

### Conditional adds

`ZADD` takes conditions, and the one you'll use most is **GT**: only update if the new score is **greater**.

```text
ZADD NX ben 1   -> False   (ben exists, nothing changes)
ZADD GT ben 40  -> False   (40 is not greater than 50)
ZADD GT ben 60  -> True
ZSCORE ben      -> 60
```

| `SortedSetWhen` | Redis | Updates an existing member when | Adds a new member |
|---|---|---|---|
| `Always` | — | always | yes |
| `NotExists` | `NX` | never | yes |
| `Exists` | `XX` | always | no |
| `GreaterThan` | `GT` | the new score is higher | yes |
| `LessThan` | `LT` | the new score is lower | yes |

One detail about the return value: `SortedSetAddAsync` returns `true` only when it *adds* a member, so it can't tell you whether `GT` updated a score. `SortedSetUpdateAsync` sends `ZADD ... CH`, which also counts changed members, and returns `true` for an update as well as an add. The leaderboard below uses that.

### Two things to know about scores

**Equal scores sort by name.** Reversed, the names reverse too:

```text
ZRANGE      -> ana ben cy
ZRANGE REV  -> cy ben ana
```

**Scores are doubles**, the same 64-bit floating point numbers as C#'s `double`:

```text
0.1 + 0.2   -> 0.30000000000000004
```

Whole numbers are exact up to 2^53 (about 9 quadrillion), which is plenty for points, and for timestamps in milliseconds. So keep scores whole: points as integers, money in cents, time as Unix milliseconds.

---

## 6.3 A Leaderboard

A leaderboard is one sorted set: the member is the player and the score is their points. The class is [`Leaderboard`](src/SortedSets/Leaderboard.cs).

**Adding points** is `ZINCRBY`, which returns the new total and starts a new player at zero:

```csharp
public Task<double> AddPointsAsync(string player, long points)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(player);

    return _db.SortedSetIncrementAsync(Key, player, points);
}
```

**The top N** is a range by rank, highest first, numbered from 1:

```csharp
var entries = await _db.SortedSetRangeByRankWithScoresAsync(Key, 0, count - 1, Order.Descending);
return ToEntries(entries, firstRank: 1);
```

**A player's own entry** needs their rank and their score, sent together in one round trip:

```csharp
var rank = _db.SortedSetRankAsync(Key, player, Order.Descending);
var score = _db.SortedSetScoreAsync(Key, player);
await Task.WhenAll(rank, score);
```

(Redis 7.2 added `ZREVRANK ... WITHSCORE`, which returns both in one command. StackExchange.Redis 3.4 has no method for it, and two pipelined commands cost the same round trip.)

**The players around me** is the player's rank, then a range from a few positions above to a few below:

```csharp
if (await _db.SortedSetRankAsync(Key, player, Order.Descending) is not { } rank)
{
    return [];
}

var start = Math.Max(0, rank - neighbours);
var entries = await _db.SortedSetRangeByRankWithScoresAsync(Key, start, rank + neighbours, Order.Descending);
```

```text
ana wins a round -> total 160
top 1. ana  160
top 2. cy   150
top 3. dee  90
dee is #3 with 90, shared rank 3   (ben has 90 too)
around eve -> #4 ben, #5 eve, #6 fay
```

### Ties

dee and ben both have 90. Redis still gives them different ranks: in reverse order, equal scores sort by name backwards, so dee is #3 and ben is #4. If that's not fair for your game, there are two common fixes:

- **Share the rank**, as sports tables do: 1, 2, 3, 3, 5. A player's shared rank is one plus the number of players with a strictly *higher* score, and `ZCOUNT` counts those: `SharedRankOfAsync` does exactly that.
- **Break the tie by time**, so whoever got there first ranks higher. Combine the points and the time into one whole-number score, or keep a second sorted set. It's more work, so only do it if your players will care.

### Best score only

Arcade games keep a player's *best* score, not the sum. That's `ZADD GT`:

```csharp
public async Task<bool> SubmitScoreAsync(string player, long score)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(player);

    return await _db.SortedSetUpdateAsync(Key, player, score, SortedSetWhen.GreaterThan);
}
```

```text
ana scores 500 -> new best? True
ana scores 300 -> new best? False
ana scores 700 -> new best? True
```

Without `GT` you'd read the old score, compare, and write, and two games finishing at once could overwrite a better score with a worse one. With `GT` the comparison happens inside Redis, in one command.

### Weekly and monthly boards

Keep one board per week (`leaderboard:2027-W01`) and give old weeks an expiry. A board for a whole month is the **union** of its weeks, with the scores added up:

```csharp
var store = db.SortedSetCombineAndStoreAsync(SetOperation.Union, key, keys, weights: null, Aggregate.Sum);
var expire = db.KeyExpireAsync(key, keepFor);
await Task.WhenAll(store, expire);
```

```text
two weeks combined -> ana 860, ben 290, cy 150
```

`ZUNIONSTORE` and `ZINTERSTORE` work like their set versions from Chapter 5, plus two options for the scores:

- **Weights** multiply each board's scores first. A weight of 2 counts that week double.
- **Aggregate** decides how a player's scores are combined: `Sum` (the default), `Min` or `Max`. Redis 8.8 adds `Count`, which gives the number of boards the player is on, for example how many weeks they played. Valkey and Garnet don't have `Count` (see 6.7).

---

## 6.4 Recently Viewed

A shop shows "you recently looked at" with the last few products, newest first, and each product once. Chapter 4's list can keep the last N, but viewing a laptop twice puts it in the list twice. A sorted set with **the time as the score** fixes that: viewing it again just updates the score, which moves it to the top.

The class is [`RecentlyViewed`](src/SortedSets/RecentlyViewed.cs):

```csharp
// Three commands in one round trip:
// ZADD sets the item's score to the view time, adding it or moving it.
// ZREMRANGEBYRANK removes everything below the newest maxItems (rank 0 is the oldest).
// EXPIRE drops the whole history if the user doesn't come back. Each view pushes it out again.
var add = _db.SortedSetAddAsync(key, itemId, viewedAt.ToUnixTimeMilliseconds());
var trim = _db.SortedSetRemoveRangeByRankAsync(key, 0, -(_maxItems + 1));
var expire = _db.KeyExpireAsync(key, _keepFor);
await Task.WhenAll(add, trim, expire);
```

`ZREMRANGEBYRANK 0 -4` removes everything from the lowest rank up to the fourth from the top, which keeps the newest three. It's the `LTRIM` of sorted sets.

```text
view laptop -> laptop
view mouse  -> mouse laptop
view laptop -> laptop mouse
view desk   -> desk laptop mouse
view lamp   -> lamp desk laptop
viewed since 09:04 -> lamp desk
```

The second view of the laptop moved it to the top with no duplicate, and when the lamp came in, the oldest item (the mouse) was dropped. Because the score is a time, "viewed since 09:04" is just a range by score.

This is a different expiry from Chapter 5's daily visitor sets. There, the expiry was set once (`EXPIRE NX`) because the day's set should vanish at a fixed time. Here, every view sets it again, so the history lasts as long as the user keeps coming back.

---

## 6.5 Delayed Jobs

"Send a reminder in 24 hours." "Retry the payment in 30 seconds." Chapter 4's queue runs jobs as soon as possible, but these need to wait. Put them in a sorted set with **the due time as the score**, and the jobs that are due are a range: from minus infinity to now.

The class is [`DelayedJobs`](src/SortedSets/DelayedJobs.cs). Scheduling is a `ZADD` with a unique job id in the member, as in Chapter 4, so two jobs with the same payload are never confused. Claiming due jobs takes two steps:

```csharp
// Step 1: which jobs are due? ZRANGE BYSCORE -inf now LIMIT 0 max.
var due = await _db.SortedSetRangeByScoreAsync(
    _key, double.NegativeInfinity, now.ToUnixTimeMilliseconds(), take: max);

// Step 2: claim them. Two workers may both see the same job in step 1, but only one ZREM can
// remove it, and only that worker gets true back. The removes go out in one round trip.
var removes = due.Select(raw => _db.SortedSetRemoveAsync(_key, raw)).ToArray();
await Task.WhenAll(removes);

return due
    .Where((_, i) => removes[i].Result)
    .Select(raw => ToJob(raw.ToString()))
    .ToList();
```

`ZREM` is the lock. Redis runs one command at a time, so if two workers both try to remove the same job, the first gets `true` and the second gets `false`. The test with four workers and 200 jobs checks that every job is claimed exactly once.

```text
scheduled 3, next due at 12:00:30
cancel 'close account' -> True
at 12:00 -> nothing due
at 12:01 -> retry payment
at 12:31 -> send reminder
left -> 0
```

Cancelling is a `ZREM` too. `NextDueAtAsync` reads the lowest score, so a worker with nothing to do can sleep until then instead of asking every second.

**What this doesn't cover.** Once a worker has claimed a job, the job is out of Redis. If the worker crashes before it finishes, the job is gone. That's the same weak spot Chapter 4 fixed for lists, and the same fix works: instead of running the job straight away, move it into Chapter 4's reliable queue. Doing the `ZREM` and the `LPUSH` as one step needs a transaction or a Lua script, which Chapters 12 and 13 cover.

---

## 6.6 Things to Watch For

- **Fast, but not free.** Adding, removing, scoring and ranking a member take time that grows with the logarithm of the size. Ranges also grow with how many members they return, so ask for the top 10, not the top 100,000.
- **Don't range the whole thing.** `ZRANGE 0 -1` on a big sorted set sends every member. Page with ranks or `skip` and `take`, or use `SortedSetScanAsync`.
- **Scores are doubles.** Keep them whole numbers. Above 2^53 they stop being exact, and decimals are never exact.
- **Memory.** Once a sorted set grows past a small size, each member is stored twice inside Redis: once in a hash table (for the score) and once in a skip list (for the order). A sorted set uses more memory than a set with the same members.
- **One sorted set is one key.** A leaderboard lives on one shard of a cluster, and combining boards needs them in the same hash slot, with braces as in Chapter 5. A single sorted set copes with millions of members, so this rarely matters.

---

## 6.7 Does It Work on Valkey and Garnet?

Almost all of it. I ran the sorted set commands against Redis 8.10.3, Valkey 9.2.0 and Garnet 2.2.13. All three agree on `ZADD` with every condition, `ZINCRBY`, `ZMSCORE`, `ZRANK` and `ZREVRANK` with `WITHSCORE`, the `ZRANGE` forms (by rank, by score, by name, `REV`, `LIMIT`), `ZRANGESTORE`, the pop and remove-range commands, `ZMPOP`, the union, intersection and difference commands with weights, and `ZINTERCARD`. Ties sort by name on all three.

The one difference:

| Feature | Redis 8.10 | Valkey 9.2 | Garnet 2.2 |
|---|---|---|---|
| `AGGREGATE COUNT` on `ZUNION`, `ZINTER` and their `STORE` versions | ✅ (since 8.8) | ❌ syntax error | ❌ syntax error |

It's the same story as Chapter 5's `SUNIONCARD`: new Redis features reach Valkey and Garnet later, if at all. The patterns in this chapter don't use `Count`, so they run on all three servers.

---

## 6.8 Running the Tests

```bash
dotnet test chapter-06/tests/SortedSets.Tests
```

With Docker running, there are 89 tests: 86 pass and 3 are skipped (the Redis-only test on Valkey and Garnet, and the "syntax error" test on Redis). The most interesting ones are:

- equal scores are ordered by name, and reversed with `REV`;
- `ZADD GT` keeps the best score, and `SortedSetUpdateAsync` tells you whether it changed;
- shared ranks come out as 1, 2, 3, 3, 5;
- viewing an item again moves it to the top without a duplicate;
- four workers and 200 due jobs, where every job is claimed exactly once.

---

## 6.9 What Changed Since the First Edition

| Then | Now |
|---|---|
| A sorted set of famous programmers, numbered 1 to 12 | A leaderboard, recently viewed items and delayed jobs |
| `SortedSetScan` to list every member | `SortedSetRangeByRankWithScoresAsync` for ranges, and `SortedSetScanAsync` only for walking big sets |
| `SortedSetIncrement` then `SortedSetDecrement` to change a score | `ZINCRBY` for points, and `ZADD GT` to keep only a best score |
| An intersection whose comment says it "doubles the key scores" | The same commands, with weights and aggregates explained |
| No mention of ties or score precision | Equal scores sort by name, shared ranks with `ZCOUNT`, and whole-number scores |
| `Console.ReadKey()` and a static `RedisStore` | One shared connection, as in Chapter 1 |

The classic sample is still in [`classic/7.RedisSortedSets`](../classic/7.RedisSortedSets).

---

## 6.10 Chapter Summary

- A sorted set is a set where each member has a score, and Redis keeps the members in score order. Equal scores sort by name.
- Ranks start at 0. `ZREVRANK` counts from the highest score, which is what a leaderboard wants.
- `ZINCRBY` adds points. `ZADD GT` keeps only the best score, in one command and without races.
- Players around me is one rank lookup plus one range. Shared ranks are one plus a `ZCOUNT` of higher scores.
- A board for a longer period is the union of shorter ones, with the scores summed.
- With the time as the score, a sorted set is a "recently viewed" list without duplicates, and a schedule of delayed jobs.
- `ZREM` returns true to only one caller, so it can hand each due job to exactly one worker.
- Keep scores whole numbers. Doubles are exact for integers up to 2^53.
- `AGGREGATE COUNT` is new in Redis 8.8 and missing from Valkey 9.2 and Garnet 2.2. Everything else behaves the same on all three.

## Up Next: Chapter 7 — HyperLogLog and Bitmaps

Chapter 5 counted unique visitors exactly with sets, at the cost of storing every visitor id. Chapter 7 counts them in 12 KB per key with **HyperLogLog**, at an error of about 1%, and uses **bitmaps** to track daily active users with one bit per user.
