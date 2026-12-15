using System.Threading.Channels;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

/// <summary>Result of an administrator's attempt to stop one partition.</summary>
public enum PartitionStopOutcome
{
    /// <summary>The partition's channel is completed; its worker leaves after the command it is executing.</summary>
    Stopped,

    /// <summary>The partition was already stopped; nothing changed.</summary>
    AlreadyStopped,

    /// <summary>Commands are waiting in the buffer and the stop was not forced: nothing changed.</summary>
    QueueNotEmpty
}

/// <summary>Consumer side of the partitioned queue: the background workers.</summary>
public interface ICommandQueueConsumer
{
    int PartitionCount { get; }
    ChannelReader<QueuedCommand> GetPartitionReader(int partition);

    /// <summary>Completes every partition: the server is shutting down.</summary>
    void Complete();

    /// <summary>False once <see cref="Complete"/> ran: the host is shutting down.</summary>
    bool IsAccepting { get; }

    IReadOnlyList<QueuedCommand> DrainRemaining();

    /// <summary>True while the partition is stopped by an administrator (as opposed to shutting down).</summary>
    bool IsPartitionStopped(int partition);

    /// <summary>
    /// Stops one partition; see PartitionedCommandQueue for the contract of <paramref name="force"/>
    /// and <paramref name="abandoned"/>.
    /// </summary>
    PartitionStopOutcome TryStopPartition(int partition, bool force, out IReadOnlyList<QueuedCommand> abandoned);

    /// <summary>Gives a stopped partition a fresh queue and wakes its worker. False when it already runs.</summary>
    bool TryStartPartition(int partition);

    /// <summary>Completes when the partition is started again; used by its worker loop.</summary>
    Task WaitForPartitionRestartAsync(int partition, CancellationToken cancellationToken = default);
}
