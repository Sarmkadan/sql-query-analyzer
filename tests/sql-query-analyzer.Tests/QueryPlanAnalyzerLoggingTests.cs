#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Linq;
using System.Threading.Tasks;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using SqlQueryAnalyzer.Services;
using SqlQueryAnalyzer.Tests.Logging;

using Xunit;

namespace SqlQueryAnalyzer.Tests;

public class QueryPlanAnalyzerLoggingTests
{
    private const int PlanLoadedEventId = 3002;
    private const int InvalidPlanXmlEventId = 3003;
    private const int ExpensiveOperatorEventId = 3007;
    private const int AnalysisCompletedEventId = 3008;

    // ShowPlanXML (cost 0) -> Hash Join (cost 7.0) -> Table Scan on Users (5000 rows, cost 1.5)
    private const string ExpensivePlanXml = """
        <ShowPlanXML>
          <RelOp PhysicalOp="Hash Join" EstimateRows="10" EstimateIO="4" EstimateCPU="3">
            <RelOp PhysicalOp="Table Scan" Table="Users" EstimateRows="5000" EstimateIO="1" EstimateCPU="0.5" />
          </RelOp>
        </ShowPlanXML>
        """;

    // ShowPlanXML (cost 0) -> Index Seek (cost 0.1), nothing expensive
    private const string CheapPlanXml = """
        <ShowPlanXML>
          <RelOp PhysicalOp="Index Seek" Table="Users" EstimateRows="1" EstimateIO="0.05" EstimateCPU="0.05" />
        </ShowPlanXML>
        """;

    private static (QueryPlanAnalyzerService Service, FakeLogger<QueryPlanAnalyzerService> Logger) CreateService()
    {
        var logger = new FakeLogger<QueryPlanAnalyzerService>();
        return (new QueryPlanAnalyzerService(logger), logger);
    }

    [Fact]
    public async Task ParseExecutionPlanAsync_ValidPlan_LogsPlanLoadedWithNodeCountAndCost()
    {
        // Arrange
        var (service, logger) = CreateService();

        // Act
        await service.ParseExecutionPlanAsync(ExpensivePlanXml);

        // Assert
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == PlanLoadedEventId).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Template.Should().Be("Execution plan loaded: {NodeCount} nodes, {TotalEstimatedCost} total estimated cost");
        entry.Values["NodeCount"].Should().Be(3);
        ((double)entry.Values["TotalEstimatedCost"]!).Should().BeApproximately(8.5, 0.0001);
        entry.Message.Should().Be("Execution plan loaded: 3 nodes, 8.5 total estimated cost");
    }

    [Fact]
    public async Task AnalyzePlanAsync_ExpensiveOperators_LogsWarningForEachOperator()
    {
        // Arrange
        var (service, logger) = CreateService();
        var plan = await service.ParseExecutionPlanAsync(ExpensivePlanXml);

        // Act
        await service.AnalyzePlanAsync(plan!);

        // Assert
        var warnings = logger.Entries
            .Where(e => e.EventId.Id == ExpensiveOperatorEventId)
            .ToList();

        warnings.Should().HaveCount(2);
        warnings.Should().OnlyContain(e => e.Level == LogLevel.Warning);
        warnings.Select(e => (string)e.Values["OperatorType"]!)
            .Should().BeEquivalentTo(["Hash Join", "Table Scan"]);

        var scan = warnings.Single(e => (string)e.Values["OperatorType"]! == "Table Scan");
        scan.Values["ObjectName"].Should().Be("Users");
        scan.Values["EstimatedRows"].Should().Be(5000);
    }

    [Fact]
    public async Task AnalyzePlanAsync_CheapPlan_LogsNoExpensiveOperatorWarnings()
    {
        // Arrange
        var (service, logger) = CreateService();
        var plan = await service.ParseExecutionPlanAsync(CheapPlanXml);

        // Act
        await service.AnalyzePlanAsync(plan!);

        // Assert
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task AnalyzePlanAsync_AnyPlan_LogsAnalysisDurationAndIssueCount()
    {
        // Arrange
        var (service, logger) = CreateService();
        var plan = await service.ParseExecutionPlanAsync(ExpensivePlanXml);

        // Act
        var issues = await service.AnalyzePlanAsync(plan!);

        // Assert
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == AnalysisCompletedEventId).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Values["IssueCount"].Should().Be(issues.Count);
        ((double)entry.Values["ElapsedMilliseconds"]!).Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task ParseExecutionPlanAsync_InvalidXml_LogsErrorWithException()
    {
        // Arrange
        var (service, logger) = CreateService();

        // Act
        Func<Task> act = async () => await service.ParseExecutionPlanAsync("INVALID XML");

        // Assert
        await act.Should().ThrowAsync<Exceptions.QueryPlanException>();
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == InvalidPlanXmlEventId).Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Exception.Should().NotBeNull();
        entry.Message.Should().Be("Invalid execution plan XML");
    }

    [Fact]
    public async Task ParseExecutionPlanAsync_ValidPlan_DoesNotLogPlanLoadedAsWarning()
    {
        // Arrange
        var (service, logger) = CreateService();

        // Act
        await service.ParseExecutionPlanAsync(CheapPlanXml);

        // Assert
        logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        logger.Entries.Should().ContainSingle(e => e.EventId.Id == PlanLoadedEventId);
    }
}
