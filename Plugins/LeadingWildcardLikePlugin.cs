#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SqlQueryAnalyzer.Constants;
using SqlQueryAnalyzer.Models;
using SqlQueryAnalyzer.Utilities;

namespace SqlQueryAnalyzer.Plugins;

/// <summary>
/// Plugin that detects <c>LIKE</c> (and <c>NOT LIKE</c>) predicates whose pattern starts with
/// <c>%</c> or <c>_</c>. Such predicates cannot seek on a B-tree index and force a scan.
/// Recommends a full-text index for substring search or a reversed, indexed column for suffix search.
/// </summary>
public class LeadingWildcardLikePlugin : AnalysisPluginBase
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex LeadingWildcardLikeRegex = new(
        @"(?<operand>\S+)\s+(?:NOT\s+)?LIKE\s+N?'(?<wildcard>[%_])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        RegexTimeout);

    private readonly ILogger<LeadingWildcardLikePlugin>? _logger;

    /// <summary>
    /// The plugin ID.
    /// </summary>
    public override string PluginId => "leading-wildcard-like-detection";
    /// <summary>
    /// The name.
    /// </summary>
    public override string Name => "Leading Wildcard LIKE Detection Plugin";
    /// <summary>
    /// The version.
    /// </summary>
    public override Version Version => new(1, 0, 0);

    /// <summary>
    /// Initializes a new instance of the <see cref="LeadingWildcardLikePlugin"/> class.
    /// </summary>
    public LeadingWildcardLikePlugin(ILogger<LeadingWildcardLikePlugin>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// Process asynchronously. Adds one warning per <c>LIKE</c> predicate whose pattern begins with a wildcard.
    /// Comments are ignored; line numbers refer to the query with comments removed.
    /// </summary>
    public override Task<QueryAnalysisResult> ProcessAsync(QueryAnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (string.IsNullOrWhiteSpace(result.Query))
        {
            _logger?.LogDebug("Query is null or empty, skipping leading wildcard LIKE detection");
            return Task.FromResult(result);
        }

        var query = result.Query.RemoveSqlComments();

        foreach (Match match in LeadingWildcardLikeRegex.Matches(query))
        {
            result.Issues.Add(CreateIssue(query, match));
            _logger?.LogInformation("Detected leading wildcard LIKE in query {QueryId}", result.QueryId);
        }

        return Task.FromResult(result);
    }

    /// <summary>
    /// Creates a non-sargable LIKE issue for a single match, with a full-text or reversed-column suggestion.
    /// </summary>
    private static PerformanceIssue CreateIssue(string query, Match match)
    {
        var lineNumber = query.AsSpan(0, match.Index).Count('\n') + 1;
        var lastNewline = query.LastIndexOf('\n', Math.Max(match.Index - 1, 0));
        var columnNumber = match.Index - lastNewline;

        var operand = match.Groups["operand"].Value;
        var wildcard = match.Groups["wildcard"].Value;

        var issue = new PerformanceIssue
        {
            IssueType = IssueType.NonSargable,
            Severity = IssueSeverity.Warning,
            Description = $"LIKE pattern on '{operand}' starts with '{wildcard}' - cannot seek an index and forces a scan",
            AffectedClause = "WHERE",
            LineNumber = lineNumber,
            ColumnNumber = columnNumber,
            EstimatedPerformanceImpact = 25.0,
            RecommendedFix = "For substring search, use a full-text index with CONTAINS/FREETEXT. " +
                             "For suffix search, store the column reversed (indexed computed column) and search it with a trailing wildcard.",
            ExampleFix = "WHERE CONTAINS(last_name, '\"son\"')  -- full-text index\n" +
                         "-- or: WHERE last_name_reversed LIKE 'nos%'  (last_name_reversed = REVERSE(last_name), indexed)"
        };

        issue.Metadata.Add("predicate_operand", operand);
        issue.Metadata.Add("leading_wildcard", wildcard);
        issue.Metadata.Add("impact_reason", "A LIKE pattern beginning with % or _ has no fixed prefix, so the index cannot be used for a range seek.");

        return issue;
    }
}
