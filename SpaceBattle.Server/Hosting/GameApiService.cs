using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Cluster;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;
namespace SpaceBattle.Server.Hosting;
public sealed class GameApiService(
    IGameRegistry registry,
    IGameAccessValidator access,
    IGameSessionReader sessions,
    IGameStateReader states,
    ICommandStatusReader statuses,
    ICommandQueueDiagnostics queues,
    ICommandQueueConsumer queue,
    IWorkerDiagnosticsReader workers,
    ICommandStatusWriter statusWriter,
    ISystemCommandDispatcher dispatcher,
    IRoutingTable routing,
    IGameMigrationJournal migrations,
    IReadinessReader readiness,
    ICommandQueueState queueState,
    IOptions<ServerOptions> options,
    InMemoryGameRegistry gameRegistry,
    IGameJournalWriter journalWriter,
    IGameJournalReader journalReader,
    GamePersistence persistence,
    IClusterProxy cluster,
    ServerMaintenanceState maintenance,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<GameApiService> logger)
{
    public CommandStatusResponse? GetCommandStatus(string id) =>
        statuses.TryGet(id, out var record) ? CommandStatusResponse.FromRecord(record) : null;

    public IReadOnlyList<GameStateSnapshot> GetGames() => states.GetAllSnapshots();

    public GameStateSnapshot? GetGame(string id) => states.TryGetSnapshot(id, out var snapshot) ? snapshot : null;

    public object? GetEvents(string id, long? after, int? limit)
    {
        if (!sessions.TryGetGame(id, out var session)) return null;
        var events = session.GetEventsAfter(Math.Max(0, after ?? 0), limit ?? 200);
        return new { events = events.Select(e => new { id = e.Id, at = e.At, tick = e.Event.Tick,
            type = e.Event.Type, actor = e.Event.Actor, target = e.Event.Target, x = e.Event.X,
            y = e.Event.Y, message = e.Event.Message }),
            last_event_id = events.Count > 0 ? events[^1].Id : Math.Max(0, after ?? 0) };
    }

    public Task<ApiOperationResult<object>> ResetAsync(string id, ResetArenaRequest? request, CancellationToken ct) =>
        DispatchSystemCommand(id, SystemCommandTypes.ResetArena, new { auto_tick = request?.AutoTick ?? true }, ct);

    public Task<ApiOperationResult<object>> SetAutoTickAsync(string id, bool enabled, CancellationToken ct) =>
        DispatchSystemCommand(id, SystemCommandTypes.SetAutoTick, new { enabled }, ct);

    public Task<ApiOperationResult<object>> TickAsync(string id, CancellationToken ct) =>
        DispatchSystemCommand(id, SystemCommandTypes.Tick, null, ct);

    private async Task<ApiOperationResult<object>> DispatchSystemCommand(string id, string type, object? args, CancellationToken ct)
    {
        if (!access.Exists(id)) return ApiOperationResult<object>.Failure(404, "Game was not found");
        var result = await dispatcher.DispatchAsync(id, type, args, ct);
        if (result.Outcome == QueueEnqueueOutcome.Enqueued)
        {
            var url = $"/commands/{result.CommandId}";
            return ApiOperationResult<object>.Success(new CommandAcceptedResponse(result.CommandId!, result.Ack!.Value,
                result.RoutingHash!.Value, "queued", url), 202, url);
        }
        var error = result.Outcome switch
        {
            QueueEnqueueOutcome.ShuttingDown => "Server is shutting down",
            QueueEnqueueOutcome.Blocked => "Game is migrating to another worker",
            QueueEnqueueOutcome.PartitionStopped => $"Worker #{routing.Resolve(id)} is stopped",
            _ => "Command queue is full"
        };
        return ApiOperationResult<object>.Failure(503, error, retryAfterSeconds: 1);
    }
    public ApiOperationResult<GameStateSnapshot> CreateGame(CreateGameRequest request)
    {
        var id = string.IsNullOrWhiteSpace(request.GameId) ? $"match-{Guid.NewGuid():N}"[..14] : request.GameId.Trim();
        var participants = request.Participants is { Length: > 0 }
            ? request.Participants.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToArray()
            : ["player1", "player2"];
        if (participants.Length == 0) return ApiOperationResult<GameStateSnapshot>.Failure(400, "At least one valid participant is required");
        if (EntityKey.IsKeyText(id) || participants.Any(EntityKey.IsKeyText))
            return ApiOperationResult<GameStateSnapshot>.Failure(400, "Game id and participant names must not look like keys ('g.<16 hex>' or 'u.<16 hex>')");
        GameRules? rules = null;
        if (!string.IsNullOrWhiteSpace(request.Rules))
        {
            if (!GameRulesParser.TryParse(request.Rules, out rules, out var parseError))
                return ApiOperationResult<GameStateSnapshot>.Failure(400, parseError ?? "Invalid rules file.");
            if (rules?.Objects is { Count: > 0 } objects)
            {
                var validIds = new HashSet<string>(participants, StringComparer.Ordinal);
                foreach (var participant in participants)
                {
                    var fleetCount = request.Fleet is not null && request.Fleet.TryGetValue(participant, out var configuredCount)
                        ? configuredCount : request.FleetSize ?? 1;
                    for (var index = 2; index <= Math.Clamp(fleetCount, 1, GameRulesAdapter.MaxShipsPerParticipant); index++)
                        validIds.Add($"{participant}-{index}");
                }
                var unknown = objects.Keys.FirstOrDefault(key => !validIds.Contains(key));
                if (unknown is not null) return ApiOperationResult<GameStateSnapshot>.Failure(400, $"Rules object '{unknown}' does not match any ship of the requested fleet.");
            }
        }
        try
        {
            if (!registry.TryRegisterGame(id, participants, request.AutoTick, request.ArenaSpawn, rules, request.Fleet, request.FleetSize))
                return ApiOperationResult<GameStateSnapshot>.Failure(409, $"Game '{id}' already exists");
        }
        catch (ArgumentException ex) { return ApiOperationResult<GameStateSnapshot>.Failure(400, ex.Message); }
        states.TryGetSnapshot(id, out var snapshot);
        journalWriter.ServerLine($"game created: {id}; participants={string.Join(",", participants)}");
        return ApiOperationResult<GameStateSnapshot>.Success(snapshot!, 201, $"/games/{id}");
    }
    public ApiOperationResult<CreateDefaultGameResponse> CreateDefaultGame()
    {
        var id = $"match-{Guid.NewGuid():N}"[..14];
        if (!registry.TryRegisterGame(id, ["player1", "player2"], autoTickEnabled: false))
            return ApiOperationResult<CreateDefaultGameResponse>.Failure(409, $"Game '{id}' already exists");
        logger.LogInformation("Default game {GameId} created from the admin panel", id);
        journalWriter.ServerLine($"game created: {id} (default, admin panel)");
        return ApiOperationResult<CreateDefaultGameResponse>.Success(new CreateDefaultGameResponse(id, $"/games/{id}"), 201, $"/games/{id}");
    }
    public AdminGameStateResponse GetGameAdminState()
    {
        var depths = queues.GetGameQueueDepths();
        var rows = states.GetGameIds().Select(id => states.TryGetSnapshot(id, out var snapshot)
                ? new AdminGameStateRow(snapshot.GameId, snapshot.Tick, depths.TryGetValue(id, out var depth) ? depth : 0, snapshot.Status, snapshot.AutoTick)
                { CreatedAt = gameRegistry.CreatedAt(id) }
                : null)
            .Where(row => row is not null).Cast<AdminGameStateRow>().OrderByDescending(row => gameRegistry.CreatedAt(row.GameId)).ToArray();
        return new AdminGameStateResponse(rows);
    }
    public AdminStateResponse GetAdminState()
    {
        var now = timeProvider.GetUtcNow();
        var queueStats = queues.GetPartitionStats();
        var workerByIndex = workers.GetPartitionStats().ToDictionary(worker => worker.Index);
        var partitions = queueStats.Select(q =>
        {
            workerByIndex.TryGetValue(q.Index, out var worker);
            return new AdminPartitionState(q.Index, q.Depth, q.Capacity, q.Capacity > 0 ? (double)q.Depth / q.Capacity : 0,
                q.EnqueuedTotal, q.RejectedTotal, worker?.ProcessedTotal ?? 0, worker?.FailedTotal ?? 0,
                worker?.BusyMilliseconds ?? 0, worker?.Utilization ?? 0, worker?.ThroughputPerSecond ?? 0,
                worker?.LastProcessedAt, AdminPartitionState.StateOf(q.Stopped));
        }).ToArray();
        var games = states.GetGameIds().OrderByDescending(id => gameRegistry.CreatedAt(id) ?? DateTimeOffset.MinValue).Select(id =>
        {
            sessions.TryGetGame(id, out var session);
            states.TryGetSnapshot(id, out var snapshot);
            return new AdminGameInPartitionState(id, routing.Resolve(id), snapshot?.Status ?? "unknown", snapshot?.Tick ?? 0,
                snapshot?.AutoTick ?? false, snapshot?.FuelEnabled ?? false, session?.Participants.ToArray() ?? [], snapshot?.Ships.Count ?? 0)
            {
                MigrationState = session?.IsMigrating == true ? "migrating" : "active",
                MigrationTargetPartition = session?.IsMigrating == true ? session.MigrationTarget?.ToPartition : null,
                CreatedAt = gameRegistry.CreatedAt(id)
            };
        }).ToArray();
        var gamesPerPartition = new int[queueStats.Count];
        foreach (var id in states.GetGameIds())
        {
            var index = sessions.PartitionOfGame(id, routing);
            if ((uint)index < (uint)gamesPerPartition.Length) gamesPerPartition[index]++;
        }
        var queueRows = queueStats.Select(q => new AdminQueueState(q.Index, q.Depth, q.PeakDepth, q.Capacity,
            q.Capacity > 0 ? (double)q.Depth / q.Capacity : 0, partitions[q.Index].Utilization, AdminPartitionState.StateOf(q.Stopped))
        { Games = gamesPerPartition[q.Index] }).ToArray();
        return new AdminStateResponse(now, readiness.WorkersRunning && queues.PartitionCount > 0, queues.PartitionCount,
            queues.CapacityPerWorker, workers.WorkersRunning, workers.StartedAt is { } started ? (now - started).TotalMilliseconds : null, partitions, games)
        { Migrations = migrations.GetRecent(), Queues = queueRows, Maintenance = maintenance.Reason };
    }
    public ApiOperationResult<object> ForceEndGame(string id)
    {
        if (!access.TryResolveGame(id, out var session)) return ApiOperationResult<object>.Failure(404, "Game was not found");
        long tick;
        string? winner;
        lock (session.ExecutionGate)
        {
            if (session.Status != GameStatus.InProgress) return ApiOperationResult<object>.Failure(409, $"Game is already finished (winner: {session.WinnerUsername ?? "none"})");
            if (session.IsMigrating) return ApiOperationResult<object>.Failure(409, "Game is being migrated to another worker");
            winner = session.DetermineLeader(); tick = session.Tick; session.ForceEnd(winner, "Administrator force end");
        }
        logger.LogInformation("Game {GameId} force-ended by administrator at tick {Tick}, winner: {Winner}", id, tick, winner ?? "none");
        return ApiOperationResult<object>.Success(new { status = "finished", winner, tick });
    }
    public async Task<ApiOperationResult<object>> StopWorkerAsync(int partition, StopWorkerRequest? request, CancellationToken ct)
    {
        if (request is null || !request.Confirm) return ApiOperationResult<object>.Failure(400, "Explicit confirmation required: send {\"confirm\": true}");
        if ((uint)partition >= (uint)queues.PartitionCount) return ApiOperationResult<object>.Failure(400, $"Partition must be between 0 and {queues.PartitionCount - 1}");
        if (queue.IsPartitionStopped(partition)) return ApiOperationResult<object>.Success(new { status = "stopped", partition, already_stopped = true });
        var action = request.GameAction;
        if (action is not null && action is not (StopWorkerRequest.Migrate or StopWorkerRequest.Pause or StopWorkerRequest.Auto))
            return ApiOperationResult<object>.Failure(400, $"Unknown game_action '{action}': use \"migrate\", \"pause\" or \"auto\"");
        if (action == StopWorkerRequest.Auto) action = routing.RunningPartitionCount > 1 ? StopWorkerRequest.Migrate : StopWorkerRequest.Pause;
        var owned = states.GetGameIds().Where(id => sessions.PartitionOfGame(id, routing) == partition).ToArray();
        if (owned.Length > 0 && action is null)
        {
            var error = $"Worker #{partition} still owns {owned.Length} game(s); send game_action \"auto\", \"migrate\" or \"pause\" to stop it with them";
            return ApiOperationResult<object>.Failure(409, error, new { error, partition, games = owned });
        }
        var last = routing.RunningPartitionCount <= 1;
        if (last && action == StopWorkerRequest.Migrate) return ApiOperationResult<object>.Failure(409, "This is the last running worker: the games cannot migrate anywhere, they will be paused");
        if (last) action = StopWorkerRequest.Pause;
        var migrated = 0; var paused = 0;
        if (owned.Length > 0 && action == StopWorkerRequest.Migrate)
        {
            var candidates = queues.GetPartitionStats().Where(q => q.Index != partition && !routing.IsPartitionStopped(q.Index)).OrderBy(q => q.Depth).ThenBy(q => q.Index).Select(q => q.Index).ToArray();
            if (candidates.Length == 0) return ApiOperationResult<object>.Failure(409, "No other running worker to migrate the games to; use game_action \"pause\" to stop the games instead");
            var assigned = new int[queues.PartitionCount];
            foreach (var id in owned)
            {
                var target = candidates.OrderBy(i => queues.GetPartitionStats()[i].Depth + assigned[i]).ThenBy(i => i).First();
                if (!access.TryResolveGame(id, out var session)) continue;
                if (!session.TryBeginMigration(routing.PartitionOf(session.GameKey), target, timeProvider.GetUtcNow())) continue;
                var dispatch = await dispatcher.DispatchAsync(id, SystemCommandTypes.MigrateGame, null, ct);
                if (dispatch.Outcome != QueueEnqueueOutcome.Enqueued) { session.AbortMigration(); continue; }
                assigned[target]++; migrated++;
            }
            if (migrated == 0) return ApiOperationResult<object>.Failure(409, $"None of the {owned.Length} game(s) of worker #{partition} could be migrated");
        }
        else if (owned.Length > 0 && action == StopWorkerRequest.Pause)
            foreach (var id in owned) if (access.TryResolveGame(id, out var session)) { session.SetAutoTick(false); paused++; }
        if (!await WaitWorkerIdleAsync(partition, TimeSpan.FromMilliseconds(500), ct)) return ApiOperationResult<object>.Failure(503, $"Worker #{partition} is still executing a command; retry in a second", retryAfterSeconds: 1);
        var outcome = queue.TryStopPartition(partition, request.Force, out var abandoned);
        if (outcome == PartitionStopOutcome.QueueNotEmpty)
        {
            var depth = queues.GetPartitionStats()[partition].Depth; var error = $"Worker #{partition} has {depth} command(s) waiting in its queue; send {StopWorkerRequest.ForceHint} to stop it and cancel them";
            return ApiOperationResult<object>.Failure(503, error, new { error, partition, queue_depth = depth }, retryAfterSeconds: 1);
        }
        routing.SetPartitionStopped(partition, true);
        foreach (var cmd in abandoned)
        {
            statusWriter.MarkCancelled(cmd.CommandId, "Worker stopped by administrator", DateTimeOffset.UtcNow);
            if (cmd.IsSystemCommand && cmd.Envelope.Command.Type == SystemCommandTypes.MigrateGame && access.TryResolveGame(cmd.GameId, out var migrating)) migrating.AbortMigration();
        }
        logger.LogWarning("Worker #{Partition} stopped by administrator (force: {Force}, commands cancelled: {Cancelled})", partition, request.Force, abandoned.Count);
        journalWriter.ServerLine($"worker #{partition} stopped (migrated: {migrated}, paused: {paused}, cancelled commands: {abandoned.Count})");
        return ApiOperationResult<object>.Success(new { status = "stopped", partition, games_migrated = migrated, games_paused = paused, cancelled_commands = abandoned.Count });
    }
    public ApiOperationResult<object> StartWorker(int partition)
    {
        if ((uint)partition >= (uint)queues.PartitionCount) return ApiOperationResult<object>.Failure(400, $"Partition must be between 0 and {queues.PartitionCount - 1}");
        if (!queue.IsPartitionStopped(partition)) return ApiOperationResult<object>.Success(new { status = "running", partition, already_running = true });
        queue.TryStartPartition(partition); routing.SetPartitionStopped(partition, false);
        logger.LogInformation("Worker #{Partition} started again by administrator", partition); journalWriter.ServerLine($"worker #{partition} started again");
        return ApiOperationResult<object>.Success(new { status = "running", partition });
    }

    public ApiOperationResult<byte[]> GameLog(string gameId)
    {
        if (!sessions.TryGetGame(gameId, out var session)) return ApiOperationResult<byte[]>.Failure(404, "Game was not found");
        var text = journalReader.BuildGameLog(session.GameId, session.LatestSnapshot.Events, session.GetEventHistory());
        return ApiOperationResult<byte[]>.Success(System.Text.Encoding.UTF8.GetBytes(text), headers: new Dictionary<string, string>
        {
            ["Content-Type"] = "text/plain; charset=utf-8",
            ["Content-Disposition"] = $"attachment; filename=\"game-{gameId}-log.txt\""
        });
    }

    public ApiOperationResult<byte[]> ServerLog() => ApiOperationResult<byte[]>.Success(
        System.Text.Encoding.UTF8.GetBytes(journalReader.BuildServerLog()),
        headers: new Dictionary<string, string>
        {
            ["Content-Type"] = "text/plain; charset=utf-8",
            ["Content-Disposition"] = "attachment; filename=\"server-log.txt\""
        });

    public byte[] ArenaPage(string contentRoot, string? webRoot) =>
        File.ReadAllBytes(Path.Combine(webRoot ?? Path.Combine(contentRoot, "wwwroot"), "index.html"));

    public byte[] AdminPage(string contentRoot, string? webRoot) =>
        File.ReadAllBytes(Path.Combine(webRoot ?? Path.Combine(contentRoot, "wwwroot"), "admin.html"));

    public HealthResponse Health() => new("ok");

    public ReadinessResponse Readiness(out bool ready)
    {
        ready = readiness.WorkersRunning && queueState.IsAccepting;
        return new ReadinessResponse(ready ? "ready" : "not_ready", readiness.WorkersRunning,
            queueState.IsAccepting, options.Value.Workers.WorkerCount);
    }
    public async Task<ApiOperationResult<byte[]>> DumpAsync(CancellationToken ct)
    {
        var records = await persistence.DumpAsync(ct);
        if (records is null) return ApiOperationResult<byte[]>.Failure(409, "A dump or restore is already in progress", retryAfterSeconds: 2);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(records, JsonSerializerOptions.Web);
        logger.LogInformation("Dump of {Games} game(s) taken: {Bytes} bytes", records.Count, bytes.Length);
        return ApiOperationResult<byte[]>.Success(bytes, headers: new Dictionary<string, string>
        {
            [AdminProtocol.XDumpSizeBytesHeader] = bytes.Length.ToString(CultureInfo.InvariantCulture),
            ["Content-Type"] = "application/json", ["Content-Disposition"] = "attachment; filename=\"spacebattle-dump.json\""
        });
    }
    public async Task<ApiOperationResult<RestoreCounts>> RestoreAsync(Stream body, long? length, CancellationToken ct)
    {
        if (length > AdminProtocol.RestoreMaxBodyBytes) return ApiOperationResult<RestoreCounts>.Failure(413, $"Restore body exceeds {AdminProtocol.RestoreMaxBodyBytes} bytes");
        GameDumpRecord[] records;
        try
        {
            using var doc = await JsonDocument.ParseAsync(new SizeLimitedStream(body, AdminProtocol.RestoreMaxBodyBytes), cancellationToken: ct);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("games", out var wrapped)) root = wrapped;
            if (root.ValueKind != JsonValueKind.Array) return ApiOperationResult<RestoreCounts>.Failure(400, "Request body must be a JSON array of game dump records");
            records = root.Deserialize<GameDumpRecord[]>(JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return ApiOperationResult<RestoreCounts>.Failure(400, $"Invalid dump: {ex.Message}"); }
        var result = persistence.Restore(records);
        if (result.Status == RestoreStatus.Busy) return ApiOperationResult<RestoreCounts>.Failure(409, "A dump or restore is already in progress", retryAfterSeconds: 2);
        if (result.Status == RestoreStatus.Rejected)
        {
            var error = $"Dump rejected: {result.RejectedRecords.Count} invalid record(s)";
            return ApiOperationResult<RestoreCounts>.Failure(400, error, new { error, errors = result.RejectedRecords });
        }
        return ApiOperationResult<RestoreCounts>.Success(result.Counts!);
    }
    public async Task<ApiOperationResult<string>> ShutdownAsync(CancellationToken ct)
    {
        var records = await persistence.DumpAsync(ct);
        if (records is null) return ApiOperationResult<string>.Failure(409, "A dump or restore is already in progress; retry shutdown in a moment", retryAfterSeconds: 2);
        _ = Task.Run(async () => { await Task.Delay(500, CancellationToken.None); lifetime.StopApplication(); });
        return ApiOperationResult<string>.Success(journalReader.BuildServerLog(), headers: new Dictionary<string, string>
        { [AdminProtocol.XDumpSizeBytesHeader] = records.Count.ToString(CultureInfo.InvariantCulture), ["Content-Type"] = "text/plain; charset=utf-8", ["Content-Disposition"] = "attachment; filename=\"server-shutdown-log.txt\"" });
    }
    public async Task<ApiOperationResult<object>> MigrateAsync(string id, MigrateGameRequest request, CancellationToken ct)
    {
        if (request.Node is not null)
        {
            var transfer = await cluster.MigrateAsync(id, ct);
            return transfer.Success
                ? ApiOperationResult<object>.Success(new { status = "migrated", node = request.Node })
                : ApiOperationResult<object>.Failure(transfer.StatusCode, transfer.Error ?? "Migration failed");
        }
        if (!access.TryResolveGame(id, out var session)) return ApiOperationResult<object>.Failure(404, "Game was not found");
        if (request.Partition < 0 || request.Partition >= routing.PartitionCount) return ApiOperationResult<object>.Failure(400, $"Partition must be between 0 and {routing.PartitionCount - 1}");
        if (routing.IsPartitionStopped(request.Partition)) return ApiOperationResult<object>.Failure(400, $"Worker #{request.Partition} is stopped");
        var from = routing.PartitionOf(session.GameKey);
        if (from == request.Partition) return ApiOperationResult<object>.Success(new { status = "unchanged", partition = from });
        var at = timeProvider.GetUtcNow();
        if (!session.TryBeginMigration(from, request.Partition, at)) return ApiOperationResult<object>.Failure(409, "Game is already being migrated");
        var dispatch = await dispatcher.DispatchAsync(id, SystemCommandTypes.MigrateGame, null, ct);
        if (dispatch.Outcome != QueueEnqueueOutcome.Enqueued) { session.AbortMigration(); return ApiOperationResult<object>.Failure(503, "Game is migrating to another worker", retryAfterSeconds: 1); }
        journalWriter.ServerLine($"migration requested game={id} from_worker=#{from} to_worker=#{request.Partition} command={dispatch.CommandId}");
        return ApiOperationResult<object>.Success(new { status = "migrating", from_partition = from, to_partition = request.Partition, requested_at = at, command_id = dispatch.CommandId }, 202, $"/commands/{dispatch.CommandId}");
    }
    private async Task<bool> WaitWorkerIdleAsync(int partition, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var q = queues.GetPartitionStats().FirstOrDefault(x => x.Index == partition);
            var w = workers.GetPartitionStats().FirstOrDefault(x => x.Index == partition);
            if (q is not null && q.Depth == 0 && w is not null && q.EnqueuedTotal == w.ProcessedTotal) return true;
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(10, ct);
        }
    }
}
public sealed record ApiOperationResult<T>(int StatusCode, T? Value, string? Error = null, string? Location = null, int? RetryAfterSeconds = null, object? Details = null, IReadOnlyDictionary<string, string>? Headers = null)
{
    public static ApiOperationResult<T> Success(T value, int status = 200, string? location = null, IReadOnlyDictionary<string, string>? headers = null) => new(status, value, null, location, null, null, headers);
    public static ApiOperationResult<T> Failure(int status, string error, object? details = null, int? retryAfterSeconds = null) => new(status, default, error, null, retryAfterSeconds, details, null);
}
internal static class AdminProtocol
{
    public const long RestoreMaxBodyBytes = 8L * 1024 * 1024;
    public const string XDumpSizeBytesHeader = "X-Dump-Size-Bytes";
    public static async Task<(string? Error, StopWorkerRequest? Request)> ReadStopRequestAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is null or 0 && !request.Headers.ContainsKey("Content-Type")) return (null, null);
        try { return (null, await JsonSerializer.DeserializeAsync<StopWorkerRequest>(request.Body, JsonSerializerOptions.Web, ct)); }
        catch (JsonException ex) { return ($"Invalid request body: {ex.Message}", null); }
    }
}
internal sealed class SizeLimitedStream(Stream inner, long maxBytes) : Stream
{
    private long _read;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => ReadInner(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer) => ReadInner(buffer);
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) { var n = await inner.ReadAsync(buffer, cancellationToken); Count(n); return n; }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    private int ReadInner(Span<byte> buffer) { var n = inner.Read(buffer); Count(n); return n; }
    private void Count(int n) { _read += n; if (_read > maxBytes) throw new InvalidDataException($"Restore body exceeds {maxBytes} bytes"); }
}