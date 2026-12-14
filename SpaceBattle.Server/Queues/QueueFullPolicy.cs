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

    /// <summary>The target game is frozen for a migration: the command was not queued.</summary>
    Blocked,

    /// <summary>The partition (worker) that owns this game is stopped by an administrator.</summary>
    PartitionStopped
}
