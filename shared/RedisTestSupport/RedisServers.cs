using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit;

namespace RedisTestSupport;

/// <summary>
/// Starts Redis, Valkey and Garnet in containers once per test run,
/// so every chapter's code is checked against all three servers.
/// </summary>
/// <remarks>
/// Each test project declares its own collection definition for this fixture:
/// <code>
/// [CollectionDefinition("Redis servers")]
/// public sealed class RedisServersCollection : ICollectionFixture&lt;RedisServers&gt; { }
/// </code>
/// </remarks>
public sealed class RedisServers : IAsyncLifetime
{
    public static readonly IReadOnlyDictionary<string, string> Images = new Dictionary<string, string>
    {
        ["redis"] = "redis:8",
        ["valkey"] = "valkey/valkey:9",
        ["garnet"] = "ghcr.io/microsoft/garnet:latest",
    };

    private const ushort RedisPort = 6379;

    private readonly Dictionary<string, IContainer> _containers = Images.ToDictionary(
        image => image.Key,
        image => new ContainerBuilder(image.Value)
            .WithPortBinding(RedisPort, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(RedisPort))
            .Build());

    /// <summary>The server names, for <c>[MemberData]</c> on a <c>[Theory]</c>.</summary>
    public static TheoryData<string> Names => new(Images.Keys);

    /// <summary>A connection string for the named server, for example <c>127.0.0.1:49153</c>.</summary>
    public string ConnectionString(string name)
    {
        var container = _containers[name];
        return $"{container.Hostname}:{container.GetMappedPublicPort(RedisPort)}";
    }

    public async ValueTask InitializeAsync() =>
        await Task.WhenAll(_containers.Values.Select(c => c.StartAsync()));

    public async ValueTask DisposeAsync()
    {
        foreach (var container in _containers.Values)
        {
            await container.DisposeAsync();
        }
    }
}
