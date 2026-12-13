using StackExchange.Redis;

namespace ConnectingToRedis;

/// <summary>
/// Builds the options for the one <see cref="ConnectionMultiplexer"/> an app should share.
/// </summary>
public static class RedisConnection
{
    public const string DefaultClientName = "redis-for-dotnet-developers";

    /// <summary>
    /// Parses a connection string such as <c>localhost:6379</c> or
    /// <c>myhost:6380,user=app,password=secret,ssl=true</c> and applies the defaults the book recommends.
    /// </summary>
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
