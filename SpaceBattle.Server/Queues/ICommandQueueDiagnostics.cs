namespace SpaceBattle.Server.Queues;

/// <summary>Live snapshot of one partition's bounded command queue.</summary>
public sealed record PartitionQueueStats(
    int Index,
    int Depth,
    int Capacity,
    long EnqueuedTotal,
    long RejectedTotal);

/// <summary>
/// Read-side diagnostics of the partitioned command queue for the admin panel
/// (queue depth and load per worker). Segregated from the producer/consumer roles.
/// </summary>
public interface ICommandQueueDiagnostics
{
    int PartitionCount { get; }

    int CapacityPerWorker { get; }

    IReadOnlyList<PartitionQueueStats> GetPartitionStats();
}
