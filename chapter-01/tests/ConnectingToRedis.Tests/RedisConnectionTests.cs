using RedisTestSupport;
using StackExchange.Redis;

namespace ConnectingToRedis.Tests;

public class RedisConnectionTests
{
    [Fact]
    public void CreateOptions_does_not_abort_when_redis_is_down()
    {
        var options = RedisConnection.CreateOptions("localhost:6379");

        Assert.False(options.AbortOnConnectFail);
    }

    [Fact]
    public void CreateOptions_sets_a_client_name_unless_one_is_given()
    {
        Assert.Equal(RedisConnection.DefaultClientName, RedisConnection.CreateOptions("localhost").ClientName);
        Assert.Equal("my-app", RedisConnection.CreateOptions("localhost,name=my-app").ClientName);
    }

    [Fact]
    public void CreateOptions_reads_user_password_and_tls_from_the_connection_string()
    {
        var options = RedisConnection.CreateOptions("cache.example.com:6380,user=app,password=secret,ssl=true");

        Assert.Equal("app", options.User);
        Assert.Equal("secret", options.Password);
        Assert.True(options.Ssl);
        Assert.Single(options.EndPoints);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void CreateOptions_rejects_an_empty_connection_string(string connectionString)
    {
        Assert.ThrowsAny<ArgumentException>(() => RedisConnection.CreateOptions(connectionString));
    }
}

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class RedisConnectionIntegrationTests(RedisServers servers)
{
    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Ping_succeeds(string server)
    {
        await using var redis = await Connect(server);

        var latency = await redis.GetDatabase().PingAsync();

        Assert.True(latency >= TimeSpan.Zero);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Set_and_get_round_trip_with_expiry(string server)
    {
        await using var redis = await Connect(server);
        var db = redis.GetDatabase();
        var key = $"chapter01:{Guid.NewGuid()}";

        await db.StringSetAsync(key, "Hello from .NET 11", TimeSpan.FromMinutes(5));

        Assert.Equal("Hello from .NET 11", await db.StringGetAsync(key));
        var ttl = await db.KeyTimeToLiveAsync(key);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
    }

    private async Task<ConnectionMultiplexer> Connect(string server) =>
        await ConnectionMultiplexer.ConnectAsync(RedisConnection.CreateOptions(servers.ConnectionString(server)));
}
