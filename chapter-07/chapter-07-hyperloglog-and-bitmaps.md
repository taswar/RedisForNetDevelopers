# Chapter 7 — HyperLogLog and Bitmaps

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** two ways to count huge numbers of things in very little memory. **HyperLogLog** estimates how many *different* values you've seen, in at most 12 KB, with an error of about 1%. **Bitmaps** store one bit per user, so you can track which of ten million users were active today in about a megabyte and work out "active every day this week" in one command. Along the way you'll meet a Garnet difference that changes the answer if you don't know about it.

---

## 7.1 Counting Without Storing

Chapter 5 counted unique visitors with a set: one member per visitor, and `SCARD` for the count. It's exact, but it stores every visitor id. Here is the cost, measured with `MEMORY USAGE` on 100,000 visitor ids:

```text
100,000 visitors -> estimate 98,922, off by 1.08%
memory: HyperLogLog 14.0 KB, set of the same ids 4.4 MB
```

The set is 300 times bigger, and it keeps growing with every visitor. The HyperLogLog stays at the same size whether you add a thousand values or a billion. In exchange, its count is an **estimate**.

This chapter covers two structures that trade something for memory:

| | HyperLogLog | Bitmap |
|---|---|---|
| Answers | "How many different values?" | "Is user N in?" and "how many are in?" |
| Size | At most 12 KB, whatever you add | One bit per id, up to the highest id |
| Exact? | No, about 0.81% standard error | Yes |
| Can list the members? | No | Yes, but you'd scan the bits |
| Works with any value? | Yes, any string | No, the ids must be whole numbers from 0, without big gaps |

The code for this chapter is in [`chapter-07/src/HyperLogLogAndBitmaps`](src/HyperLogLogAndBitmaps):

```bash
docker compose up -d
cd chapter-07/src/HyperLogLogAndBitmaps
dotnet run
```

---

## 7.2 HyperLogLog Commands

There are only three:

```csharp
await db.HyperLogLogAddAsync(monday, ["ana", "ben", "cy"]);   // PFADD
await db.HyperLogLogLengthAsync(monday);                      // PFCOUNT
await db.HyperLogLogLengthAsync([monday, tuesday]);           // PFCOUNT with several keys
await db.HyperLogLogMergeAsync(week, [monday, tuesday]);      // PFMERGE
```

```text
PFADD ana ben cy      -> True   (the estimate changed)
PFADD ana again       -> False   (no change)
PFCOUNT monday        -> 3
PFCOUNT monday tuesday -> 4   (cy counts once)
PFMERGE, PFCOUNT week -> 4
```

(The `PF` is for Philippe Flajolet, who invented the algorithm.)

**How it works, in one paragraph.** Each value is hashed. The HyperLogLog keeps 16,384 small counters, called registers. The hash picks a register, and the register remembers the longest run of zero bits it has seen at the start of a hash. Long runs are rare, so a long run means many different values went past. Combining all 16,384 registers gives an estimate with a standard error of 0.81%. Adding the same value again produces the same hash, so it never changes anything, and that is why repeats don't count.

Three things follow from that:

- **`PFADD` returns whether a register changed, not whether the value is new.** A new value that doesn't beat its register's record returns `false`. So `PFADD` can't tell you "first visit" for certain. If you need that, use a set.
- **You can't get the values back.** A HyperLogLog only holds the registers. You can't list the visitors, remove one, or ask whether "ana" was there.
- **Merging is exact.** Merging two HyperLogLogs keeps the higher value of each register, which is exactly the HyperLogLog you'd have got by adding all the values to one key. So "unique visitors this week" from seven daily keys is as good as one weekly key.

Small counts usually come out exact, because Redis keeps a compact "sparse" form until the HyperLogLog fills up. Don't rely on that, though: treat every count as an estimate.

---

## 7.3 Unique Visitors, Estimated

[`VisitorEstimator`](src/HyperLogLogAndBitmaps/VisitorEstimator.cs) is Chapter 5's `UniqueVisitors` rebuilt on HyperLogLog. Recording a visit is the same pipelined pair as before, `PFADD` plus `EXPIRE NX`:

