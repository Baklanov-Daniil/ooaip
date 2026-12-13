using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace SpaceBattle.Server.Routing;

/// <summary>One completed migration of a game between two workers (partitions).</summary>
public sealed record GameMigrationRecord(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("from_partition")] int FromPartition,
    [property: JsonPropertyName("to_partition")] int ToPartition,
    [property: JsonPropertyName("requested_at")] DateTimeOffset RequestedAt,
    [property: JsonPropertyName("completed_at")] DateTimeOffset CompletedAt);

/// <summary>Bounded append-only journal of completed game migrations, shown in the admin panel.</summary>
public interface IGameMigrationJournal
{
    void Record(GameMigrationRecord record);

    /// <summary>Newest first.</summary>
    IReadOnlyList<GameMigrationRecord> GetRecent();
}

public sealed class InMemoryGameMigrationJournal : IGameMigrationJournal
{
    public const int DefaultCapacity = 100;

    private readonly ConcurrentQueue<GameMigrationRecord> _records = new();
    private readonly int _capacity;

    public InMemoryGameMigrationJournal(int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
    }

    public void Record(GameMigrationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        _records.Enqueue(record);
        while (_records.Count > _capacity && _records.TryDequeue(out _))
        {
            // Drop the oldest entries so the journal stays bounded.
        }
    }

    public IReadOnlyList<GameMigrationRecord> GetRecent()
    {
        var snapshot = _records.ToArray();
        Array.Reverse(snapshot);
        return snapshot;
    }
}
