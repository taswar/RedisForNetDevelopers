# Chapter 1 — Connecting to Redis from .NET 10

📥 **Read it offline:** this chapter is part of the free ebook *Redis for .NET Developers (2027 Edition)*, coming soon to Leanpub.

> **What you'll learn:** what Redis is good at, how Redis, Valkey and Garnet relate to each other, how to run a server in one command, and how to connect from C# the right way: one shared `ConnectionMultiplexer`, configured from `appsettings.json`, registered with dependency injection.

---

## 1.1 Why Redis Is Still Worth Learning

Redis has been around since 2009, and the first edition of this series came out in 2015. A lot has changed since then, but the core idea hasn't: Redis keeps data **in memory**, gives it **useful shapes** (strings, hashes, lists, sets, sorted sets, streams and more), and answers in well under a millisecond.

That makes it the go-to tool when you need:

- **A cache** in front of a slow database or API
- **Counters and rate limits** that many app instances update at once
- **Leaderboards and rankings** without a `SELECT ... ORDER BY` on every request
- **Messaging** between services with pub/sub or streams
- **Session state** shared across a web farm
- **Vector search** for AI features, which we'll get to in Part 4

You don't have to give up your SQL database to use it. Most apps use Redis *next to* their main database, for the jobs a relational database is slow or awkward at.

---

## 1.2 Redis, Valkey and Garnet

In 2015 there was one Redis. Today, when people say "Redis" they might mean any of three servers that all speak the same protocol (RESP):

| Server | Who's behind it | Why you'd pick it |
|---|---|---|
| **Redis** | Redis Ltd. | The original. Redis 8 includes JSON, search, time series and vector sets in the core server. |
| **Valkey** | Linux Foundation | A community fork of Redis 7.2, created in 2024 after Redis changed its license. Used by several cloud providers. |
| **Garnet** | Microsoft Research | A cache server written in C# on .NET. Very fast, and supports most of the commands you'll use day to day. |

Because they share a protocol, the same C# client talks to all three. The code in this book uses **StackExchange.Redis**, and every chapter's tests run against **all three servers** so you can see exactly what works where.

> 💡 When a feature works only on one of the servers, the chapter says so up front.

---

## 1.3 Running a Server

You need a Redis server running somewhere. The quickest way is Docker. From the root of the repo:

```bash
docker compose up -d
```

That starts Redis 8 on `localhost:6379`. To try Valkey or Garnet instead, stop it and start one of the other profiles:

```bash
docker compose down
docker compose --profile valkey up -d valkey
```

Check that it's up with `redis-cli` inside the container:

```bash
docker compose exec redis redis-cli ping
```

You should see `PONG`.

---

## 1.4 Adding the Client

Create a console app and add the two packages this chapter uses:

```bash
dotnet new console -n ConnectingToRedis
cd ConnectingToRedis
dotnet add package StackExchange.Redis
dotnet add package Microsoft.Extensions.Hosting
```

`Microsoft.Extensions.Hosting` gives a console app the same configuration and dependency injection you get in ASP.NET Core, so the code you write here moves straight into a web app later.

---

## 1.5 The One Rule: Share a Single ConnectionMultiplexer

The most important thing to know about StackExchange.Redis is that **`ConnectionMultiplexer` is designed to be created once and shared** by your whole app.

It's thread-safe. It keeps its connections open, sends commands from many threads down the same socket (that's the "multiplexer" part), and reconnects by itself when the network drops. Creating one per request is the most common Redis mistake in .NET code: it's slow, and it can run your server out of connections.

In the first edition we wrapped it in a static `Lazy<ConnectionMultiplexer>`. In a modern .NET app, register it as a **singleton** instead, and let dependency injection hand it out.

---

## 1.6 Building the Connection Options

Connection strings for StackExchange.Redis are a comma-separated list: one or more `host:port` endpoints, followed by options.

```text
localhost:6379
cache.example.com:6380,user=app,password=secret,ssl=true
```

We parse the string and apply two defaults we want everywhere:

```csharp
using StackExchange.Redis;

namespace ConnectingToRedis;

public static class RedisConnection
{
    public const string DefaultClientName = "redis-for-dotnet-developers";

    public static ConfigurationOptions CreateOptions(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var options = ConfigurationOptions.Parse(connectionString);

        // Keep retrying in the background instead of throwing when Redis is not up yet.
        options.AbortOnConnectFail = false;

        // Shows up in CLIENT LIST, which makes it easy to spot this app on a busy server.
        options.ClientName ??= DefaultClientName;

        return options;
    }
}
```

