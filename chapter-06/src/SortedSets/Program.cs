using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using SortedSets;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

static string Show(IEnumerable<SortedSetEntry> entries) => string.Join(" ", entries.Select(e => $"{e.Element}={e.Score}"));
static string Names(IEnumerable<RedisValue> values) => string.Join(" ", values);

// --- 6.2 The basic commands --------------------------------------------------
Console.WriteLine("== Add, score, rank and range");
const string scores = "chapter06:scores";
await db.KeyDeleteAsync(scores);

await db.SortedSetAddAsync(scores, [new("ana", 10), new("ben", 20), new("cy", 20), new("dee", 5)]);   // ZADD
Console.WriteLine($"ZRANGE 0 -1        -> {Show(await db.SortedSetRangeByRankWithScoresAsync(scores))}");
Console.WriteLine($"ZRANGE 0 1 REV     -> {Show(await db.SortedSetRangeByRankWithScoresAsync(scores, 0, 1, Order.Descending))}");
Console.WriteLine($"ZINCRBY ana 15     -> {await db.SortedSetIncrementAsync(scores, "ana", 15)}");
Console.WriteLine($"ZSCORE ben         -> {await db.SortedSetScoreAsync(scores, "ben")}");
Console.WriteLine($"ZMSCORE ana nobody -> {string.Join(" ", (await db.SortedSetScoresAsync(scores, ["ana", "nobody"])).Select(s => s?.ToString() ?? "(nil)"))}");
Console.WriteLine($"ZRANK dee          -> {await db.SortedSetRankAsync(scores, "dee")}   (0 = lowest score)");
Console.WriteLine($"ZREVRANK ana       -> {await db.SortedSetRankAsync(scores, "ana", Order.Descending)}   (0 = highest score)");
Console.WriteLine($"ZCARD              -> {await db.SortedSetLengthAsync(scores)}");

Console.WriteLine("== Ranges by score");
Console.WriteLine($"score 10 to 20      -> {Names(await db.SortedSetRangeByScoreAsync(scores, 10, 20))}");
Console.WriteLine($"score above 20      -> {Names(await db.SortedSetRangeByScoreAsync(scores, 20, double.PositiveInfinity, Exclude.Start))}");
Console.WriteLine($"ZCOUNT 10 to 20     -> {await db.SortedSetLengthAsync(scores, 10, 20)}");
Console.WriteLine($"ZPOPMIN             -> {string.Join(" ", (await db.SortedSetPopAsync(scores, 1)).Select(e => $"{e.Element}={e.Score}"))}");
Console.WriteLine($"ZREMRANGEBYSCORE <=20 -> removed {await db.SortedSetRemoveRangeByScoreAsync(scores, double.NegativeInfinity, 20)}");
Console.WriteLine($"now                 -> {Show(await db.SortedSetRangeByRankWithScoresAsync(scores))}");

Console.WriteLine("== Conditional adds");
await db.SortedSetAddAsync(scores, "ben", 50);
Console.WriteLine($"ZADD NX ben 1   -> {await db.SortedSetAddAsync(scores, "ben", 1, SortedSetWhen.NotExists)}   (ben exists, nothing changes)");
Console.WriteLine($"ZADD GT ben 40  -> {await db.SortedSetUpdateAsync(scores, "ben", 40, SortedSetWhen.GreaterThan)}   (40 is not greater than 50)");
Console.WriteLine($"ZADD GT ben 60  -> {await db.SortedSetUpdateAsync(scores, "ben", 60, SortedSetWhen.GreaterThan)}");
Console.WriteLine($"ZSCORE ben      -> {await db.SortedSetScoreAsync(scores, "ben")}");

Console.WriteLine("== Equal scores sort by member name");
const string ties = "chapter06:ties";
await db.KeyDeleteAsync(ties);
await db.SortedSetAddAsync(ties, [new("cy", 1), new("ana", 1), new("ben", 1)]);
Console.WriteLine($"ZRANGE      -> {Names(await db.SortedSetRangeByRankAsync(ties))}");
Console.WriteLine($"ZRANGE REV  -> {Names(await db.SortedSetRangeByRankAsync(ties, order: Order.Descending))}");

Console.WriteLine("== Scores are doubles");
const string money = "chapter06:money";
await db.KeyDeleteAsync(money);
await db.SortedSetAddAsync(money, "x", 0.1);
Console.WriteLine($"0.1 + 0.2   -> {await db.SortedSetIncrementAsync(money, "x", 0.2):R}");

