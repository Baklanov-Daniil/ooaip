namespace SpaceBattle.Server.Queues;

public enum QueueFullPolicy
{
    Reject,
    Wait
}

public enum QueueEnqueueOutcome
{
    Enqueued,
    QueueFull,
    ShuttingDown,
    ClientCancelled,
    Blocked,

    PartitionStopped
}
