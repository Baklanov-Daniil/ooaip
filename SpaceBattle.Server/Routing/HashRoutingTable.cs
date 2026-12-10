using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Routing;

public sealed class HashRoutingTable : IRoutingTable
{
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
    }

    public int PartitionCount { get; }

    public int Resolve(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        // Deterministic FNV-1a 32-bit hash so a gameId always routes to the same partition.
        unchecked
        {
            uint hash = 2166136261u;
            foreach (var ch in gameId)
            {
                hash ^= ch;
                hash *= 16777619u;
            }

            return (int)(hash % (uint)PartitionCount);
        }
    }
}
