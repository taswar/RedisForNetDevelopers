using HyperLogLogAndBitmaps;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

// --- 7.2 HyperLogLog commands ------------------------------------------------
Console.WriteLine("== HyperLogLog: add, count, merge");
const string monday = "chapter07:hll:monday";
const string tuesday = "chapter07:hll:tuesday";
const string week = "chapter07:hll:week";
await db.KeyDeleteAsync([monday, tuesday, week]);

Console.WriteLine($"PFADD ana ben cy      -> {await db.HyperLogLogAddAsync(monday, ["ana", "ben", "cy"])}   (the estimate changed)");
Console.WriteLine($"PFADD ana again       -> {await db.HyperLogLogAddAsync(monday, "ana")}   (no change)");
Console.WriteLine($"PFCOUNT monday        -> {await db.HyperLogLogLengthAsync(monday)}");
await db.HyperLogLogAddAsync(tuesday, ["cy", "dee"]);
Console.WriteLine($"PFCOUNT monday tuesday -> {await db.HyperLogLogLengthAsync([monday, tuesday])}   (cy counts once)");
await db.HyperLogLogMergeAsync(week, [monday, tuesday]);
Console.WriteLine($"PFMERGE, PFCOUNT week -> {await db.HyperLogLogLengthAsync(week)}");

Console.WriteLine("== How close is the estimate?");
const string big = "chapter07:hll:big";
const string exact = "chapter07:set:big";
await db.KeyDeleteAsync([big, exact]);
foreach (var chunk in Enumerable.Range(1, 100_000).Select(i => (RedisValue)$"visitor-{i}").Chunk(10_000))
{
    await Task.WhenAll(db.HyperLogLogAddAsync(big, chunk), db.SetAddAsync(exact, chunk));
}
var estimate = await db.HyperLogLogLengthAsync(big);
Console.WriteLine($"100,000 visitors -> estimate {estimate:N0}, off by {Math.Abs(estimate - 100_000) / 1000.0:0.00}%");
Console.WriteLine($"memory: HyperLogLog {await MemoryAsync(big)}, set of the same ids {await MemoryAsync(exact)}");

// --- 7.3 Unique visitors, estimated ------------------------------------------
Console.WriteLine("== Visitor estimator");
await DeleteByPatternAsync("hll:visitors:home:*");
var visitors = new VisitorEstimator(db, TimeSpan.FromDays(400));
var day1 = new DateOnly(2027, 1, 4);
foreach (var visitor in new[] { "ana", "ben", "ana", "cy" })
{
    await visitors.RecordAsync("home", visitor, day1);
}
await visitors.RecordManyAsync("home", ["ben", "dee", "eve"], day1.AddDays(1));
Console.WriteLine($"day 1               -> {await visitors.CountAsync("home", day1)}");
Console.WriteLine($"day 2               -> {await visitors.CountAsync("home", day1.AddDays(1))}");
Console.WriteLine($"days 1-7            -> {await visitors.CountAcrossAsync("home", day1, day1.AddDays(6))}   (ben counts once)");
var rolledUp = await visitors.RollUpAsync("home", day1, day1.AddDays(6), "2027-W01", TimeSpan.FromDays(400));
Console.WriteLine($"rolled up to {rolledUp} -> {await db.HyperLogLogLengthAsync(rolledUp)}");

// --- 7.4 Bitmap commands -----------------------------------------------------
Console.WriteLine("== Bitmaps: set, get, count, position");
const string bits = "chapter07:bits";
await db.KeyDeleteAsync(bits);
Console.WriteLine($"SETBIT 7 1   -> old value {await db.StringSetBitAsync(bits, 7, true)}");
Console.WriteLine($"SETBIT 7 1   -> old value {await db.StringSetBitAsync(bits, 7, true)}");
Console.WriteLine($"GETBIT 7     -> {await db.StringGetBitAsync(bits, 7)}");
Console.WriteLine($"GETBIT 100   -> {await db.StringGetBitAsync(bits, 100)}   (past the end reads as 0)");
Console.WriteLine($"STRLEN       -> {await db.StringLengthAsync(bits)} byte");
await db.StringSetBitAsync(bits, 1_000_000, true);
Console.WriteLine($"SETBIT 1000000, STRLEN -> {await db.StringLengthAsync(bits):N0} bytes   (Redis fills the gap with zeros)");
Console.WriteLine($"BITCOUNT     -> {await db.StringBitCountAsync(bits)}");
Console.WriteLine($"BITPOS 1     -> {await db.StringBitPositionAsync(bits, true)}");

