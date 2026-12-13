using Geospatial;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

var hill = OttawaSampleData.ParliamentHill;

// --- 8.2 The geo commands ----------------------------------------------------
Console.WriteLine("== Add, position, distance, hash");
const string places = "chapter08:places";
await db.KeyDeleteAsync(places);

var added = await db.GeoAddAsync(places, OttawaSampleData.Stores.Select(s => new GeoEntry(s.Longitude, s.Latitude, s.Id)).ToArray());
Console.WriteLine($"GEOADD 8 stores           -> {added} added");
var position = await db.GeoPositionAsync(places, "byward-market");
Console.WriteLine($"GEOPOS byward-market      -> {position?.Longitude:0.000000}, {position?.Latitude:0.000000}   (stored as -75.692, 45.4289)");
Console.WriteLine($"GEODIST byward to kanata  -> {await db.GeoDistanceAsync(places, "byward-market", "kanata", GeoUnit.Kilometers):0.00} km");
Console.WriteLine($"GEODIST in miles          -> {await db.GeoDistanceAsync(places, "byward-market", "kanata", GeoUnit.Miles):0.00} mi");
Console.WriteLine($"GEOHASH byward-market     -> {await db.GeoHashAsync(places, "byward-market")}");
Console.WriteLine($"TYPE                      -> {await db.KeyTypeAsync(places)}   (a geo set is a sorted set)");

Console.WriteLine("== GEOSEARCH from Parliament Hill");
var circle = await db.GeoSearchAsync(places, hill.Longitude, hill.Latitude, new GeoSearchCircle(3, GeoUnit.Kilometers),
    order: Order.Ascending, options: GeoRadiusOptions.WithDistance);
Console.WriteLine($"within 3 km   -> {string.Join(", ", circle.Select(r => $"{r.Member} {r.Distance:0.00} km"))}");
var box = await db.GeoSearchAsync(places, hill.Longitude, hill.Latitude, new GeoSearchBox(10, 30, GeoUnit.Kilometers),
    order: Order.Ascending);
Console.WriteLine($"30 x 10 km box -> {string.Join(", ", box.Select(r => r.Member))}");

try
{
    await db.GeoAddAsync(places, 200, 100, "nowhere");
}
catch (RedisServerException ex)
{
    Console.WriteLine($"GEOADD 200 100 -> {ex.Message}");
}

// --- 8.3 A store locator -----------------------------------------------------
Console.WriteLine("== Store locator");
await db.KeyDeleteAsync("stores:demo");
var locator = new StoreLocator(db, "demo");
await locator.AddAsync(OttawaSampleData.Stores);

foreach (var store in await locator.NearestAsync(hill.Longitude, hill.Latitude, radiusKm: 10, count: 3))
{
    Console.WriteLine($"nearest to the Hill -> {store.Id,-14} {store.DistanceKm:0.00} km");
}
Console.WriteLine($"the Glebe is closed, try -> {string.Join(", ", (await locator.NearStoreAsync("the-glebe", 5, 2)).Select(s => $"{s.Id} {s.DistanceKm:0.00} km"))}");
Console.WriteLine($"within 50 km of the Hill  -> {(await locator.NearestAsync(hill.Longitude, hill.Latitude, 50, 100)).Count} stores");
Console.WriteLine($"remove kanata             -> {await locator.RemoveAsync("kanata")}");
Console.WriteLine($"within 50 km of the Hill  -> {(await locator.NearestAsync(hill.Longitude, hill.Latitude, 50, 100)).Count} stores");

// --- 8.4 Tracking drivers ----------------------------------------------------
Console.WriteLine("== Driver tracker");
await db.KeyDeleteAsync(["drivers:demo:positions", "drivers:demo:last-seen"]);
var tracker = new DriverTracker(db, "demo", maxAge: TimeSpan.FromMinutes(2));
var now = new DateTimeOffset(2027, 1, 4, 18, 0, 0, TimeSpan.Zero);

await tracker.UpdateAsync("driver-1", -75.6950, 45.4260, now.AddSeconds(-10));
await tracker.UpdateAsync("driver-2", -75.7100, 45.4200, now.AddSeconds(-30));
await tracker.UpdateAsync("driver-3", -75.7010, 45.4240, now.AddMinutes(-10));   // phone stopped reporting
await tracker.UpdateAsync("driver-4", -75.9000, 45.3100, now.AddSeconds(-5));    // in Kanata, too far

foreach (var driver in await tracker.FindNearbyAsync(hill.Longitude, hill.Latitude, radiusKm: 5, count: 3, now))
{
    Console.WriteLine($"pickup at the Hill -> {driver.DriverId} {driver.DistanceKm:0.00} km");
}

await tracker.UpdateAsync("driver-2", -75.7012, 45.4238, now);   // driver-2 drives right up to the Hill
Console.WriteLine($"driver-2 moves     -> closest is now {(await tracker.FindNearbyAsync(hill.Longitude, hill.Latitude, 5, 1, now))[0].DriverId}");
Console.WriteLine($"remove stale       -> {await tracker.RemoveStaleAsync(now)} removed, {await tracker.CountAsync()} left");
Console.WriteLine($"driver-4 goes home -> {await tracker.GoOfflineAsync("driver-4")}, {await tracker.CountAsync()} left");
