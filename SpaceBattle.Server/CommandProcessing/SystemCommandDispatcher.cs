using System.Text.Json;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.CommandProcessing;

public sealed class SystemCommandDispatcher(
    ICommandEnqueuer enqueuer,
    ISequenceGenerator sequenceGenerator,
    IRoutingTable routingTable,
    ICommandStatusWriter statusWriter,
    TimeProvider timeProvider) : ISystemCommandDispatcher
{
    private static readonly JsonElement EmptyArgs = CreateEmptyArgs();

    public async ValueTask<SystemCommandDispatchResult> DispatchAsync(
        string gameId,
        string commandType,
        object? args,
        CancellationToken cancellationToken,
        bool trackStatus = true)
    {
        if (!enqueuer.IsAccepting)
            return new SystemCommandDispatchResult(QueueEnqueueOutcome.ShuttingDown, null, null, null);

        var commandId = $"sys-{Guid.NewGuid():N}";
        var sequence = sequenceGenerator.Next();
        var partition = routingTable.Resolve(gameId);
        var argsElement = args is null
            ? EmptyArgs
            : JsonSerializer.SerializeToElement(args);

        var envelope = new CommandEnvelope("__system__", gameId, new CommandPayload(commandType, argsElement));
        var queued = new QueuedCommand(
            commandId,
            sequence,
            partition,
            envelope,
            timeProvider.GetUtcNow(),
            IsSystemCommand: true);

        if (trackStatus)
        {
            statusWriter.RegisterQueued(queued);
        }

        var outcome = await enqueuer.EnqueueAsync(queued, cancellationToken).ConfigureAwait(false);
        if (outcome != QueueEnqueueOutcome.Enqueued && trackStatus)
        {
            statusWriter.Remove(commandId);
        }

        return outcome == QueueEnqueueOutcome.Enqueued
            ? new SystemCommandDispatchResult(outcome, commandId, sequence, partition)
            : new SystemCommandDispatchResult(outcome, null, null, null);
    }

    private static JsonElement CreateEmptyArgs()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}
