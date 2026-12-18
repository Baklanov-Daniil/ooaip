using System.Collections.Concurrent;
using System.Text;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.CommandProcessing;

/// <summary>One entry of a game's command history (правки 18.12 №7).</summary>
public sealed record GameLogEntry(
    DateTimeOffset At,
    string Username,
    string CommandType,
    string? CommandId,
    string Status,
    string? Detail);

/// <summary>
/// Bounded in-memory journal of every command accepted for a game: who sent it, when, the
/// command type and how it ended. Feeds the downloadable game log ("история всех команд").
/// The per-game buffer is capped; the server log keeps the last N lines overall.
/// </summary>
public interface IGameJournalWriter
{
    void Record(string gameId, GameLogEntry entry);

    void ServerLine(string line);
}

public interface IGameJournalReader
{
    /// <summary>Plain-text game log: header plus one line per recorded command.</summary>
    string BuildGameLog(string gameId, IReadOnlyList<GameEventSnapshot>? tailEvents = null);

    /// <summary>Plain-text server log tail (last lines across all games and the server).</summary>
    string BuildServerLog();
}

public sealed class InMemoryGameJournal : IGameJournalWriter, IGameJournalReader
{
    // Восстановление/миграции не пишутся в лог игры — только судьба команд.
    private const int MaxEntriesPerGame = 5000;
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
            while (queue.Count > MaxEntriesPerGame)
                queue.Dequeue();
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

    public string BuildGameLog(string gameId, IReadOnlyList<GameEventSnapshot>? tailEvents = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Лог игры {gameId}");
        sb.AppendLine($"# сгенерирован {_timeProvider.GetUtcNow():yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();

        if (!_perGame.TryGetValue(gameId, out var queue))
        {
            sb.AppendLine("Команд в журнале нет.");
        }
        else
        {
            GameLogEntry[] entries;
            lock (queue) entries = queue.ToArray();

            sb.AppendLine($"## Команды ({entries.Length})");
            foreach (var e in entries)
            {
                var detail = string.IsNullOrEmpty(e.Detail) ? "" : $" :: {e.Detail}";
                sb.AppendLine($"{e.At:HH:mm:ss.fff} {e.Username,-10} {e.CommandType,-12} [{e.Status}]{detail}");
            }
        }

        if (tailEvents is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine($"## Последние события игры ({tailEvents.Count})");
            foreach (var ev in tailEvents)
                sb.AppendLine($"{ev.Tick,5} тик {ev.Type,-14} {ev.Actor ?? "-"} -> {ev.Target ?? "-"} @({ev.X},{ev.Y}) {ev.Message}");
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
}
