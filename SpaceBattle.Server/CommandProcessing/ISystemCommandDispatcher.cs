using SpaceBattle.Server.Queues;

namespace SpaceBattle.Server.CommandProcessing;

public sealed record SystemCommandDispatchResult(
    QueueEnqueueOutcome Outcome,
    string? CommandId,
    long? Ack,
    int? RoutingHash);

public interface ISystemCommandDispatcher
{
    ValueTask<SystemCommandDispatchResult> DispatchAsync(
        string gameId,
        string commandType,
        object? args,
        CancellationToken cancellationToken,
        bool trackStatus = true);
}
