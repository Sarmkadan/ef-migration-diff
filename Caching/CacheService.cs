#nullable enable
namespace EfMigrationDiff.Caching;

/// <summary>
/// In-memory caching service with expiration support.
/// Stores cached values with optional TTL, supports generic types, and provides cache statistics.
/// Thread-safe for concurrent access.
/// </summary>
public class CacheService : IDisposable
{
    private const string EmptyKeyMessage = "Cache key cannot be null or empty";
    private const string KeyNotFoundOrExpiredMessage = "Cache key not found or expired: ";
    private const string KeyNotFoundMessage = "Cache key not found: ";
    private const string InvalidCastMessagePrefix = "Cache entry for key '";
    private const string InvalidCastMessageSuffix = "' is not of type ";

    private readonly Dictionary<string, CacheEntry> _cache = new();
    private readonly ReaderWriterLockSlim _lock = new();
    private Timer? _cleanupTimer;

    /// <summary>
    /// Initializes a new instance of the <see cref="CacheService"/> class.
    /// </summary>
    /// <param name="cleanupInterval">
    /// Optional interval at which expired entries are removed in the background.
    /// When <c>null</c> or not greater than zero, no background cleanup runs and expired entries
    /// are only removed on access or via <see cref="RemoveExpiredEntries"/>.
    /// </param>
    public CacheService(TimeSpan? cleanupInterval = null)
    {
        // Start cleanup timer if specified
        if (cleanupInterval.HasValue && cleanupInterval.Value.TotalSeconds > 0)
        {
            _cleanupTimer = new Timer(
                _ => RemoveExpiredEntries(),
                null,
                cleanupInterval.Value,
                cleanupInterval.Value);
        }
    }

    /// <summary>
    /// Sets a value in cache with optional expiration. If the key already exists,
    /// the entry is replaced with the new value and expiration time.
    /// </summary>
    /// <typeparam name="T">The type of value to cache.</typeparam>
    /// <param name="key">A unique cache key. Must not be null or empty.</param>
    /// <param name="value">The value to store in cache.</param>
    /// <param name="expiration">
    /// Optional time-to-live for the entry. When <c>null</c>, the entry never expires
    /// and must be removed manually or via <see cref="Clear"/>.
    /// </param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is null or empty.</exception>
    public void Set<T>(string key, T value, TimeSpan? expiration = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrEmpty(key))
            throw new ArgumentException(EmptyKeyMessage, nameof(key));

