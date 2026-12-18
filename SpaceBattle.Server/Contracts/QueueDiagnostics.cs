namespace SpaceBattle.Server.Contracts;

public interface IQueueDiagnostics
{
    IReadOnlyList<QueuePartitionDiagnostics> GetDiagnostics();
    void MarkDequeued(QueuedCommand command);
}

public sealed record QueuePartitionDiagnostics(
    int Partition,
    long PendingCount,
    int? ChannelCount,
    IReadOnlyList<QueueGameDiagnostics> Games);

public sealed record QueueGameDiagnostics(string GameId, int PendingCount);