- **`AbortOnConnectFail = false`** means your app still starts when Redis is briefly unavailable, and connects as soon as it can. That's what you want in containers and in the cloud, where your app often starts before its dependencies.
- **`ClientName`** labels your connection on the server. Run `CLIENT LIST` in `redis-cli` and you'll see it, which helps a lot when several apps share one server. If the connection string already sets `name=...`, we keep it.

---

## 1.7 Putting It Together

Here's the whole program:

```csharp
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
```

And `appsettings.json`:

```json
{
  "ConnectionStrings": {
    "redis": "localhost:6379"
  }
}
```

A few things to notice:

- **Configuration, not hard-coded strings.** The connection string comes from `appsettings.json`, and the `ConnectionStrings__redis` environment variable overrides it. That's how you point the same build at a local container, a test server or a cloud cache.
- **`ConnectAsync`.** Connect without blocking a thread. The multiplexer you get back is the one you register as a singleton.
- **Connection events.** `ConnectionFailed` and `ConnectionRestored` tell you when the network drops and comes back. In a real app, send these to your logger instead of the console.
- **`IDatabase` is cheap.** `GetDatabase()` returns a lightweight object. Call it whenever you need it; don't store it in a field.
- **Keys with prefixes.** `chapter01:greeting` uses a `:` to group keys. It's only a convention, but it makes keys much easier to find and manage.
- **Expiry.** The `TimeSpan` on `StringSetAsync` makes Redis delete the key after five minutes. Setting an expiry on cache entries is a habit worth forming now.

Run it:

```bash
cd chapter-01/src/ConnectingToRedis
dotnet run
```

```text
PING took 0.84 ms
GET chapter01:greeting -> Hello from .NET 10
Connected to localhost:6379 (Standalone, version 8.x)
```

Your timings and version will differ.

---

## 1.8 Connecting to a Secured Server

Your local container has no password. Anything outside your laptop should. Redis 6 and later support **ACL users**, so you connect with a user name and password, and usually over TLS:

```text
cache.example.com:6380,user=app,password=secret,ssl=true
```

Never put that string in `appsettings.json` in source control. Keep it in **user secrets** while you develop:

```bash
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:redis" "cache.example.com:6380,user=app,password=secret,ssl=true"
```

In production, use environment variables or your platform's secret store. Chapter 21 shows how to skip passwords entirely on Azure by signing in with Microsoft Entra ID.

---

## 1.9 Testing Against Redis, Valkey and Garnet

Every chapter in this book comes with tests, and they run against real servers rather than mocks. The test project uses **Testcontainers** to start Redis, Valkey and Garnet in Docker, then runs each test once per server:

```csharp
[Theory]
[MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
public async Task Set_and_get_round_trip_with_expiry(string server)
{
    await using var redis = await Connect(server);
    var db = redis.GetDatabase();
    var key = $"chapter01:{Guid.NewGuid()}";

    await db.StringSetAsync(key, "Hello from .NET 10", TimeSpan.FromMinutes(5));

    Assert.Equal("Hello from .NET 10", await db.StringGetAsync(key));
    var ttl = await db.KeyTimeToLiveAsync(key);
    Assert.NotNull(ttl);
    Assert.InRange(ttl.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
}
```

With Docker running, run all the tests from the repo root:

```bash
dotnet test
```

To run only the tests that don't need Docker:

```bash
dotnet test --filter-not-trait "Category=Integration"
```

The same tests run in GitHub Actions on every push, so the build badge on the README tells you the samples still work.

---

## 1.10 Chapter Summary

- Redis keeps data in memory in useful shapes, and it's the usual choice for caching, counters, leaderboards, messaging and sessions.
- Redis, Valkey and Garnet speak the same protocol, so one C# client works with all three.
- `docker compose up -d` gives you a local server in one command.
- Create **one** `ConnectionMultiplexer`, register it as a singleton, and share it.
- Read the connection string from configuration, set `AbortOnConnectFail = false`, and name your client.
- Keep passwords out of source control: use user secrets locally and a secret store in production.

## Up Next: Chapter 2 — Strings and Counters

Strings are the simplest Redis type, and the most used. In Chapter 2 we'll use them for caching, counters and simple rate limits, and look at the atomic commands that make them safe to use from many app instances at once.