```csharp
var add = _db.HyperLogLogAddAsync(key, visitorId);
var expire = _db.KeyExpireAsync(key, _retention, ExpireWhen.HasNoExpiry);
await Task.WhenAll(add, expire);
return add.Result;
```

Counting over several days is where it gets simpler. Chapter 5 had to `SUNIONSTORE` into a temporary key and delete it. `PFCOUNT` with several keys merges them on the fly and stores nothing:

```csharp
public Task<long> CountAcrossAsync(string page, DateOnly from, DateOnly to)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(page);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);

    return _db.HyperLogLogLengthAsync(DayKeys(page, from, to));
}
```

```text
day 1               -> 3
day 2               -> 3
days 1-7            -> 5   (ben counts once)
rolled up to hll:visitors:home:2027-W01 -> 5
```

A count over many keys does the merge every time you ask. If a dashboard asks for "this month" on every page load, `RollUpAsync` stores the merge once with `PFMERGE`, and later counts read one key.

**When to use which.** Use a set (Chapter 5) when you need the exact number, or the ids themselves: "who visited", "did ana visit". Use a HyperLogLog when you only need the number, there are a lot of values, and 1% either way is fine: page views by unique visitor, distinct search terms, unique IPs.

---

## 7.4 Bitmap Commands

A bitmap isn't a separate type. It's a **string** that you read and write one bit at a time. Bit 0 is the first bit of the first byte.

```text
SETBIT 7 1   -> old value False
SETBIT 7 1   -> old value True
GETBIT 7     -> True
GETBIT 100   -> False   (past the end reads as 0)
STRLEN       -> 1 byte
SETBIT 1000000, STRLEN -> 125,001 bytes   (Redis fills the gap with zeros)
BITCOUNT     -> 2
BITPOS 1     -> 7
```

```csharp
await db.StringSetBitAsync(bits, 7, true);     // SETBIT: returns the old value
await db.StringGetBitAsync(bits, 7);           // GETBIT
await db.StringBitCountAsync(bits);            // BITCOUNT: how many bits are 1
await db.StringBitPositionAsync(bits, true);   // BITPOS: where the first 1 is
```

The important line is the one with a million. Setting bit 1,000,000 makes the string 125,001 bytes long, because every bit before it has to exist too. That's what makes bitmaps cheap or expensive: **the size depends on the highest bit you set, not on how many bits are set.** A bitmap with ids 0 to 10 million is 1.25 MB whether one user or all of them are in it.

`BITCOUNT` and `BITPOS` take an optional range. By default the range is in **bytes**. Since Redis 7, `StringIndexType.Bit` makes it a range of bits.

### Combining bitmaps

`BITOP` combines bitmaps bit by bit and writes the result to a key:

```text
x has bits 0 1 2, y has bits 1 2 3
BITOP And  -> bits 1 2
BITOP Or   -> bits 0 1 2 3
BITOP Xor  -> bits 0 3
BITOP Diff -> bits 0
```

`AND`, `OR`, `XOR` and `NOT` have been there since Redis 2.6. Redis 8.2 adds four more, and StackExchange.Redis 3.4 has them in the `Bitwise` enum:

| `Bitwise` | Result |
|---|---|
| `Diff` | in the first bitmap but none of the others ("active last week, not this week") |
| `Diff1` | in any of the others but not the first |
| `AndOr` | in the first bitmap and at least one of the others |
| `One` | in exactly one of the bitmaps |

Before 8.2 you could get the same results by combining `AND`, `OR` and `NOT` through temporary keys. Valkey and Garnet don't have all of them yet (see 7.7).

### Packed counters with BITFIELD

`BITFIELD` treats a string as an array of small integers of any width, from 1 to 64 bits. Here are two 8-bit counters in two bytes:

```csharp
var u8 = BitFieldEncoding.Unsigned(8);
await db.StringBitFieldAsync(counters, BitFieldOperation.Set(u8, BitFieldOffset.Element(0), 250));
await db.StringBitFieldAsync(counters, BitFieldOperation.IncrementBy(u8, BitFieldOffset.Element(0), 10));
```

```text
u8 #0 = 250, INCRBY 10            -> 4   (wraps around)
u8 #1 = 250, OVERFLOW SAT INCRBY 10 -> 255   (stops at the top)
```

