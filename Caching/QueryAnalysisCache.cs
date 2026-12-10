#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SqlQueryAnalyzer.Models;
using SqlQueryAnalyzer.Utilities;

namespace SqlQueryAnalyzer.Caching;

/// <summary>
/// In-memory cache for query analysis results.
/// Improves performance by avoiding re-analysis of identical queries.
/// Implements LRU eviction strategy when cache exceeds size limits.
/// </summary>
public sealed class QueryAnalysisCache
{
    private readonly ILogger<QueryAnalysisCache> _logger;
    private readonly QueryCacheKeyGenerator _keyGenerator;
    private readonly MemoryCache _cache;
    private readonly int _maxEntries;
    private readonly TimeSpan _entryTtl;
    private readonly ConcurrentDictionary<string, CacheEntryMetadata> _metadata = new();
    private readonly object _cacheLock = new();
    private long _hits;
    private long _misses;

    // Singleton instance for static access
    private static QueryAnalysisCache? _instance;

    /// <summary>
    /// The instance.
    /// </summary>
    public static QueryAnalysisCache Instance => _instance ?? throw new InvalidOperationException("QueryAnalysisCache not initialized. Register with DI first.");

    /// <summary>
    /// Gets a value indicating whether the static <see cref="Instance"/> has been registered (via DI).
    /// Lets callers use the cache opportunistically without throwing when it is absent.
    /// </summary>
    public static bool IsInitialized => _instance is not null;

    /// <summary>
    /// Initializes a new instance of the <see cref="QueryAnalysisCache"/> class.
    /// </summary>
    public QueryAnalysisCache(
        ILogger<QueryAnalysisCache> logger,
        QueryCacheKeyGenerator keyGenerator,
        int maxEntries = 1000,
        int ttlSeconds = 3600)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(keyGenerator);

        _logger = logger;
        _keyGenerator = keyGenerator;
        _maxEntries = maxEntries;
        _entryTtl = TimeSpan.FromSeconds(ttlSeconds);

