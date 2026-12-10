#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SqlQueryAnalyzer.BackgroundWorkers;
using SqlQueryAnalyzer.Models;
using SqlQueryAnalyzer.Services;
using Xunit;

namespace SqlQueryAnalyzer.Tests;

/// <summary>
/// Unit tests for the <see cref="AnalysisQueueProcessor"/> class covering concurrent enqueueing,
/// failed-task cleanup, and queue statistics.
/// </summary>
public class AnalysisQueueProcessorTests
{
    private const string FailingQuery = "SELECT fail_me";

    /// <summary>
    /// Verifies that concurrent enqueue calls from many threads never lose or duplicate a task.
    /// </summary>
    [Fact]
    public void EnqueueAnalysis_ConcurrentCallsFromManyThreads_RegistersEveryTaskOnce()
    {
        var processor = CreateProcessor(CreateSuccessfulAnalyzer().Object);
        const int threadCount = 16;
        const int enqueuesPerThread = 100;
        var ids = new ConcurrentBag<string>();

        Parallel.For(0, threadCount, new ParallelOptions { MaxDegreeOfParallelism = threadCount }, _ =>
        {
            for (var i = 0; i < enqueuesPerThread; i++)
            {
                ids.Add(processor.EnqueueAnalysis("SELECT 1"));
            }
        });

        var distinctIds = ids.Distinct().ToList();
        distinctIds.Should().HaveCount(threadCount * enqueuesPerThread);
        processor.GetStatistics().QueuedCount.Should().Be(threadCount * enqueuesPerThread);
        foreach (var id in distinctIds)
        {
            var task = processor.GetTaskStatus(id);
            task.Should().NotBeNull();
            task!.Status.Should().Be(AnalysisTaskStatus.Queued);
        }
    }

    /// <summary>
    /// Verifies that a failed task is removed from the active set but stays available via GetTaskStatus.
    /// </summary>
    [Fact]
    public async Task ProcessQueue_FailedTask_IsRemovedFromActiveAndStillQueryable()
    {
        var analyzer = new Mock<IQueryAnalyzerService>();
        analyzer.Setup(a => a.AnalyzeQueryAsync(It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var processor = CreateProcessor(analyzer.Object);

        var taskId = processor.EnqueueAnalysis("SELECT 1");
        processor.Start();
        try
        {
            await WaitUntilAsync(() => processor.GetStatistics().TotalProcessed == 1);

            var task = processor.GetTaskStatus(taskId);
            task.Should().NotBeNull();
            task!.Status.Should().Be(AnalysisTaskStatus.Failed);
            task.ErrorMessage.Should().Be("boom");
            task.CompletedAt.Should().NotBeNull();

            var stats = processor.GetStatistics();
            stats.ActiveCount.Should().Be(0);
            stats.QueuedCount.Should().Be(0);
            stats.TotalProcessed.Should().Be(1);
        }
        finally
        {
            await processor.StopAsync(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>
    /// Verifies that statistics count every finished task and average only over finished tasks.
    /// </summary>
    [Fact]
    public async Task GetStatistics_MixedOutcomes_ReportsCountsAndAverageFromFinishedTasks()
    {
        var analyzer = CreateSuccessfulAnalyzer();
        analyzer.Setup(a => a.AnalyzeQueryAsync(FailingQuery))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var processor = CreateProcessor(analyzer.Object);

        processor.EnqueueAnalysis("SELECT 1");
        processor.EnqueueAnalysis(FailingQuery);
        processor.EnqueueAnalysis("SELECT 2");

        var idle = processor.GetStatistics();
        idle.QueuedCount.Should().Be(3);
        idle.ActiveCount.Should().Be(0);
        idle.TotalProcessed.Should().Be(0);
        idle.AverageProcessingTimeMs.Should().Be(0);

        processor.Start();
        try
        {
            await WaitUntilAsync(() => processor.GetStatistics().TotalProcessed == 3);
        }
        finally
        {
            await processor.StopAsync(TimeSpan.FromSeconds(10));
        }

        var stats = processor.GetStatistics();
        stats.QueuedCount.Should().Be(0);
        stats.ActiveCount.Should().Be(0);
        stats.MaxConcurrency.Should().Be(4);
        stats.TotalProcessed.Should().Be(3);
        stats.AverageProcessingTimeMs.Should().BeGreaterThanOrEqualTo(0);
    }

    /// <summary>
    /// Verifies that the average processing time equals the mean elapsed time of the finished tasks.
    /// </summary>
    [Fact]
    public async Task GetStatistics_AfterProcessing_AverageEqualsMeanOfFinishedTaskDurations()
    {
        var analyzer = CreateSuccessfulAnalyzer();
        var processor = CreateProcessor(analyzer.Object);

        var ids = new[]
        {
            processor.EnqueueAnalysis("SELECT 1"),
            processor.EnqueueAnalysis("SELECT 2")
        };

        processor.Start();
        try
        {
            await WaitUntilAsync(() => processor.GetStatistics().TotalProcessed == 2);
        }
        finally
        {
            await processor.StopAsync(TimeSpan.FromSeconds(10));
        }

        var expected = ids
            .Select(id => processor.GetTaskStatus(id)!.GetElapsedTime().TotalMilliseconds)
            .Average();
        processor.GetStatistics().AverageProcessingTimeMs.Should().BeApproximately(expected, 0.001);
    }

    private static Mock<IQueryAnalyzerService> CreateSuccessfulAnalyzer()
    {
        var analyzer = new Mock<IQueryAnalyzerService>();
        analyzer.Setup(a => a.AnalyzeQueryAsync(It.IsAny<string>()))
            .ReturnsAsync(new QueryAnalysisResult());
        return analyzer;
    }

    private static AnalysisQueueProcessor CreateProcessor(IQueryAnalyzerService analyzer) =>
        new(analyzer, NullLogger<AnalysisQueueProcessor>.Instance, maxConcurrentTasks: 4);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met before the timeout.");
            }

            await Task.Delay(10);
        }
    }
}