// --- 6.3 A leaderboard -------------------------------------------------------
Console.WriteLine("== Leaderboard");
await db.KeyDeleteAsync(["leaderboard:week-1", "leaderboard:week-2", "leaderboard:two-weeks"]);
var week1 = new Leaderboard(db, "week-1");
foreach (var (player, points) in new[] { ("ana", 120L), ("ben", 90L), ("cy", 150L), ("dee", 90L), ("eve", 60L), ("fay", 30L) })
{
    await week1.AddPointsAsync(player, points);
}
Console.WriteLine($"ana wins a round -> total {await week1.AddPointsAsync("ana", 40)}");

foreach (var e in await week1.TopAsync(3))
{
    Console.WriteLine($"top {e.Rank}. {e.Player,-4} {e.Score}");
}
var dee = await week1.EntryOfAsync("dee");
Console.WriteLine($"dee is #{dee!.Rank} with {dee.Score}, shared rank {await week1.SharedRankOfAsync("dee")}   (ben has 90 too)");
Console.WriteLine($"around eve -> {string.Join(", ", (await week1.AroundAsync("eve", 1)).Select(e => $"#{e.Rank} {e.Player}"))}");

Console.WriteLine("== Best score only");
var arcade = new Leaderboard(db, "week-2");
Console.WriteLine($"ana scores 500 -> new best? {await arcade.SubmitScoreAsync("ana", 500)}");
Console.WriteLine($"ana scores 300 -> new best? {await arcade.SubmitScoreAsync("ana", 300)}");
Console.WriteLine($"ana scores 700 -> new best? {await arcade.SubmitScoreAsync("ana", 700)}");
await arcade.SubmitScoreAsync("ben", 200);
Console.WriteLine($"week 2 -> {string.Join(", ", (await arcade.TopAsync(5)).Select(e => $"{e.Player} {e.Score}"))}");

var both = await Leaderboard.CombineAsync(db, "two-weeks", [week1, arcade], TimeSpan.FromDays(7));
Console.WriteLine($"two weeks combined -> {string.Join(", ", (await both.TopAsync(3)).Select(e => $"{e.Player} {e.Score}"))}");

// --- 6.4 Recently viewed -----------------------------------------------------
Console.WriteLine("== Recently viewed (keeps 3)");
await db.KeyDeleteAsync("viewed:demo");
var viewed = new RecentlyViewed(db, maxItems: 3, keepFor: TimeSpan.FromDays(30));
var at = new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);
foreach (var item in new[] { "laptop", "mouse", "laptop", "desk", "lamp" })
{
    at = at.AddMinutes(1);
    await viewed.ViewAsync("demo", item, at);
    Console.WriteLine($"view {item,-6} -> {string.Join(" ", await viewed.LatestAsync("demo", 10))}");
}
Console.WriteLine($"viewed since 09:04 -> {string.Join(" ", await viewed.ViewedSinceAsync("demo", at.AddMinutes(-1)))}");

// --- 6.5 Delayed jobs --------------------------------------------------------
Console.WriteLine("== Delayed jobs");
await db.KeyDeleteAsync("delayed:demo");
var jobs = new DelayedJobs(db, "demo");
var now = new DateTimeOffset(2027, 1, 4, 12, 0, 0, TimeSpan.Zero);
await jobs.ScheduleAsync("send reminder", now.AddMinutes(30));
await jobs.ScheduleAsync("retry payment", now.AddSeconds(30));
var cancelled = await jobs.ScheduleAsync("close account", now.AddHours(1));
Console.WriteLine($"scheduled {await jobs.PendingCountAsync()}, next due at {await jobs.NextDueAtAsync():HH:mm:ss}");
Console.WriteLine($"cancel 'close account' -> {await jobs.CancelAsync(cancelled)}");

foreach (var minutes in new[] { 0, 1, 31 })
{
    var claimed = await jobs.ClaimDueAsync(now.AddMinutes(minutes), max: 10);
    Console.WriteLine($"at 12:{minutes:00} -> {(claimed.Count == 0 ? "nothing due" : string.Join(", ", claimed.Select(j => j.Payload)))}");
}
Console.WriteLine($"left -> {await jobs.PendingCountAsync()}");
