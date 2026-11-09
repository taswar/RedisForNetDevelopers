using ConnectingToRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json, or override it with the ConnectionStrings__redis environment variable.
var connectionString = builder.Configuration.GetConnectionString("redis") ?? "localhost:6379";

// One multiplexer for the whole app: it is thread-safe and designed to be shared.
var redis = await ConnectionMultiplexer.ConnectAsync(RedisConnection.CreateOptions(connectionString));
redis.ConnectionFailed += (_, e) => Console.WriteLine($"Connection failed: {e.EndPoint} {e.FailureType}");
redis.ConnectionRestored += (_, e) => Console.WriteLine($"Connection restored: {e.EndPoint}");

builder.Services.AddSingleton<IConnectionMultiplexer>(redis);

using var host = builder.Build();

var multiplexer = host.Services.GetRequiredService<IConnectionMultiplexer>();
var db = multiplexer.GetDatabase();

var latency = await db.PingAsync();
Console.WriteLine($"PING took {latency.TotalMilliseconds:F2} ms");

await db.StringSetAsync("chapter01:greeting", "Hello from .NET 10", TimeSpan.FromMinutes(5));
var greeting = await db.StringGetAsync("chapter01:greeting");
Console.WriteLine($"GET chapter01:greeting -> {greeting}");

foreach (var endpoint in multiplexer.GetEndPoints())
{
    var server = multiplexer.GetServer(endpoint);
    Console.WriteLine($"Connected to {endpoint} ({server.ServerType}, version {server.Version})");
}
