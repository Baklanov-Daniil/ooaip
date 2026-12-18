namespace SpaceBattle.Server.Queues;
public sealed record PartitionQueueStats(
    int Index,
    int Depth,
    int Capacity,
    long EnqueuedTotal,
    long RejectedTotal,

    long PeakDepth,
    bool Stopped = false);
public interface ICommandQueueDiagnostics
{
    int PartitionCount { get; }
    int CapacityPerWorker { get; }
    IReadOnlyList<PartitionQueueStats> GetPartitionStats();
    IReadOnlyDictionary<string, int> GetGameQueueDepths();
}
