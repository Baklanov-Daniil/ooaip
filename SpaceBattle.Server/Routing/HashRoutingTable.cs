using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Routing;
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

        Volatile.Write(ref _stopped[partition], Flag(stopped));
    }
    public int Resolve(string gameIdOrKey)

    {

        ArgumentException.ThrowIfNullOrWhiteSpace(gameIdOrKey);

        if (EntityKey.TryParse(gameIdOrKey, out var parsed))
        {

            if (_routes.TryGetValue(parsed.Hash, out var byKey))
                return byKey.Partition;
            return DefaultPartition(parsed.Hash);

        }
        var key = EntityKey.ForGame(gameIdOrKey);
        return _routes.GetOrAdd(key.Hash, (_, k) => new GameRoute(k, DefaultPartition(k.Hash)), key).Partition;
    }

    public int PartitionOf(in EntityKey key)
    {
        if (_routes.TryGetValue(key.Hash, out var route))
            return route.Partition;
        return DefaultPartition(key.Hash);
    }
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
    private static int Flag(bool value)
    {
        if (value)
            return 1;
        return 0;
    }

    private int DefaultPartition(ulong hash)
    {
        var start = (int)(hash % (uint)PartitionCount);
        return Enumerable.Range(0, PartitionCount)
            .Select(offset => (start + offset) % PartitionCount)
            .FirstOrDefault(partition => !IsPartitionStopped(partition), start);
    }
}