        // Configure MemoryCache with size limit and thread-safe operations
        var cacheOptions = new MemoryCacheOptions
        {
            SizeLimit = maxEntries,
            ExpirationScanFrequency = TimeSpan.FromSeconds(30)
        };
        _cache = new MemoryCache(cacheOptions);
    }

    /// <summary>
    /// Sets the singleton instance (for DI integration).
    /// </summary>
    internal static void SetInstance(QueryAnalysisCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _instance = cache;
    }

    /// <summary>
    /// Tries to get cached analysis result for a query.
    /// Returns true and sets result if found and not expired.
    /// </summary>
    public bool TryGetResult(string query, out QueryAnalysisResult? result)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);

        result = null;

        try
        {
            var key = _keyGenerator.GenerateQueryKey(query);

            if (_cache.TryGetValue(key, out CacheEntry? entry) && entry is not null)
            {
                // Update access metadata
                if (_metadata.TryGetValue(key, out var metadata))
                {
                    lock (metadata)
                    {
                        metadata.LastAccessedAt = DateTime.UtcNow;
                        metadata.AccessCount++;
                    }
                }

                result = entry.Result;
                _logger.LogDebug("Cache hit for query. Key: {Key}", key);
                Interlocked.Increment(ref _hits);
                return true;
            }

            _logger.LogDebug("Cache miss for query. Key: {Key}", key);
            Interlocked.Increment(ref _misses);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _misses);
            _logger.LogWarning(ex, "Error retrieving from cache");
        }

        return false;
    }

    /// <summary>
    /// Stores analysis result in cache.
    /// Automatically evicts oldest entries if cache is at capacity.
    /// </summary>
    public void Set(string query, QueryAnalysisResult result)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        ArgumentNullException.ThrowIfNull(result);

        try
        {
            var key = _keyGenerator.GenerateQueryKey(query);

            var entry = new CacheEntry
            {
                Result = result
            };

            // Register metadata before the entry is visible so an eviction callback
            // for this entry always finds (and can remove) its own metadata.
            _metadata[key] = new CacheEntryMetadata
            {
                Entry = entry,
                LastAccessedAt = DateTime.UtcNow,
                AccessCount = 0
            };

            // Set with size = 1 (each entry counts as 1 unit toward limit)
            var cacheOptions = new MemoryCacheEntryOptions
            {
                Size = 1,
                Priority = CacheItemPriority.Normal,
                AbsoluteExpirationRelativeToNow = _entryTtl
            };

            // Track eviction callbacks for LRU tracking
            cacheOptions.RegisterPostEvictionCallback(EvictionCallback);

            _cache.Set(key, entry, cacheOptions);

            _logger.LogDebug("Cached analysis result. Key: {Key}, Size: {Current}/{Max}",
                key, GetCacheCount(), _maxEntries);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error storing in cache");
        }
    }

    /// <summary>
    /// Invalidates cache entry for a specific query.
    /// </summary>
    public void Invalidate(string query)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);

        try
        {
            var key = _keyGenerator.GenerateQueryKey(query);
            if (_cache.TryGetValue<CacheEntry>(key, out _))
            {
                _cache.Remove(key);
                _metadata.TryRemove(key, out _);
                _logger.LogDebug("Cache invalidated for query. Key: {Key}", key);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error invalidating cache");
        }
    }

    /// <summary>
    /// Clears entire cache.
    /// </summary>
    public void Clear()
    {
        lock (_cacheLock)
        {
            var count = GetCacheCount();
            _cache.Clear();
            _metadata.Clear();
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
            _logger.LogInformation("Cache cleared. {Count} entries removed.", count);
        }
    }

    /// <summary>
    /// Removes expired entries from cache.
    /// Can be called periodically as maintenance.
    /// </summary>
    public void RemoveExpiredEntries()
    {
        // MemoryCache automatically handles expiration during TryGetValue
        // This method is kept for backward compatibility
        var expiredKeys = _metadata.Keys
            .Where(key => !_cache.TryGetValue<CacheEntry>(key, out _))
            .ToList();

        foreach (var key in expiredKeys)
        {
            _metadata.TryRemove(key, out _);
        }

        if (expiredKeys.Count > 0)
        {
            _logger.LogDebug("Removed {Count} expired cache entries", expiredKeys.Count);
        }
    }

    /// <summary>
    /// Gets cache statistics for monitoring.
    /// </summary>
    public CacheStatistics GetStatistics()
    {
        var metadataValues = _metadata.Values.ToList();
        var accessCount = metadataValues.Sum(e => e.AccessCount);
        var totalEntries = GetCacheCount();
        var hits = Interlocked.Read(ref _hits);
        var misses = Interlocked.Read(ref _misses);
        var lookups = hits + misses;

        return new CacheStatistics
        {
            TotalEntries = totalEntries,
            MaxEntries = _maxEntries,
            Hits = hits,
            Misses = misses,
            HitRate = lookups > 0 ? (hits * 100.0) / lookups : 0,
            AverageAccessCount = metadataValues.Count > 0 ? (double)accessCount / metadataValues.Count : 0,
            OldestEntryAge = metadataValues.Count > 0
                ? (DateTime.UtcNow - metadataValues.Min(e => e.CreatedAt)).TotalSeconds
                : 0
        };
    }

    /// <summary>
    /// Gets the current cache entry count safely (thread-safe).
    /// </summary>
    private int GetCacheCount()
    {
        // MemoryCache doesn't expose Count directly, so we track it via metadata
        // This is more accurate anyway since it reflects actual cached entries
        return _metadata.Count;
    }

    /// <summary>
    /// Evicts least-recently-used entry from cache.
    /// Called automatically by MemoryCache when size limit is reached.
    /// </summary>
    private void EvictLruEntry(string key, object? value, EvictionReason reason, object? state)
    {
        // Eviction callbacks run asynchronously, so only remove metadata that still belongs to
        // the evicted entry; a Set that replaced it has already installed fresh metadata.
        if (value is CacheEntry evicted
            && _metadata.TryGetValue(key, out var metadata)
            && ReferenceEquals(metadata.Entry, evicted))
        {
            _metadata.TryRemove(new KeyValuePair<string, CacheEntryMetadata>(key, metadata));
        }

        if (reason == EvictionReason.Capacity)
        {
            _logger.LogDebug("Evicted LRU cache entry: {Key}", key);
        }
    }

    /// <summary>
    /// Callback for MemoryCache eviction events.
    /// </summary>
    private void EvictionCallback(object key, object? value, EvictionReason reason, object? state)
    {
        EvictLruEntry((string)key, value, reason, state);
    }

    /// <summary>
    /// Returns current cache size.
    /// </summary>
    public int Count => GetCacheCount();

    /// <summary>
    /// Gets the current cache entry count safely (thread-safe).
    /// </summary>
    public int SafeCount => GetCacheCount();
}

/// <summary>
/// Represents a single cached analysis result.
/// </summary>
internal class CacheEntry
{
    public QueryAnalysisResult Result { get; set; } = null!;
}

/// <summary>
/// Metadata about cache entries for LRU tracking and statistics.
/// </summary>
internal class CacheEntryMetadata
{
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public DateTime LastAccessedAt { get; set; }
    public int AccessCount { get; set; }
    public CacheEntry? Entry { get; init; }
}

/// <summary>
/// Cache performance statistics.
/// </summary>
public sealed class CacheStatistics
{
    /// <summary>
    /// Gets or sets the total entries.
    /// </summary>
    public int TotalEntries { get; set; }
    /// <summary>
    /// Gets or sets the max entries.
    /// </summary>
    public int MaxEntries { get; set; }
    /// <summary>
    /// Gets or sets the hits.
    /// </summary>
    public long Hits { get; set; }
    /// <summary>
    /// Gets or sets the misses.
    /// </summary>
    public long Misses { get; set; }
    /// <summary>
    /// Gets or sets the hit rate.
    /// </summary>
    public double HitRate { get; set; }
    /// <summary>
    /// Gets or sets the average access count.
    /// </summary>
    public double AverageAccessCount { get; set; }
    /// <summary>
    /// Gets or sets the oldest entry age.
    /// </summary>
    public double OldestEntryAge { get; set; }

    /// <summary>
    /// Returns a string that represents the current object.
    /// </summary>
    public override string ToString() =>
        $"Cache Stats: {TotalEntries}/{MaxEntries} entries, " +
        $"Hit Rate: {HitRate:F1}%, Avg Accesses: {AverageAccessCount:F1}";
}