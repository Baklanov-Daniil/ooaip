using System.Threading.Channels;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;
public enum PartitionStopOutcome

{
    Stopped,
    AlreadyStopped,
    QueueNotEmpty
}
public interface ICommandQueueConsumer
{
    int PartitionCount { get; }

    ChannelReader<QueuedCommand> GetPartitionReader(int partition);
    void Complete();
    bool IsAccepting { get; }

    IReadOnlyList<QueuedCommand> DrainRemaining();
    bool IsPartitionStopped(int partition);
    PartitionStopOutcome TryStopPartition(int partition, bool force, out IReadOnlyList<QueuedCommand> abandoned);
    bool TryStartPartition(int partition);

    Task WaitForPartitionRestartAsync(int partition, CancellationToken cancellationToken = default);
}