An 8-bit counter can't hold 260, so by default it wraps around to 4, the same as a `byte` in unchecked C#. `BitFieldOverflow.Saturate` stops at 255 instead, and `Fail` refuses the increment. Packed counters are handy when you need millions of small numbers, such as a 4-bit "times seen" per user per feature, and a hash would use far more memory.

---

## 7.5 Daily Active Users

"How many people used the app today?" With a bitmap per day, user 42 is bit 42:

```text
dau:demo:2027-01-04   bits 1 2 3 5 8 set
dau:demo:2027-01-05   bits 1 2 5 13 set
dau:demo:2027-01-06   bits 1 2 8 13 21 set
```

[`DailyActiveUsers`](src/HyperLogLogAndBitmaps/DailyActiveUsers.cs) marks a user active with `SETBIT` and the usual `EXPIRE NX`. Counting is `BITCOUNT`. The useful questions are the ones across days:

- **Active every day this week** (your most loyal users) is an `AND` of the seven days.
- **Active on any day this week** (weekly active users) is an `OR`.

`BITOP` writes its result to a key, so the class uses a temporary key and sends the three commands together:

```csharp
var temp = $"dau:{_name}:tmp:{Guid.NewGuid():N}";
var combine = _db.StringBitOperationAsync(operation, temp, keys);
var count = _db.StringBitCountAsync(temp);
var delete = _db.KeyDeleteAsync(temp);
await Task.WhenAll(combine, count, delete);
return count.Result;
```

```text
day 1: users 1 2 3 5 8       -> 5 active
day 2: users 1 2 5 13        -> 4 active
day 3: users 1 2 8 13 21     -> 5 active
user 5 on day 2?        -> True
active every day        -> 2   (users 1 and 2)
active on any day       -> 7
lowest active id, day 3 -> 1
one day's bitmap        -> 2 bytes
```

### A day nobody showed up

What if one day in the range has no key at all, because nobody was active or the key already expired? Nobody was active every day, so the answer should be 0. Redis and Valkey treat a missing key in `BITOP AND` as all zeros and get 0. **Garnet 2.2 skips the missing key** and ANDs the days that do exist, so it reports users as active every day even though one day had no activity at all.

The class sends an `EXISTS` for all the day keys in the same round trip, and returns 0 if any is missing:

```csharp
var existing = _db.KeyExistsAsync(keys);
var count = CombineAndCountAsync(Bitwise.And, keys);
await Task.WhenAll(existing, count);
return existing.Result < keys.Length ? 0 : count.Result;
```

That gives the right answer on all three servers. A test found this, not me: the "active every day" test passed on Redis and Valkey and failed on Garnet. It's a good example of why the tests in this book run against all three.

### When bitmaps fit, and when they don't

Bitmaps need **dense whole-number ids**: 1, 2, 3, and so on, like an `int` identity column. Ten million users take 1.25 MB per day, which is very little for exact answers.

They don't fit when:

- **Your ids are GUIDs or strings.** You'd need a mapping from each id to a number first, and keep it forever. Use a HyperLogLog (for counts) or a set (for exact membership) instead.
- **Your ids are sparse.** If your user ids start at 1,000,000,000, every daily bitmap is 125 MB of mostly zeros. Subtract an offset, or don't use a bitmap.
- **The ids are larger than 2^32 − 1.** That's the highest bit offset Redis allows, because a string can be at most 512 MB.

---

## 7.6 Things to Watch For

- **Estimates are estimates.** A HyperLogLog count is usually within about 1%, and occasionally a bit further. Never use it for billing or anything someone will add up by hand.
- **Setting a high bit allocates memory at once.** The first `SETBIT` at offset 4 billion creates a 512 MB string, and Redis blocks while it does. Check the ids you write, as `DailyActiveUsers` does.
- **`BITOP` and `BITCOUNT` on big bitmaps take time.** They are fast per byte, but a megabyte is a megabyte. Combining 30 days of 10-million-user bitmaps is a 37 MB scan, so run it in a background job and store the result, not on every page load.
- **A bitmap is a string.** `GET` returns the raw bytes and `SET` overwrites the whole thing, so don't mix string commands into a bitmap key by accident.
- **Multi-key commands in a cluster.** `PFCOUNT` and `PFMERGE` over several keys, and `BITOP`, need all the keys in one hash slot, as in Chapter 5. Use braces: `dau:{demo}:2027-01-04`.

