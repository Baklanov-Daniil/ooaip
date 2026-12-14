using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Routing;

/// <summary>
/// Hash-routing table backed by a ConcurrentDictionary keyed by the 64-bit game key hash.
/// A game's partition is <c>hash % partition count</c> when it is first registered and stays
/// in the table until it is re-pointed by a migration; requests by key look the row up by hash
/// directly and never re-hash a name.
/// </summary>
public sealed class HashRoutingTable : IRoutingTable
{
    private readonly ConcurrentDictionary<ulong, GameRoute> _routes = new();
    private readonly int[] _stopped;

    [ActivatorUtilitiesConstructor]
    public HashRoutingTable(IOptions<ServerOptions> options)
        : this(options.Value.Workers.WorkerCount)
    {
    }

    public HashRoutingTable(int partitionCount)
    {
        if (partitionCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(partitionCount), "Partition count must be positive.");

        PartitionCount = partitionCount;
        _stopped = new int[partitionCount];
    }

    public int PartitionCount { get; }

    public int Count => _routes.Count;

    public bool IsPartitionStopped(int partition) =>
        (uint)partition < (uint)_stopped.Length && Volatile.Read(ref _stopped[partition]) == 1;

    public int RunningPartitionCount => _stopped.Count(static stopped => Volatile.Read(ref stopped) == 0);

    public void SetPartitionStopped(int partition, bool stopped)
    {
        if ((uint)partition >= (uint)_stopped.Length)
            throw new ArgumentOutOfRangeException(nameof(partition));

        Volatile.Write(ref _stopped[partition], stopped ? 1 : 0);
    }

    public int Resolve(string gameIdOrKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameIdOrKey);

        if (EntityKey.TryParse(gameIdOrKey, out var parsed))
        {
            // A key addresses a row directly; a key that was never registered still routes deterministically.
            return _routes.TryGetValue(parsed.Hash, out var byKey) ? byKey.Partition : DefaultPartition(parsed.Hash);
        }

        var key = EntityKey.ForGame(gameIdOrKey);
        return _routes.GetOrAdd(key.Hash, (_, k) => new GameRoute(k, DefaultPartition(k.Hash)), key).Partition;
    }

    public int PartitionOf(in EntityKey key) =>
        _routes.TryGetValue(key.Hash, out var route) ? route.Partition : DefaultPartition(key.Hash);

    public bool TryGet(string gameIdOrKey, [NotNullWhen(true)] out GameRoute? route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameIdOrKey);

        if (EntityKey.TryParse(gameIdOrKey, out var parsed))
            return _routes.TryGetValue(parsed.Hash, out route);

        var hash = EntityKey.HashOf(gameIdOrKey);
        if (_routes.TryGetValue(hash, out var byName) && string.Equals(byName.Key.Name, gameIdOrKey, StringComparison.Ordinal))
        {
            route = byName;
            return true;
        }

        route = null;
        return false;
    }

    public bool TryRegister(string gameId, [NotNullWhen(true)] out GameRoute? route, [NotNullWhen(false)] out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        var key = EntityKey.ForGame(gameId);
        if (_routes.TryGetValue(key.Hash, out var existing))
        {
            if (string.Equals(existing.Key.Name, gameId, StringComparison.Ordinal))
            {
                route = existing;
                error = null;
                return true;
            }

            // A different game hashes to the same 64-bit key: never merge two games into one row.
            route = null;
            error = $"Game key collision for '{gameId}': another game occupies the same key hash.";
            return false;
        }

        route = _routes.GetOrAdd(key.Hash, (_, k) => new GameRoute(k, DefaultPartition(k.Hash)), key);
        error = null;
        return true;
    }

    public bool TryReassign(in EntityKey key, int partition)
    {
        if ((uint)partition >= (uint)PartitionCount)
            throw new ArgumentOutOfRangeException(nameof(partition));

        if (!_routes.TryGetValue(key.Hash, out var current) || current.Key != key)
            return false;

        return _routes.TryUpdate(key.Hash, current with { Partition = partition }, current);
    }

    /// <summary>
    /// Where a game lands when it is first registered: <c>hash % partition count</c>, or the next
    /// running partition after it when that one is stopped (a stopped worker takes no commands).
    /// When every partition is stopped the plain hash is returned: nothing can be queued anywhere.
    /// </summary>
    private int DefaultPartition(ulong hash)
    {
        var start = (int)(hash % (uint)PartitionCount);
        for (var offset = 0; offset < PartitionCount; offset++)
        {
            var candidate = (start + offset) % PartitionCount;
            if (!IsPartitionStopped(candidate))
                return candidate;
        }

        return start;
    }
}
