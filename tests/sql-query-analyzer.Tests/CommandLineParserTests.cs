#nullable enable

using FluentAssertions;
using SqlQueryAnalyzer.CLI;
using Xunit;

namespace SqlQueryAnalyzer.Tests;

/// <summary>
/// Tests for CommandLineParser covering malformed input, repeated options and quoted query text.
/// </summary>
public class CommandLineParserTests
{
    [Fact]
    public void Parse_NullArgs_ThrowsArgumentNullException()
    {
        var act = () => CommandLineParser.Parse(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Parse_EmptyArgs_ReturnsDefaultsAndFailsValidation()
    {
        var result = CommandLineParser.Parse(Array.Empty<string>());

        result.Query.Should().BeNull();
        result.QueryFile.Should().BeNull();
        result.OutputFormat.Should().Be("json");
        result.ShowHelp.Should().BeFalse();
        CommandLineArgumentsValidation.Validate(result)
            .Should().ContainSingle(p => p.Contains("--query or --query-file"));
    }

    [Theory]
    [InlineData("--query")]
    [InlineData("--query-file")]
    [InlineData("--threads")]
    [InlineData("--max-results")]
    [InlineData("--format")]
    [InlineData("-f")]
    [InlineData("-o")]
    public void Parse_OptionWithoutValueAtEnd_Throws(string option)
    {
        var args = new[] { "--report", option };

        var act = () => CommandLineParser.Parse(args);

        act.Should().Throw<ArgumentException>().WithMessage("*requires a value*");
    }

    [Theory]
    [InlineData("--query", "--verbose")]
    [InlineData("--format", "--report")]
    public void Parse_OptionFollowedByAnotherOption_Throws(string option, string next)
    {
        var args = new[] { option, next };

        var act = () => CommandLineParser.Parse(args);

        act.Should().Throw<ArgumentException>().WithMessage("*requires a value*");
    }

    [Theory]
    [InlineData("--threads", "abc")]
    [InlineData("--threads", "")]
    [InlineData("--threads", "4.5")]
    [InlineData("--max-results", "ten")]
    [InlineData("--threads=abc", null)]
    public void Parse_NonNumericIntegerOption_Throws(string option, string? value)
    {
        var args = value is null ? new[] { option } : new[] { option, value };

        var act = () => CommandLineParser.Parse(args);

        act.Should().Throw<ArgumentException>().WithMessage("*must be an integer*");
    }

    [Theory]
    [InlineData("--threads", "-1")]
    [InlineData("--threads=-4", null)]
    [InlineData("--threads", "0")]
    public void Parse_NegativeOrZeroThreadCount_ParsesAndFailsValidation(string option, string? value)
    {
        var args = value is null
            ? new[] { "--query", "SELECT 1", option }
            : new[] { "--query", "SELECT 1", option, value };

        var result = CommandLineParser.Parse(args);

        result.ThreadCount.Should().BeLessThan(1);
        CommandLineArgumentsValidation.Validate(result)
            .Should().ContainSingle(p => p.Contains("Thread count must be at least 1"));
    }

    [Fact]
    public void Parse_PositiveThreadCount_IsStored()
    {
        var result = CommandLineParser.Parse(new[] { "--query", "SELECT 1", "--threads", "3" });

        result.ThreadCount.Should().Be(3);
    }

    [Theory]
    [InlineData("--frobnicate")]
    [InlineData("--frobnicate=yes")]
    [InlineData("-x")]
    public void Parse_UnknownOption_Throws(string option)
    {
        var args = new[] { "--query", "SELECT 1", option };

        var act = () => CommandLineParser.Parse(args);

        act.Should().Throw<ArgumentException>().WithMessage("*Unknown option*");
    }

    [Fact]
    public void Parse_BooleanOptionWithEquals_Throws()
    {
        var act = () => CommandLineParser.Parse(new[] { "--verbose=true" });

        act.Should().Throw<ArgumentException>().WithMessage("*does not take a value*");
    }

    [Fact]
    public void Parse_RepeatedValueOption_LastValueWins()
    {
        var result = CommandLineParser.Parse(new[]
        {
            "--format", "csv", "--format=xml", "--query", "SELECT 1", "--query", "SELECT 2"
        });

        result.OutputFormat.Should().Be("xml");
        result.Query.Should().Be("SELECT 2");
    }

    [Fact]
    public void Parse_RepeatedBooleanOption_IsSetToTrue()
    {
        var result = CommandLineParser.Parse(new[] { "--batch", "--batch", "--query", "SELECT 1" });

        result.BatchMode.Should().BeTrue();
    }

    [Fact]
    public void Parse_QuotedQueryWithSpacesAndDashes_KeepsTextIntact()
    {
        const string query = "SELECT * FROM Orders o -- main table\nWHERE o.Id = 1";

        var separate = CommandLineParser.Parse(new[] { "--query", query });
        var inline = CommandLineParser.Parse(new[] { "--query=" + query });

        separate.Query.Should().Be(query);
        inline.Query.Should().Be(query);
    }

    [Fact]
    public void Parse_QueryStartingWithDashes_RequiresInlineForm()
    {
        const string query = "-- find recent orders\nSELECT 1";

        var act = () => CommandLineParser.Parse(new[] { "--query", query });
        var inline = CommandLineParser.Parse(new[] { "--query=" + query });

        act.Should().Throw<ArgumentException>().WithMessage("*--query=<value>*");
        inline.Query.Should().Be(query);
    }

    [Fact]
    public void Parse_VersionWithoutValue_SetsShowVersion()
    {
        var result = CommandLineParser.Parse(new[] { "--version" });

        result.ShowVersion.Should().BeTrue();
        result.SqlServerVersion.Should().Be("2019");
    }

    [Fact]
    public void Parse_VersionWithValue_SetsSqlServerVersion()
    {
        var result = CommandLineParser.Parse(new[] { "--version", "2022", "--query", "SELECT 1" });

        result.SqlServerVersion.Should().Be("2022");
        result.ShowVersion.Should().BeFalse();
    }

    [Fact]
    public void Parse_ShortFileFlagValueContainingEquals_IsNotReinterpretedAsOption()
    {
        var result = CommandLineParser.Parse(new[] { "-f", "data=1.sql", "--verbose" });

        result.QueryFile.Should().Be("data=1.sql");
        result.Verbose.Should().BeTrue();
    }
}
