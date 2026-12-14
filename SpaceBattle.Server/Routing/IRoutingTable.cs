using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Server.Routing;

/// <summary>One row of the routing table: a game's key and the partition (worker) that owns it.</summary>
public sealed record GameRoute(EntityKey Key, int Partition);

/// <summary>
/// Routing table "game key → worker partition". Rows are written when a game is registered
/// (the key hash is computed once, there) and are the single place that decides which worker
/// a game's commands go to, so a migration only has to re-point one row.
/// </summary>
public interface IRoutingTable
{
    int PartitionCount { get; }

    /// <summary>Number of rows currently in the table.</summary>
    int Count { get; }

    /// <summary>
    /// Partition of a game given by name or key. A game that is not in the table yet (for example
    /// one created before the table existed) is registered on the fly by its hash.
    /// </summary>
    int Resolve(string gameIdOrKey);

    /// <summary>Partition of a registered key; unregistered keys fall back to hash % partition count.</summary>
    int PartitionOf(in EntityKey key);

    /// <summary>Row for a game given by name or key; false when the game is not in the table.</summary>
    bool TryGet(string gameIdOrKey, [NotNullWhen(true)] out GameRoute? route);

    /// <summary>
    /// Registers a game under its key with partition = key hash % partition count. Registering
    /// an already registered game is idempotent and keeps its current partition (it may have been
    /// migrated). Fails when a different game already occupies the same key hash.
    /// </summary>
    bool TryRegister(string gameId, [NotNullWhen(true)] out GameRoute? route, [NotNullWhen(false)] out string? error);

    /// <summary>
    /// Re-points a registered row to another partition. False when the game is not registered;
    /// this is the only write a migration performs.
    /// </summary>
    bool TryReassign(in EntityKey key, int partition);

    /// <summary>True while the partition (worker) is stopped by an administrator.</summary>
    bool IsPartitionStopped(int partition);

    /// <summary>Marks a partition stopped or running; new games land only on running partitions.</summary>
    void SetPartitionStopped(int partition, bool stopped);

    /// <summary>Number of partitions whose worker is not stopped.</summary>
    int RunningPartitionCount { get; }
}
