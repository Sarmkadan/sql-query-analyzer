#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.RegularExpressions;

namespace SqlQueryAnalyzer.CLI;

/// <summary>
/// Parses command-line arguments into CommandLineArguments.
/// Uses simple but robust parsing to handle common CLI patterns.
/// </summary>
public static class CommandLineParser
{
    /// <summary>
    /// Long options that take a value (names as written after the leading dashes).
    /// </summary>
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "query", "query-file", "file", "f", "output", "o", "format", "connection", "config",
        "threads", "severity", "version", "max-results", "cache-path", "slow-log", "slow-log-file", "slow-log-format",
    };

    /// <summary>
    /// Long options that are switches (names as written after the leading dashes).
    /// </summary>
    private static readonly HashSet<string> BooleanOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "verbose", "v", "report", "batch", "execution-plan", "dry-run", "export-suggestions",
        "cache", "help", "h", "version", "parse-slow-log",
    };

    /// <summary>
    /// Parses array of command-line arguments into structured object.
    /// Supports both --flag=value and --flag value formats.
    /// </summary>
    /// <param name="args">The raw command-line arguments; may be empty.</param>
    /// <returns>The parsed arguments. Range and semantic checks are left to validation.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="args"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown for an unknown option, a value option without a value, a value that is not an integer
    /// where one is required, or a switch given a value with '='. A value starting with "--" must be
    /// passed in the --flag=value form.
    /// </exception>
    public static CommandLineArguments Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var arguments = new CommandLineArguments();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];

            // Handle flag=value format
            if (arg.Contains('='))
            {
                var parts = arg.Split('=', 2);
                var flag = parts[0].TrimStart('-');
                var value = parts[1];
                if (ValueOptions.Contains(flag))
                {
                    SetArgument(arguments, flag, value);
                }
                else if (BooleanOptions.Contains(flag))
                {
                    throw new ArgumentException($"Option '{parts[0]}' does not take a value");
                }
                else
                {
                    throw new ArgumentException($"Unknown option '{parts[0]}'");
                }
            }
            // Handle long options
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var flag = arg.TrimStart('-');
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);

                if (hasValue && ValueOptions.Contains(flag))
                {
                    SetArgument(arguments, flag, args[++i]);
                }
                else if (BooleanOptions.Contains(flag))
                {
                    SetBooleanArgument(arguments, flag, true);
                }
                else if (ValueOptions.Contains(flag))
                {
                    throw new ArgumentException(
                        $"Option '{arg}' requires a value (use {arg}=<value> for values starting with '--')");
                }
                else
                {
                    throw new ArgumentException($"Unknown option '{arg}'");
                }
            }
            // Handle single-dash short flags
            else if (arg.StartsWith('-') && arg.Length == 2)
            {
                HandleShortFlag(arguments, arg[1], args, ref i);
            }
        }

        return arguments;
    }

    /// <summary>
    /// Displays help text with all supported options and examples.
    /// </summary>
    public static void PrintHelp()
    {
        Console.WriteLine(@"
SQL Query Analyzer v1.0.0
Advanced SQL query analysis for performance optimization

USAGE:
  sqlanalyzer [OPTIONS]

OPTIONS:
  Query Input:
    --query <sql>              SQL query to analyze
    --query-file <path>        Path to file containing SQL query
    -f, --file <path>         Alias for --query-file

  Output:
    -o, --output <path>        Output file path
    --format <type>            Output format: json|csv|xml|html|text (default: json)
    --report                   Generate detailed HTML report
    --export-suggestions       Export index suggestions to file

  Database:
    --connection <string>      Database connection string
    --version <ver>            SQL Server version: 2019|2022 (default: 2019)

  Analysis Options:
    --execution-plan           Include execution plan in output
    --severity <level>         Filter by severity: Critical|Warning|Info
    --max-results <n>          Limit results to N issues
    --parse-slow-log           Parse slow query log file
    --slow-log-file <path>     Path to slow query log file
    --slow-log-format <fmt>    Log format: mysql|postgresql|sqlserver (default: mysql)

  Performance:
    --batch                    Enable batch mode for multiple queries
    --threads <n>              Number of parallel threads (default: CPU count)
    --cache                    Enable result caching (default: true)
    --cache-path <path>        Custom cache directory

  Other:
    --config <path>            Load configuration from JSON file
    --dry-run                  Run without making changes (analysis only)
    -v, --verbose              Verbose output logging
    -h, --help                 Show this help message
    --version                  Show version information

EXAMPLES:
  # Analyze a single query
  sqlanalyzer --query ""SELECT * FROM Orders""

  # Analyze from file with report
  sqlanalyzer --query-file queries.sql --report --format json

  # Batch analysis with custom threading
  sqlanalyzer --batch --threads 4 --cache-path ./cache

  # Export with severity filtering
  sqlanalyzer --query-file query.sql --severity Critical --export-suggestions
");
    }

    /// <summary>
    /// Displays version information.
    /// </summary>
    public static void PrintVersion()
    {
        Console.WriteLine("SQL Query Analyzer v1.0.0");
        Console.WriteLine("Author: Vladyslav Zaiets");
        Console.WriteLine("License: MIT");
    }

    private static void SetArgument(CommandLineArguments args, string flag, string value)
    {
        switch (flag.ToLower())
        {
            case "query":
                args.Query = value;
                break;
            case "query-file" or "file" or "f":
                args.QueryFile = value;
                break;
            case "output" or "o":
                args.OutputPath = value;
                break;
            case "format":
                args.OutputFormat = value;
                break;
            case "connection":
                args.DatabaseConnection = value;
                break;
            case "config":
                args.ConfigFile = value;
                break;
            case "threads":
                args.ThreadCount = ParseInteger(value, "--threads");
                break;
            case "severity":
                args.FilterBySeverity = value;
                break;
            case "version":
                args.SqlServerVersion = value;
                break;
            case "max-results":
                args.MaxResults = ParseInteger(value, "--max-results");
                break;
            case "cache-path":
                args.CachePath = value;
                break;
            case "slow-log" or "slow-log-file":
                args.SlowLogFile = value;
                break;
            case "slow-log-format":
                args.SlowLogFormat = value;
                break;
        }
    }

    private static void SetBooleanArgument(CommandLineArguments args, string flag, bool value)
    {
        switch (flag.ToLower())
        {
            case "verbose" or "v":
                args.Verbose = value;
                break;
            case "report":
                args.GenerateReport = value;
                break;
            case "batch":
                args.BatchMode = value;
                break;
            case "execution-plan":
                args.ShowExecutionPlan = value;
                break;
            case "dry-run":
                args.DryRun = value;
                break;
            case "export-suggestions":
                args.ExportSuggestions = value;
                break;
            case "cache":
                args.EnableCache = value;
                break;
            case "help" or "h":
                args.ShowHelp = value;
                break;
            case "version":
                args.ShowVersion = value;
                break;
            case "parse-slow-log":
                args.ParseSlowLog = value;
                break;
        }
    }

    private static int ParseInteger(string value, string option)
    {
        if (!int.TryParse(value, out var number))
        {
            throw new ArgumentException($"Option '{option}' must be an integer");
        }

        return number;
    }

    private static void HandleShortFlag(CommandLineArguments args, char flag, string[] allArgs, ref int index)
    {
        switch (char.ToLower(flag))
        {
            case 'f':
                SetArgument(args, "file", ReadShortFlagValue(allArgs, ref index, flag));
                break;
            case 'o':
                SetArgument(args, "output", ReadShortFlagValue(allArgs, ref index, flag));
                break;
            case 'v':
                args.Verbose = true;
                break;
            case 'h':
                args.ShowHelp = true;
                break;
            default:
                throw new ArgumentException($"Unknown option '-{flag}'");
        }
    }

    private static string ReadShortFlagValue(string[] allArgs, ref int index, char flag)
    {
        if (index + 1 >= allArgs.Length)
        {
            throw new ArgumentException($"Option '-{flag}' requires a value");
        }

        return allArgs[++index];
    }
}
