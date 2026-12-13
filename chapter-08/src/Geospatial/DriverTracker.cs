using StackExchange.Redis;

namespace Geospatial;

/// <param name="DriverId">The driver.</param>
/// <param name="DistanceKm">How far they are from the pickup point, in kilometres.</param>
public sealed record NearbyDriver(string DriverId, double DistanceKm);

/// <summary>
/// Tracks where delivery drivers are and finds the closest ones to a pickup. Drivers send their position
/// every few seconds. A driver whose phone stops reporting must not be offered jobs, so every update also
/// records the time in a second sorted set, and searches skip drivers that haven't reported recently.
/// </summary>
public sealed class DriverTracker
{
    private readonly IDatabase _db;
    private readonly string _positions;
    private readonly string _lastSeen;
    private readonly TimeSpan _maxAge;

    public DriverTracker(IDatabase db, string name, TimeSpan maxAge)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxAge, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _positions = $"drivers:{name}:positions";
        _lastSeen = $"drivers:{name}:last-seen";
        _maxAge = maxAge;
    }

    /// <summary>Records a driver's position and when it was reported.</summary>
    public async Task UpdateAsync(string driverId, double longitude, double latitude, DateTimeOffset reportedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverId);
        GeoGuard.CheckPosition(longitude, latitude);

        // GEOADD moves the driver if they're already there. ZADD records the time. One round trip.
        var move = _db.GeoAddAsync(_positions, longitude, latitude, driverId);
        var seen = _db.SortedSetAddAsync(_lastSeen, driverId, reportedAt.ToUnixTimeMilliseconds());
        await Task.WhenAll(move, seen);
    }

    /// <summary>The closest drivers within a radius who reported recently, nearest first.</summary>
    public async Task<IReadOnlyList<NearbyDriver>> FindNearbyAsync(double longitude, double latitude, double radiusKm, int count, DateTimeOffset now)
    {
        GeoGuard.CheckPosition(longitude, latitude);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radiusKm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        // Step 1: every driver in the radius, nearest first. No COUNT here, because some of the closest
        // may turn out to be stale, and we'd rather fall back to the next ones than return too few.
        var inRange = await _db.GeoSearchAsync(
            _positions, longitude, latitude, new GeoSearchCircle(radiusKm, GeoUnit.Kilometers),
            order: Order.Ascending, options: GeoRadiusOptions.WithDistance);
        if (inRange.Length == 0)
        {
            return [];
        }

        // Step 2: when did each of them last report? ZMSCORE gets all the times in one command.
        var seen = await _db.SortedSetScoresAsync(_lastSeen, inRange.Select(r => r.Member).ToArray());
        var cutoff = (now - _maxAge).ToUnixTimeMilliseconds();

        return inRange
            .Where((_, i) => seen[i] is { } at && at >= cutoff)
            .Take(count)
            .Select(r => new NearbyDriver(r.Member.ToString(), r.Distance ?? 0))
            .ToList();
    }

    /// <summary>Removes a driver who goes off shift.</summary>
    public async Task<bool> GoOfflineAsync(string driverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverId);

        // A geo set is a sorted set, so ZREM works on it. GeoRemoveAsync sends exactly that.
        var position = _db.GeoRemoveAsync(_positions, driverId);
        var seen = _db.SortedSetRemoveAsync(_lastSeen, driverId);
        await Task.WhenAll(position, seen);
        return position.Result;
    }

    /// <summary>
    /// Removes drivers who haven't reported within the max age, so the geo set doesn't fill up with
    /// drivers whose phones died. Run it every minute or so from a background job. Returns how many it removed.
    /// </summary>
    public async Task<int> RemoveStaleAsync(DateTimeOffset now)
    {
        var cutoff = (now - _maxAge).ToUnixTimeMilliseconds();
        var stale = await _db.SortedSetRangeByScoreAsync(_lastSeen, double.NegativeInfinity, cutoff, Exclude.Stop);
        if (stale.Length == 0)
        {
            return 0;
        }

        // If a driver reports between the two steps they are removed anyway, and come back with their next
        // update a few seconds later. For a tracker that's fine.
        await Task.WhenAll(_db.SortedSetRemoveAsync(_positions, stale), _db.SortedSetRemoveAsync(_lastSeen, stale));
        return stale.Length;
    }

    public Task<long> CountAsync() => _db.SortedSetLengthAsync(_positions);
}
