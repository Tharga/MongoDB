using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace Tharga.MongoDB.Tests.Support;

/// <summary>
/// Keeps each log line with its level and its exception's <c>ToString()</c>, for tests that check what reaches the logs
/// (a driver message, for instance, shows only in the exception). <see cref="ListLogger"/> keeps the message alone.
/// </summary>
internal sealed class CapturingLogger : ILogger
{
    private readonly List<string> _entries = [];

    public string[] Entries
    {
        get { lock (_entries) return _entries.ToArray(); }
    }

    public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
    {
        lock (_entries) _entries.Add($"{logLevel}: {formatter(state, exception)} {exception}");
    }
}

internal sealed class CapturingLoggerProvider(CapturingLogger logger) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => logger;

    public void Dispose()
    {
    }
}
