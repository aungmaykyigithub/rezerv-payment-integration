using Microsoft.Extensions.Logging;
using RezervPayment.Application;
using StackExchange.Redis;

namespace RezervPayment.Infrastructure;

internal sealed class RedisCheckoutLock(IConnectionMultiplexer redis, ILogger<RedisCheckoutLock> logger) : ICheckoutLock
{
    public async Task<IAsyncDisposable?> AcquireAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var db = redis.GetDatabase();
        var name = "rezerv:checkout:" + key;
        var owner = Guid.NewGuid().ToString("N");
        try
        {
            // StackExchange.Redis uses SET NX with expiry and owner-checked release.
            return await db.LockTakeAsync(name, owner, CheckoutService.LeaseDuration)
                ? new Lease(db, name, owner, logger) : null;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning("Redis unavailable. Using the MySQL unique checkout reservation.");
            return new Lease(null, name, owner, logger);
        }
    }

    private sealed class Lease(IDatabase? db, string name, string owner, ILogger logger) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (db is null) return;
            try { await db.LockReleaseAsync(name, owner); }
            catch (Exception ex) when (ex is RedisException or TimeoutException)
            {
                logger.LogWarning("Checkout lock release failed. The lease will expire.");
            }
        }
    }
}
