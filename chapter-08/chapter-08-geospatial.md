# Chapter 8 — Geospatial Queries

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** how Redis stores places and finds the ones near a point, and two patterns built on that: a **store locator** ("the three closest stores within 10 km") and a **driver tracker** that finds the nearest delivery drivers and leaves out the ones whose phones stopped reporting. You'll also see why a geo set is really a sorted set, and why distances on Garnet differ in the fourth digit.

---

## 8.1 What a Geo Set Is

A **geo set** holds members with a position: a longitude and a latitude. Redis can tell you the distance between two members, and find every member within a radius or a box of a point, nearest first.

There's no separate geo type underneath. Redis turns each position into a 52-bit number called a **geohash**, which interleaves the bits of the longitude and the latitude, and stores it as the member's score in a **sorted set** (Chapter 6). Places that are close together tend to have close geohashes, so a search near a point becomes a few range lookups on the scores. That has two consequences you'll use:

- Every sorted set command works on a geo set. `ZREM` removes a place, `ZCARD` counts them, and `TYPE` says `zset`.
- Positions come back very slightly different from what you stored, off by well under a metre.

The examples use made-up stores at approximate neighbourhood centres around Ottawa, a nod to the first edition's sample, which used Ottawa's open data on basketball courts. The coordinates are good enough for a demo, not for navigation.

The code for this chapter is in [`chapter-08/src/Geospatial`](src/Geospatial):

```bash
docker compose up -d
cd chapter-08/src/Geospatial
dotnet run
```

---

## 8.2 The Geo Commands

**Longitude comes first** in every Redis geo command and in `GeoEntry`. That's x before y, the opposite of how most people say coordinates aloud ("45.42 north, 75.70 west"). Swapping them is the most common geo bug. Ottawa is at longitude −75.7, latitude 45.4.

```csharp
await db.GeoAddAsync(places, stores.Select(s => new GeoEntry(s.Longitude, s.Latitude, s.Id)).ToArray());   // GEOADD
await db.GeoPositionAsync(places, "byward-market");                                         // GEOPOS
await db.GeoDistanceAsync(places, "byward-market", "kanata", GeoUnit.Kilometers);           // GEODIST
await db.GeoHashAsync(places, "byward-market");                                             // GEOHASH
```

```text
GEOADD 8 stores           -> 8 added
GEOPOS byward-market      -> -75.692000, 45.428901   (stored as -75.692, 45.4289)
GEODIST byward to kanata  -> 21.02 km
GEODIST in miles          -> 13.06 mi
GEOHASH byward-market     -> f244mw4f880
TYPE                      -> SortedSet   (a geo set is a sorted set)
```

- `GeoUnit` is metres (the default), kilometres, miles or feet.
- `GEODIST` is the straight-line distance over the earth's surface, worked out with the haversine formula on a sphere. The earth isn't quite a sphere, so it can be off by up to 0.5%. For "which store is closer" that doesn't matter. It isn't a driving distance either: for that you need a routing service.
- `GEOHASH` returns the standard 11-character geohash string, which other tools understand. You can paste it into geohash.org to see the spot on a map.
- A missing member has no position and no distance, so those methods return `null`.

Redis only accepts longitudes from −180 to 180 and latitudes from about −85.05 to 85.05 (the limits of the usual web map projection). Anything else is an error:

```text
GEOADD 200 100 -> ERR invalid longitude,latitude pair 200.000000,100.000000
```

### Searching

`GEOSEARCH` (Redis 6.2) is the one search command you need. It searches around a **point** (`FROMLONLAT`) or around a **member** (`FROMMEMBER`), inside a **circle** (`BYRADIUS`) or a **box** (`BYBOX`):

```csharp
await db.GeoSearchAsync(places, hill.Longitude, hill.Latitude, new GeoSearchCircle(3, GeoUnit.Kilometers),
    order: Order.Ascending, options: GeoRadiusOptions.WithDistance);

await db.GeoSearchAsync(places, hill.Longitude, hill.Latitude, new GeoSearchBox(10, 30, GeoUnit.Kilometers),
    order: Order.Ascending);
```

```text
within 3 km   -> centretown 0.88 km, byward-market 0.91 km, hull 1.20 km, the-glebe 2.77 km
30 x 10 km box -> centretown, byward-market, hull, the-glebe, westboro
```

The options worth knowing:

| Option | In StackExchange.Redis | What it does |
|---|---|---|
| `ASC` / `DESC` | `order: Order.Ascending` | Nearest first, or furthest first. Without it, the order is whatever Redis found first |
| `COUNT n` | `count: n` | At most n results |
| `ANY` | `demandClosest: false` | With `COUNT`, stop as soon as n matches are found, even if they aren't the closest. Faster, rarely what you want |
| `WITHDIST` | `GeoRadiusOptions.WithDistance` | Include each result's distance, in the search's unit |
| `WITHCOORD` | `GeoRadiusOptions.WithCoordinates` | Include each result's position |

