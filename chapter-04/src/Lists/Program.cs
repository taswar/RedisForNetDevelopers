using System.Collections.Concurrent;
using Lists;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

static string Show(IEnumerable<RedisValue> values) => string.Join(" ", values);

// --- 4.2 The basic commands --------------------------------------------------
Console.WriteLine("== Push, pop and range");
const string letters = "chapter04:letters";
await db.KeyDeleteAsync(letters);

await db.ListRightPushAsync(letters, ["c", "d", "e"]);   // RPUSH: add to the right (the end)
await db.ListLeftPushAsync(letters, ["b", "a"]);          // LPUSH: add to the left (the front), one by one
Console.WriteLine($"LRANGE 0 -1  -> {Show(await db.ListRangeAsync(letters, 0, -1))}");
Console.WriteLine($"LRANGE -2 -1 -> {Show(await db.ListRangeAsync(letters, -2, -1))}   (negative numbers count from the end)");
Console.WriteLine($"LLEN         -> {await db.ListLengthAsync(letters)}");
Console.WriteLine($"LINDEX 2     -> {await db.ListGetByIndexAsync(letters, 2)}");
Console.WriteLine($"LPOP         -> {await db.ListLeftPopAsync(letters)}");
Console.WriteLine($"RPOP         -> {await db.ListRightPopAsync(letters)}");
Console.WriteLine($"now          -> {Show(await db.ListRangeAsync(letters, 0, -1))}");

await db.ListInsertBeforeAsync(letters, "d", "c2");
await db.ListSetByIndexAsync(letters, 0, "B");
Console.WriteLine($"insert and set -> {Show(await db.ListRangeAsync(letters, 0, -1))}");
Console.WriteLine($"LREM c2      -> removed {await db.ListRemoveAsync(letters, "c2")}");
Console.WriteLine($"LPOS d       -> {await db.ListPositionAsync(letters, "d")}");

// --- 4.3 The latest N items --------------------------------------------------
Console.WriteLine("== Activity feed (keeps the latest 5)");
var feed = new ActivityFeed(db, maxItems: 5);
await db.KeyDeleteAsync("feed:demo");
for (var i = 1; i <= 8; i++)
{
    await feed.AddAsync("demo", $"event {i}");
}
Console.WriteLine($"stored       -> {await feed.CountAsync("demo")} items");
Console.WriteLine($"latest 3     -> {string.Join(", ", await feed.LatestAsync("demo", 3))}");
Console.WriteLine($"latest 10    -> {string.Join(", ", await feed.LatestAsync("demo", 10))}");

// --- 4.4 A queue that survives a crash ---------------------------------------
Console.WriteLine("== Reliable queue: a worker crashes");
var queue = new ReliableQueue(db, "demo");
await db.KeyDeleteAsync(["queue:demo", "queue:demo:processing"]);
foreach (var order in new[] { "order-1", "order-2", "order-3" })
{
    await queue.EnqueueAsync(order);
}

var first = await queue.TryDequeueAsync();
Console.WriteLine($"worker takes {first!.Payload} and finishes it -> {await queue.CompleteAsync(first)}");
var second = await queue.TryDequeueAsync();
Console.WriteLine($"worker takes {second!.Payload} and crashes before finishing");
Console.WriteLine($"pending {await queue.PendingCountAsync()}, in progress {await queue.InProgressCountAsync()}");

Console.WriteLine($"on restart, requeued -> {await queue.RequeueUnfinishedAsync()} job");
while (await queue.TryDequeueAsync() is { } job)
{
    await queue.CompleteAsync(job);
    Console.WriteLine($"processed {job.Payload}");
}

Console.WriteLine("== Reliable queue: four workers, 200 jobs");
await db.KeyDeleteAsync(["queue:busy", "queue:busy:processing"]);
var busy = new ReliableQueue(db, "busy");
await Task.WhenAll(Enumerable.Range(1, 200).Select(i => busy.EnqueueAsync($"job-{i}")));

var done = new ConcurrentBag<string>();
await Task.WhenAll(Enumerable.Range(1, 4).Select(async worker =>
{
    var count = 0;
    while (await busy.TryDequeueAsync() is { } next)
    {
        done.Add(next.Id);
        await busy.CompleteAsync(next);
        count++;
    }
    Console.WriteLine($"worker {worker} processed {count} jobs");
}));
Console.WriteLine($"total {done.Count}, unique {done.Distinct().Count()}, left over {await busy.PendingCountAsync() + await busy.InProgressCountAsync()}");
