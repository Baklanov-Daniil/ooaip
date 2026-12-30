using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;

namespace SpaceBattle.Server.Hosting;

public sealed class WorkerAdminService(
    ICommandQueueDiagnostics queues,
    ICommandQueueConsumer queue,
    IWorkerDiagnosticsReader workers,
    ICommandStatusWriter statusWriter,
    IGameAccessValidator access,
    IGameSessionReader sessions,
    IGameStateReader states,
    ISystemCommandDispatcher dispatcher,
    IRoutingTable routing,
    IReadinessReader readiness,
    IGameJournalWriter journalWriter,
    IGameMigrationJournal migrations,
    IGameRegistry registry,
    ServerMaintenanceState maintenance,
    TimeProvider timeProvider,
    ILogger<WorkerAdminService> logger)
{
    public AdminGameStateResponse GetGameAdminState()
    {
        var depths = queues.GetGameQueueDepths();
        var rows = states.GetGameIds()
            .Select(id => BuildGameAdminRow(id, depths))
            .Where(row => row is not null)
            .Cast<AdminGameStateRow>()
            .OrderByDescending(row => registry.CreatedAt(row.GameId))
            .ToArray();
        return new AdminGameStateResponse(rows);
    }

    public AdminStateResponse GetAdminState()
    {
        var now = timeProvider.GetUtcNow();
        var queueStats = queues.GetPartitionStats();
        var partitions = BuildPartitions(queueStats);
        return new AdminStateResponse(
            now,
            readiness.WorkersRunning && queues.PartitionCount > 0,
            queues.PartitionCount,
            queues.CapacityPerWorker,
            workers.WorkersRunning,
            Uptime(now),
            partitions,
            BuildGames())
        {
            Migrations = migrations.GetRecent(),
            Queues = BuildQueueRows(queueStats, partitions),
            Maintenance = maintenance.Reason
        };
    }

    public async Task<ApiOperationResult<object>> StopWorkerAsync(int partition, StopWorkerRequest? request, CancellationToken ct)
    {
        if (request is null || !request.Confirm)
            return ApiOperationResult<object>.Failure(400, "Explicit confirmation required: send {\"confirm\": true}");
        if ((uint)partition >= (uint)queues.PartitionCount)
            return ApiOperationResult<object>.Failure(400, $"Partition must be between 0 and {queues.PartitionCount - 1}");
        if (queue.IsPartitionStopped(partition))
            return ApiOperationResult<object>.Success(new { status = "stopped", partition, already_stopped = true });
        var (action, actionError) = ResolveGameAction(request.GameAction, routing.RunningPartitionCount > 1);
        if (actionError is not null)
            return ApiOperationResult<object>.Failure(400, actionError);
        var owned = states.GetGameIds().Where(id => sessions.PartitionOfGame(id, routing) == partition).ToArray();
        if (owned.Length > 0 && action is null)
        {
            var error = $"Worker #{partition} still owns {owned.Length} game(s); send game_action \"auto\", \"migrate\" or \"pause\" to stop it with them";
            return ApiOperationResult<object>.Failure(409, error, new { error, partition, games = owned });
        }
        var migrated = 0;
        var paused = 0;
        if (owned.Length > 0 && action == StopWorkerRequest.Migrate)
        {
            var (count, migrationError) = await MigrateOwnedGamesAsync(partition, owned, ct);
            if (migrationError is not null)
                return ApiOperationResult<object>.Failure(409, migrationError);
            migrated = count;
        }
        if (owned.Length > 0 && action == StopWorkerRequest.Pause)
            paused = PauseOwnedGames(owned);
        if (!await WaitWorkerIdleAsync(partition, TimeSpan.FromMilliseconds(500), ct))
            return ApiOperationResult<object>.Failure(503, $"Worker #{partition} is still executing a command; retry in a second", retryAfterSeconds: 1);
        var outcome = queue.TryStopPartition(partition, request.Force, out var abandoned);
        if (outcome == PartitionStopOutcome.QueueNotEmpty)
        {
            var depth = queues.GetPartitionStats()[partition].Depth;
            var error = $"Worker #{partition} has {depth} command(s) waiting in its queue; send {StopWorkerRequest.ForceHint} to stop it and cancel them";
            return ApiOperationResult<object>.Failure(503, error, new { error, partition, queue_depth = depth }, retryAfterSeconds: 1);
        }
        routing.SetPartitionStopped(partition, true);
        CancelAbandonedCommands(abandoned);
        logger.LogWarning("Worker #{Partition} stopped by administrator (force: {Force}, commands cancelled: {Cancelled})", partition, request.Force, abandoned.Count);
        journalWriter.ServerLine($"worker #{partition} stopped (migrated: {migrated}, paused: {paused}, cancelled commands: {abandoned.Count})");
        return ApiOperationResult<object>.Success(new { status = "stopped", partition, games_migrated = migrated, games_paused = paused, cancelled_commands = abandoned.Count });
    }

    public ApiOperationResult<object> StartWorker(int partition)
    {
        if ((uint)partition >= (uint)queues.PartitionCount)
            return ApiOperationResult<object>.Failure(400, $"Partition must be between 0 and {queues.PartitionCount - 1}");
        if (!queue.IsPartitionStopped(partition))
            return ApiOperationResult<object>.Success(new { status = "running", partition, already_running = true });
        queue.TryStartPartition(partition);
        routing.SetPartitionStopped(partition, false);
        logger.LogInformation("Worker #{Partition} started again by administrator", partition);
        journalWriter.ServerLine($"worker #{partition} started again");
        return ApiOperationResult<object>.Success(new { status = "running", partition });
    }

    private AdminGameStateRow? BuildGameAdminRow(string id, IReadOnlyDictionary<string, int> depths)
    {
        if (!states.TryGetSnapshot(id, out var snapshot))
            return null;
        var depth = 0;
        if (depths.TryGetValue(id, out var queued))
            depth = queued;
        return new AdminGameStateRow(snapshot.GameId, snapshot.Tick, depth, snapshot.Status, snapshot.AutoTick)
        {
            CreatedAt = registry.CreatedAt(id)
        };
    }

    private AdminPartitionState[] BuildPartitions(IReadOnlyList<PartitionQueueStats> queueStats)
    {
        var workerByIndex = workers.GetPartitionStats().ToDictionary(worker => worker.Index);
        return queueStats.Select(q =>
        {
            workerByIndex.TryGetValue(q.Index, out var worker);
            return new AdminPartitionState(
                q.Index, q.Depth, q.Capacity, FillRatio(q),
                q.EnqueuedTotal, q.RejectedTotal, worker?.ProcessedTotal ?? 0, worker?.FailedTotal ?? 0,
                worker?.BusyMilliseconds ?? 0, worker?.Utilization ?? 0, worker?.ThroughputPerSecond ?? 0,
                worker?.LastProcessedAt, AdminPartitionState.StateOf(q.Stopped));
        }).ToArray();
    }

    private AdminGameInPartitionState[] BuildGames() =>
        states.GetGameIds()
            .OrderByDescending(id => registry.CreatedAt(id) ?? DateTimeOffset.MinValue)
            .Select(BuildGameAdminState)
            .ToArray();

    private AdminGameInPartitionState BuildGameAdminState(string id)
    {
        sessions.TryGetGame(id, out var session);
        states.TryGetSnapshot(id, out var snapshot);
        return new AdminGameInPartitionState(
            id, routing.Resolve(id), snapshot?.Status ?? "unknown", snapshot?.Tick ?? 0,
            snapshot?.AutoTick ?? false, snapshot?.FuelEnabled ?? false, session?.Participants.ToArray() ?? [], snapshot?.Ships.Count ?? 0)
        {
            MigrationState = MigrationStateOf(session),
            MigrationTargetPartition = MigrationTargetOf(session),
            CreatedAt = registry.CreatedAt(id)
        };
    }

    private AdminQueueState[] BuildQueueRows(
        IReadOnlyList<PartitionQueueStats> queueStats,
        IReadOnlyList<AdminPartitionState> partitions)
    {
        var gamesPerPartition = new int[queueStats.Count];
        foreach (var id in states.GetGameIds())
        {
            var index = sessions.PartitionOfGame(id, routing);
            if ((uint)index < (uint)gamesPerPartition.Length)
                gamesPerPartition[index]++;
        }
        return queueStats.Select(q => new AdminQueueState(
            q.Index, q.Depth, q.PeakDepth, q.Capacity,
            FillRatio(q), partitions[q.Index].Utilization, AdminPartitionState.StateOf(q.Stopped))
        {
            Games = gamesPerPartition[q.Index]
        }).ToArray();
    }

    private double? Uptime(DateTimeOffset now)
    {
        if (workers.StartedAt is { } started)
            return (now - started).TotalMilliseconds;
        return null;
    }

    private static double FillRatio(PartitionQueueStats stats)
    {
        if (stats.Capacity > 0)
            return (double)stats.Depth / stats.Capacity;
        return 0;
    }

    private static string MigrationStateOf(GameSession? session)
    {
        if (session?.IsMigrating == true)
            return "migrating";
        return "active";
    }

    private static int? MigrationTargetOf(GameSession? session)
    {
        if (session?.IsMigrating == true)
            return session.MigrationTarget?.ToPartition;
        return null;
    }

    private async Task<(int Migrated, string? Error)> MigrateOwnedGamesAsync(
        int partition,
        IReadOnlyList<string> owned,
        CancellationToken ct)
    {
        var candidates = queues.GetPartitionStats()
            .Where(q => q.Index != partition && !routing.IsPartitionStopped(q.Index))
            .OrderBy(q => q.Depth)
            .ThenBy(q => q.Index)
            .Select(q => q.Index)
            .ToArray();
        if (candidates.Length == 0)
            return (0, "No other running worker to migrate the games to; use game_action \"pause\" to stop the games instead");
        var assigned = new int[queues.PartitionCount];
        var migrated = 0;
        foreach (var id in owned)
        {
            var target = candidates.OrderBy(i => queues.GetPartitionStats()[i].Depth + assigned[i]).ThenBy(i => i).First();
            if (!access.TryResolveGame(id, out var session))
                continue;
            if (!session.TryBeginMigration(routing.PartitionOf(session.GameKey), target, timeProvider.GetUtcNow()))
                continue;
            var dispatch = await dispatcher.DispatchAsync(id, SystemCommandTypes.MigrateGame, null, ct);
            if (dispatch.Outcome != QueueEnqueueOutcome.Enqueued)
            {
                session.AbortMigration();
                continue;
            }
            assigned[target]++;
            migrated++;
        }
        if (migrated > 0)
            return (migrated, null);
        return (0, $"None of the {owned.Count} game(s) of worker #{partition} could be migrated");
    }

    private int PauseOwnedGames(IEnumerable<string> owned)
    {
        var paused = 0;
        foreach (var id in owned)
        {
            if (access.TryResolveGame(id, out var session))
            {
                session.SetAutoTick(false);
                paused++;
            }
        }
        return paused;
    }

    private void CancelAbandonedCommands(IReadOnlyList<QueuedCommand> abandoned)
    {
        foreach (var command in abandoned)
        {
            statusWriter.MarkCancelled(command.CommandId, "Worker stopped by administrator", DateTimeOffset.UtcNow);
            if (command.IsSystemCommand && command.Envelope.Command.Type == SystemCommandTypes.MigrateGame &&
                access.TryResolveGame(command.GameId, out var migrating))
            {
                migrating.AbortMigration();
            }
        }
    }

    private static (string? Action, string? Error) ResolveGameAction(string? action, bool hasAlternativeWorker)
    {
        if (action is null)
            return (null, null);
        if (action == StopWorkerRequest.Auto)
        {
            if (hasAlternativeWorker)
                return (StopWorkerRequest.Migrate, null);
            return (StopWorkerRequest.Pause, null);
        }
        if (action == StopWorkerRequest.Migrate && !hasAlternativeWorker)
            return (null, "This is the last running worker: the games cannot migrate anywhere, they will be paused");
        if (action == StopWorkerRequest.Migrate || action == StopWorkerRequest.Pause)
            return (action, null);
        return (null, $"Unknown game_action '{action}': use \"migrate\", \"pause\" or \"auto\"");
    }

    private async Task<bool> WaitWorkerIdleAsync(int partition, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var q = queues.GetPartitionStats().FirstOrDefault(x => x.Index == partition);
            var w = workers.GetPartitionStats().FirstOrDefault(x => x.Index == partition);
            if (q is not null && q.Depth == 0 && w is not null && q.EnqueuedTotal == w.ProcessedTotal)
                return true;
            if (DateTime.UtcNow >= deadline)
                return false;
            await Task.Delay(10, ct);
        }
    }
}
