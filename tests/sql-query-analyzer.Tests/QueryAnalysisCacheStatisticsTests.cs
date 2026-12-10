#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SqlQueryAnalyzer.Caching;
using SqlQueryAnalyzer.Models;
using SqlQueryAnalyzer.Utilities;
using Xunit;

namespace SqlQueryAnalyzer.Tests;

/// <summary>
/// Contains unit tests for <see cref="QueryAnalysisCache"/> statistics: hits and misses must
/// reflect lookups only, and entry counts must follow MemoryCache evictions.
/// </summary>
public class QueryAnalysisCacheStatisticsTests
{
    /// <summary>
    /// Tests that two stores followed by three hits and one miss report exactly three hits,
    /// one miss and a 75% hit rate, with writes not counted as hits.
    /// </summary>
    [Fact]
    public void GetStatistics_TwoSetsThreeHitsOneMiss_ReportsExactCountsAndHitRate()
    {
        // Arrange
        var cache = CreateCache(maxEntries: 100);
        const string first = "SELECT * FROM StatsA";
        const string second = "SELECT * FROM StatsB";
        cache.Set(first, CreateAnalysisResult(first));
        cache.Set(second, CreateAnalysisResult(second));

        // Act
        var hit1 = cache.TryGetResult(first, out _);
        var hit2 = cache.TryGetResult(first, out _);
        var hit3 = cache.TryGetResult(second, out _);
        var miss = cache.TryGetResult("SELECT * FROM StatsMissing", out _);
        var stats = cache.GetStatistics();

        // Assert
        hit1.Should().BeTrue();
        hit2.Should().BeTrue();
        hit3.Should().BeTrue();
        miss.Should().BeFalse();
        stats.TotalEntries.Should().Be(2);
        stats.Hits.Should().Be(3);
        stats.Misses.Should().Be(1);
        stats.HitRate.Should().Be(75.0);
    }

    /// <summary>
    /// Tests that storing entries without any lookup leaves the hit, miss and hit-rate counters at zero.
    /// </summary>
    [Fact]
    public void GetStatistics_SetWithoutLookups_LeavesCountersAtZero()
    {
        // Arrange
        var cache = CreateCache(maxEntries: 100);
        const string query = "SELECT * FROM WritesOnly";

        // Act
        cache.Set(query, CreateAnalysisResult(query));
        cache.Set(query, CreateAnalysisResult(query));
        var stats = cache.GetStatistics();

        // Assert
        stats.Hits.Should().Be(0);
        stats.Misses.Should().Be(0);
        stats.HitRate.Should().Be(0);
    }

    /// <summary>
    /// Tests that a lookup that misses on an absent key is counted as a miss and the hit rate becomes zero.
    /// </summary>
    [Fact]
    public void GetStatistics_OnlyMisses_ReportsZeroHitRate()
    {
        // Arrange
        var cache = CreateCache(maxEntries: 100);

        // Act
        cache.TryGetResult("SELECT * FROM NeverStored", out _);
        cache.TryGetResult("SELECT * FROM NeverStoredEither", out _);
        var stats = cache.GetStatistics();

        // Assert
        stats.Hits.Should().Be(0);
        stats.Misses.Should().Be(2);
        stats.HitRate.Should().Be(0);
    }

    /// <summary>
    /// Tests that overwriting an existing key does not drop its metadata, so the entry count stays at one.
    /// </summary>
    [Fact]
    public void Set_OverwritingSameKey_KeepsSingleCountedEntry()
    {
        // Arrange
        var cache = CreateCache(maxEntries: 100);
        const string query = "SELECT * FROM Overwritten";

        // Act
        cache.Set(query, CreateAnalysisResult(query));
        cache.Set(query, CreateAnalysisResult(query));
        cache.Set(query, CreateAnalysisResult(query));
        var found = cache.TryGetResult(query, out _);
        var stats = cache.GetStatistics();

        // Assert
        found.Should().BeTrue();
        stats.TotalEntries.Should().Be(1);
        stats.Hits.Should().Be(1);
    }

    /// <summary>
    /// Tests that Clear resets the hit and miss counters along with the entries.
    /// </summary>
    [Fact]
    public void Clear_AfterLookups_ResetsHitAndMissCounters()
    {
        // Arrange
        var cache = CreateCache(maxEntries: 100);
        const string query = "SELECT * FROM ClearedStats";
        cache.Set(query, CreateAnalysisResult(query));
        cache.TryGetResult(query, out _);
        cache.TryGetResult("SELECT * FROM ClearedMissing", out _);

        // Act
        cache.Clear();
        var stats = cache.GetStatistics();

        // Assert
        stats.TotalEntries.Should().Be(0);
        stats.Hits.Should().Be(0);
        stats.Misses.Should().Be(0);
        stats.HitRate.Should().Be(0);
    }

    /// <summary>
    /// Tests that when MemoryCache evicts entries for capacity, their metadata is removed so
    /// the reported entry count matches the entries that remain.
    /// </summary>
    [Fact]
    public void GetStatistics_AfterCapacityEviction_CountsOnlyRetainedEntries()
    {
        // Arrange
        var cache = CreateCache(maxEntries: 2);

        // Act
        for (int i = 0; i < 6; i++)
        {
            var query = $"SELECT * FROM Evicted{i}";
            cache.Set(query, CreateAnalysisResult(query));
        }

        // MemoryCache compacts in the background, so wait for eviction callbacks to settle.
        var settled = WaitUntil(() => cache.Count <= 2, TimeSpan.FromSeconds(10));
        var stats = cache.GetStatistics();

        // Assert
        settled.Should().BeTrue();
        stats.TotalEntries.Should().Be(cache.Count);
        stats.TotalEntries.Should().BeLessThanOrEqualTo(2);
    }

    /// <summary>
    /// Creates a cache with a one-hour TTL and the given capacity.
    /// </summary>
    private static QueryAnalysisCache CreateCache(int maxEntries) =>
        new(NullLogger<QueryAnalysisCache>.Instance, new QueryCacheKeyGenerator(), maxEntries: maxEntries, ttlSeconds: 3600);

    /// <summary>
    /// Polls a condition until it holds or the timeout elapses.
    /// </summary>
    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return condition();
    }

    /// <summary>
    /// Creates a minimal analysis result for the given query.
    /// </summary>
    private static QueryAnalysisResult CreateAnalysisResult(string query) =>
        new()
        {
            Query = query,
            QueryId = Guid.NewGuid().ToString(),
            AnalyzedAt = DateTime.UtcNow,
            PerformanceScore = 85.0
        };
}
