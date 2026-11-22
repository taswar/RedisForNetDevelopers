# Chapter 2 — Strings and Counters

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** how to store, read and expire values with Redis strings, and how to use them for the three jobs they do best: **caching**, **counting** and **guarding** (rate limits and "do this only once"). Every example runs against Redis, Valkey and Garnet.

---

## 2.1 Why Start with Strings

A Redis **string** is the simplest value you can store: a key that points to some bytes. It can hold text, a number, a JSON document or a small file, up to 512 MB. (In the first edition of this series this took two posts, one for text and one for numbers. It's one chapter now because the commands work together.)

Strings are also the type you'll use most. Cache entries, counters, flags, tokens and locks are all strings. If you learn only one Redis type well, make it this one.

The code for this chapter is in [`chapter-02/src/StringsAndCounters`](src/StringsAndCounters). Start a server and run it:

```bash
docker compose up -d
cd chapter-02/src/StringsAndCounters
dotnet run
```

---

## 2.2 SET and GET

```csharp
await db.StringSetAsync("chapter02:name", "Redis", TimeSpan.FromMinutes(5));
Console.WriteLine($"GET -> {await db.StringGetAsync("chapter02:name")}");
```

```text
GET -> Redis
```

The third argument is a **time to live**. Redis deletes the key when it runs out, so you don't need a cleanup job. Give every cache entry one.

> ⚠️ **A plain `SET` removes the expiry.** If a key has 5 minutes left and you call `StringSetAsync(key, value)` without a time to live, the key now lives forever. When you update a value and want to keep its timer, pass `keepTtl: true`.

### Getting the old value back

Sometimes you want to replace a value and see what was there. The first edition used `GETSET`, which Redis has deprecated. The replacement is `SET ... GET`, which is `StringSetAndGetAsync`:

```csharp
var previous = await db.StringSetAndGetAsync("chapter02:name", "Valkey", TimeSpan.FromMinutes(5));
Console.WriteLine($"SET GET returned the old value -> {previous}");
```

```text
SET GET returned the old value -> Redis
```

It's a single command, so nobody can change the value between the read and the write.

---

## 2.3 Setting a Value Only If the Key Is Missing

Pass `When.NotExists` and Redis sets the key only if it isn't there. The result tells you whether you won:

```csharp
Console.WriteLine($"first  -> {await db.StringSetAsync("chapter02:lock", "a", TimeSpan.FromSeconds(30), When.NotExists)}");
Console.WriteLine($"second -> {await db.StringSetAsync("chapter02:lock", "b", TimeSpan.FromSeconds(30), When.NotExists)}");
```

```text
first  -> True
second -> False
```

This is `SET ... NX`, and it's the building block for "only one caller gets through". We'll use it in section 2.8.

> 💡 The first edition passed `TimeSpan.MaxValue` here to mean "no expiry". Don't: leave the expiry out, or give a real one. A key that is meant to be temporary should always have a time to live.

---

## 2.4 Many Keys in One Round Trip

`MSET` and `MGET` write and read several keys with one network call:

```csharp
await db.StringSetAsync([
    new KeyValuePair<RedisKey, RedisValue>("chapter02:a", "x"),
    new KeyValuePair<RedisKey, RedisValue>("chapter02:b", "y"),
]);
var values = await db.StringGetAsync(["chapter02:b", "chapter02:a", "chapter02:missing"]);
```

```text
MGET -> y, x, (nil)
```

Values come back in the order you asked for. A key that doesn't exist gives a `RedisValue` where `HasValue` is `false`, so check that instead of comparing with an empty string. Chapter 11 covers pipelining, which makes this idea work for any mix of commands.

---

## 2.5 Caching with JSON

The most common use of a string is a cache in front of something slow. The pattern is called **cache-aside**: look in Redis first, and only call the slow source on a miss.

```csharp
public sealed class JsonCache(IDatabase db)
{
    public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan timeToLive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);

        var cached = await db.StringGetAsync(key);
        if (cached.HasValue)
        {
            return JsonSerializer.Deserialize<T>(cached.ToString())
                ?? throw new InvalidOperationException($"The value in '{key}' is JSON null.");
        }

        var value = await factory();
        await db.StringSetAsync(key, JsonSerializer.Serialize(value), timeToLive);
        return value;
    }
}
```

Using it:

```csharp
var user = await cache.GetOrCreateAsync("chapter02:user:42", LoadFromSlowDatabase, TimeSpan.FromMinutes(10));
```

Three calls, and a database that takes 200 ms to answer:

```text
call 1: Taswar in 272 ms (database hit 1 time(s))
call 2: Taswar in 8 ms (database hit 1 time(s))
call 3: Taswar in 1 ms (database hit 1 time(s))
```

Your timings will differ, but the shape won't: one slow call, then fast ones, and the database is asked once.

Things to know before you use this in production:

- **Serialization.** We use `System.Text.Json`, which is built in. The first edition used Newtonsoft.Json; you no longer need an extra package.
- **Stampedes.** If 100 requests miss at the same moment, all 100 call the factory. For a cheap query that's fine. For an expensive one, you want only one caller to rebuild the value. Chapter 14 shows how HybridCache does that for you.
- **Invalidation.** When the data changes, delete the key (`KeyDeleteAsync`) or let the time to live run out. Pick a time to live you can live with if the data is stale for that long.
- **Not for queries.** A string holding JSON is opaque to Redis: you can only read it or write it whole. If you need to read one field, or search, use a hash (Chapter 3) or Redis JSON (Chapter 17).

---

## 2.6 Counters

If a string holds a whole number, Redis can add to it in place. The five commands:

```csharp
Console.WriteLine($"INCR        -> {await db.StringIncrementAsync("chapter02:counter")}");
Console.WriteLine($"INCRBY 10   -> {await db.StringIncrementAsync("chapter02:counter", 10)}");
Console.WriteLine($"DECR        -> {await db.StringDecrementAsync("chapter02:counter")}");
Console.WriteLine($"INCRBYFLOAT -> {await db.StringIncrementAsync("chapter02:price", 1.5)}");
Console.WriteLine($"INCRBYFLOAT -> {await db.StringIncrementAsync("chapter02:price", 0.25)}");
```

```text
INCR        -> 1
INCRBY 10   -> 11
DECR        -> 10
INCRBYFLOAT -> 1.5
INCRBYFLOAT -> 1.75
```

A key that doesn't exist counts as zero, so the first `INCR` gives 1. There's no need to create it first. A `long` overload does `INCRBY`, and a `double` overload does `INCRBYFLOAT`.

### Why this is better than read, add, write

The code you might write without Redis commands looks like this:

```csharp
// Don't do this.
var current = (long?)await db.StringGetAsync(key) ?? 0;
await db.StringSetAsync(key, current + 1);
```

If two requests run it at once, both read 41, both write 42, and a view is lost. `INCR` does the read, the add and the write as **one command**, and Redis runs each command atomically, so the count stays exact however many app instances call it.

Here's a page view counter and a test of that claim: 1000 concurrent hits.

```csharp
public sealed class PageViewCounter(IDatabase db)
{
    public Task<long> HitAsync(string page) => db.StringIncrementAsync($"pageviews:{page}");

    public async Task<long> GetAsync(string page) =>
        (long?)await db.StringGetAsync($"pageviews:{page}") ?? 0;
}
```

```csharp
await Task.WhenAll(Enumerable.Range(0, 1000).Select(_ => views.HitAsync("/home")));
Console.WriteLine($"1000 concurrent hits -> {await views.GetAsync("/home")} views");
```

```text
1000 concurrent hits -> 1000 views
```

Counters have two limits worth knowing: they hold 64-bit integers, and calling `INCR` on a key that holds text like `"hello"` fails with an error.

---

## 2.7 Rate Limiting

A **rate limiter** says "each client gets N requests per time window". A counter with an expiry is all you need: count the requests, and let the counter disappear when the window ends.

```csharp
public async Task<RateLimitResult> TryAcquireAsync(string clientId)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

    var key = $"ratelimit:{clientId}";

    // Both commands go out together. EXPIRE ... NX sets the expiry only when the key has none,
    // so the counter can never be left behind without a time limit, even if the app
    // crashes between the two commands or a later request arrives first.
    var increment = _db.StringIncrementAsync(key);
    var expire = _db.KeyExpireAsync(key, _window, ExpireWhen.HasNoExpiry);
    await Task.WhenAll(increment, expire);

    var count = await increment;
    return new RateLimitResult(count <= _limit, count, Math.Max(0, _limit - count));
}
```

Three requests allowed per 10 seconds, five requests made:

```text
request 1: allowed=True, remaining=2
request 2: allowed=True, remaining=1
request 3: allowed=True, remaining=0
request 4: allowed=False, remaining=0
request 5: allowed=False, remaining=0
```

The detail that matters is the second command. The obvious version is "increment, and if the result is 1, set the expiry". But if the app crashes between those two steps, the counter has no expiry and that client is blocked **forever**. `ExpireWhen.HasNoExpiry` (the `NX` option of `EXPIRE`, available in Redis 7 and later) sets the timer only when there isn't one, so every request repairs the problem.

This is a **fixed window** limiter, and it has a known weakness: a client can send a full allowance at the end of one window and another at the start of the next, so for a moment it gets twice the rate. That's fine for protecting a login form or a free API tier. For smoother limits, Chapter 13 builds a sliding-window version with a Lua script. ASP.NET Core also has a built-in rate limiter, which Chapter 15 covers.

---

## 2.8 Doing Something Only Once

Payment providers, webhook senders and message queues often deliver the same message twice. If sending an email or shipping an order twice is a problem, you need to remember which messages you've handled. `SET ... NX` with an expiry is exactly that:

```csharp
public Task<bool> TryClaimAsync(string key, TimeSpan timeToLive) =>
    db.StringSetAsync($"claim:{key}", "1", timeToLive, When.NotExists);
```

```csharp
Console.WriteLine($"first delivery  -> process? {await guard.TryClaimAsync("webhook-1001", TimeSpan.FromMinutes(1))}");
Console.WriteLine($"second delivery -> process? {await guard.TryClaimAsync("webhook-1001", TimeSpan.FromMinutes(1))}");
```

```text
first delivery  -> process? True
second delivery -> process? False
```

Only one caller gets `true`, even if a hundred arrive at the same instant. The time to live is how long you remember: long enough to cover the sender's retries, short enough that the key doesn't pile up.

> ⚠️ **This is not a full distributed lock.** If the first caller crashes after claiming, nobody retries until the key expires. That's usually the right behavior for "do it once", but it's the wrong tool for protecting a critical section. Chapter 12 covers locks and optimistic concurrency properly.

---

## 2.9 Does It Work on Valkey and Garnet?

Yes. The test project for this chapter has 36 tests, and the 30 that talk to a server run against **Redis 8, Valkey 9 and Garnet**. All of them pass on all three, including `SET ... GET`, `EXPIRE ... NX`, `INCRBYFLOAT` and 500 concurrent increments.

Run them yourself with Docker running:

```bash
dotnet test chapter-02/tests/StringsAndCounters.Tests
```

---

## 2.10 What Changed Since the First Edition

If you read the 2015 posts, here's what's different:

| Then | Now |
|---|---|
| `GETSET` | `SET ... GET` (`StringSetAndGetAsync`) |
| `TimeSpan.MaxValue` for "no expiry" | Leave the expiry out, or give a real one |
| Newtonsoft.Json | `System.Text.Json` |
| Blocking calls and `Console.ReadKey()` | `async` / `await` everywhere |
| A static `RedisStore` class | One shared connection, as in Chapter 1 |

The classic samples are still in [`classic/2.RedisString`](../classic/2.RedisString) and [`classic/3.RedisStringsAsInt`](../classic/3.RedisStringsAsInt).

---

## 2.11 Chapter Summary

- A Redis string holds text, numbers or JSON, up to 512 MB.
- `SET` with a time to live makes a cache entry that cleans itself up. A plain `SET` on an existing key **removes** its expiry.
- `SET ... GET` replaces the old `GETSET`; `When.NotExists` (`SET ... NX`) sets a key only if it's missing.
- `INCR`, `INCRBY`, `DECR` and `INCRBYFLOAT` change a number atomically, so counters stay exact with many callers.
- A counter plus an expiry makes a rate limiter. Use `EXPIRE ... NX` so a crash can't leave a counter without a time limit.
- `SET ... NX` with an expiry makes an idempotency guard for "process this only once".

## Up Next: Chapter 3 — Hashes

A string holds one value. When you have an object with several fields, such as a user with a name, an email and a last-login time, a hash stores them under one key, and lets you read or change a single field without touching the rest. Chapter 3 also covers per-field expiration, which arrived in Redis 7.4.
