# Chapter 3 — Hashes

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** how to store an object in a Redis hash and read or change one field at a time, how to use a hash as a set of counters, and how to give **each field its own expiry**, a feature that arrived in Redis 7.4 and changes what a hash can do. We'll also see the first place where Redis, Valkey and Garnet differ.

---

## 3.1 Why Hashes

In Chapter 2 we cached a user as a JSON string. It works, but Redis sees the JSON as one opaque blob: to change the user's plan you read all of it, change it in your app, and write all of it back. Two requests doing that at once can overwrite each other.

A **hash** is a key that holds a small collection of **fields**, each with its own value. It's the closest Redis type to an object, a row, or a `Dictionary<string, string>`:

```text
user:demo
  name      -> Taswar
  email     -> taswar@example.com
  plan      -> pro
  logins    -> 2
  createdAt -> 1795340686
```

You can read one field, change one field, or add one to a counter, and Redis never touches the others. That's the main reason to choose a hash over a JSON string.

The code for this chapter is in [`chapter-03/src/Hashes`](src/Hashes):

```bash
docker compose up -d
cd chapter-03/src/Hashes
dotnet run
```

---

## 3.2 Storing an Object

Our user store keeps one user per hash, with the user id in the key:

```csharp
public async Task SaveAsync(string userId, string name, string email, string plan)
{
    var key = Key(userId);

    var fields = db.HashSetAsync(key,
    [
        new HashEntry("name", name),
        new HashEntry("email", email),
        new HashEntry("plan", plan),
    ]);
    var created = db.HashSetAsync(key, "createdAt", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), When.NotExists);
    await Task.WhenAll(fields, created);
}
```

Two commands, two jobs:

- **`HSET`** writes several fields in one command. It creates the hash if it doesn't exist, and overwrites fields that do.
- **`HSETNX`** (`When.NotExists`) writes a field only if it's missing. We use it for `createdAt`, so saving the user again later never resets it.

Reading is just as direct:

```csharp
var entries = await db.HashGetAllAsync(Key(userId));   // HGETALL: every field
var email   = await db.HashGetAsync(Key(userId), "email"); // HGET: one field
```

```text
email only   -> taswar@example.com
whole object -> UserProfile { Name = Taswar, Email = taswar@example.com, Plan = pro, LoginCount = 2, CreatedAt = 11/22/2026 9:47:10 AM +00:00 }
saved again  -> logins 2, created time kept
```

`HashGetAllAsync` returns an empty array for a key that doesn't exist, so `GetAsync` returns `null` for an unknown user. Redis has no "empty hash": a hash with no fields is deleted.

Changing one field never loads the others:

```csharp
public Task<bool> ChangePlanAsync(string userId, string plan) =>
    db.HashSetAsync(Key(userId), "plan", plan);

public Task<long> RecordLoginAsync(string userId) =>
    db.HashIncrementAsync(Key(userId), "logins");
```

`HashIncrementAsync` is `HINCRBY`: the same atomic counter as `INCR` in Chapter 2, but for a single field. Two servers can count logins for the same user at the same moment and nothing is lost. There's also a `double` overload for `HINCRBYFLOAT`.

> ⚠️ **Every value is a string.** A hash field holds text or bytes, not a nested object or a list. `year` looks like a number only because Redis can read `"2016"` as one when you ask it to add. You do the converting, as `GetAsync` does with `(long)logins`.

---

## 3.3 A Hash as a Set of Counters

A hash doesn't have to be an object. When the fields are things you're counting, it's a compact way to keep many counters under one key. A shopping cart is the classic example: each field is a product id, each value is a quantity.

```csharp
public async Task<long> AddAsync(string cartId, string productId, long quantity = 1)
{
    var key = Key(cartId);

    var newQuantity = _db.HashIncrementAsync(key, productId, quantity);
    var expire = _db.KeyExpireAsync(key, _idleTimeout);
    await Task.WhenAll(newQuantity, expire);

    return await newQuantity;
}
```

Adding a product that isn't in the cart creates the field, and adding one that is increases its quantity. Both go out in the same round trip as a `KeyExpire`, so every change restarts the cart's idle timer, and an abandoned cart cleans itself up.

```text
sku-mouse x 3
different products -> 1
```

(The demo adds a keyboard and two mice, then one more mouse, then removes the keyboard: `HDEL` through `HashDeleteAsync`. `HLEN`, `HashLengthAsync`, counts the fields.)

Notice that the expiry here applies to the **whole hash**. Until Redis 7.4 that was the only choice: a hash has one timer, on the key. Section 3.6 shows what changed.