        _lock.EnterWriteLock();
        try
        {
            _cache[key] = new CacheEntry
            {
                Value = value,
                ExpiresAt = expiration.HasValue ? DateTime.UtcNow.Add(expiration.Value) : null,
                CreatedAt = DateTime.UtcNow
            };
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Tries to get a value from cache. Returns <c>false</c> if the key is not found,
    /// has expired, or the stored value cannot be cast to <typeparamref name="T"/>.
    /// Expired entries are automatically evicted on access.
    /// </summary>
    /// <typeparam name="T">The expected type of the cached value.</typeparam>
    /// <param name="key">The cache key to look up.</param>
    /// <param name="value">When this method returns <c>true</c>, contains the cached value; otherwise <c>default</c>.</param>
    /// <returns><c>true</c> if a valid, non-expired entry was found and successfully cast; otherwise <c>false</c>.</returns>
    public bool TryGet<T>(string key, out T? value)
    {
        ArgumentNullException.ThrowIfNull(key);

        value = default;

        if (string.IsNullOrEmpty(key))
            return false;

        // Use an upgradeable read lock so we can promote to write lock if we need to remove an expired entry
        _lock.EnterUpgradeableReadLock();
        try
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                if (entry.IsExpired)
                {
                    // Remove expired entry
                    _lock.EnterWriteLock();
                    try
                    {
                        _cache.Remove(key);
                    }
                    finally
                    {
                        _lock.ExitWriteLock();
                    }
                    return false;
                }

                if (entry.Value is T typedValue)
                {
                    value = typedValue;
                    entry.LastAccessedAt = DateTime.UtcNow;
                    return true;
                }
            }

            return false;
        }
        finally
        {
            _lock.ExitUpgradeableReadLock();
        }
    }

    /// <summary>
    /// Gets a value from cache. Throws <see cref="KeyNotFoundException"/> if the key
    /// is not present or has expired.
    /// </summary>
    /// <typeparam name="T">The expected type of the cached value.</typeparam>
    /// <param name="key">The cache key to look up.</param>
    /// <returns>The cached value.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when the key does not exist or has expired.</exception>
    public T Get<T>(string key)
    {
        // Validate key
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrEmpty(key))
            throw new ArgumentException(EmptyKeyMessage, nameof(key));

        // Use an upgradeable read lock so we can promote to write lock if we need to remove an expired entry
        _lock.EnterUpgradeableReadLock();
        try
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                if (entry.IsExpired)
                {
                    // Remove expired entry
                    _lock.EnterWriteLock();
                    try
                    {
                        _cache.Remove(key);
                    }
                    finally
                    {
                        _lock.ExitWriteLock();
                    }

                    throw new KeyNotFoundException($"{KeyNotFoundOrExpiredMessage}{key}");
                }

                if (entry.Value is T typedValue)
                {
                    // Update last accessed timestamp
                    entry.LastAccessedAt = DateTime.UtcNow;
                    return typedValue;
                }

                // If the stored value cannot be cast to the requested type, treat it as a missing key
                throw new InvalidCastException($"{InvalidCastMessagePrefix}{key}{InvalidCastMessageSuffix}{typeof(T).FullName}");
            }

            throw new KeyNotFoundException($"{KeyNotFoundMessage}{key}");
        }
        finally
        {
            _lock.ExitUpgradeableReadLock();
        }
    }

    /// <summary>
    /// Gets a value or default if not found.
    /// </summary>
    public T? GetOrDefault<T>(string key, T? defaultValue = default)
    {
        return TryGet<T>(key, out var value) ? value : defaultValue;
    }

    /// <summary>
    /// Removes a key from cache.
    /// </summary>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (string.IsNullOrEmpty(key))
            return false;

        _lock.EnterWriteLock();
        try
        {
            return _cache.Remove(key);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Removes all keys matching a pattern.
    /// </summary>
    public int RemoveByPattern(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        _lock.EnterWriteLock();
        try
        {
            var keys = _cache.Keys.Where(k => k.Contains(pattern, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var key in keys)
                _cache.Remove(key);
            return keys.Count;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Clears all cache entries.
    /// </summary>
    public void Clear()
    {
        _lock.EnterWriteLock();
        try
        {
            _cache.Clear();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Removes all expired entries from cache.
    /// </summary>
    public int RemoveExpiredEntries()
    {
        _lock.EnterWriteLock();
        try
        {
            var expiredKeys = _cache
                .Where(kv => kv.Value.IsExpired)
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in expiredKeys)
                _cache.Remove(key);

            return expiredKeys.Count;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Gets cache statistics.
    /// </summary>
    public CacheStatistics GetStatistics()
    {
        _lock.EnterReadLock();
        try
        {
            var validEntries = _cache.Values.Where(e => !e.IsExpired).ToList();

            return new CacheStatistics
            {
                TotalEntries = _cache.Count,
                ValidEntries = validEntries.Count,
                ExpiredEntries = _cache.Count - validEntries.Count,
                OldestEntry = _cache.Values.OrderBy(e => e.CreatedAt).FirstOrDefault()?.CreatedAt
            };
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Returns a string summarizing the cache, including the first stored entry's details
    /// and the total and valid entry counts.
    /// </summary>
    /// <returns>A human-readable description of the cache state.</returns>
    public override string ToString()
    {
        var stats = GetStatistics();
        object? value = null;
        DateTime? expiresAt = null;
        DateTime createdAt = DateTime.MinValue;
        DateTime? lastAccessedAt = null;

        if (_cache.Count > 0)
        {
            var firstEntry = _cache.First().Value;
            value = firstEntry.Value;
            expiresAt = firstEntry.ExpiresAt;
            createdAt = firstEntry.CreatedAt;
            lastAccessedAt = firstEntry.LastAccessedAt;
        }

        return $"{nameof(CacheService)} {{ Value = {value}, ExpiresAt = {expiresAt}, CreatedAt = {createdAt}, LastAccessedAt = {lastAccessedAt}, TotalEntries = {stats.TotalEntries}, ValidEntries = {stats.ValidEntries} }}";
    }

    /// <summary>
    /// Releases the background cleanup timer and the internal lock.
    /// Cached entries are not cleared; the instance should not be used after disposal.
    /// </summary>
    public void Dispose()
    {
        _cleanupTimer?.Dispose();
        _lock?.Dispose();
    }

    /// <summary>
    /// Internal cache entry structure.
    /// </summary>
    private class CacheEntry
    {
        public object? Value { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? LastAccessedAt { get; set; }

        public bool IsExpired => ExpiresAt.HasValue && DateTime.UtcNow > ExpiresAt.Value;
    }
}

/// <summary>
/// Statistics about cache performance.
/// </summary>
public class CacheStatistics
{
    /// <summary>
    /// Gets or sets the total number of entries in the cache, including expired ones not yet removed.
    /// </summary>
    public int TotalEntries { get; set; }

    /// <summary>
    /// Gets or sets the number of entries that have not expired.
    /// </summary>
    public int ValidEntries { get; set; }

    /// <summary>
    /// Gets or sets the number of entries that have expired but have not yet been removed.
    /// </summary>
    public int ExpiredEntries { get; set; }

    /// <summary>
    /// Gets or sets the creation time (UTC) of the oldest entry, or <c>null</c> when the cache is empty.
    /// </summary>
    public DateTime? OldestEntry { get; set; }
}
