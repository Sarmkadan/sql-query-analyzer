#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using SqlQueryAnalyzer.Services;
using Xunit;

namespace SqlQueryAnalyzer.Tests;

/// <summary>
/// Provides unit tests for the <see cref="SlowQueryLogParser"/> class.
/// Tests parsing functionality for MySQL and PostgreSQL slow query logs.
/// </summary>
public class SlowQueryLogParserTests
{
	/// <summary>
	/// System under test - instance of <see cref="SlowQueryLogParser"/> used for testing.
	/// </summary>
	private readonly SlowQueryLogParser _sut;

	/// <summary>
	/// Initializes a new instance of the <see cref="SlowQueryLogParserTests"/> class.
	/// </summary>
	public SlowQueryLogParserTests()
	{
		var logger = new Mock<ILogger<SlowQueryLogParser>>();
		_sut = new SlowQueryLogParser(logger.Object);
	}

	/// <summary>
	/// Runs the action with a non-UTC culture (de-DE) as the current culture and restores the original afterwards.
	/// </summary>
	private static async Task<T> RunInGermanCultureAsync<T>(Func<Task<T>> action)
	{
		var originalCulture = CultureInfo.CurrentCulture;
		var originalUiCulture = CultureInfo.CurrentUICulture;
		var germanCulture = new CultureInfo("de-DE");
		CultureInfo.CurrentCulture = germanCulture;
		CultureInfo.CurrentUICulture = germanCulture;
		try
		{
			return await action();
		}
		finally
		{
			CultureInfo.CurrentCulture = originalCulture;
			CultureInfo.CurrentUICulture = originalUiCulture;
		}
	}

