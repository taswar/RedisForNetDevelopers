using StackExchange.Redis;

namespace Geospatial;

/// <summary>A store and where it is. Longitude comes first, as in every Redis geo command.</summary>
public sealed record Store(string Id, double Longitude, double Latitude);

/// <param name="Id">The store's id.</param>
/// <param name="DistanceKm">How far it is from the point you searched from, in kilometres.</param>
public sealed record NearbyStore(string Id, double DistanceKm);

/// <summary>
/// Finds the stores near a point. All the stores are in one geo set, which is a sorted set whose
/// scores encode each store's position, so "nearest first within 5 km" is one GEOSEARCH.
/// </summary>
public sealed class StoreLocator
{
    private readonly IDatabase _db;
    private readonly string _key;

    public StoreLocator(IDatabase db, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _key = $"stores:{name}";
    }

    /// <summary>Adds stores, or moves ones that are already there (GEOADD). Returns how many were new.</summary>
    public Task<long> AddAsync(IReadOnlyCollection<Store> stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        foreach (var store in stores)
        {
            GeoGuard.CheckPosition(store.Longitude, store.Latitude);
        }

        return _db.GeoAddAsync(_key, stores.Select(s => new GeoEntry(s.Longitude, s.Latitude, s.Id)).ToArray());
    }

    public Task<bool> RemoveAsync(string storeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeId);

        return _db.GeoRemoveAsync(_key, storeId);
    }

    /// <summary>The closest stores within a radius of a point, nearest first.</summary>
    public async Task<IReadOnlyList<NearbyStore>> NearestAsync(double longitude, double latitude, double radiusKm, int count)
    {
        GeoGuard.CheckPosition(longitude, latitude);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radiusKm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        // GEOSEARCH FROMLONLAT ... BYRADIUS ... km ASC COUNT n WITHDIST
        var results = await _db.GeoSearchAsync(
            _key, longitude, latitude, new GeoSearchCircle(radiusKm, GeoUnit.Kilometers),
            count, demandClosest: true, Order.Ascending, GeoRadiusOptions.WithDistance);
        return ToNearby(results);
    }

    /// <summary>The other stores near a store, nearest first. Useful for "this store is closed, try...".</summary>
    public async Task<IReadOnlyList<NearbyStore>> NearStoreAsync(string storeId, double radiusKm, int count)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radiusKm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        // GEOSEARCH FROMMEMBER: search around a member's own position. The store itself comes back
        // first at distance 0, so ask for one more and drop it.
        var results = await _db.GeoSearchAsync(
            _key, storeId, new GeoSearchCircle(radiusKm, GeoUnit.Kilometers),
            count + 1, demandClosest: true, Order.Ascending, GeoRadiusOptions.WithDistance);
        return ToNearby(results).Where(s => s.Id != storeId).Take(count).ToList();
    }

    /// <summary>Stores inside a rectangle centred on a point, for example the area shown on a map.</summary>
    public async Task<IReadOnlyList<NearbyStore>> WithinBoxAsync(double longitude, double latitude, double widthKm, double heightKm)
    {
        GeoGuard.CheckPosition(longitude, latitude);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthKm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightKm);

        var results = await _db.GeoSearchAsync(
            _key, longitude, latitude, new GeoSearchBox(heightKm, widthKm, GeoUnit.Kilometers),
            order: Order.Ascending, options: GeoRadiusOptions.WithDistance);
        return ToNearby(results);
    }

    /// <summary>The distance between two stores in kilometres (GEODIST), or null if either is missing.</summary>
    public Task<double?> DistanceKmAsync(string fromStoreId, string toStoreId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fromStoreId);
        ArgumentException.ThrowIfNullOrWhiteSpace(toStoreId);

        return _db.GeoDistanceAsync(_key, fromStoreId, toStoreId, GeoUnit.Kilometers);
    }

    /// <summary>Where a store is (GEOPOS), or null. Expect a tiny difference from what you stored.</summary>
    public Task<GeoPosition?> PositionOfAsync(string storeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeId);

        return _db.GeoPositionAsync(_key, storeId);
    }

    private static List<NearbyStore> ToNearby(GeoRadiusResult[] results) =>
        results.Select(r => new NearbyStore(r.Member.ToString(), r.Distance ?? 0)).ToList();
}

internal static class GeoGuard
{
    // Redis accepts longitudes from -180 to 180 and latitudes from about -85.05 to 85.05.
    public static void CheckPosition(double longitude, double latitude)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(longitude, -180);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(longitude, 180);
        ArgumentOutOfRangeException.ThrowIfLessThan(latitude, -85.05112878);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(latitude, 85.05112878);
    }
}
