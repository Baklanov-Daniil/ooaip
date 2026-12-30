using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

using SpaceBattle.Server.Contracts;
namespace SpaceBattle.Server.CommandProcessing;
public sealed record GameLogEntry(
    DateTimeOffset At,
    string Username,
    string CommandType,
    string? CommandId,
    string Status,
    string? Detail,
    string? Target = null,
    string? Parameters = null,
    long? Sequence = null,
    int? Partition = null);
public interface IGameJournalWriter
{
    void Record(string gameId, GameLogEntry entry);
    void ServerLine(string line);
}

public interface IGameJournalReader
{

    string BuildGameLog(
        string gameId,
        IReadOnlyList<GameEventSnapshot>? tailEvents = null,
        IReadOnlyList<(DateTimeOffset At, GameEventSnapshot Event)>? fullEvents = null);
    string BuildServerLog();
}

public sealed class InMemoryGameJournal : IGameJournalWriter, IGameJournalReader
{
    private const int MaxServerLines = 2000;
    private readonly ConcurrentDictionary<string, Queue<GameLogEntry>> _perGame = new();
    private readonly Queue<string> _serverLines = new();
    private readonly Lock _serverLock = new();
    private readonly TimeProvider _timeProvider;

    public InMemoryGameJournal(TimeProvider timeProvider) => _timeProvider = timeProvider;
    public void Record(string gameId, GameLogEntry entry)
    {
        var queue = _perGame.GetOrAdd(gameId, _ => new Queue<GameLogEntry>());

        lock (queue)

        {
            queue.Enqueue(entry);
        }
    }
    public void ServerLine(string line)
    {
        lock (_serverLock)
        {
            _serverLines.Enqueue($"{_timeProvider.GetUtcNow():HH:mm:ss.fff} {line}");
            while (_serverLines.Count > MaxServerLines)
                _serverLines.Dequeue();
        }

    }
    public string BuildGameLog(
        string gameId,
        IReadOnlyList<GameEventSnapshot>? tailEvents = null,
        IReadOnlyList<(DateTimeOffset At, GameEventSnapshot Event)>? fullEvents = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Лог игры {gameId}");
        sb.AppendLine($"# сгенерирован {_timeProvider.GetUtcNow():yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();
        GameLogEntry[] entries = [];
        if (_perGame.TryGetValue(gameId, out var queue))
        {
            lock (queue) entries = queue.ToArray();
        }
        sb.AppendLine($"## Команды ({entries.Length})");
        if (entries.Length == 0)
            sb.AppendLine("Команд в журнале нет.");
        foreach (var e in entries.OrderBy(entry => entry.At))
        {
            var detail = TextOr(e.Detail, " :: ");
            var target = $"корабль {e.Target ?? e.Username}";
            if (e.Username == "__system__" || e.Username == "система")
                target = "система игры";
            var parameters = e.Parameters;
            if (string.IsNullOrEmpty(parameters))
                parameters = "{}";
            var sequence = TextOr(e.Sequence?.ToString(), " seq=");
            var partition = TextOr(e.Partition?.ToString(), " worker=#");
            sb.AppendLine(
                $"{e.At:yyyy-MM-dd HH:mm:ss.fff} UTC от {e.Username} -> {target} | команда={e.CommandType} | параметры={parameters} | id={e.CommandId ?? "-"}{sequence}{partition} | статус={e.Status}{detail}");
        }
        if (tailEvents is { Count: > 0 } || fullEvents is { Count: > 0 })
        {
            var allEvents = fullEvents?.ToArray() ?? tailEvents?.Select(ev => (_timeProvider.GetUtcNow(), ev)).ToArray() ?? [];
            sb.AppendLine();
            sb.AppendLine($"## События игры (полная история: {allEvents.Length})");

            foreach (var (at, ev) in allEvents)
                sb.AppendLine($"{at:yyyy-MM-dd HH:mm:ss.fff} UTC тик {ev.Tick,5} {ev.Type,-14} {ev.Actor ?? "-"} -> {ev.Target ?? "-"} @({ev.X},{ev.Y}) {ev.Message}");
            var recentEvents = allEvents.TakeLast(20).ToArray();
            sb.AppendLine();
            sb.AppendLine($"## Последние события игры ({recentEvents.Length})");
            foreach (var (at, ev) in recentEvents)
                sb.AppendLine($"{at:yyyy-MM-dd HH:mm:ss.fff} UTC тик {ev.Tick,5} {ev.Type,-14} {ev.Actor ?? "-"} -> {ev.Target ?? "-"} @({ev.X},{ev.Y}) {ev.Message}");
        }
        return sb.ToString();
    }
    public string BuildServerLog()
    {
        string[] lines;
        lock (_serverLock) lines = _serverLines.ToArray();
        var sb = new StringBuilder();
        sb.AppendLine("# Лог сервера SpaceBattle.Server (последние строки)");
        sb.AppendLine($"# сгенерирован {_timeProvider.GetUtcNow():yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();
        foreach (var line in lines)
            sb.AppendLine(line);
        return sb.ToString();
    }
    private static string TextOr(string? value, string prefix)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        return prefix + value;
    }
}
public sealed class GameJournalLoggerProvider(IGameJournalWriter journal) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new GameJournalLogger(journal, categoryName);
    public void Dispose() { }
    private sealed class GameJournalLogger(IGameJournalWriter journal, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information && logLevel != LogLevel.None;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var message = formatter(state, exception);
            if (exception is not null)
                message = $"{message} | {exception}";
            journal.ServerLine($"[{logLevel}] {categoryName}: {message}");
        }
    }

}
