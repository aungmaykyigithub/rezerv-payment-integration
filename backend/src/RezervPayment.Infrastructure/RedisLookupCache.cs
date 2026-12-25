using System.Text.Json;
using Microsoft.Extensions.Logging;
using RezervPayment.Application;
using StackExchange.Redis;

namespace RezervPayment.Infrastructure;

public sealed class RedisLookupCache(IConnectionMultiplexer redis, ILogger<RedisLookupCache> logger) : ILookupCache
{
    private const string Prefix = "rezerv:lookup:v1:";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T> GetAsync<T>(string key, TimeSpan lifetime, Func<Task<T>> load,
        CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        if (!redis.IsConnected) return await load();
        var db = redis.GetDatabase();
        RedisKey fullKey = Prefix + key;
        RedisValue previous = RedisValue.Null;
        try
        {
            previous = await db.StringGetAsync(fullKey).WaitAsync(token);
            if (previous.HasValue && !previous.ToString().StartsWith('!') &&
                JsonSerializer.Deserialize<T>(previous.ToString(), Json) is { } cached)
                return cached;
        }
        catch (JsonException)
        {
            logger.LogWarning("Replacing malformed cache entry {Key}", key);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning("Cache read failed for {Key}. Using MySQL.", key);
            return await load();
        }

        var result = await load();
        try
        {
            // Do not repopulate a stale list if a write invalidated it during the SQL query.
            var batch = db.CreateTransaction();
            batch.AddCondition(previous.IsNull ? Condition.KeyNotExists(fullKey)
                : Condition.StringEqual(fullKey, previous));
            _ = batch.StringSetAsync(fullKey, JsonSerializer.Serialize(result, Json), lifetime);
            await batch.ExecuteAsync().WaitAsync(token);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning("Cache write failed for {Key}", key);
        }
        return result;
    }

    public async Task InvalidateAsync(string key)
    {
        try
        {
            // A unique marker also invalidates reads already in progress.
            await redis.GetDatabase().StringSetAsync(Prefix + key, $"!{Guid.NewGuid():N}", TimeSpan.FromMinutes(5));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning("Cache invalidation failed for {Key}. Existing data will expire by TTL.", key);
        }
    }
}
