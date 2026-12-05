using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Sets;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

// Sets have no order, so the demo sorts members before printing them.
static string Show(IEnumerable<RedisValue> values) => string.Join(" ", values.Select(v => v.ToString()).Order(StringComparer.Ordinal));

// --- 5.2 The basic commands --------------------------------------------------
Console.WriteLine("== Add, check, count and remove");
const string colors = "chapter05:colors";
await db.KeyDeleteAsync(colors);

Console.WriteLine($"SADD red green blue -> {await db.SetAddAsync(colors, ["red", "green", "blue"])} added");
Console.WriteLine($"SADD red again      -> {await db.SetAddAsync(colors, "red")}   (already there, nothing changes)");
Console.WriteLine($"SISMEMBER green     -> {await db.SetContainsAsync(colors, "green")}");
Console.WriteLine($"SMISMEMBER red pink -> {string.Join(" ", await db.SetContainsAsync(colors, ["red", "pink"]))}");
Console.WriteLine($"SCARD               -> {await db.SetLengthAsync(colors)}");
Console.WriteLine($"SREM green          -> {await db.SetRemoveAsync(colors, "green")}");
Console.WriteLine($"SMEMBERS            -> {Show(await db.SetMembersAsync(colors))}");

Console.WriteLine("== Random members, move and scan");
const string raffle = "chapter05:raffle";
const string winners = "chapter05:winners";
await db.KeyDeleteAsync([raffle, winners]);
await db.SetAddAsync(raffle, Enumerable.Range(1, 10).Select(i => (RedisValue)$"ticket-{i}").ToArray());

Console.WriteLine($"SMOVE ticket-10 to winners -> {await db.SetMoveAsync(raffle, winners, "ticket-10")}");
Console.WriteLine($"SMOVE ticket-10 again      -> {await db.SetMoveAsync(raffle, winners, "ticket-10")}   (no longer in the source)");

var matches = new List<RedisValue>();
await foreach (var ticket in db.SetScanAsync(raffle, "ticket-1*"))
{
    matches.Add(ticket);
}
Console.WriteLine($"SSCAN MATCH ticket-1*      -> {Show(matches)}   (ticket-10 has moved)");

Console.WriteLine($"SRANDMEMBER 3 -> {Show(await db.SetRandomMembersAsync(raffle, 3))}   (they stay in the set)");
Console.WriteLine($"SPOP 2        -> {Show(await db.SetPopAsync(raffle, 2))}   (they are removed)");
Console.WriteLine($"SCARD         -> {await db.SetLengthAsync(raffle)}");

// --- 5.3 Combining sets ------------------------------------------------------
Console.WriteLine("== Intersection, union and difference");
const string backend = "chapter05:skills:alice";
const string frontend = "chapter05:skills:bob";
const string shared = "chapter05:skills:shared";
await db.KeyDeleteAsync([backend, frontend, shared]);
await db.SetAddAsync(backend, ["csharp", "sql", "redis", "docker"]);
await db.SetAddAsync(frontend, ["typescript", "css", "redis", "docker"]);

Console.WriteLine($"SINTER  -> {Show(await db.SetCombineAsync(SetOperation.Intersect, backend, frontend))}");
Console.WriteLine($"SUNION  -> {Show(await db.SetCombineAsync(SetOperation.Union, backend, frontend))}");
Console.WriteLine($"SDIFF   -> {Show(await db.SetCombineAsync(SetOperation.Difference, backend, frontend))}   (alice has, bob does not)");
Console.WriteLine($"SINTERSTORE -> {await db.SetCombineAndStoreAsync(SetOperation.Intersect, shared, backend, frontend)} stored in {shared}");
Console.WriteLine($"SINTERCARD  -> {await db.SetIntersectionLengthAsync([backend, frontend])}");

try
{
    Console.WriteLine($"SUNIONCARD  -> {await db.SetCombineLengthAsync(SetOperation.Union, [backend, frontend])}   (Redis 8.10+)");
}
catch (RedisServerException ex)
{
    Console.WriteLine($"SUNIONCARD  -> not on this server: {ex.Message}");
}

