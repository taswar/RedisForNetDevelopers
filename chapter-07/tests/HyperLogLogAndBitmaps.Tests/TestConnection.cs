using RedisTestSupport;
using StackExchange.Redis;

namespace HyperLogLogAndBitmaps.Tests;

internal static class TestConnection
{
    public static async Task<ConnectionMultiplexer> ConnectAsync(RedisServers servers, string server) =>
        await ConnectionMultiplexer.ConnectAsync(servers.ConnectionString(server));

    /// <summary>A key that no other test uses, so tests never see each other's data.</summary>
    public static string UniqueKey(string prefix) => $"{prefix}:{Guid.NewGuid():N}";
}
