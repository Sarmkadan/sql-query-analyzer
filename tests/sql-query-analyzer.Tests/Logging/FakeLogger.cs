#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace SqlQueryAnalyzer.Tests.Logging;

/// <summary>
/// In-memory <see cref="ILogger{T}"/> that records every log entry for assertions.
/// </summary>
public sealed class FakeLogger<T> : ILogger<T>
{
    private readonly List<LogEntry> _entries = [];
    private readonly object _gate = new();

    /// <summary>
    /// Snapshot of all entries written so far.
    /// </summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NoopScope.Instance;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        string? template = null;

        if (state is IReadOnlyList<KeyValuePair<string, object?>> list)
        {
            foreach (var kv in list)
            {
                if (kv.Key == "{OriginalFormat}")
                {
                    template = kv.Value as string;
                }
                else
                {
                    values[kv.Key] = kv.Value;
                }
            }
        }

        lock (_gate)
        {
            _entries.Add(new LogEntry(
                logLevel,
                eventId,
                formatter(state, exception),
                template,
                values,
                exception));
        }
    }

    /// <summary>
    /// A single recorded log entry.
    /// </summary>
    /// <param name="Level">Severity.</param>
    /// <param name="EventId">Event identifier.</param>
    /// <param name="Message">Rendered message.</param>
    /// <param name="Template">Original message template (e.g. "Plan loaded: {NodeCount}").</param>
    /// <param name="Values">Structured named values from the template.</param>
    /// <param name="Exception">Attached exception, if any.</param>
    public sealed record LogEntry(
        LogLevel Level,
        EventId EventId,
        string Message,
        string? Template,
        IReadOnlyDictionary<string, object?> Values,
        Exception? Exception);

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }
}
