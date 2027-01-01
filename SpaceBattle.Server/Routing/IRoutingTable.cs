using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Server.Routing;
public sealed record GameRoute(EntityKey Key, int Partition);

public interface IRoutingTable
{
    int PartitionCount { get; }
    int Count { get; }
    int Resolve(string gameIdOrKey);
    int PartitionOf(in EntityKey key);
    bool TryGet(string gameIdOrKey, [NotNullWhen(true)] out GameRoute? route);

    bool TryRegister(string gameId, [NotNullWhen(true)] out GameRoute? route, [NotNullWhen(false)] out string? error);
    bool TryReassign(in EntityKey key, int partition);
    bool IsPartitionStopped(int partition);
    void SetPartitionStopped(int partition, bool stopped);
    int RunningPartitionCount { get; }
}