	/// <summary>
	/// Tests that a MySQL '# Time:' value with a 'Z' suffix is parsed to the exact UTC instant, regardless of culture.
	/// </summary>
	[Fact]
	public async Task ParseMySqlLogAsync_WithZSuffixAndNonUtcCulture_ReturnsExactUtcTimestamp()
	{
		const string log = """
# Time: 2024-01-15T10:30:00.000000Z
# User@Host: app[app] @ localhost [] Id: 123
# Query_time: 1.000000 Lock_time: 0.000000 Rows_sent: 1 Rows_examined: 10
SELECT 1;
""";

		var entries = await RunInGermanCultureAsync(() => _sut.ParseMySqlLogAsync(log));

		entries.Should().ContainSingle();
		entries[0].Timestamp.Should().Be(new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc));
		entries[0].Timestamp.Kind.Should().Be(DateTimeKind.Utc);
	}

	/// <summary>
	/// Tests that a MySQL '# Time:' value without a zone is taken as UTC, not as host-local time.
	/// </summary>
	[Fact]
	public async Task ParseMySqlLogAsync_WithoutZoneAndNonUtcCulture_AssumesUtc()
	{
		const string log = """
# Time: 2024-01-15T10:30:00.000000
# User@Host: app[app] @ localhost [] Id: 123
# Query_time: 1.000000 Lock_time: 0.000000 Rows_sent: 1 Rows_examined: 10
SELECT 1;
""";

		var entries = await RunInGermanCultureAsync(() => _sut.ParseMySqlLogAsync(log));

		entries.Should().ContainSingle();
		entries[0].Timestamp.Should().Be(new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc));
		entries[0].Timestamp.Kind.Should().Be(DateTimeKind.Utc);
	}

	/// <summary>
	/// Tests that a PostgreSQL timestamp with the 'UTC' zone abbreviation is parsed to the exact UTC instant.
	/// </summary>
	[Fact]
	public async Task ParsePostgreSqlLogAsync_WithUtcAbbreviationAndNonUtcCulture_ReturnsExactUtcTimestamp()
	{
		const string log = "2024-01-15 10:30:00.123 UTC [12345] app@mydb LOG: duration: 1234.567 ms statement: SELECT 1;";

		var entries = await RunInGermanCultureAsync(() => _sut.ParsePostgreSqlLogAsync(log));

		entries.Should().ContainSingle();
		entries[0].Timestamp.Should().Be(new DateTime(2024, 1, 15, 10, 30, 0, 123, DateTimeKind.Utc));
		entries[0].Timestamp.Kind.Should().Be(DateTimeKind.Utc);
	}

	/// <summary>
	/// Tests that a PostgreSQL timestamp with a numeric '+02' offset is converted to the exact UTC instant.
	/// </summary>
	[Fact]
	public async Task ParsePostgreSqlLogAsync_WithPlusTwoOffsetAndNonUtcCulture_ReturnsExactUtcTimestamp()
	{
		const string log = "2024-01-15 12:30:00.123 +02 [12345] app@mydb LOG: duration: 1234.567 ms statement: SELECT 1;";

		var entries = await RunInGermanCultureAsync(() => _sut.ParsePostgreSqlLogAsync(log));

		entries.Should().ContainSingle();
		entries[0].Timestamp.Should().Be(new DateTime(2024, 1, 15, 10, 30, 0, 123, DateTimeKind.Utc));
		entries[0].Timestamp.Kind.Should().Be(DateTimeKind.Utc);
	}

	/// <summary>
	/// Tests parsing of MySQL slow query log entries.
	/// </summary>
	[Fact]
	public async Task ParseMySqlLogAsync_WithValidLog_ParsesEntries()
	{
		const string log = """
# Time: 2024-01-15T10:30:00.000000Z
# User@Host: app[app] @ localhost [] Id: 123
# Query_time: 2.345678 Lock_time: 0.001234 Rows_sent: 5 Rows_examined: 50000
use mydb;
SELECT * FROM Orders WHERE CustomerId = 1;
""";

		var entries = await _sut.ParseMySqlLogAsync(log);

		entries.Should().ContainSingle();
		entries[0].Duration.TotalSeconds.Should().BeApproximately(2.345678, 0.000001);
		entries[0].RowsExamined.Should().Be(50000);
		entries[0].RowsSent.Should().Be(5);
	}

	/// <summary>
	/// Tests parsing of PostgreSQL slow query log entries.
	/// </summary>
	[Fact]
	public async Task ParsePostgreSqlLogAsync_WithValidLog_ParsesDuration()
	{
		const string log = "2024-01-15 10:30:00.123 UTC [12345] app@mydb LOG: duration: 1234.567 ms statement: SELECT * FROM orders;";

		var entries = await _sut.ParsePostgreSqlLogAsync(log);

		entries.Should().ContainSingle();
		entries[0].Duration.TotalMilliseconds.Should().BeApproximately(1234.567, 0.001);
		entries[0].Database.Should().Be("mydb");
	}

	/// <summary>
	/// Tests that a SQL Server export row maps avg_rows to RowsExamined and leaves RowsSent at zero.
	/// </summary>
	[Fact]
	public async Task ParseSqlServerLogAsync_WithValidRow_MapsRowsExaminedFromAvgRows()
	{
		const string log = "timestamp\tquery_text\tduration_ms\texecution_count\tavg_rows\n2024-01-15 10:30:00\tSELECT * FROM Orders\t2345.5\t12\t50000";

		var entries = await _sut.ParseSqlServerLogAsync(log);

		entries.Should().ContainSingle();
		entries[0].RowsExamined.Should().Be(50000);
		entries[0].RowsSent.Should().Be(0);
		entries[0].Metadata["avg_rows"].Should().Be("50000");
		entries[0].Metadata["execution_count"].Should().Be("12");
	}

	/// <summary>
	/// Tests that a SQL Server row with an unparseable timestamp keeps the entry, uses DateTime.MinValue, and logs a warning.
	/// </summary>
	[Fact]
	public async Task ParseSqlServerLogAsync_WithMalformedTimestamp_UsesMinValueAndLogsWarning()
	{
		var logger = new Mock<ILogger<SlowQueryLogParser>>();
		var sut = new SlowQueryLogParser(logger.Object);
		const string log = "timestamp\tquery_text\tduration_ms\texecution_count\tavg_rows\nnot-a-date\tSELECT 1\t10.0\t1\t1";

		var entries = await sut.ParseSqlServerLogAsync(log);

		entries.Should().ContainSingle();
		entries[0].Timestamp.Should().Be(DateTime.MinValue);
		logger.Verify(
			l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
			Times.Once);
	}
}