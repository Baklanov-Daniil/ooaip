using System.Diagnostics;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;

namespace SpaceBattle.Server.Workers;
public sealed class CommandWorkerService(
    ICommandQueueConsumer queue,
    ICommandProcessor processor,
    ICommandStatusWriter statusWriter,
    IGameJournalWriter journal,

    IReadinessReporter readiness,
    IWorkerDiagnosticsReporter workerDiagnostics,
    IOptions<ServerOptions> options,
    TimeProvider timeProvider,
    ILogger<CommandWorkerService> logger) : BackgroundService
{
    private readonly TimeSpan _shutdownDrainTimeout =
        TimeSpan.FromMilliseconds(options.Value.Workers.ShutdownDrainTimeoutMilliseconds);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var partitionCount = queue.PartitionCount;
        workerDiagnostics.Initialize(partitionCount);
        workerDiagnostics.MarkWorkersStarted();
        readiness.MarkWorkersRunning();
        logger.LogInformation("CommandWorkerService started with {WorkerCount} partition workers", partitionCount);
        var workerTasks = new Task[partitionCount];
        for (var partition = 0; partition < partitionCount; partition++)
        {

            var partitionIndex = partition;
            workerTasks[partition] = RunPartitionLoopAsync(partitionIndex, stoppingToken);
        }
        try
        {
            await Task.WhenAll(workerTasks).ConfigureAwait(false);
        }

        finally
        {
            readiness.MarkWorkersStopped();
            logger.LogInformation("CommandWorkerService stopped");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "CommandWorkerService stopping; completing queue and draining up to {DrainTimeoutMs} ms",
            _shutdownDrainTimeout.TotalMilliseconds);
        readiness.MarkWorkersStopped();
        queue.Complete();
        var executeTask = ExecuteTask;
        if (executeTask is not null && !executeTask.IsCompleted)
        {

            using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            drainCts.CancelAfter(_shutdownDrainTimeout);
            var timeoutTask = WaitForCancellationAsync(drainCts.Token);
            var finished = await Task.WhenAny(executeTask, timeoutTask).ConfigureAwait(false);
            if (finished != executeTask)

            {
                logger.LogWarning(

                    "Shutdown drain timeout ({DrainTimeoutMs} ms) exceeded; cancelling remaining worker execution",
                    _shutdownDrainTimeout.TotalMilliseconds);
            }
        }
        await base.StopAsync(cancellationToken).ConfigureAwait(false);

        MarkRemainingAsCancelled();
    }

    private async Task RunPartitionLoopAsync(int partition, CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                var reader = queue.GetPartitionReader(partition);
                var processed = 0;
                await foreach (var command in reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
                {
                    await ProcessSingleCommandAsync(command, stoppingToken).ConfigureAwait(false);
                    processed++;
                }

                if (stoppingToken.IsCancellationRequested)
                    return;
                if (!queue.IsAccepting)

                {
                    logger.LogInformation(
                        "Partition worker {Partition} finished; the server is shutting down",
                        partition);
                    return;
                }
                logger.LogInformation(
                    "Partition worker {Partition} stopped by administrator after {Processed} command(s); waiting for a restart",
                    partition,
                    processed);
                await queue.WaitForPartitionRestartAsync(partition, stoppingToken).ConfigureAwait(false);
                logger.LogInformation("Partition worker {Partition} started again by administrator", partition);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogInformation("Partition worker {Partition} cancelled during shutdown", partition);
                return;
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Unexpected fatal error in partition worker {Partition}", partition);
                throw;
            }

        }
    }

    private async Task ProcessSingleCommandAsync(QueuedCommand command, CancellationToken stoppingToken)
    {
        statusWriter.MarkRunning(command.CommandId);
        var busyStartedAt = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            var result = await processor.ProcessAsync(command, stoppingToken).ConfigureAwait(false);
            var completedAt = timeProvider.GetUtcNow();
            failed = !result.Succeeded;
            if (result.Succeeded)
                RecordSuccess(command, result, completedAt);
            else
                RecordFailure(command, result.ErrorMessage ?? "Command execution failed.", completedAt);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            RecordCancelled(command);
            throw;
        }
        catch (Exception ex)
        {
            failed = true;
            RecordInternalError(command, ex);
        }
        finally
        {
            workerDiagnostics.ReportProcessed(
                command.Partition,
                Stopwatch.GetElapsedTime(busyStartedAt),
                failed);
        }
    }

    private void RecordSuccess(QueuedCommand command, CommandExecutionResult result, DateTimeOffset completedAt)
    {
        statusWriter.MarkSucceeded(command.CommandId, result.Snapshot, completedAt);
        var target = GetCommandTarget(command.Envelope.Command.Args, command.Envelope.Username);
        var parameters = System.Text.Json.JsonSerializer.Serialize(command.Envelope.Command.Args);
        if (command.IsSystemCommand)
        {
            journal.ServerLine(
                $"system command succeeded game={command.GameId} type={command.Envelope.Command.Type} args={parameters} id={command.CommandId} seq={command.Sequence} worker=#{command.Partition}");
            logger.LogDebug(
                "System command {CommandType} ({CommandId}) succeeded for game {GameId} on partition {Partition}",
                command.Envelope.Command.Type,
                command.CommandId,
                command.GameId,
                command.Partition);
            return;
        }
        journal.Record(command.GameId, new GameLogEntry(
            completedAt,
            command.Envelope.Username,
            command.Envelope.Command.Type,
            command.CommandId,
            "succeeded",
            null,
            target,
            command.Envelope.Command.Args.GetRawText(),
            command.Sequence,
            command.Partition));
        logger.LogInformation(
            "Command {CommandId} (seq={Sequence}, game={GameId}, from={Username}, to={Target}, type={CommandType}, args={Args}) succeeded on partition {Partition}",
            command.CommandId,
            command.Sequence,
            command.GameId,
            command.Envelope.Username,
            target,
            command.Envelope.Command.Type,
            parameters,
            command.Partition);
    }

    private void RecordFailure(QueuedCommand command, string reason, DateTimeOffset completedAt)
    {
        statusWriter.MarkFailed(command.CommandId, reason, completedAt);
        var target = GetCommandTarget(command.Envelope.Command.Args, command.Envelope.Username);
        var parameters = System.Text.Json.JsonSerializer.Serialize(command.Envelope.Command.Args);
        if (!command.IsSystemCommand)
        {
            journal.Record(command.GameId, new GameLogEntry(
                completedAt,
                command.Envelope.Username,
                command.Envelope.Command.Type,
                command.CommandId,
                "failed",
                reason,
                target,
                command.Envelope.Command.Args.GetRawText(),
                command.Sequence,
                command.Partition));
        }
        logger.LogWarning(
            "Command {CommandId} (seq={Sequence}, game={GameId}, from={Username}, to={Target}, type={CommandType}, args={Args}) failed on partition {Partition}: {Reason}",
            command.CommandId,
            command.Sequence,
            command.GameId,
            command.Envelope.Username,
            target,
            command.Envelope.Command.Type,
            parameters,
            command.Partition,
            reason);
    }

    private void RecordCancelled(QueuedCommand command)
    {
        journal.Record(command.GameId, new GameLogEntry(
            timeProvider.GetUtcNow(),
            command.Envelope.Username,
            command.Envelope.Command.Type,
            command.CommandId,
            "cancelled",
            "Server stopped before command completed.",
            GetCommandTarget(command.Envelope.Command.Args, command.Envelope.Username),
            command.Envelope.Command.Args.GetRawText(),
            command.Sequence,
            command.Partition));
        statusWriter.MarkCancelled(
            command.CommandId,
            "Server stopped before command completed.",
            timeProvider.GetUtcNow());
        logger.LogWarning(
            "Command {CommandId} (seq={Sequence}, game={GameId}) cancelled due to server shutdown",
            command.CommandId,
            command.Sequence,
            command.GameId);
    }

    private void RecordInternalError(QueuedCommand command, Exception exception)
    {
        journal.Record(command.GameId, new GameLogEntry(
            timeProvider.GetUtcNow(),
            command.Envelope.Username,
            command.Envelope.Command.Type,
            command.CommandId,
            "failed",
            "Command processing failed due to an internal error.",
            GetCommandTarget(command.Envelope.Command.Args, command.Envelope.Username),
            command.Envelope.Command.Args.GetRawText(),
            command.Sequence,
            command.Partition));
        statusWriter.MarkFailed(
            command.CommandId,
            "Command processing failed due to an internal error.",
            timeProvider.GetUtcNow());
        logger.LogError(
            exception,
            "Command {CommandId} (seq={Sequence}, game={GameId}, type={CommandType}) threw an unhandled exception on partition {Partition}; worker continuing",
            command.CommandId,
            command.Sequence,
            command.GameId,
            command.Envelope.Command.Type,
            command.Partition);
    }

    private void MarkRemainingAsCancelled()
    {
        var remaining = queue.DrainRemaining();
        if (remaining.Count == 0)
            return;
        var now = timeProvider.GetUtcNow();
        foreach (var command in remaining)
        {
            statusWriter.MarkCancelled(command.CommandId, "Server stopped before command could be processed.", now);
        }
        logger.LogWarning(
            "Marked {CancelledCount} unprocessed queued command(s) as cancelled during shutdown",
            remaining.Count);
    }
    private static string GetCommandTarget(System.Text.Json.JsonElement args, string username) =>
        args.ValueKind == System.Text.Json.JsonValueKind.Object && args.TryGetProperty("ship_id", out var shipId)
            ? shipId.ToString()
            : username;
    private static Task WaitForCancellationAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), tcs);
        tcs.Task.ContinueWith(
            static (_, reg) => ((CancellationTokenRegistration)reg!).Dispose(),
            registration,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return tcs.Task;
    }
}
