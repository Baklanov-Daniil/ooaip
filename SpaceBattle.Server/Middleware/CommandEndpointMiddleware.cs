using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Middleware;

public sealed class CommandEndpointMiddleware(
    RequestDelegate next,
    ICommandEnqueuer enqueuer,
    ISequenceGenerator sequenceGenerator,
    IRoutingTable routingTable,
    ICommandStatusWriter statusWriter,
    TimeProvider timeProvider,
    ILogger<CommandEndpointMiddleware> logger,
    ServerMaintenanceState? maintenance = null) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPath(context))
        {
            await Next(context);
            return;
        }

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.Headers.Allow = HttpMethods.Post;
            await WriteErrorAsync(context, StatusCodes.Status405MethodNotAllowed, "Method not allowed");
            return;
        }

        if (!enqueuer.IsAccepting)
        {
            logger.LogWarning("Rejected command: server is shutting down");
            await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, "Server is shutting down", retryAfterSeconds: 1);
            return;
        }

        // Dump/restore (ТЗ 2.3): while a consistent copy is being taken, no command is admitted,
        // so the queues drain and the sessions do not change under the dump.
        if (maintenance is { IsSuspended: true })
        {
            logger.LogWarning("Rejected command: {Reason} is in progress", maintenance.Reason);
            await WriteErrorAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                $"Server is in maintenance ({maintenance.Reason}); retry in a second",
                retryAfterSeconds: 1);
            return;
        }

        var state = State(context);
        var envelope = state.Envelope!;
        var commandId = Guid.NewGuid().ToString("N");
        var sequence = sequenceGenerator.Next();

        // A resolved session is addressed by its key: a row lookup by hash in the routing table.
        var partition = state.Game is { } session
            ? routingTable.PartitionOf(session.GameKey)
            : routingTable.Resolve(envelope.GameId);
        var queuedCommand = new QueuedCommand(
            commandId,
            sequence,
            partition,
            envelope,
            timeProvider.GetUtcNow());

        // Register Queued state before writing to the channel so the worker never races ahead of registration.
        statusWriter.RegisterQueued(queuedCommand);

        var outcome = await enqueuer.EnqueueAsync(queuedCommand, context.RequestAborted);
        switch (outcome)
        {
            case QueueEnqueueOutcome.Enqueued:
                logger.LogInformation(
                    "Accepted command {CommandId} (seq={Sequence}, game={GameId}, type={CommandType}, partition={Partition})",
                    commandId,
                    sequence,
                    envelope.GameId,
                    envelope.Command.Type,
                    partition);

                var statusUrl = $"/commands/{commandId}";
                context.Response.StatusCode = StatusCodes.Status202Accepted;
                context.Response.Headers.Location = statusUrl;

                var response = new CommandAcceptedResponse(
                    commandId,
                    sequence,
                    partition,
                    "queued",
                    statusUrl);

                try
                {
                    await context.Response.WriteAsJsonAsync(response, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // Command is already accepted and enqueued; background worker will complete it.
                    logger.LogInformation(
                        "Client disconnected after command {CommandId} (game={GameId}) was enqueued",
                        commandId,
                        envelope.GameId);
                }
                return;

            case QueueEnqueueOutcome.QueueFull:
                await RejectAsync(
                    context,
                    commandId,
                    LogLevel.Warning,
                    "Rejected command {CommandId} (game={GameId}, type={CommandType}): partition {Partition} queue is full",
                    "Command queue is full",
                    commandId,
                    envelope.GameId,
                    envelope.Command.Type,
                    partition);
                return;

            case QueueEnqueueOutcome.ShuttingDown:
                await RejectAsync(
                    context,
                    commandId,
                    LogLevel.Warning,
                    "Rejected command {CommandId} (game={GameId}): server is shutting down",
                    "Server is shutting down",
                    commandId,
                    envelope.GameId);
                return;

            case QueueEnqueueOutcome.PartitionStopped:
                await RejectAsync(
                    context,
                    commandId,
                    LogLevel.Warning,
                    "Rejected command {CommandId} (game={GameId}, type={CommandType}): worker {Partition} is stopped",
                    $"Worker #{partition} is stopped",
                    commandId,
                    envelope.GameId,
                    envelope.Command.Type,
                    partition);
                return;

            case QueueEnqueueOutcome.ClientCancelled:
                statusWriter.Remove(commandId);
                logger.LogInformation(
                    "Dropped command {CommandId} (game={GameId}) before enqueue due to client cancellation",
                    commandId,
                    envelope.GameId);
                return;
        }
    }

    /// <summary>
    /// Common rejection of an outcome the client may retry later: drop the status record, log
    /// the structured reason and answer 503 with Retry-After.
    /// </summary>
    private async Task RejectAsync(
        HttpContext context,
        string commandId,
        LogLevel level,
        string reasonTemplate,
        string clientMessage,
        params object?[] args)
    {
        statusWriter.Remove(commandId);
        logger.Log(level, reasonTemplate, args);
        await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, clientMessage, retryAfterSeconds: 1);
    }
}
