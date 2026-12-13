using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using StringsAndCounters;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

// --- 2.2 SET and GET --------------------------------------------------------
Console.WriteLine("== SET and GET");
await db.StringSetAsync("chapter02:name", "Redis", TimeSpan.FromMinutes(5));
Console.WriteLine($"GET   -> {await db.StringGetAsync("chapter02:name")}");

var previous = await db.StringSetAndGetAsync("chapter02:name", "Valkey", TimeSpan.FromMinutes(5));
Console.WriteLine($"SET GET returned the old value -> {previous}");

// --- 2.3 Only set when the key is missing -----------------------------------
Console.WriteLine("== SET NX");
await db.KeyDeleteAsync("chapter02:lock");
Console.WriteLine($"first  -> {await db.StringSetAsync("chapter02:lock", "a", TimeSpan.FromSeconds(30), When.NotExists)}");
Console.WriteLine($"second -> {await db.StringSetAsync("chapter02:lock", "b", TimeSpan.FromSeconds(30), When.NotExists)}");

// --- 2.4 Many keys at once --------------------------------------------------
Console.WriteLine("== MSET and MGET");
await db.StringSetAsync([
    new KeyValuePair<RedisKey, RedisValue>("chapter02:a", "x"),
    new KeyValuePair<RedisKey, RedisValue>("chapter02:b", "y"),
]);
var values = await db.StringGetAsync(["chapter02:b", "chapter02:a", "chapter02:missing"]);
Console.WriteLine($"MGET -> {string.Join(", ", values.Select(v => v.HasValue ? v.ToString() : "(nil)"))}");

// --- 2.5 Cache-aside with JSON ----------------------------------------------
Console.WriteLine("== JSON cache");
var cache = new JsonCache(db);
await db.KeyDeleteAsync("chapter02:user:42");
var calls = 0;
async Task<UserProfile> LoadFromSlowDatabase()
{
    calls++;
    await Task.Delay(200);
    return new UserProfile(42, "Taswar", "taswar@example.com");
}

for (var i = 1; i <= 3; i++)
{
    var started = System.Diagnostics.Stopwatch.StartNew();
    var user = await cache.GetOrCreateAsync("chapter02:user:42", LoadFromSlowDatabase, TimeSpan.FromMinutes(10));
    Console.WriteLine($"call {i}: {user.Name} in {started.ElapsedMilliseconds} ms (database hit {calls} time(s))");
}

// --- 2.6 Counters -----------------------------------------------------------
Console.WriteLine("== Counters");
await db.KeyDeleteAsync(["chapter02:counter", "chapter02:price"]);
Console.WriteLine($"INCR      -> {await db.StringIncrementAsync("chapter02:counter")}");
Console.WriteLine($"INCRBY 10 -> {await db.StringIncrementAsync("chapter02:counter", 10)}");
Console.WriteLine($"DECR      -> {await db.StringDecrementAsync("chapter02:counter")}");
Console.WriteLine($"INCRBYFLOAT -> {await db.StringIncrementAsync("chapter02:price", 1.5)}");
Console.WriteLine($"INCRBYFLOAT -> {await db.StringIncrementAsync("chapter02:price", 0.25)}");

var views = new PageViewCounter(db);
await db.KeyDeleteAsync("pageviews:/home");
await Task.WhenAll(Enumerable.Range(0, 1000).Select(_ => views.HitAsync("/home")));
Console.WriteLine($"1000 concurrent hits -> {await views.GetAsync("/home")} views");

// --- 2.7 Rate limiting ------------------------------------------------------
Console.WriteLine("== Rate limiter (3 requests per 10 seconds)");
var limiter = new FixedWindowRateLimiter(db, limit: 3, window: TimeSpan.FromSeconds(10));
await db.KeyDeleteAsync("ratelimit:demo-client");
for (var i = 1; i <= 5; i++)
{
    var result = await limiter.TryAcquireAsync("demo-client");
    Console.WriteLine($"request {i}: allowed={result.Allowed}, remaining={result.Remaining}");
}

// --- 2.8 Do something only once ---------------------------------------------
Console.WriteLine("== Idempotency guard");
var guard = new IdempotencyGuard(db);
await db.KeyDeleteAsync("claim:webhook-1001");
Console.WriteLine($"first delivery  -> process? {await guard.TryClaimAsync("webhook-1001", TimeSpan.FromMinutes(1))}");
Console.WriteLine($"second delivery -> process? {await guard.TryClaimAsync("webhook-1001", TimeSpan.FromMinutes(1))}");

internal sealed record UserProfile(int Id, string Name, string Email);
