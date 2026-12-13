using RedisTestSupport;

namespace Hashes.Tests;

[CollectionDefinition(Name)]
public sealed class RedisServersCollection : ICollectionFixture<RedisServers>
{
    public const string Name = "Redis servers";
}
