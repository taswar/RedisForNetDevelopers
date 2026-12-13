# Chapter 5 — Sets

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** how Redis sets work, how to combine them with intersection, union and difference **inside Redis** instead of in your app, and three patterns built on that: a **tag index**, **unique visitors** per day, and **"people you may know"**. You'll also meet two new commands that only Redis 8.10 has so far.

---

## 5.1 What a Set Is

A Redis **set** is a collection of unique strings with no order. Add a value twice and the set still holds it once. Ask for the members and they come back in whatever order Redis keeps them in.

```text
chapter05:colors   { red, green, blue }        SADD red   → 0, nothing changes
```

That sounds like less than a list, but it buys you two things a list can't do quickly:

- **Is this value a member?** One command, and it takes the same time whether the set has ten members or ten million.
- **Combine sets.** What two sets have in common (intersection), everything in either (union), and what's in one but not the other (difference), each in one command that runs on the server.

The second one is what makes sets useful. When your question sounds like "which items have *all* of these tags" or "which of my friends' friends don't I know yet", it's a set question, and Redis can answer it without sending every member to your app.

A set can hold over four billion members. As with hashes and lists, a set that becomes empty is deleted.

The code for this chapter is in [`chapter-05/src/Sets`](src/Sets):

```bash
docker compose up -d
cd chapter-05/src/Sets
dotnet run
```

---

## 5.2 The Basic Commands

```csharp
await db.SetAddAsync(colors, ["red", "green", "blue"]);   // SADD: returns how many were new
await db.SetAddAsync(colors, "red");                      // false: already there
await db.SetContainsAsync(colors, "green");               // SISMEMBER
await db.SetContainsAsync(colors, ["red", "pink"]);       // SMISMEMBER: several at once
await db.SetLengthAsync(colors);                          // SCARD
await db.SetRemoveAsync(colors, "green");                 // SREM
await db.SetMembersAsync(colors);                         // SMEMBERS: every member
```

```text
SADD red green blue -> 3 added
SADD red again      -> False   (already there, nothing changes)
SISMEMBER green     -> True
SMISMEMBER red pink -> True False
SCARD               -> 3
SREM green          -> True
SMEMBERS            -> blue red
```

The demo sorts members before printing them. Redis doesn't promise any order, so neither should your code. Sort in the app if you need to show or compare them.

### Random members, moving and scanning

```csharp
await db.SetMoveAsync(raffle, winners, "ticket-10");   // SMOVE: from one set to another, in one step
await foreach (var t in db.SetScanAsync(raffle, "ticket-1*")) { }   // SSCAN with a pattern
await db.SetRandomMembersAsync(raffle, 3);             // SRANDMEMBER: look, don't take
await db.SetPopAsync(raffle, 2);                       // SPOP: take and remove
```

```text
SMOVE ticket-10 to winners -> True
SMOVE ticket-10 again      -> False   (no longer in the source)
SSCAN MATCH ticket-1*      -> ticket-1   (ticket-10 has moved)
SRANDMEMBER 3 -> ticket-4 ticket-5 ticket-7   (they stay in the set)
SPOP 2        -> ticket-2 ticket-5   (they are removed)
SCARD         -> 7
```

Your random picks will differ. A few details are worth knowing:

- `SMOVE` moves the member you name. It isn't random. It returns `false` if the member wasn't in the source set.
- `SPOP` removes what it returns, so two app instances drawing raffle winners at the same time never get the same ticket.
- `SRANDMEMBER` with a positive count never repeats a member. With a **negative** count it can, and it returns exactly that many, even more than the set holds.
- `SetScanAsync` returns an `IAsyncEnumerable` and fetches the set in pages behind the scenes. Use it instead of `SMEMBERS` on large sets (see 5.7).

---

## 5.3 Combining Sets

Here are two people's skills:

```csharp
await db.SetAddAsync(alice, ["csharp", "sql", "redis", "docker"]);
await db.SetAddAsync(bob,   ["typescript", "css", "redis", "docker"]);

await db.SetCombineAsync(SetOperation.Intersect, alice, bob);    // SINTER
await db.SetCombineAsync(SetOperation.Union, alice, bob);        // SUNION
await db.SetCombineAsync(SetOperation.Difference, alice, bob);   // SDIFF
await db.SetCombineAndStoreAsync(SetOperation.Intersect, shared, alice, bob);   // SINTERSTORE
await db.SetIntersectionLengthAsync([alice, bob]);               // SINTERCARD
```