---

## 7.7 Does It Work on Valkey and Garnet?

I ran every command in this chapter against Redis 8.10.3, Valkey 9.2.0 and Garnet 2.2.13. `PFADD`, `PFCOUNT` and `PFMERGE` give the same results everywhere, and so do `SETBIT`, `GETBIT`, `BITCOUNT` with byte and bit ranges, `BITPOS`, `BITFIELD` with overflow modes, and `BITOP AND`, `OR`, `XOR` and `NOT` when all the keys exist.

The differences:

| What | Redis 8.10 | Valkey 9.2 | Garnet 2.2 |
|---|---|---|---|
| `BITOP AND` with a missing key | all zeros (result empty) | all zeros | **skips the key** (result is the other keys ANDed) |
| `BITOP DIFF` | ✅ | ❌ syntax error | ✅, but needs every source key to exist |
| `BITOP DIFF1`, `ANDOR`, `ONE` | ✅ | ❌ syntax error | ❌ syntax error |
| HyperLogLog storage format | Redis format | Redis format | Garnet's own |

The last row only matters if you move raw HyperLogLog values between servers, for example with `DUMP` and `RESTORE` or by copying the string: a Garnet HyperLogLog isn't readable by Redis, or the other way round. The commands themselves behave the same.

The tests cover each row: `BITOP AND` with a missing key checks the expected result per server, `DIFF` runs on Redis and Garnet, and `DIFF1`, `ANDOR` and `ONE` run on Redis, with a matching "syntax error" test on Valkey and Garnet.

---

## 7.8 Running the Tests

```bash
dotnet test chapter-07/tests/HyperLogLogAndBitmaps.Tests
```

With Docker running, there are 76 tests: 72 pass and 4 are skipped, where a server doesn't have a command. The most interesting ones are:

- 100,000 values counted by a HyperLogLog land within 2% of the truth, on all three servers;
- a HyperLogLog never grows past 12 KB, even with 200,000 values;
- setting bit 10,000,000 makes a 1.25 MB string;
- "active every day" is 0 when one of the days has no key, on Garnet too.

---

## 7.9 What Changed Since the First Edition

| Then | Now |
|---|---|
| `HyperLogLogAdd` one value at a time, with a blocking call | `HyperLogLogAddAsync` with an array, so a batch is one command |
| Counts of three letters and three numbers | Unique visitors per page per day, with roll-ups and expiry |
| No comparison with sets | Memory measured: 14 KB against 4.4 MB for 100,000 ids |
| No bitmaps | Bitmaps, `BITOP` (including Redis 8.2's new operations) and `BITFIELD` counters, and daily active users |
| `Console.ReadKey()` and a static `RedisStore` | One shared connection, as in Chapter 1 |

The classic sample is still in [`classic/8.RedisHyperLogLog`](../classic/8.RedisHyperLogLog).

---

## 7.10 Chapter Summary

- A HyperLogLog estimates how many different values it has seen, in at most 12 KB, with a standard error of 0.81%.
- `PFCOUNT` over several keys counts each value once and stores nothing. `PFMERGE` stores a merge you'll ask for often.
- A HyperLogLog can't list values or say whether one was seen, and `PFADD`'s return value isn't a reliable "new" flag.
- A bitmap is a string read and written bit by bit. Its size depends on the highest bit set.
- With one bitmap per day, `BITCOUNT` gives daily actives, `AND` gives "every day" and `OR` gives "any day".
- Bitmaps need dense whole-number ids up to 2^32 − 1.
- `BITFIELD` packs many small counters into one string, with a choice of wrap, saturate or fail on overflow.
- Garnet skips missing keys in `BITOP AND`, so check that the keys exist. Redis 8.2's `DIFF1`, `ANDOR` and `ONE` are Redis-only, and Valkey has no `DIFF`.

## Up Next: Chapter 8 — Geospatial Queries

The last data type in Part 1 stores places. Chapter 8 builds a store locator ("the three closest stores within 10 km") and a tracker that finds the nearest delivery drivers and ignores the ones whose phones went quiet, all on a geo set, which turns out to be a sorted set in disguise.