---

## 3.4 Hash or JSON String?

| | Hash | JSON string (Chapter 2) |
|---|---|---|
| Read one field | `HGET`, nothing else is sent | Load and parse everything |
| Change one field | `HSET`, atomic | Read, change, write back: can lose updates |
| Add to a number in it | `HINCRBY`, atomic | Not possible without reading it |
| Nested objects and lists | No: flat fields of text | Yes |
| Expire one part of it | Yes, per field (section 3.6) | No |
| Load it all in one call | `HGETALL` | `GET` |
| Works with any serializer | You map each field yourself | `System.Text.Json` does it |

A good rule: if you mostly read and write the **whole object**, use a JSON string. If you often touch **single fields**, count things inside it, or have many small updates, use a hash. If you need to **search** inside the objects, neither is the answer: that's Redis JSON and the Query Engine, in Part 4.

---

## 3.5 Things to Watch For

- **`HGETALL` on a big hash.** It returns every field in one go, and Redis does nothing else while it runs. For a hash with thousands of fields, use `HashScanAsync` (`HSCAN`), which walks the hash in small batches.
- **One huge hash is one hot key.** In a cluster, a key lives on one shard, so putting all your data in a single hash gives you no scaling. Prefer one hash per object (`user:42`, `cart:abc`) over one hash for everything.
- **Small hashes are cheap.** Redis stores small hashes in a very compact form, so a million small hashes often use less memory than a million JSON strings. Don't be afraid of many small hashes.
- **No type inside a field.** Nothing stops you writing `"abc"` into a field you also increment, and `HINCRBY` on it returns an error. Keep the field names and meanings in one class, as `UserProfileStore` does.

---

## 3.6 Per-Field Expiration

A normal Redis key can have a time to live. Until Redis 7.4, a hash's fields could not: you could expire the whole hash or nothing. If you wanted a thousand short-lived items to expire independently, you needed a thousand keys.

Now each field can have its own timer. The commands are `HEXPIRE` (seconds), `HPEXPIRE` (milliseconds), `HTTL` and `HPTTL` (time left), `HPERSIST` (remove the timer) and `HEXPIRETIME`. In C#:

```csharp
var result = await db.HashFieldExpireAsync(key, ["short"], TimeSpan.FromSeconds(1));
var left   = await db.HashFieldGetTimeToLiveAsync(key, ["short", "long", "missing"]);
var kept   = await db.HashFieldPersistAsync(key, ["short"]);
```

`HashFieldGetTimeToLiveAsync` answers in milliseconds, with two special values: **-1** means the field exists but has no timer, and **-2** means there's no such field. `HashFieldExpireAsync` returns one `ExpireResult` per field: `Success`, `NoSuchField`, `ConditionNotMet` (when you used a condition like `ExpireWhen.HasNoExpiry` and it didn't hold) or `Due` (the time was already past).

### Example: holding seats while a customer pays

When someone starts buying a ticket, you hold the seat for ten minutes. If they don't pay, the seat goes back on sale. With per-field expiry, an event is one hash: each field is a seat, its value is the user holding it, and each field has its own timer.

```csharp
public async Task<bool> TryHoldAsync(string eventId, string seat, string userId, TimeSpan holdFor)
{
    var key = Key(eventId);

    var claimed = db.HashSetAsync(key, seat, userId, When.NotExists);
    var timer = db.HashFieldExpireAsync(key, [seat], holdFor, ExpireWhen.HasNoExpiry);
    await Task.WhenAll(claimed, timer);

    return await claimed;
}
```

It's the same shape as the rate limiter in Chapter 2: `HSETNX` claims the seat, so only one caller wins, and `HEXPIRE ... NX` puts the timer on a field only if it has none. They're sent together, and if the app crashes between them, the next call still adds the timer, so a hold can never be left behind forever.

Booking the seat means removing its timer:

```csharp
var results = await db.HashFieldPersistAsync(Key(eventId), [seat]);
return results[0] == PersistResult.Success;
```

Here's the demo, with a 2-second hold so you can watch it expire:

```text
ana holds A1 for 2s -> True
ben holds A1        -> False
ben holds A2 for 1h -> True
A1 status -> held by ana, about 2s left
ben pays for A2, confirmed -> True
seats now -> A1=ana, A2=ben
waiting 2.5 seconds...
seats now -> A2=ben
ben holds A1 again  -> True
```

Ana's hold on A1 disappears on its own. Ben's confirmed seat A2 stays, because its timer was removed. Nothing in the app runs a cleanup job.

