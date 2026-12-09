#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using SqlQueryAnalyzer.Constants;
using SqlQueryAnalyzer.Models;

namespace SqlQueryAnalyzer.Services;

/// <summary>
/// Analyzes SQL Server execution plans for performance issues
/// </summary>
public partial class QueryPlanAnalyzerService : IQueryPlanAnalyzerService
{
    private readonly ILogger<QueryPlanAnalyzerService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="QueryPlanAnalyzerService"/> class.
    /// </summary>
    public QueryPlanAnalyzerService(ILogger<QueryPlanAnalyzerService> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>
    /// Parse execution plan asynchronously.
    /// </summary>
    public async Task<QueryPlan?> ParseExecutionPlanAsync(string planXml)
    {
        if (string.IsNullOrWhiteSpace(planXml))
        {
            throw new ArgumentNullException(nameof(planXml), "Execution plan XML cannot be null or empty.");
        }

        try
        {
            LogParsingPlanXml(_logger);

            var doc = XDocument.Parse(planXml);
            var plan = new QueryPlan
            {
                Format = PlanFormat.SqlServer,
                CapturedAt = DateTime.UtcNow
            };

            // Parse root node
            var showPlanElement = doc.Descendants("ShowPlanXML").FirstOrDefault();
            if (showPlanElement != null)
            {
                plan.RootNode = ParsePlanNode(showPlanElement, 0);
            }

            plan.Initialize();

            var totalCost = plan.AllNodes.Sum(n => n.EstimatedCost);
            LogPlanLoaded(_logger, plan.AllNodes.Count, totalCost);
            return plan;
        }
        catch (System.Xml.XmlException ex)
        {
            LogInvalidPlanXml(_logger, ex);
            throw new Exceptions.QueryPlanException("Invalid execution plan XML format.", ex);
        }
        catch (Exception ex)
        {
            LogPlanParseFailed(_logger, ex);
            throw new Exceptions.QueryPlanException("An unexpected error occurred while parsing the execution plan.", ex);
        }
    }

    /// <summary>
    /// Get missing indexes asynchronously.
    /// </summary>
    public async Task<List<string>> GetMissingIndexesAsync(QueryPlan plan)
    {
        if (plan == null)
        {
            throw new ArgumentNullException(nameof(plan), "Query plan cannot be null.");
        }

        LogAnalyzingMissingIndexes(_logger);

        var missingIndexes = new List<string>();

        // Find table scans
        var tableScans = plan.GetTableScans();
        foreach (var tableScan in tableScans)
        {
            if (!string.IsNullOrEmpty(tableScan.ObjectName))
            {
                missingIndexes.Add($"Consider adding index on {tableScan.ObjectName}");
            }
        }

        // Analyze table access patterns
        foreach (var access in plan.TableAccesses)
        {
            if (access.EstimatedRows > 1000 && access.AccessMethod == "Table Scan")
            {
                missingIndexes.Add(
                    $"High-volume table scan on {access.TableName} " +
                    $"({access.EstimatedRows:N0} rows estimated)");
            }
        }

        return missingIndexes;
    }

    /// <summary>
    /// Analyze plan asynchronously.
    /// </summary>
    public async Task<List<PerformanceIssue>> AnalyzePlanAsync(QueryPlan plan)
    {
        if (plan == null)
        {
            throw new ArgumentNullException(nameof(plan), "Query plan cannot be null.");
        }

        var startedAt = Stopwatch.GetTimestamp();
        LogAnalyzingPlan(_logger);

        var issues = new List<PerformanceIssue>();

        // Detect table scans
        var tableScans = plan.GetTableScans();
        foreach (var scan in tableScans)
        {
            if (scan.EstimatedRows > 1000)
            {
                LogExpensiveOperatorDetected(_logger, scan.NodeType, scan.ObjectName, scan.EstimatedRows, scan.EstimatedCost);
                issues.Add(new PerformanceIssue
                {
                    IssueType = IssueType.TableScan,
                    Severity = IssueSeverity.Warning,
                    Description = $"Table scan on {scan.ObjectName} with {scan.EstimatedRows:N0} estimated rows",
                    AffectedClause = "FROM",
                    EstimatedPerformanceImpact = 25.0,
                    RecommendedFix = "Add appropriate indexes for this table",
                    Priority = 1
                });
            }
        }

        // Detect inefficient joins
        foreach (var join in plan.Joins)
        {
            if (join.EstimatedCost > 5.0)
            {
                LogExpensiveOperatorDetected(_logger, join.JoinType, string.Empty, join.EstimatedRows, join.EstimatedCost);
                issues.Add(new PerformanceIssue
                {
                    IssueType = IssueType.IneffectiveJoin,
                    Severity = IssueSeverity.Warning,
                    Description = $"Expensive {join.JoinType} with estimated cost {join.EstimatedCost:F2}",
                    EstimatedPerformanceImpact = 20.0,
                    RecommendedFix = "Review join conditions and indexes",
                    Priority = 2
                });
            }
        }

        LogAnalysisCompleted(_logger, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, issues.Count);
        return issues;
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "Parsing execution plan XML")]
    private static partial void LogParsingPlanXml(ILogger logger);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Information, Message = "Execution plan loaded: {NodeCount} nodes, {TotalEstimatedCost} total estimated cost")]
    private static partial void LogPlanLoaded(ILogger logger, int nodeCount, double totalEstimatedCost);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Error, Message = "Invalid execution plan XML")]
    private static partial void LogInvalidPlanXml(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Error, Message = "Error parsing execution plan")]
    private static partial void LogPlanParseFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Information, Message = "Analyzing plan for missing indexes")]
    private static partial void LogAnalyzingMissingIndexes(ILogger logger);

    [LoggerMessage(EventId = 3006, Level = LogLevel.Information, Message = "Analyzing execution plan for performance issues")]
    private static partial void LogAnalyzingPlan(ILogger logger);

    [LoggerMessage(EventId = 3007, Level = LogLevel.Warning, Message = "Expensive operator detected: {OperatorType} on '{ObjectName}' with {EstimatedRows} estimated rows and {EstimatedCost} estimated cost")]
    private static partial void LogExpensiveOperatorDetected(ILogger logger, string operatorType, string objectName, double estimatedRows, double estimatedCost);

    [LoggerMessage(EventId = 3008, Level = LogLevel.Information, Message = "Plan analysis completed in {ElapsedMilliseconds} ms with {IssueCount} issues")]
    private static partial void LogAnalysisCompleted(ILogger logger, double elapsedMilliseconds, int issueCount);

    private PlanNode ParsePlanNode(XElement element, int depth)
    {
        var node = new PlanNode
        {
            Depth = depth,
            NodeType = element.Name.LocalName,
            ObjectName = element.Attribute("Table")?.Value ?? string.Empty
        };

        // Extract metrics
        var physicalOpAttr = element.Attribute("PhysicalOp")?.Value;
        if (!string.IsNullOrEmpty(physicalOpAttr))
            node.NodeType = physicalOpAttr;

        var estimatedIOCost = double.TryParse(
            element.Attribute("EstimateIO")?.Value, out var io) ? io : 0;
        var estimatedCpuCost = double.TryParse(
            element.Attribute("EstimateCPU")?.Value, out var cpu) ? cpu : 0;

        node.EstimatedIoCost = estimatedIOCost;
        node.EstimatedCpuCost = estimatedCpuCost;
        node.EstimatedCost = estimatedIOCost + estimatedCpuCost;

        if (int.TryParse(element.Attribute("EstimateRows")?.Value, out var rows))
            node.EstimatedRows = rows;

        // Parse child nodes
        foreach (var child in element.Elements())
        {
            node.Children.Add(ParsePlanNode(child, depth + 1));
        }

        return node;
    }
}
