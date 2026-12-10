using Microsoft.Extensions.Logging;

namespace SpaceBattle.Lib.Tests;

/// <summary>
/// Test-only logger provider that captures every log entry together with its attached
/// exception in a thread-safe list. Used to observe host startup failures deterministically:
/// Microsoft.Extensions.Hosting logs the real startup exception ("Hosting failed to start")
/// <em>before</em> Mvc.Testing's deferred host can dispose the service provider, so the cause
/// of a failed startup is always observable through the captured entries, even when the
/// surfaced exception is the framework's ObjectDisposedException race artifact
/// (see <c>ServerConfigurationTests.InvalidConfigurationPreventsServerStartup</c>).
/// </summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<CapturedLogEntry> _entries = [];

    public IReadOnlyList<CapturedLogEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToArray();
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (owner._entries)
            {
                owner._entries.Add(new CapturedLogEntry(category, logLevel, eventId, formatter(state, exception), exception));
            }
        }
    }
}

public sealed record CapturedLogEntry(
    string Category,
    LogLevel Level,
    EventId EventId,
    string Message,
    Exception? Exception = null);