// --- 5.4 Tags ----------------------------------------------------------------
Console.WriteLine("== Tag index");
await DeleteByPatternAsync("tags:demo:*");
var tags = new TagIndex(db, "demo");
await tags.TagAsync("post-1", "redis", "dotnet", "caching");
await tags.TagAsync("post-2", "Redis", "Docker");
await tags.TagAsync("post-3", "dotnet", "aspire");
await tags.TagAsync("post-4", "redis", "dotnet", "ai");

Console.WriteLine($"tags of post-2          -> {string.Join(" ", await tags.TagsOfAsync("post-2"))}   (normalized to lower case)");
Console.WriteLine($"redis AND dotnet        -> {string.Join(" ", await tags.ItemsWithAllAsync("redis", "dotnet"))}");
Console.WriteLine($"docker OR aspire        -> {string.Join(" ", await tags.ItemsWithAnyAsync("docker", "aspire"))}");
Console.WriteLine($"redis but NOT dotnet    -> {string.Join(" ", await tags.ItemsWithButNotAsync("redis", "dotnet"))}");
Console.WriteLine($"count redis AND dotnet  -> {await tags.CountWithAllAsync(["redis", "dotnet"])}");
await tags.UntagAsync("post-4", "dotnet");
Console.WriteLine($"after untagging post-4  -> {string.Join(" ", await tags.ItemsWithAllAsync("redis", "dotnet"))}");

// --- 5.5 Unique visitors -----------------------------------------------------
Console.WriteLine("== Unique visitors");
await DeleteByPatternAsync("visitors:home:*");
var visitors = new UniqueVisitors(db, TimeSpan.FromDays(30));
var monday = new DateOnly(2027, 1, 4);
var tuesday = monday.AddDays(1);

foreach (var visitor in new[] { "ana", "ben", "ana", "cy", "ana" })
{
    var first = await visitors.RecordAsync("home", visitor, monday);
    Console.WriteLine($"monday  {visitor,-4} -> {(first ? "new today" : "seen already")}");
}
foreach (var visitor in new[] { "ben", "dee" })
{
    await visitors.RecordAsync("home", visitor, tuesday);
}

Console.WriteLine($"unique monday          -> {await visitors.CountAsync("home", monday)}");
Console.WriteLine($"unique tuesday         -> {await visitors.CountAsync("home", tuesday)}");
Console.WriteLine($"unique monday-tuesday  -> {await visitors.CountAcrossAsync("home", monday, tuesday)}   (not 3 + 2: ben counts once)");
Console.WriteLine($"came back on tuesday   -> {await visitors.ReturningAsync("home", monday, tuesday)}");
Console.WriteLine($"monday set expires in  -> {Math.Round((await db.KeyTimeToLiveAsync($"visitors:home:{monday:yyyy-MM-dd}"))?.TotalDays ?? 0)} days");

// --- 5.6 People you may know -------------------------------------------------
Console.WriteLine("== People you may know");
await DeleteByPatternAsync("friends:demo:*");
var graph = new FriendGraph(db, "demo");
foreach (var (a, b) in new[]
{
    ("ana", "ben"), ("ana", "cy"), ("ana", "dee"),
    ("ben", "cy"), ("ben", "eve"), ("cy", "eve"), ("cy", "fay"), ("dee", "gus"),
})
{
    await graph.AddFriendshipAsync(a, b);
}

Console.WriteLine($"ana's friends          -> {string.Join(" ", await graph.FriendsOfAsync("ana"))}");
Console.WriteLine($"ana and eve mutual     -> {string.Join(" ", await graph.MutualFriendsAsync("ana", "eve"))}");
foreach (var suggestion in await graph.SuggestAsync("ana", max: 5))
{
    Console.WriteLine($"suggest {suggestion.User,-4} -> {suggestion.MutualFriends} mutual friend(s)");
}

// Clears the demo's own keys between runs. SCAN walks the keyspace a page at a time instead of blocking
// the server like KEYS would. Fine for a demo; production code should know its keys instead.
async Task DeleteByPatternAsync(string pattern)
{
    var server = redis.GetServers().First();
    await foreach (var key in server.KeysAsync(pattern: pattern))
    {
        await db.KeyDeleteAsync(key);
    }
}
