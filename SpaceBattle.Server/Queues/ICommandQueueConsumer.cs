using System.Threading.Channels;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

public interface ICommandQueueConsumer
{
    int PartitionCount { get; }
    ChannelReader<QueuedCommand> GetPartitionReader(int partition);
    void Complete();
    IReadOnlyList<QueuedCommand> DrainRemaining();
}
