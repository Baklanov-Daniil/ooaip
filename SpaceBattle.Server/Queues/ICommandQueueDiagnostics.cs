namespace SpaceBattle.Server.Queues;

/// <summary>
/// Live snapshot of one partition's bounded command queue. PeakDepth is the largest depth seen
/// since server start: a worker that keeps up empties the queue between two admin polls, so the
/// current depth alone always shows an idle queue. Stopped marks a partition halted by an
/// administrator: it takes no commands until it is started again.
/// </summary>
public sealed record PartitionQueueStats(
    int Index,
    int Depth,
    int Capacity,
    long EnqueuedTotal,
    long RejectedTotal,
    long PeakDepth,
    bool Stopped = false);

/// <summary>
/// Read-side diagnostics of the partitioned command queue for the admin panel
/// (queue depth and load per worker). Segregated from the producer/consumer roles.
/// </summary>
public interface ICommandQueueDiagnostics
{
    int PartitionCount { get; }

    int CapacityPerWorker { get; }

    IReadOnlyList<PartitionQueueStats> GetPartitionStats();

    /// <summary>
    /// Depth of the command queue per game id: how many commands of that game are waiting in the
    /// partition buffers right now. A game with stopped ticks accumulates them here. Cheap
    /// snapshot: iterates the partitions' channel readers once.
    /// </summary>
    IReadOnlyDictionary<string, int> GetGameQueueDepths();
}
