#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Linq;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using SqlQueryAnalyzer.Services;
using SqlQueryAnalyzer.Tests.Logging;

using Xunit;

namespace SqlQueryAnalyzer.Tests;

public class StatisticsCollectorLoggingTests
{
    private const int ExecutionRecordedEventId = 4001;
    private const int RecordSkippedEventId = 4002;
    private const int ResetEventId = 4003;

    // Sentinel that stands in for a real secret. It must never appear in any log output.
    private const string SecretSentinel = "S3cr3t-Sentinel-7f2a";

    private static (StatisticsCollector Collector, FakeLogger<StatisticsCollector> Logger) CreateCollector()
    {
        var logger = new FakeLogger<StatisticsCollector>();
        return (new StatisticsCollector(logger), logger);
    }

    [Fact]
    public void Record_ValidExecution_LogsDebugWithHashDurationAndRows()
    {
        // Arrange
        var (collector, logger) = CreateCollector();

        // Act
        collector.Record("hash-abc", TimeSpan.FromMilliseconds(250), 42);

        // Assert
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == ExecutionRecordedEventId).Subject;
        entry.Level.Should().Be(LogLevel.Debug);
        entry.Template.Should().Be("Recorded execution for {QueryHash}: {DurationMs} ms, {RowsAffected} rows");
        entry.Values["QueryHash"].Should().Be("hash-abc");
        ((double)entry.Values["DurationMs"]!).Should().BeApproximately(250.0, 0.0001);
        entry.Values["RowsAffected"].Should().Be(42L);
        entry.Message.Should().Be("Recorded execution for hash-abc: 250 ms, 42 rows");
    }

    [Fact]
    public void Record_EmptyHash_LogsWarningAndDoesNotTrackQuery()
    {
        // Arrange
        var (collector, logger) = CreateCollector();

        // Act
        collector.Record(string.Empty, TimeSpan.FromMilliseconds(10), 1);

        // Assert
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == RecordSkippedEventId).Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Be("Ignored execution record: query hash is empty");
        logger.Entries.Should().NotContain(e => e.EventId.Id == ExecutionRecordedEventId);
        collector.GetMostFrequent().Should().BeEmpty();
    }

    [Fact]
    public void Reset_WithTrackedQueries_LogsInformationWithClearedCount()
    {
        // Arrange
        var (collector, logger) = CreateCollector();
        collector.Record("hash-1", TimeSpan.FromMilliseconds(1), 1);
        collector.Record("hash-2", TimeSpan.FromMilliseconds(1), 1);
        collector.Record("hash-2", TimeSpan.FromMilliseconds(1), 1);

        // Act
        collector.Reset();

        // Assert
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == ResetEventId).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Values["ClearedQueryCount"].Should().Be(2);
        entry.Message.Should().Be("Statistics collector reset: 2 query templates cleared");
    }

    [Fact]
    public void Reset_NothingTracked_LogsZeroClearedCount()
    {
        // Arrange
        var (collector, logger) = CreateCollector();

        // Act
        collector.Reset();

        // Assert
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == ResetEventId).Subject;
        entry.Message.Should().Be("Statistics collector reset: 0 query templates cleared");
    }

    [Fact]
    public void AllLogPaths_NoSecretInputs_NoSecretSentinelLogged()
    {
        // Arrange: the collector only receives template hashes and numbers, never connection strings.
        // This verifies that every logging path (record, skip, reset) emits no secret-like content.
        var (collector, logger) = CreateCollector();

        // Act: exercise every logging path.
        collector.Record("template-hash", TimeSpan.FromMilliseconds(5), 3);
        collector.Record(string.Empty, TimeSpan.FromMilliseconds(5), 3);
        collector.Reset();

        // Assert
        logger.Entries.Should().NotBeEmpty();
        foreach (var entry in logger.Entries)
        {
            entry.Message.Should().NotContain(SecretSentinel);
            entry.Message.Should().NotContain("Password=");
            if (entry.Exception is not null)
            {
                entry.Exception.ToString().Should().NotContain(SecretSentinel);
            }

            foreach (var value in entry.Values.Values)
            {
                (value?.ToString() ?? string.Empty).Should().NotContain(SecretSentinel);
            }
        }
    }

    [Fact]
    public void AllLogPaths_ValidExecution_LogsOnlyExpectedFields()
    {
        // Arrange
        var (collector, logger) = CreateCollector();

        // Act
        collector.Record("template-hash", TimeSpan.FromMilliseconds(5), 3);

        // Assert: only the documented placeholders are present; no extra state leaks into the log.
        var entry = logger.Entries.Single();
        entry.Values.Keys.Should().BeEquivalentTo(new[] { "QueryHash", "DurationMs", "RowsAffected" });
        entry.Values.Keys.Should().NotContain(k => k.Contains("Password", StringComparison.OrdinalIgnoreCase)
            || k.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase));
    }
}