`GeoSearchBox` takes the **height first, then the width**. The width runs east–west and the height north–south. `GEOSEARCHSTORE` (`GeoSearchAndStoreAsync`) writes the results to another key, with the distances as scores if you ask for them.

You'll still see `GEORADIUS` and `GEORADIUSBYMEMBER` in older code and in the first edition. They have been deprecated since Redis 6.2 in favour of `GEOSEARCH`, which does everything they did.

---

## 8.3 A Store Locator

"Find the three closest stores within 10 km of me" is one `GEOSEARCH`. [`StoreLocator`](src/Geospatial/StoreLocator.cs) wraps it:

```csharp
public async Task<IReadOnlyList<NearbyStore>> NearestAsync(double longitude, double latitude, double radiusKm, int count)
{
    GeoGuard.CheckPosition(longitude, latitude);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radiusKm);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

    // GEOSEARCH FROMLONLAT ... BYRADIUS ... km ASC COUNT n WITHDIST
    var results = await _db.GeoSearchAsync(
        _key, longitude, latitude, new GeoSearchCircle(radiusKm, GeoUnit.Kilometers),
        count, demandClosest: true, Order.Ascending, GeoRadiusOptions.WithDistance);
    return ToNearby(results);
}
```

`GeoGuard.CheckPosition` checks the longitude and latitude limits in .NET first, so a swapped pair throws a clear `ArgumentOutOfRangeException` naming the argument, instead of a server error, and `AddAsync` rejects a whole batch before sending any of it.

"This store is closed, try one of these" searches around the store itself with `FROMMEMBER`. The store comes back first, at distance 0, so the method asks for one extra result and drops it:

```text
nearest to the Hill -> centretown     0.88 km
nearest to the Hill -> byward-market  0.91 km
nearest to the Hill -> hull           1.20 km
the Glebe is closed, try -> centretown 1.91 km, byward-market 3.14 km
within 50 km of the Hill  -> 8 stores
remove kanata             -> True
within 50 km of the Hill  -> 7 stores
```

`WithinBoxAsync` finds the stores inside a rectangle, which is what a map on a phone shows: pass the map's centre and its width and height in kilometres.

A store locator is a good fit for Redis when the list of stores changes rarely and the searches are many. Keep the stores' details (name, opening hours, address) in a hash per store (Chapter 3), and keep only the ids in the geo set.

---

## 8.4 Tracking Delivery Drivers

Drivers' phones send their position every few seconds. When an order comes in, you want the closest drivers who are **actually online**. A phone that loses signal stops reporting, but its last position stays in the geo set, so the search would keep offering a driver who can't be reached.

[`DriverTracker`](src/Geospatial/DriverTracker.cs) fixes that with a second sorted set that records **when** each driver last reported:

```text
drivers:demo:positions   (geo set)       driver-1 → position, driver-2 → position, ...
drivers:demo:last-seen   (sorted set)    driver-1 → 18:00:00, driver-2 → 17:59:30, ...
```

Each update writes both, in one round trip:

```csharp
// GEOADD moves the driver if they're already there. ZADD records the time. One round trip.
var move = _db.GeoAddAsync(_positions, longitude, latitude, driverId);
var seen = _db.SortedSetAddAsync(_lastSeen, driverId, reportedAt.ToUnixTimeMilliseconds());
await Task.WhenAll(move, seen);
```

Finding drivers is a search followed by a check of their times with `ZMSCORE`:

```csharp
// Step 1: every driver in the radius, nearest first. No COUNT here, because some of the closest
// may turn out to be stale, and we'd rather fall back to the next ones than return too few.
var inRange = await _db.GeoSearchAsync(
    _positions, longitude, latitude, new GeoSearchCircle(radiusKm, GeoUnit.Kilometers),
    order: Order.Ascending, options: GeoRadiusOptions.WithDistance);

// Step 2: when did each of them last report? ZMSCORE gets all the times in one command.
var seen = await _db.SortedSetScoresAsync(_lastSeen, inRange.Select(r => r.Member).ToArray());
var cutoff = (now - _maxAge).ToUnixTimeMilliseconds();

return inRange
    .Where((_, i) => seen[i] is { } at && at >= cutoff)
    .Take(count)
    .Select(r => new NearbyDriver(r.Member.ToString(), r.Distance ?? 0))
    .ToList();
```

```text
pickup at the Hill -> driver-1 0.53 km
pickup at the Hill -> driver-2 0.82 km
driver-2 moves     -> closest is now driver-2
remove stale       -> 1 removed, 3 left
driver-4 goes home -> True, 2 left
```

driver-3 was the closest of all, but last reported ten minutes ago, so it's left out. driver-4 is in Kanata, outside the 5 km radius.

**Cleaning up.** Stale drivers are skipped by the search, but they'd stay in both sets forever. `RemoveStaleAsync` reads the drivers whose time is older than the cutoff and removes them from both sets. Because a geo set is a sorted set, `SortedSetRemoveAsync` removes positions just as well as times. Run it from a background job every minute or so.

