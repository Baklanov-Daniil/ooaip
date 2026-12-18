using Microsoft.Extensions.Logging;

namespace SpaceBattle.Lib.Tests;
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
