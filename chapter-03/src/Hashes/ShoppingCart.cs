using StackExchange.Redis;

namespace Hashes;

/// <summary>
/// A shopping cart in one hash: each field is a product id and its value is the quantity.
/// The whole cart expires after it has been idle for a while.
/// </summary>
public sealed class ShoppingCart
{
    private readonly IDatabase _db;
    private readonly TimeSpan _idleTimeout;

    public ShoppingCart(IDatabase db, TimeSpan idleTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idleTimeout, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(db);

        _db = db;
        _idleTimeout = idleTimeout;
    }

    /// <summary>Adds to a product's quantity, even if the product is not in the cart yet. Returns the new quantity.</summary>
    public async Task<long> AddAsync(string cartId, string productId, long quantity = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartId);
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        ArgumentOutOfRangeException.ThrowIfZero(quantity);

        var key = Key(cartId);

        // Both commands go out together; touching the cart restarts its idle timer.
        var newQuantity = _db.HashIncrementAsync(key, productId, quantity);
        var expire = _db.KeyExpireAsync(key, _idleTimeout);
        await Task.WhenAll(newQuantity, expire);

        return await newQuantity;
    }

    /// <summary>Removes one product from the cart. Returns false if it was not there.</summary>
    public Task<bool> RemoveAsync(string cartId, string productId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartId);
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);

        return _db.HashDeleteAsync(Key(cartId), productId);
    }

    /// <summary>The cart as product id to quantity. An empty or expired cart gives an empty dictionary.</summary>
    public async Task<IReadOnlyDictionary<string, long>> GetAsync(string cartId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartId);

        var entries = await _db.HashGetAllAsync(Key(cartId));
        return entries.ToDictionary(e => e.Name.ToString(), e => (long)e.Value);
    }

    /// <summary>How many different products are in the cart.</summary>
    public Task<long> CountProductsAsync(string cartId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartId);

        return _db.HashLengthAsync(Key(cartId));
    }

    public Task<bool> ClearAsync(string cartId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cartId);

        return _db.KeyDeleteAsync(Key(cartId));
    }

    private static string Key(string cartId) => $"cart:{cartId}";
}
