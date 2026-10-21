using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Oms.Application.Interfaces;

namespace Oms.Infrastructure.Caching;

public class RedisIdempotencyStore : IIdempotencyStore
{
    private readonly IDistributedCache? _cache;
    private readonly ILogger<RedisIdempotencyStore> _logger;
    private static readonly ConcurrentDictionary<string, (IdempotencyRecord Record, DateTime ExpiresAt)> LocalMemoryCache = new();

    public RedisIdempotencyStore(
        IDistributedCache? cache,
        ILogger<RedisIdempotencyStore> logger)
    {
        _cache = cache;
        _logger = logger;
    }

    public async Task<IdempotencyRecord?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var cacheKey = $"idempotency:{key}";

        if (_cache != null)
        {
            try
            {
                var cachedData = await _cache.GetStringAsync(cacheKey, cancellationToken);
                if (!string.IsNullOrEmpty(cachedData))
                {
                    return JsonSerializer.Deserialize<IdempotencyRecord>(cachedData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to retrieve idempotency key {Key} from Redis. Checking in-memory fallback.", key);
            }
        }

        // Check fallback in-memory cache
        if (LocalMemoryCache.TryGetValue(cacheKey, out var entry))
        {
            if (DateTime.UtcNow <= entry.ExpiresAt)
            {
                return entry.Record;
            }
            LocalMemoryCache.TryRemove(cacheKey, out _);
        }

        return null;
    }

    public async Task SetAsync(string key, IdempotencyRecord record, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var cacheKey = $"idempotency:{key}";
        var json = JsonSerializer.Serialize(record);

        if (_cache != null)
        {
            try
            {
                var options = new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = ttl
                };
                await _cache.SetStringAsync(cacheKey, json, options, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to persist idempotency key {Key} in Redis. Saving to in-memory fallback.", key);
            }
        }

        LocalMemoryCache[cacheKey] = (record, DateTime.UtcNow.Add(ttl));
    }
}
