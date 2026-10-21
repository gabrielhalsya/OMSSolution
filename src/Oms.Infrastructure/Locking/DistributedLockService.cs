using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Oms.Application.Interfaces;
using RedLockNet.SERedis;
using RedLockNet.SERedis.Configuration;
using StackExchange.Redis;

namespace Oms.Infrastructure.Locking;

public class RedLockDistributedLockService : IDistributedLockService
{
    private readonly RedLockFactory? _redLockFactory;
    private readonly ILogger<RedLockDistributedLockService> _logger;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LocalSemaphores = new();

    public RedLockDistributedLockService(
        IConnectionMultiplexer? redisMultiplexer,
        ILogger<RedLockDistributedLockService> logger)
    {
        _logger = logger;

        if (redisMultiplexer != null && redisMultiplexer.IsConnected)
        {
            var endPoints = redisMultiplexer.GetEndPoints();
            var multiplexers = new List<RedLockMultiplexer> { new RedLockMultiplexer(redisMultiplexer) };
            _redLockFactory = RedLockFactory.Create(multiplexers);
            _logger.LogInformation("RedLockFactory initialized successfully with Redis endpoints: {Endpoints}",
                string.Join(", ", endPoints.Select(e => e.ToString())));
        }
        else
        {
            _logger.LogWarning("Redis connection not active. Distributed lock service using in-process semaphore fallback.");
        }
    }

    public async Task<IDistributedLockHandle?> TryAcquireLockAsync(
        string resource,
        TimeSpan expiryTime,
        TimeSpan waitTime,
        TimeSpan retryTime,
        CancellationToken cancellationToken = default)
    {
        if (_redLockFactory != null)
        {
            try
            {
                var redLock = await _redLockFactory.CreateLockAsync(
                    resource,
                    expiryTime,
                    waitTime,
                    retryTime,
                    cancellationToken);

                if (redLock.IsAcquired)
                {
                    return new RedLockHandle(redLock);
                }

                return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "RedLock acquisition failed for resource {Resource}. Falling back to local lock.", resource);
            }
        }

        // Local semaphore fallback for environments without Redis
        var sem = LocalSemaphores.GetOrAdd(resource, _ => new SemaphoreSlim(1, 1));
        var acquired = await sem.WaitAsync(waitTime, cancellationToken);
        if (!acquired)
            return null;

        return new LocalLockHandle(sem);
    }

    private sealed class RedLockHandle : IDistributedLockHandle
    {
        private readonly RedLockNet.IRedLock _lock;

        public RedLockHandle(RedLockNet.IRedLock redLock)
        {
            _lock = redLock;
        }

        public bool IsAcquired => _lock.IsAcquired;

        public async ValueTask DisposeAsync()
        {
            _lock.Dispose();
            await Task.CompletedTask;
        }
    }

    private sealed class LocalLockHandle : IDistributedLockHandle
    {
        private readonly SemaphoreSlim _semaphore;
        private bool _disposed;

        public LocalLockHandle(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
            IsAcquired = true;
        }

        public bool IsAcquired { get; }

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _semaphore.Release();
                _disposed = true;
            }
            return ValueTask.CompletedTask;
        }
    }
}