```text
SINTER  -> docker redis
SUNION  -> csharp css docker redis sql typescript
SDIFF   -> csharp sql   (alice has, bob does not)
SINTERSTORE -> 2 stored in chapter05:skills:shared
SINTERCARD  -> 2
SUNIONCARD  -> 6   (Redis 8.10+)
```

Each of these takes any number of keys, not just two. The rules:

- **Intersection** is what every set has. **Union** is what any set has. **Difference** is the *first* set minus all the others, so the order of the keys matters: `SDIFF alice bob` is `csharp sql`, and `SDIFF bob alice` is `css typescript`.
- **A missing key counts as an empty set.** An intersection with a missing key is empty, and a union or difference just ignores it. You never have to check that a key exists first.
- **The `STORE` versions** write the result to a key and return its size. They **overwrite** the destination, and if the result is empty they delete it.
- **`SINTERCARD`** returns only the *size* of the intersection, and takes an optional limit: Redis stops counting once it gets there. That's all a "100+ results" label needs.

### New in Redis 8.10: `SUNIONCARD` and `SDIFFCARD`

Until recently only the intersection had a counting command. To count a union you had to store it with `SUNIONSTORE` (which returns the size) and then delete it. Redis 8.10 adds `SUNIONCARD` and `SDIFFCARD`, and StackExchange.Redis 3.4 has a method for all three:

```csharp
await db.SetCombineLengthAsync(SetOperation.Union, [alice, bob]);        // SUNIONCARD
await db.SetCombineLengthAsync(SetOperation.Difference, [alice, bob]);   // SDIFFCARD
await db.SetCombineLengthAsync(SetOperation.Union, keys, limit: 1000);   // stop at 1000
```

`SUNIONCARD` also accepts `APPROX` (the `approximate` argument), which asks for an estimate instead of an exact count.

These are the newest commands in the book, and **only Redis has them**. Valkey 9.2 and Garnet 2.2 answer `ERR unknown command`. That's why the unique visitors code below uses `SUNIONSTORE` and works everywhere. If you only run Redis 8.10 or later, swap it for `SetCombineLengthAsync`.

---

## 5.4 Tags

A blog post has tags, and you want to find posts by tag: "everything tagged `redis` and `dotnet`". The trick is to keep **two** kinds of set:

```text
tags:demo:item:post-1   { redis, dotnet, caching }     what tags does post-1 have?
tags:demo:tag:redis     { post-1, post-2, post-4 }     which posts have the redis tag?
tags:demo:tag:dotnet    { post-1, post-3, post-4 }
```

The second kind is the **index**. "Posts tagged `redis` AND `dotnet`" is the intersection of two tag sets. "OR" is the union, and "but NOT" is the difference. The class is [`TagIndex`](src/Sets/TagIndex.cs):

```csharp
public async Task TagAsync(string itemId, params string[] tags)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
    var clean = Clean(tags);

    // One SADD for the item's own set, then one SADD per tag set. They all go out together in one round trip.
    var writes = new List<Task> { _db.SetAddAsync(ItemKey(itemId), clean.Select(t => (RedisValue)t).ToArray()) };
    writes.AddRange(clean.Select(tag => _db.SetAddAsync(TagKey(tag), itemId)));
    await Task.WhenAll(writes);
}

public async Task<IReadOnlyList<string>> ItemsWithAllAsync(params string[] tags) =>
    Sorted(await _db.SetCombineAsync(SetOperation.Intersect, TagKeys(tags)));
```

`Clean` trims tags and makes them lower case, so `Redis`, ` redis ` and `REDIS` are one tag. Without that, a set would happily hold all three.

```text
tags of post-2          -> docker redis   (normalized to lower case)
redis AND dotnet        -> post-1 post-4
docker OR aspire        -> post-2 post-3
redis but NOT dotnet    -> post-2
count redis AND dotnet  -> 2
after untagging post-4  -> post-1
```

`UntagAsync` removes the tag from both sides. Those writes are separate commands, so if the app stopped halfway the two sides could disagree until the next write. For tags that's usually fine. Chapter 12 shows how to make several writes happen all or nothing with a transaction.

---

## 5.5 Unique Visitors

