#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Reflection;
using FluentAssertions;
using SqlQueryAnalyzer.Utilities;
using Xunit;

namespace SqlQueryAnalyzer.Tests;

/// <summary>
/// Contains unit tests for <see cref="QueryCacheKeyGenerator"/> key creation tracking:
/// creation timestamps must be recorded once, and the tracking store must stay bounded.
/// </summary>
public class QueryCacheKeyGeneratorTests
{
    /// <summary>
    /// Tests that repeated generation of the same query key does not overwrite its creation time.
    /// </summary>
    [Fact]
    public async Task GenerateQueryKey_RepeatedGeneration_KeepsOriginalCreationTime()
    {
        // Arrange
        var generator = new QueryCacheKeyGenerator();
        var key = generator.GenerateQueryKey("SELECT repeat_created_at_col FROM repeat_created_at_table");
        var firstCreatedAt = generator.GetKeyCreatedAt(key);

        // Ensure a later generation would have a different timestamp if it overwrote the entry.
        await Task.Delay(20);

        // Act
        var secondKey = generator.GenerateQueryKey("SELECT repeat_created_at_col FROM repeat_created_at_table");
        var secondCreatedAt = generator.GetKeyCreatedAt(secondKey);

        // Assert
        secondKey.Should().Be(key);
        firstCreatedAt.Should().NotBeNull();
        secondCreatedAt.Should().Be(firstCreatedAt);
    }

    /// <summary>
    /// Tests that regenerating an old key does not reset its age, so <see cref="QueryCacheKeyGeneratorExtensions.IsCacheKeyExpired"/>
    /// still reports it as expired.
    /// </summary>
    [Fact]
    public void IsCacheKeyExpired_KeyRegeneratedAfterAging_ReportsExpired()
    {
        // Arrange
        var generator = new QueryCacheKeyGenerator();
        const string query = "SELECT aging_col FROM aging_table";
        var key = generator.GenerateQueryKey(query);
        var backdated = DateTimeOffset.UtcNow - TimeSpan.FromHours(2);
        TrackedStore()[key] = backdated;

        // Act – a cache lookup regenerates the same key
        var regeneratedKey = generator.GenerateQueryKey(query);

        // Assert
        regeneratedKey.Should().Be(key);
        generator.GetKeyCreatedAt(key).Should().Be(backdated);
        generator.IsCacheKeyExpired(key, maxAgeHours: 1).Should().BeTrue();
    }

    /// <summary>
    /// Tests that the creation-time store never grows beyond <see cref="QueryCacheKeyGenerator"/>'s
    /// tracking limit when many distinct queries are generated.
    /// </summary>
    [Fact]
    public void GenerateQueryKey_ManyDistinctQueries_TrackedKeyCountStaysBounded()
    {
        // Arrange
        var generator = new QueryCacheKeyGenerator();
        var generatedCount = QueryCacheKeyGenerator.MaxTrackedKeys + 1_000;

        // Act
        for (var i = 0; i < generatedCount; i++)
        {
            generator.GenerateQueryKey($"SELECT bounded_col_{i} FROM bounded_table_{i}");
        }

        // Assert
        QueryCacheKeyGenerator.TrackedKeyCount.Should().BeLessThanOrEqualTo(QueryCacheKeyGenerator.MaxTrackedKeys);
    }

    /// <summary>
    /// Tests that a creation time older than the tracking TTL is dropped, and the key reads as unknown.
    /// </summary>
    [Fact]
    public void GetKeyCreatedAt_CreationTimeOlderThanTrackingTtl_ReturnsNullAndRemovesEntry()
    {
        // Arrange
        var generator = new QueryCacheKeyGenerator();
        var key = generator.GenerateQueryKey("SELECT ttl_col FROM ttl_table");
        TrackedStore()[key] = DateTimeOffset.UtcNow - QueryCacheKeyGenerator.TrackedKeyTtl - TimeSpan.FromMinutes(1);

        // Act
        var createdAt = generator.GetKeyCreatedAt(key);

        // Assert
        createdAt.Should().BeNull();
        TrackedStore().ContainsKey(key).Should().BeFalse();
    }

    /// <summary>
    /// Gets the private creation-time store so tests can backdate entries without waiting for the TTL.
    /// </summary>
    private static ConcurrentDictionary<string, DateTimeOffset> TrackedStore() =>
        (ConcurrentDictionary<string, DateTimeOffset>)typeof(QueryCacheKeyGenerator)
            .GetField("s_keyCreatedAt", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
}
