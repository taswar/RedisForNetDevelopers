using Hashes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

var options = ConfigurationOptions.Parse(connectionString);
options.AbortOnConnectFail = false;
await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var db = redis.GetDatabase();

// --- 3.2 One object, one hash -----------------------------------------------
Console.WriteLine("== User profile in a hash");
var users = new UserProfileStore(db);
await users.DeleteAsync("demo");
await users.SaveAsync("demo", "Taswar", "taswar@example.com", "free");
await users.RecordLoginAsync("demo");
await users.RecordLoginAsync("demo");

Console.WriteLine($"email only   -> {await users.GetEmailAsync("demo")}");
await users.ChangePlanAsync("demo", "pro");
var profile = await users.GetAsync("demo");
Console.WriteLine($"whole object -> {profile}");

await users.SaveAsync("demo", "Taswar B.", "taswar@example.com", "pro");
Console.WriteLine($"saved again  -> logins {(await users.GetAsync("demo"))!.LoginCount}, created time kept");

// --- 3.3 A hash as a collection of counters ---------------------------------
Console.WriteLine("== Shopping cart");
var cart = new ShoppingCart(db, TimeSpan.FromDays(7));
await cart.ClearAsync("demo");
await cart.AddAsync("demo", "sku-keyboard");
await cart.AddAsync("demo", "sku-mouse", 2);
await cart.AddAsync("demo", "sku-mouse");
await cart.RemoveAsync("demo", "sku-keyboard");
foreach (var (product, quantity) in await cart.GetAsync("demo"))
{
    Console.WriteLine($"{product} x {quantity}");
}
Console.WriteLine($"different products -> {await cart.CountProductsAsync("demo")}");

// --- 3.5 Per-field expiration -----------------------------------------------
Console.WriteLine("== Seat holds (each seat has its own timer)");
var holds = new SeatHolds(db);
await db.KeyDeleteAsync("holds:demo-show");
Console.WriteLine($"ana holds A1 for 2s -> {await holds.TryHoldAsync("demo-show", "A1", "ana", TimeSpan.FromSeconds(2))}");
Console.WriteLine($"ben holds A1        -> {await holds.TryHoldAsync("demo-show", "A1", "ben", TimeSpan.FromSeconds(2))}");
Console.WriteLine($"ben holds A2 for 1h -> {await holds.TryHoldAsync("demo-show", "A2", "ben", TimeSpan.FromHours(1))}");

var status = await holds.GetStatusAsync("demo-show", "A1");
Console.WriteLine($"A1 status -> held by {status.Holder}, about {status.TimeLeft?.TotalSeconds:F0}s left");
Console.WriteLine($"ben pays for A2, confirmed -> {await holds.ConfirmAsync("demo-show", "A2")}");
Console.WriteLine($"seats now -> {string.Join(", ", (await holds.ListAsync("demo-show")).Select(s => $"{s.Key}={s.Value}"))}");

Console.WriteLine("waiting 2.5 seconds...");
await Task.Delay(2500);
Console.WriteLine($"seats now -> {string.Join(", ", (await holds.ListAsync("demo-show")).Select(s => $"{s.Key}={s.Value}"))}");
Console.WriteLine($"ben holds A1 again  -> {await holds.TryHoldAsync("demo-show", "A1", "ben", TimeSpan.FromMinutes(10))}");

// --- 3.6 Commands only some servers have ------------------------------------
Console.WriteLine("== Flash messages (Redis 8 and Valkey 9 only)");
try
{
    var flash = new FlashMessages(db);
    await flash.SetAsync("demo-session", "saved", "Profile saved", TimeSpan.FromMinutes(1));
    Console.WriteLine($"first read  -> {await flash.TakeAsync("demo-session", "saved") ?? "(nothing)"}");
    Console.WriteLine($"second read -> {await flash.TakeAsync("demo-session", "saved") ?? "(nothing)"}");
}
catch (RedisServerException e) when (e.Message.Contains("unknown command", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("This server does not support HSETEX/HGETDEL (Garnet 2.x). Use Redis 8 or Valkey 9 for this part.");
}