How many different people visited the home page today? A counter from Chapter 2 counts *visits*. A set counts *visitors*, because the same visitor id added twice is still one member.

```text
visitors:home:2027-01-04   { ana, ben, cy }
visitors:home:2027-01-05   { ben, dee }
```

One set per page per day, and each set expires after the retention period. The class is [`UniqueVisitors`](src/Sets/UniqueVisitors.cs):

```csharp
public async Task<bool> RecordAsync(string page, string visitorId, DateOnly day)
{
    var key = Key(page, day);

    // SADD returns true only if the visitor was not in the set yet. The expiry is set once, when the
    // day's set gets its first member (EXPIRE NX), and later visits leave it alone.
    var add = _db.SetAddAsync(key, visitorId);
    var expire = _db.KeyExpireAsync(key, _retention, ExpireWhen.HasNoExpiry);
    await Task.WhenAll(add, expire);
    return add.Result;
}
```

That's the same "set the expiry only if there isn't one" pattern as the rate limiter in Chapter 2.

Visitors over a **range** of days is the interesting part. You can't add the daily counts: someone who came on Monday and Tuesday would count twice. You need the size of the **union** of the daily sets:

```csharp
// SUNIONSTORE builds the union inside Redis and returns its size, so the visitor ids never travel
// to the app. The temporary key is deleted in the same round trip.
var temp = $"visitors:{page}:tmp:{Guid.NewGuid():N}";
var union = _db.SetCombineAndStoreAsync(SetOperation.Union, temp, days);
var delete = _db.KeyDeleteAsync(temp);
await Task.WhenAll(union, delete);
return union.Result;
```

Both commands go out together, and Redis runs them in the order they were sent, so the delete always comes after the union. Returning visitors, who came on both days, is the size of the intersection, `SINTERCARD`.

```text
monday  ana  -> new today
monday  ben  -> new today
monday  ana  -> seen already
monday  cy   -> new today
monday  ana  -> seen already
unique monday          -> 3
unique tuesday         -> 2
unique monday-tuesday  -> 4   (not 3 + 2: ben counts once)
came back on tuesday   -> 1
monday set expires in  -> 30 days
```

**How big does this get?** A set stores every visitor id, so a page with a million visitors a day needs tens of megabytes per day. If you only need the count and can live with an error of about 1%, Chapter 7's **HyperLogLog** does the same job in at most 12 KB per key. Use a set when you need the exact number, or the ids themselves.

---

## 5.6 People You May Know

Each user has a set of friends. A friendship goes both ways, so `AddFriendshipAsync` writes it to both sets:

```text
friends:demo:ana   { ben, cy, dee }
friends:demo:ben   { ana, cy, eve }
friends:demo:cy    { ana, ben, eve, fay }
friends:demo:dee   { ana, gus }
```

**Mutual friends** of ana and eve are an intersection: `SINTER friends:demo:ana friends:demo:eve` gives `ben cy`.

**People ana may know** take a little more. They are the friends of ana's friends (a union), minus the people ana already knows (a difference), minus ana. Then rank them by how many friends they share with ana. Here is the heart of [`FriendGraph`](src/Sets/FriendGraph.cs):

```csharp
// Step 1, in one round trip: put the union of all my friends' friend sets in a temporary key,
// subtract my own friend set from it (SDIFF), and delete the temporary key.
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
```

```text
ana's friends          -> ben cy dee
ana and eve mutual     -> ben cy
suggest eve  -> 2 mutual friend(s)
suggest fay  -> 1 mutual friend(s)
suggest gus  -> 1 mutual friend(s)
```

Two round trips, whatever the number of friends, and only the candidates travel to the app, never the full friend lists.

This works well for friend lists in the hundreds. A network where people have thousands of friends makes the union big, and the second step sends one `SINTERCARD` per candidate. At that size you'd work out the suggestions ahead of time in a background job and store them, or use a graph database.

---

## 5.7 Things to Watch For