> ⚠️ `ConfirmAsync` in this sample does not check **who** is confirming. A real booking system must confirm only if the caller is the one holding the seat, and that check-then-act has to be atomic. Chapter 12 (transactions) and Chapter 13 (Lua scripts) show how.

---

## 3.7 Where the Servers Differ

Everything so far works on Redis 8, Valkey 9 and Garnet: the whole `HEXPIRE` family, `HSETNX`, `HINCRBY`, and the rest. The first difference shows up with three newer commands:

| Command | What it does | Redis 8 | Valkey 9 | Garnet 2.2 |
|---|---|:-:|:-:|:-:|
| `HSETEX` | Set a field and its expiry in one command | ✅ | ✅ | ❌ |
| `HGETEX` | Read a field and change its expiry | ✅ | ✅ | ❌ |
| `HGETDEL` | Read a field and delete it, in one command | ✅ | ✅ | ❌ |

(These are the versions I tested while writing: Redis 8.10.3, Valkey 9.2.0 and Garnet 2.2.13. Run the tests yourself to see what your versions do.)

`HGETDEL` is handy for things that should be read once. Our `FlashMessages` class shows a "Profile saved" banner after a redirect:

```csharp
// HSETEX: set the field and its expiry in one command.
await db.HashFieldSetAndSetExpiryAsync(key, "saved", "Profile saved", TimeSpan.FromMinutes(1));

// HGETDEL: read it and remove it in one command.
var message = await db.HashFieldGetAndDeleteAsync(key, "saved");
```

```text
first read  -> Profile saved
second read -> (nothing)
```

On Garnet, the same code fails with `ERR unknown command`. The demo catches that and tells you which commands the server lacks:

```text
This server does not support HSETEX/HGETDEL (Garnet 2.x). Use Redis 8 or Valkey 9 for this part.
```

In the test project, the flash message test is **skipped** on Garnet instead of failing, with the reason shown. That keeps the build green and the difference visible: if a future Garnet adds these commands, remove the `SkipWhen` line and the test will cover it.

> 💡 **A habit worth building:** when you choose a server, look at the commands you use, not just the protocol. "Compatible with Redis" usually means the core commands; the newest ones are where the gaps are. Chapter 20 collects these differences for the whole book.

---

## 3.8 Running the Tests

The chapter's test project covers every class on all three servers:

```bash
dotnet test chapter-03/tests/Hashes.Tests
```

With Docker running, you'll see 40 tests pass and one skipped (the Garnet flash message test above). Several of them wait one or two seconds, because they check that fields really expire.

---

## 3.9 What Changed Since the First Edition

| Then | Now |
|---|---|
| Only the whole key could expire | Each field can have its own expiry (`HEXPIRE` family) |
| `HashSet` and `HashGet` with blocking calls | The same commands, as `async` methods |
| `HashDecrement(key, "year", 1.5)` on a year | Counters in the examples that make sense: logins and cart quantities |
| `HashKeys` and `HashValues` to list names and values | Still available (`HKEYS`, `HVALS`); `HashGetAllAsync` returns names and values together |
| `Console.ReadKey()` and a static `RedisStore` | One shared connection, as in Chapter 1 |

The classic sample is still in [`classic/4.RedisHashes`](../classic/4.RedisHashes).

---

## 3.10 Chapter Summary

- A hash is a key with named fields: the natural fit for an object, and cheaper than a JSON string when you read or change single fields.
- `HSET` writes fields, `HGET` and `HGETALL` read them, `HSETNX` writes only if missing, and `HINCRBY` adds to a field atomically.
- A hash of counters, like a shopping cart, is an everyday use that isn't an "object" at all.
- Fields hold text, not nested data. For nesting or search, use Redis JSON (Part 4).
- `HGETALL` on a huge hash is slow; use `HSCAN`. One giant hash is one hot key in a cluster.
- Per-field expiry (`HEXPIRE`, `HTTL`, `HPERSIST`) lets each field expire on its own. Pair `HSETNX` with `HEXPIRE ... NX` so a crash can't leave a field without a timer.
- `HSETEX`, `HGETEX` and `HGETDEL` work on Redis 8 and Valkey 9 but not on Garnet 2.x.

## Up Next: Chapter 4 — Lists

A hash is a set of named fields. A **list** is an ordered sequence you add to at either end, which makes it the building block for queues, activity feeds and "latest N" views. Chapter 4 also looks at why a list is usually not the right queue any more, now that streams exist.
