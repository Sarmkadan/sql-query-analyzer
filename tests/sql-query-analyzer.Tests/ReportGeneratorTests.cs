#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Globalization;
using FluentAssertions;
using SqlQueryAnalyzer.Constants;
using SqlQueryAnalyzer.Models;
using SqlQueryAnalyzer.Utilities;
using Xunit;

namespace SqlQueryAnalyzer.Tests;

public class ReportGeneratorTests
{
    [Fact]
    public void GenerateHtmlReport_DescriptionWithScriptTag_EncodesMarkup()
    {
        var analysis = CreateAnalysis();
        analysis.Issues.Add(new PerformanceIssue
        {
            IssueType = IssueType.TableScan,
            Severity = IssueSeverity.Critical,
            Description = "<script>alert(1)</script>",
            EstimatedPerformanceImpact = 10
        });

        var html = ReportGenerator.GenerateHtmlReport(analysis);

        html.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;");
        html.Should().NotContain("<script>alert(1)</script>");
    }

    [Fact]
    public void GenerateHtmlReport_TableNameWithMarkup_EncodesMarkup()
    {
        var analysis = CreateAnalysis();
        analysis.IndexSuggestions.Add(new IndexSuggestion
        {
            TableName = "<img src=x onerror=alert(1)>",
            IndexName = "IX_Test",
            IndexColumns = ["Id"],
            EstimatedPerformanceGain = 5
        });

        var html = ReportGenerator.GenerateHtmlReport(analysis);

        html.Should().Contain("&lt;img src=x onerror=alert(1)&gt;");
        html.Should().NotContain("<img src=x");
    }

    [Fact]
    public void GenerateHtmlReport_GermanCulture_UsesInvariantDecimalSeparator()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var analysis = CreateAnalysis();
            analysis.PerformanceScore = 12.5;
            analysis.EstimatedExecutionTime = TimeSpan.FromMilliseconds(1234);
            analysis.Issues.Add(new PerformanceIssue
            {
                IssueType = IssueType.TableScan,
                Severity = IssueSeverity.Warning,
                Description = "Scan",
                EstimatedPerformanceImpact = 33.3
            });

            var html = ReportGenerator.GenerateHtmlReport(analysis);

            html.Should().Contain("Score: 12.5/100");
            html.Should().Contain("1234ms");
            html.Should().Contain("33.3%");
            html.Should().NotContain("12,5");
            html.Should().NotContain("33,3%");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static QueryAnalysisResult CreateAnalysis() => new()
    {
        QueryId = "query-1",
        AnalyzedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)
    };
}