Why not give each driver a key with an expiry instead? Because expiry works on whole keys, and every driver's position lives in the same key. Per-member expiry exists for hash fields (Chapter 3), but not for sorted set members, so a "last seen" sorted set is the usual way.

**How far does this scale?** A `GEOSEARCH` looks at the members in the few geohash cells that cover the circle, so its cost grows with how many drivers are in that area, not with how many there are in total. One geo set handles a city's drivers easily. For a whole country, use one geo set per city or region: it keeps each search small, and spreads the load over a cluster.

---

## 8.5 Things to Watch For

- **Longitude first.** Every geo command and `GeoEntry` take longitude, then latitude. A swapped pair either fails (a latitude can't be −75) or, worse, quietly puts the place somewhere else.
- **Straight-line distance.** `GEODIST` and the search radius measure over the earth's surface, not along roads or around a lake. Use them to pick candidates, then ask a routing service for travel times if you need them.
- **The poles and the 180° line.** The latitude limit of 85.05° leaves out the poles. If your places are near the 180° meridian (Fiji, the far east of Russia), test searches that cross it before you rely on them.
- **Don't search with a huge radius and no `COUNT`.** A 1,000 km radius over a big set returns everything. Put a limit on what users can ask for.
- **More than distance.** "Pizza places within 2 km that are open now and rated 4+" needs a filter as well as a radius. You could intersect the results with sets by hand, but the Redis Query Engine does it in one query, with points and polygons. Chapter 18 covers it.

---

## 8.6 Does It Work on Valkey and Garnet?

Yes. I ran every geo command against Redis 8.10.3, Valkey 9.2.0 and Garnet 2.2.13. `GEOADD` (with `NX`, `XX` and `CH`), `GEOPOS`, `GEODIST`, `GEOHASH`, `GEOSEARCH` in all its forms, `GEOSEARCHSTORE` and the old `GEORADIUS` all work, and the searches return the same members in the same order.

The numbers differ slightly:

| What | Redis 8.10 | Valkey 9.2 | Garnet 2.2 |
|---|---|---|---|
| `GEODIST` Parliament Hill to ByWard Market | 0.9195 km | 0.9195 km | 0.9197997… km |
| Decimal places in distances | 4 | 4 | all of them |
| Stored position of Parliament Hill (latitude) | 45.423601… | 45.423601… | 45.423599… |

Garnet works out distances and stores positions with slightly different maths, so its answers differ from Redis's in about the fourth significant digit, a few tenths of a metre per kilometre. That's far below the 0.5% error that all three already have from treating the earth as a sphere. It's still a trap for tests that compare distances exactly: the tests in this chapter compare to a haversine calculation within 0.5%, and that passes on all three.

---

## 8.7 Running the Tests

```bash
dotnet test chapter-08/tests/Geospatial.Tests
```

With Docker running, all 62 tests pass on all three servers. The most interesting ones are:

- distances agree with the haversine formula within 0.5%, in kilometres, metres and miles;
- a box 30 km wide and 10 km tall reaches Westboro but not Barrhaven or Orleans;
- a geo set is a sorted set, and `ZREM` removes a place;
- the closest driver is skipped if they stopped reporting, and the next one is offered instead;
- stale drivers are removed from both sets.

---

## 8.8 What Changed Since the First Edition

| Then | Now |
|---|---|
| Park positions downloaded from Ottawa's open data API with RestSharp at startup | A small set of built-in sample positions, so the demo and tests run offline |
| `GeoRadius` (deprecated since Redis 6.2) | `GeoSearchAsync` with circles and boxes, around a point or a member |
| Distances printed as they come | Distances checked against the haversine formula, within the 0.5% Redis documents |
| Places that never move | Drivers that move, with stale positions skipped and cleaned up |
| `Console.ReadKey()` and a static `RedisStore` | One shared connection, as in Chapter 1 |

The classic sample is still in [`classic/13.RedisGeo`](../classic/13.RedisGeo).

---

## 8.9 Chapter Summary

- A geo set stores each place's position as a 52-bit geohash score in a sorted set. Sorted set commands work on it.
- Longitude comes first, always. Redis accepts longitudes from −180 to 180 and latitudes from −85.05 to 85.05.
- `GEOSEARCH` finds members around a point or a member, in a circle or a box, nearest first with `ASC` and limited with `COUNT`.
- Distances are straight lines on a sphere, accurate to about 0.5%.
- A store locator is one `GEOSEARCH`. Keep the details in hashes and only ids in the geo set.
- For moving things, record a "last seen" time in a second sorted set, skip stale members when searching, and clean them up in the background.
- The commands behave the same on Redis, Valkey and Garnet, but Garnet's distances differ in the fourth digit, so compare with a tolerance.

## Part 1 Is Done. Up Next: Part 2 — Messaging and Coordination

Part 1 covered the data types. Part 2 is about Redis as the glue between parts of an application. It starts with **Chapter 9 — Pub/Sub**: sending a message to every service that's listening, what happens to messages when nobody is, and how sharded Pub/Sub works in a cluster.
