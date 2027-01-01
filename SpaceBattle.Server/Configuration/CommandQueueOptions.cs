using SpaceBattle.Server.Queues;

namespace SpaceBattle.Server.Configuration;

public sealed class CommandQueueOptions
{
    public int CapacityPerWorker { get; set; } = 1024;
    public QueueFullPolicy FullPolicy { get; set; } = QueueFullPolicy.Reject;
    public int EnqueueTimeoutMilliseconds { get; set; } = 500;
}
