using RedisTestSupport;
using StackExchange.Redis;

namespace HyperLogLogAndBitmaps.Tests;

[Collection(RedisServersCollection.Name)]
[Trait("Category", "Integration")]
public class CommandTests(RedisServers servers)
{
    // --- HyperLogLog ---------------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task HyperLogLog_counts_small_sets_exactly_and_ignores_repeats(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hll");

        Assert.True(await db.HyperLogLogAddAsync(key, ["a", "b", "c"]));
        Assert.False(await db.HyperLogLogAddAsync(key, "a"));

        Assert.Equal(3, await db.HyperLogLogLengthAsync(key));
        Assert.Equal(0, await db.HyperLogLogLengthAsync(TestConnection.UniqueKey("test:missing")));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Count_over_several_keys_and_merge_count_shared_values_once(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var a = TestConnection.UniqueKey("test:hll");
        var b = TestConnection.UniqueKey("test:hll");
        var merged = TestConnection.UniqueKey("test:hll");
        await db.HyperLogLogAddAsync(a, ["a", "b", "c"]);
        await db.HyperLogLogAddAsync(b, ["c", "d"]);

        Assert.Equal(4, await db.HyperLogLogLengthAsync([a, b]));

        await db.HyperLogLogMergeAsync(merged, [a, b]);
        Assert.Equal(4, await db.HyperLogLogLengthAsync(merged));
        Assert.Equal(3, await db.HyperLogLogLengthAsync(a));   // the sources are unchanged
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_large_count_is_within_two_percent(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hll");

        foreach (var chunk in Enumerable.Range(1, 100_000).Select(i => (RedisValue)$"visitor-{i}").Chunk(10_000))
        {
            await db.HyperLogLogAddAsync(key, chunk);
        }

        Assert.InRange(await db.HyperLogLogLengthAsync(key), 98_000, 102_000);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_HyperLogLog_never_grows_past_12_KB(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:hll");

        foreach (var chunk in Enumerable.Range(1, 200_000).Select(i => (RedisValue)i).Chunk(20_000))
        {
            await db.HyperLogLogAddAsync(key, chunk);
        }

        // The dense form is 12 KB of registers plus a small header.
        Assert.InRange(await db.StringLengthAsync(key), 1, 12 * 1024 + 64);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_plain_string_is_not_a_HyperLogLog(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:string");
        await db.StringSetAsync(key, "not a HyperLogLog");

        var error = await Assert.ThrowsAsync<RedisServerException>(() => db.HyperLogLogAddAsync(key, "x"));
        Assert.StartsWith("WRONGTYPE", error.Message);
    }

    // --- Bitmaps -------------------------------------------------------------

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Setbit_returns_the_old_value_and_reading_past_the_end_gives_zero(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:bits");

        Assert.False(await db.StringSetBitAsync(key, 7, true));
        Assert.True(await db.StringSetBitAsync(key, 7, true));
        Assert.True(await db.StringGetBitAsync(key, 7));
        Assert.False(await db.StringGetBitAsync(key, 6));
        Assert.False(await db.StringGetBitAsync(key, 10_000));
        Assert.Equal(1, await db.StringLengthAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task A_high_bit_makes_the_string_long_enough_to_hold_it(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:bits");

        await db.StringSetBitAsync(key, 1_000_000, true);

        Assert.Equal(125_001, await db.StringLengthAsync(key));   // 1,000,001 bits round up to 125,001 bytes
        Assert.Equal(1, await db.StringBitCountAsync(key));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitcount_and_bitpos_work_on_byte_or_bit_ranges(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:bits");
        foreach (var offset in new long[] { 3, 9, 10, 20 })
        {
            await db.StringSetBitAsync(key, offset, true);
        }

        Assert.Equal(4, await db.StringBitCountAsync(key));
        Assert.Equal(1, await db.StringBitCountAsync(key, 0, 0));                          // byte 0 is bits 0-7
        Assert.Equal(3, await db.StringBitCountAsync(key, 0, 10, StringIndexType.Bit));
        Assert.Equal(3, await db.StringBitPositionAsync(key, true));
        Assert.Equal(9, await db.StringBitPositionAsync(key, true, 1));                    // from byte 1
        Assert.Equal(0, await db.StringBitPositionAsync(key, false));
        Assert.Equal(-1, await db.StringBitPositionAsync(TestConnection.UniqueKey("test:missing"), true));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitop_and_or_xor_and_not_combine_bitmaps(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var (x, y) = await SampleBitmapsAsync(db);
        var result = TestConnection.UniqueKey("test:result");

        Assert.Equal(new long[] { 1L, 2L }, await BitsAsync(db, Bitwise.And, result, x, y));
        Assert.Equal(new long[] { 0L, 1L, 2L, 3L }, await BitsAsync(db, Bitwise.Or, result, x, y));
        Assert.Equal(new long[] { 0L, 3L }, await BitsAsync(db, Bitwise.Xor, result, x, y));
        Assert.Equal(new long[] { 3L, 4L, 5L, 6L, 7L }, await BitsAsync(db, Bitwise.Not, result, x));   // NOT works on whole bytes
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitop_and_with_a_missing_key_differs_on_Garnet(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var (x, _) = await SampleBitmapsAsync(db);
        var result = TestConnection.UniqueKey("test:result");

        await db.StringBitOperationAsync(Bitwise.And, result, x, TestConnection.UniqueKey("test:missing"));

        // Redis and Valkey treat a missing key as all zeros, so the AND is empty.
        // Garnet 2.2 skips the missing key and returns x unchanged. If Garnet changes, this test will say so.
        var expected = server == "garnet" ? 3 : 0;
        Assert.Equal(expected, await db.StringBitCountAsync(result));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitop_diff_works_on_Redis_and_Garnet(string server)
    {
        Assert.SkipWhen(server == "valkey", "Valkey 9.2 has no BITOP DIFF.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var (x, y) = await SampleBitmapsAsync(db);

        Assert.Equal(new long[] { 0L }, await BitsAsync(db, Bitwise.Diff, TestConnection.UniqueKey("test:result"), x, y));
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitop_diff1_andor_and_one_need_Redis(string server)
    {
        Assert.SkipWhen(server != "redis", "BITOP DIFF1, ANDOR and ONE are new in Redis 8.2. Valkey 9.2 and Garnet 2.2 don't have them.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var (x, y) = await SampleBitmapsAsync(db);
        var z = TestConnection.UniqueKey("test:z");
        await db.StringSetBitAsync(z, 2, true);
        var result = TestConnection.UniqueKey("test:result");

        Assert.Equal(new long[] { 3L }, await BitsAsync(db, Bitwise.Diff1, result, x, y));               // in y but not in x
        Assert.Equal(new long[] { 2L }, await BitsAsync(db, Bitwise.AndOr, result, x, z));               // in x and in z
        Assert.Equal(new long[] { 0L, 3L }, await BitsAsync(db, Bitwise.One, result, x, y, z));          // in exactly one
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitop_one_is_a_syntax_error_on_Valkey_and_Garnet(string server)
    {
        Assert.SkipWhen(server == "redis", "Redis 8.2 has BITOP ONE.");

        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var (x, y) = await SampleBitmapsAsync(db);

        var error = await Assert.ThrowsAsync<RedisServerException>(() =>
            db.StringBitOperationAsync(Bitwise.One, TestConnection.UniqueKey("test:result"), [x, y]));
        Assert.Contains("syntax error", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(RedisServers.Names), MemberType = typeof(RedisServers))]
    public async Task Bitfield_counters_wrap_by_default_and_can_saturate(string server)
    {
        await using var redis = await TestConnection.ConnectAsync(servers, server);
        var db = redis.GetDatabase();
        var key = TestConnection.UniqueKey("test:bitfield");
        var u8 = BitFieldEncoding.Unsigned(8);

        await db.StringBitFieldAsync(key, BitFieldOperation.Set(u8, BitFieldOffset.Element(0), 250));
        await db.StringBitFieldAsync(key, BitFieldOperation.Set(u8, BitFieldOffset.Element(1), 250));

        Assert.Equal(4, await db.StringBitFieldAsync(key, BitFieldOperation.IncrementBy(u8, BitFieldOffset.Element(0), 10)));
        Assert.Equal(255, await db.StringBitFieldAsync(key, BitFieldOperation.IncrementBy(u8, BitFieldOffset.Element(1), 10, BitFieldOverflow.Saturate)));
        Assert.Equal(2, await db.StringLengthAsync(key));   // two 8-bit counters in two bytes
    }

    private static async Task<(string X, string Y)> SampleBitmapsAsync(IDatabase db)
    {
        var x = TestConnection.UniqueKey("test:x");
        var y = TestConnection.UniqueKey("test:y");
        foreach (var offset in new long[] { 0, 1, 2 }) await db.StringSetBitAsync(x, offset, true);
        foreach (var offset in new long[] { 1, 2, 3 }) await db.StringSetBitAsync(y, offset, true);
        return (x, y);
    }

    private static async Task<long[]> BitsAsync(IDatabase db, Bitwise op, string result, params string[] keys)
    {
        await db.StringBitOperationAsync(op, result, keys.Select(k => (RedisKey)k).ToArray());
        var set = new List<long>();
        for (var i = 0; i < 8; i++)
        {
            if (await db.StringGetBitAsync(result, i)) set.Add(i);
        }
        return set.ToArray();
    }
}
