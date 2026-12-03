namespace SpaceBattle.Server.Routing;

public interface IRoutingTable
{
    int PartitionCount { get; }
    int Resolve(string gameId);
}
