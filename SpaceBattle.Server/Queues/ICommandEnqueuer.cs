using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

public interface ICommandEnqueuer : ICommandQueueState
{
    ValueTask<QueueEnqueueOutcome> EnqueueAsync(QueuedCommand command, CancellationToken cancellationToken);
}