Console.WriteLine("== Bitmaps: BITOP");
const string x = "chapter07:x";
const string y = "chapter07:y";
const string result = "chapter07:result";
await db.KeyDeleteAsync([x, y, result]);
foreach (var offset in new long[] { 0, 1, 2 }) await db.StringSetBitAsync(x, offset, true);
foreach (var offset in new long[] { 1, 2, 3 }) await db.StringSetBitAsync(y, offset, true);
Console.WriteLine("x has bits 0 1 2, y has bits 1 2 3");
foreach (var op in new[] { Bitwise.And, Bitwise.Or, Bitwise.Xor, Bitwise.Diff })
{
    try
    {
        await db.StringBitOperationAsync(op, result, x, y);
        Console.WriteLine($"BITOP {op,-4} -> {await BitsAsync(result, 8)}");
    }
    catch (RedisServerException ex)
    {
        Console.WriteLine($"BITOP {op,-4} -> not on this server: {ex.Message}");
    }
}

Console.WriteLine("== BITFIELD: small counters packed in one string");
const string counters = "chapter07:counters";
await db.KeyDeleteAsync(counters);
var u8 = BitFieldEncoding.Unsigned(8);
await db.StringBitFieldAsync(counters, BitFieldOperation.Set(u8, BitFieldOffset.Element(0), 250));
var wrapped = await db.StringBitFieldAsync(counters, BitFieldOperation.IncrementBy(u8, BitFieldOffset.Element(0), 10));
Console.WriteLine($"u8 #0 = 250, INCRBY 10            -> {wrapped}   (wraps around)");
await db.StringBitFieldAsync(counters, BitFieldOperation.Set(u8, BitFieldOffset.Element(1), 250));
var saturated = await db.StringBitFieldAsync(counters, BitFieldOperation.IncrementBy(u8, BitFieldOffset.Element(1), 10, BitFieldOverflow.Saturate));
Console.WriteLine($"u8 #1 = 250, OVERFLOW SAT INCRBY 10 -> {saturated}   (stops at the top)");

// --- 7.5 Daily active users --------------------------------------------------
Console.WriteLine("== Daily active users");
await DeleteByPatternAsync("dau:demo:*");
var dau = new DailyActiveUsers(db, "demo", TimeSpan.FromDays(90));
var start = new DateOnly(2027, 1, 4);
var activity = new Dictionary<int, long[]>
{
    [0] = [1, 2, 3, 5, 8],
    [1] = [1, 2, 5, 13],
    [2] = [1, 2, 8, 13, 21],
};
foreach (var (offset, users) in activity)
{
    foreach (var user in users)
    {
        await dau.MarkActiveAsync(user, start.AddDays(offset));
    }
    Console.WriteLine($"day {offset + 1}: users {string.Join(" ", users),-14} -> {await dau.CountAsync(start.AddDays(offset))} active");
}
Console.WriteLine($"user 5 on day 2?        -> {await dau.WasActiveAsync(5, start.AddDays(1))}");
Console.WriteLine($"active every day        -> {await dau.CountActiveEveryDayAsync(start, start.AddDays(2))}   (users 1 and 2)");
Console.WriteLine($"active on any day       -> {await dau.CountActiveAnyDayAsync(start, start.AddDays(2))}");
Console.WriteLine($"lowest active id, day 3 -> {await dau.FirstActiveUserAsync(start.AddDays(2))}");
Console.WriteLine($"one day's bitmap        -> {await db.StringLengthAsync($"dau:demo:{start:yyyy-MM-dd}")} bytes");

async Task<string> BitsAsync(string key, int count)
{
    var set = new List<int>();
    for (var i = 0; i < count; i++)
    {
        if (await db.StringGetBitAsync(key, i)) set.Add(i);
    }
    return set.Count == 0 ? "(none)" : "bits " + string.Join(" ", set);
}

async Task<string> MemoryAsync(string key)
{
    var bytes = (long)await db.ExecuteAsync("MEMORY", "USAGE", key);
    return bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0.0} KB";
}

// Clears the demo's own keys between runs. Fine for a demo; production code should know its keys instead.
async Task DeleteByPatternAsync(string pattern)
{
    var server = redis.GetServers().First();
    await foreach (var key in server.KeysAsync(pattern: pattern))
    {
        await db.KeyDeleteAsync(key);
    }
}