- **Membership is fast; combining is not free.** `SADD`, `SREM`, `SISMEMBER` and `SCARD` take the same time at any size. `SINTER` grows with the size of the *smallest* set times the number of sets, and `SUNION` and `SDIFF` grow with the total size of all of them. Combining two sets of a million members holds up other commands while it runs.
- **Don't `SMEMBERS` a huge set.** It sends every member in one reply. Use `SetScanAsync`, which fetches pages with `SSCAN`. A scan can return a member twice if the set changes during it, so be ready for duplicates.
- **No order.** If you need members sorted by score or time, you want a sorted set: Chapter 6.
- **Combining in a cluster.** In a Redis cluster, a command that uses several keys only works if all the keys are in the same **hash slot**. Put the shared part of the name in braces, for example `tags:{demo}:tag:redis` and `tags:{demo}:tag:dotnet`. Only the part in braces decides the slot, so those keys land together. The catch is that everything with the same braces lives on one shard. The code in this chapter runs on a single server and doesn't use braces.

---

## 5.8 Does It Work on Valkey and Garnet?

Almost everything does. I ran every set command against Redis 8.10.3, Valkey 9.2.0 and Garnet 2.2.13. `SADD`, `SMISMEMBER`, the combining commands and their `STORE` versions, `SINTERCARD` with a limit, `SMOVE`, `SPOP` and `SRANDMEMBER` with counts, and `SSCAN` with a pattern all behave the same.

The one difference is the newest commands:

| Command | Redis 8.10 | Valkey 9.2 | Garnet 2.2 |
|---|---|---|---|
| `SUNIONCARD`, `SDIFFCARD` | ✅ | ❌ unknown command | ❌ unknown command |

The tests show both sides: one checks that `SetCombineLengthAsync` works on Redis, and another checks that Valkey and Garnet reject it. If they add it later, that second test will fail and tell us to update this table. The three patterns in this chapter don't use these commands, so they run on all three servers.

---

## 5.9 Running the Tests

```bash
dotnet test chapter-05/tests/Sets.Tests
```

With Docker running, there are 83 tests: 80 pass and 3 are skipped (the Redis-only test on Valkey and Garnet, and the "unknown command" test on Redis). The most interesting ones are:

- an empty result from a `STORE` command deletes the destination key;
- `SINTERCARD` with a limit stops counting at 10 when the real answer is 50;
- tags in different cases end up as one tag;
- a visitor on Monday and Tuesday counts once, and the temporary union key is gone afterwards;
- "people you may know" leaves out your friends and you, and ranks the rest by mutual friends.

---

## 5.10 What Changed Since the First Edition

| Then | Now |
|---|---|
| `SetCombine`, `SetMove`, `SetPop` as blocking calls | The same commands as `async` methods |
| `SetPop` takes one member | `SetPopAsync(key, count)` takes several in one command |
| `SetScan` with a pattern, returning a blocking sequence | `SetScanAsync`, an `IAsyncEnumerable` you read with `await foreach` |
| One `SetContains` call per value | `SMISMEMBER` checks several values in one command |
| Combine the sets, then count the members in the app | `SINTERCARD` counts on the server, with an optional limit. Redis 8.10 adds `SUNIONCARD` and `SDIFFCARD` |
| Sets of numbers and letters | Tags, unique visitors and "people you may know" |
| `Console.ReadKey()` and a static `RedisStore` | One shared connection, as in Chapter 1 |

The classic sample is still in [`classic/6.RedisSet`](../classic/6.RedisSet).

---

## 5.11 Chapter Summary

- A set holds each value once, in no order, and answers "is this a member?" in the same time at any size.
- Intersection, union and difference run on the server and take any number of keys. A missing key is an empty set, and the order of keys matters for difference.
- The `STORE` versions save the result and return its size. `SINTERCARD` returns only the size, and can stop at a limit.
- Tags are two kinds of set, one per item and one per tag. The per-tag sets are the index.
- One set per day counts unique visitors exactly. The union of the daily sets counts them across days.
- "People you may know" is a union minus a difference, ranked with `SINTERCARD`.
- Use `SSCAN` instead of `SMEMBERS` on big sets, and hash tags in braces for multi-key commands in a cluster.
- `SUNIONCARD` and `SDIFFCARD` are new in Redis 8.10. Valkey 9.2 and Garnet 2.2 don't have them yet. Everything else behaves the same on all three.

## Up Next: Chapter 6 — Sorted Sets and Leaderboards

A set has no order. A **sorted set** gives every member a score and keeps them ordered by it, so "top 10", "rank of this player" and "everything between two times" are each one command. Chapter 6 builds a leaderboard, and a "recently viewed" list that never holds the same item twice.
