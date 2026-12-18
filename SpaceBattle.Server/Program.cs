using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using SpaceBattle.Server;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.CommandProcessing.Handlers;
using SpaceBattle.Server.CommandProcessing.SystemHandlers;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Middleware;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.RateLimiting;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;

var builder = WebApplication.CreateBuilder(args);

// Single canonical Options configuration with startup validation.
builder.Services
    .AddOptions<ServerOptions>()
    .BindConfiguration(ServerOptions.SectionName)
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ServerOptions>, ServerOptionsValidator>();
builder.Services.AddSingleton<IConfigureOptions<KestrelServerOptions>, KestrelServerOptionsSetup>();

// Core server infrastructure with segregated role interfaces (ISP + DIP).
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddSingleton<ServerReadinessState>();
builder.Services.AddSingleton<IReadinessReader>(sp => sp.GetRequiredService<ServerReadinessState>());
builder.Services.AddSingleton<IReadinessReporter>(sp => sp.GetRequiredService<ServerReadinessState>());

// Keys and routing: every game/user gets a 64-bit FNV-1a key once, at registration; the
// routing table (game key -> worker partition) is the single source of truth for placement.
builder.Services.AddSingleton<IRoutingTable, HashRoutingTable>();
builder.Services.AddSingleton<InMemoryGameRegistry>();
builder.Services.AddSingleton<IGameRegistry>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameAccessValidator>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameSessionReader>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameStateReader>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IAutoTickGameProvider>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameMigrationJournal, InMemoryGameMigrationJournal>();

builder.Services.AddSingleton<ISequenceGenerator, MonotonicSequenceGenerator>();
builder.Services.AddSingleton<IRateLimiter, TokenBucketRateLimiter>();

builder.Services.AddSingleton<PartitionedCommandQueue>();
builder.Services.AddSingleton<ICommandQueueState>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
builder.Services.AddSingleton<ICommandEnqueuer>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
builder.Services.AddSingleton<ICommandQueueConsumer>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
builder.Services.AddSingleton<ICommandQueueDiagnostics>(sp => sp.GetRequiredService<PartitionedCommandQueue>());

builder.Services.AddSingleton<WorkerDiagnosticsState>();
builder.Services.AddSingleton<IWorkerDiagnosticsReporter>(sp => sp.GetRequiredService<WorkerDiagnosticsState>());
builder.Services.AddSingleton<IWorkerDiagnosticsReader>(sp => sp.GetRequiredService<WorkerDiagnosticsState>());

builder.Services.AddSingleton<InMemoryCommandStatusStore>();
builder.Services.AddSingleton<ICommandStatusReader>(sp => sp.GetRequiredService<InMemoryCommandStatusStore>());
builder.Services.AddSingleton<ICommandStatusWriter>(sp => sp.GetRequiredService<InMemoryCommandStatusStore>());
builder.Services.AddSingleton<InMemoryGameJournal>();
builder.Services.AddSingleton<IGameJournalWriter>(sp => sp.GetRequiredService<InMemoryGameJournal>());
builder.Services.AddSingleton<IGameJournalReader>(sp => sp.GetRequiredService<InMemoryGameJournal>());

// Extensible command processing pipeline (SRP + OCP).
builder.Services.AddSingleton<ICommandArgumentParser, JsonCommandArgumentParser>();
builder.Services.AddSingleton<IGameCommandHandler, StartCommandHandler>();
builder.Services.AddSingleton<IGameCommandHandler, StopCommandHandler>();
builder.Services.AddSingleton<IGameCommandHandler, MoveCommandHandler>();
builder.Services.AddSingleton<IGameCommandHandler, ThrustCommandHandler>();
builder.Services.AddSingleton<IGameCommandHandler, RotateCommandHandler>();
builder.Services.AddSingleton<IGameCommandHandler, FireCommandHandler>();
builder.Services.AddSingleton<IGameCommandHandler, NoOpCommandHandler>();

builder.Services.AddSingleton<ISystemCommandHandler, TickSystemCommandHandler>();
builder.Services.AddSingleton<ISystemCommandHandler, ResetArenaSystemCommandHandler>();
builder.Services.AddSingleton<ISystemCommandHandler, SetAutoTickSystemCommandHandler>();
builder.Services.AddSingleton<ISystemCommandHandler, MigrateGameSystemCommandHandler>();
builder.Services.AddSingleton<ISystemCommandDispatcher, SystemCommandDispatcher>();

builder.Services.AddSingleton<ICommandProcessor, GameCommandProcessor>();

builder.Services.AddHostedService<CommandWorkerService>();
builder.Services.AddHostedService<GameTickService>();

// Administrative maintenance: a dump or restore suspends command admission for its duration.
builder.Services.AddSingleton<ServerMaintenanceState>();
builder.Services.AddSingleton<GamePersistence>();

var app = builder.Build();

// Serve visual battle dashboard from wwwroot/index.html on GET /.
app.UseDefaultFiles();
app.UseStaticFiles();

// "На арену" opens "/": the arena page is served for it directly.
var arenaPagePath = Path.Combine(
    builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot"),
    "index.html");
app.MapGet("/", () => Results.Bytes(File.ReadAllBytes(arenaPagePath), "text/html"));

// Explicit HTTP pipeline order:
// 1. Global error shield (prevents leaking internals, normalizes 500/413/cancellation).
// 2. Per-request state initialization.
// 3. Concurrency cap before reading/allocating request bodies.
// 4. Body size and read timeout enforcement.
// 5. Strict JSON schema validation (before hitting game/rate-limit state).
// 6. Game existence check.
// 7. Participant membership check (before rate limiter so outsiders cannot pollute buckets).
// 8. Per-player token bucket rate limiter (before sequence allocation & queueing).
// 9. Command admission endpoint (POST /command, 405 for other methods).
app.UseMiddleware<UnhandledExceptionMiddleware>();
app.UseMiddleware<RequestStateMiddleware>();
app.UseMiddleware<ParsingConcurrencyMiddleware>();
app.UseMiddleware<RequestBodyMiddleware>();
app.UseMiddleware<StrictJsonMiddleware>();
app.UseMiddleware<GameValidationMiddleware>();
app.UseMiddleware<ParticipantValidationMiddleware>();
app.UseMiddleware<RateLimitMiddleware>();
app.UseMiddleware<CommandEndpointMiddleware>();

app.MapGet("/commands/{commandId}", (string commandId, ICommandStatusReader statusReader) =>
{
    if (!statusReader.TryGet(commandId, out var record))
        return Results.Json(new ErrorResponse("Command was not found"), statusCode: StatusCodes.Status404NotFound);

    return Results.Ok(CommandStatusResponse.FromRecord(record));
});

app.MapGet("/games", (IGameStateReader stateReader) =>
{
    return Results.Ok(new { games = stateReader.GetAllSnapshots() });
});

app.MapGet("/games/{gameId}", (string gameId, IGameStateReader stateReader) =>
{
    if (!stateReader.TryGetSnapshot(gameId, out var snapshot))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    return Results.Ok(snapshot);
});

app.MapPost("/games", (CreateGameRequest request, IGameRegistry registry) =>
{
    var gameId = string.IsNullOrWhiteSpace(request.GameId)
        ? $"match-{Guid.NewGuid():N}"[..14]
        : request.GameId.Trim();

    var participants = request.Participants is { Length: > 0 }
        ? request.Participants.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToArray()
        : ["player1", "player2"];

    if (participants.Length == 0)
        return Results.Json(new ErrorResponse("At least one valid participant is required"), statusCode: StatusCodes.Status400BadRequest);

    // Key-shaped names are reserved: a request would otherwise be unable to tell the game's
    // name from its key, and two games could share one key.
    if (EntityKey.IsKeyText(gameId) || participants.Any(EntityKey.IsKeyText))
        return Results.Json(
            new ErrorResponse("Game id and participant names must not look like keys ('g.<16 hex>' or 'u.<16 hex>')"),
            statusCode: StatusCodes.Status400BadRequest);

    // Optional rules: the uploaded .txt file content (JSON) parsed into per-object rules.
    SpaceBattle.Server.Configuration.GameRules? rules = null;
    if (!string.IsNullOrWhiteSpace(request.Rules))
    {
        if (!GameRulesParser.TryParse(request.Rules, out rules, out var rulesError))
            return Results.Json(new ErrorResponse(rulesError ?? "Invalid rules file."), statusCode: StatusCodes.Status400BadRequest);

        // Per-object overrides must address real ships: validate against the requested fleet.
        if (rules?.Objects is { Count: > 0 } objects)
        {
            var validShipIds = new HashSet<string>(participants, StringComparer.Ordinal);
            foreach (var participant in participants)
            {
                var count = request.Fleet is not null && request.Fleet.TryGetValue(participant, out var perParticipant)
                    ? perParticipant
                    : request.FleetSize ?? 1;
                for (var i = 2; i <= Math.Clamp(count, 1, GameRulesAdapter.MaxShipsPerParticipant); i++)
                {
                    validShipIds.Add($"{participant}-{i}");
                }
            }

            var unknown = objects.Keys.FirstOrDefault(key => !validShipIds.Contains(key));
            if (unknown is not null)
                return Results.Json(
                    new ErrorResponse($"Rules object '{unknown}' does not match any ship of the requested fleet."),
                    statusCode: StatusCodes.Status400BadRequest);
        }
    }

    GameStateSnapshot? snapshot = null;
    try
    {
        if (!registry.TryRegisterGame(gameId, participants, request.AutoTick, request.ArenaSpawn, rules, request.Fleet, request.FleetSize))
            return Results.Json(new ErrorResponse($"Game '{gameId}' already exists"), statusCode: StatusCodes.Status409Conflict);
    }
    catch (ArgumentException ex)
    {
        // Invalid rules against this fleet (e.g. a spawn point outside the arena).
        return Results.Json(new ErrorResponse(ex.Message), statusCode: StatusCodes.Status400BadRequest);
    }

    registry.TryGetSnapshot(gameId, out snapshot);
    return Results.Created($"/games/{gameId}", snapshot);
});

// Quick template game (правки 15.12 §2.3): the smallest useful match — two participants, the
// standard arena, default ships — with a server-generated id, so the admin panel can create
// games in one click without a per-game form.
app.MapPost("/admin/games/create-default", (
    IGameRegistry registry,
    IGameJournalWriter journal,
    TimeProvider timeProvider,
    ILogger<Program> logger) =>
{
    var gameId = $"match-{Guid.NewGuid():N}"[..14];
    if (!registry.TryRegisterGame(gameId, ["player1", "player2"], autoTickEnabled: false))
        return Results.Json(new ErrorResponse($"Game '{gameId}' already exists"), statusCode: StatusCodes.Status409Conflict);

    logger.LogInformation("Default game {GameId} created from the admin panel", gameId);
    journal.ServerLine($"game created: {gameId} (default, admin panel)");
    return Results.Created($"/games/{gameId}", new CreateDefaultGameResponse(gameId, $"/games/{gameId}"));
});

// Live state of every game (правки 15.12 §2.4): current tick, per-game command queue depth and
// status — the data of the "Состояние игр" admin table.
app.MapGet("/admin/games/state", (
    IGameStateReader stateReader,
    ICommandQueueDiagnostics queueDiagnostics,
    InMemoryGameRegistry registry) =>
{
    var depths = queueDiagnostics.GetGameQueueDepths();
    var rows = stateReader.GetGameIds()
        .Select(gameId => stateReader.TryGetSnapshot(gameId, out var snapshot)
            ? new AdminGameStateRow(
                snapshot.GameId,
                snapshot.Tick,
                depths.TryGetValue(gameId, out var depth) ? depth : 0,
                snapshot.Status,
                snapshot.AutoTick)
            {
                CreatedAt = registry.CreatedAt(gameId)
            }
            : null)
        .Where(row => row is not null)
        .Cast<AdminGameStateRow>()
        // Правки 18.12 №8: по времени создания, новые сверху (null — старые записи — вниз).
        .OrderByDescending(row => registry.CreatedAt(row.GameId))
        .ToArray();

    return Results.Ok(new AdminGameStateResponse(rows));
});

app.MapGet("/admin/state", (
    HttpContext http,
    ICommandQueueDiagnostics queueDiagnostics,
    IWorkerDiagnosticsReader workerDiagnostics,
    IGameStateReader stateReader,
    IGameSessionReader sessionReader,
    InMemoryGameRegistry registry,
    IRoutingTable routingTable,
    IGameMigrationJournal migrationJournal,
    IReadinessReader readiness,
    TimeProvider timeProvider) =>
{
    var now = timeProvider.GetUtcNow();
    var queueStats = queueDiagnostics.GetPartitionStats();
    var workerStats = workerDiagnostics.GetPartitionStats();
    var workerByIndex = workerStats.ToDictionary(static s => s.Index);
    var maintenance = http.RequestServices.GetRequiredService<ServerMaintenanceState>();

    var partitions = queueStats.Select(q =>
    {
        workerByIndex.TryGetValue(q.Index, out var w);
        return new AdminPartitionState(
            q.Index,
            q.Depth,
            q.Capacity,
            q.Capacity > 0 ? (double)q.Depth / q.Capacity : 0,
            q.EnqueuedTotal,
            q.RejectedTotal,
            w?.ProcessedTotal ?? 0,
            w?.FailedTotal ?? 0,
            w?.BusyMilliseconds ?? 0,
            w?.Utilization ?? 0,
            w?.ThroughputPerSecond ?? 0,
            w?.LastProcessedAt,
            AdminPartitionState.StateOf(q.Stopped));
    }).ToArray();

    var games = stateReader.GetGameIds()
        // Правки 18.12 №8: сортировка по времени создания (новые сверху), а не по алфавиту id.
        .OrderByDescending(gameId => registry.CreatedAt(gameId) ?? DateTimeOffset.MinValue)
        .Select(gameId =>
        {
            sessionReader.TryGetGame(gameId, out var session);
            stateReader.TryGetSnapshot(gameId, out var snapshot);
            return new AdminGameInPartitionState(
                gameId,
                routingTable.Resolve(gameId),
                snapshot?.Status ?? "unknown",
                snapshot?.Tick ?? 0,
                snapshot?.AutoTick ?? false,
                snapshot?.FuelEnabled ?? false,
                session?.Participants.ToArray() ?? [],
                snapshot?.Ships.Count ?? 0)
            {
                MigrationState = session?.IsMigrating == true ? "migrating" : "active",
                MigrationTargetPartition = session?.IsMigrating == true ? session.MigrationTarget?.ToPartition : null,
                CreatedAt = registry.CreatedAt(gameId)
            };
        })
        .ToArray();

    return Results.Ok(new AdminStateResponse(
        now,
        readiness.WorkersRunning && queueDiagnostics.PartitionCount > 0,
        queueDiagnostics.PartitionCount,
        queueDiagnostics.CapacityPerWorker,
        workerDiagnostics.WorkersRunning,
        workerDiagnostics.StartedAt is { } started ? (now - started).TotalMilliseconds : null,
        partitions,
        games)
    {
        Migrations = migrationJournal.GetRecent(),
        Queues = BuildQueueStates(queueStats, partitions, games, routingTable, stateReader, sessionReader),
        Maintenance = maintenance.Reason
    });
});

/// <summary>
/// Rows of the "Очередь игр" table: depth, peak depth, fill and utilization of every partition's
/// command queue, plus the number of games it currently owns.
/// </summary>
static IReadOnlyList<AdminQueueState> BuildQueueStates(
    IReadOnlyList<PartitionQueueStats> queueStats,
    IReadOnlyList<AdminPartitionState> partitions,
    IReadOnlyList<AdminGameInPartitionState> games,
    IRoutingTable routingTable,
    IGameStateReader stateReader,
    IGameSessionReader sessionReader)
{
    var gamesPerPartition = new int[queueStats.Count];
    foreach (var gameId in stateReader.GetGameIds())
    {
        var partition = sessionReader.PartitionOfGame(gameId, routingTable);
        if (partition >= 0 && partition < gamesPerPartition.Length)
            gamesPerPartition[partition]++;
    }

    return queueStats.Select(q =>
        new AdminQueueState(
            q.Index,
            q.Depth,
            q.PeakDepth,
            q.Capacity,
            q.Capacity > 0 ? (double)q.Depth / q.Capacity : 0,
            partitions[q.Index].Utilization,
            AdminPartitionState.StateOf(q.Stopped))
        {
            Games = gamesPerPartition[q.Index]
        })
        .ToArray();
}

// Force end (ТЗ 1.3): finishes a game immediately under its execution gate, so it never
// interleaves with a running command. Commands still queued for the game fail as for any
// finished game; the tick service skips it from the next interval.
app.MapPost("/admin/games/{gameId}/force-end", (
    string gameId,
    IGameAccessValidator access,
    ILogger<Program> logger) =>
{
    if (!access.TryResolveGame(gameId, out var session))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    long tick;
    string? winner;
    lock (session.ExecutionGate)
    {
        if (session.Status != GameStatus.InProgress)
            return Results.Json(
                new ErrorResponse($"Game is already finished (winner: {session.WinnerUsername ?? "none"})"),
                statusCode: StatusCodes.Status409Conflict);

        if (session.IsMigrating)
            return Results.Json(
                new ErrorResponse("Game is being migrated to another worker"),
                statusCode: StatusCodes.Status409Conflict);

        winner = session.DetermineLeader();
        tick = session.Tick;
        session.ForceEnd(winner, "Administrator force end");
    }

    logger.LogInformation(
        "Game {GameId} force-ended by administrator at tick {Tick}, winner: {Winner}",
        gameId, tick, winner ?? "none");

    return Results.Ok(new { status = "finished", winner, tick });
});

// Worker stop (ТЗ 1.1 + правки 15.12 §3.1): a partition with an empty queue and no games is
// stopped directly. A partition that owns games can be stopped too, with an explicit
// game_action: "migrate" moves every game to the least loaded other worker (the migration
// barrier keeps each game consistent while its commands drain), "pause" keeps the games in
// the registry with AutoTick off until the worker runs again.
app.MapPost("/admin/workers/{partition:int}/stop", async (
    int partition,
    HttpContext http,
    ICommandQueueConsumer queue,
    ICommandQueueDiagnostics queueDiagnostics,
    IWorkerDiagnosticsReader workerDiagnostics,
    IRoutingTable routingTable,
    IGameAccessValidator access,
    IGameJournalWriter journal,
    IGameStateReader stateReader,
    ICommandStatusWriter statusWriter,
    ISystemCommandDispatcher dispatcher,
    TimeProvider timeProvider,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    // The body is read by hand: bound as a parameter, a request without a body would not
    // reach the handler at all, and the confirmation must be judged here (400, not 404).
    var (readError, request) = await AdminProtocol.ReadStopRequestAsync(http, ct);
    if (readError is not null)
        return Results.Json(new ErrorResponse(readError), statusCode: StatusCodes.Status400BadRequest);

    if (request is null || !request.Confirm)
        return Results.Json(
            new ErrorResponse("Explicit confirmation required: send {\"confirm\": true}"),
            statusCode: StatusCodes.Status400BadRequest);

    if (partition < 0 || partition >= queueDiagnostics.PartitionCount)
        return Results.Json(
            new ErrorResponse($"Partition must be between 0 and {queueDiagnostics.PartitionCount - 1}"),
            statusCode: StatusCodes.Status400BadRequest);

    if (queue.IsPartitionStopped(partition))
        return Results.Ok(new { status = "stopped", partition, already_stopped = true });

    var gameAction = request.GameAction;
    if (gameAction is not null &&
        gameAction != StopWorkerRequest.Migrate &&
        gameAction != StopWorkerRequest.Pause &&
        gameAction != StopWorkerRequest.Auto)
        return Results.Json(
            new ErrorResponse($"Unknown game_action '{gameAction}': use \"migrate\", \"pause\" or \"auto\""),
            statusCode: StatusCodes.Status400BadRequest);

    // One-click rule: "auto" decides by the fleet of running workers — migrate when another
    // worker can take the games, pause when none can.
    if (gameAction == StopWorkerRequest.Auto)
        gameAction = routingTable.RunningPartitionCount > 1 ? StopWorkerRequest.Migrate : StopWorkerRequest.Pause;

    var ownedGames = FindGamesOnPartition(partition, access, stateReader, routingTable);
    if (ownedGames.Count > 0 && gameAction is null)
        return Results.Json(
            new
            {
                error = $"Worker #{partition} still owns {ownedGames.Count} game(s); send game_action \"auto\", \"migrate\" or \"pause\" to stop it with them",
                partition,
                games = ownedGames
            },
            statusCode: StatusCodes.Status409Conflict);

    // Правки 18.12 №4: остановка последнего воркера больше не блокируется — его игры
    // замораживаются (автотики off, команды копятся в очереди) и оживут при «Запустить».
    // Мигрировать некуда: это единственный воркер.
    var lastWorker = routingTable.RunningPartitionCount <= 1;
    if (lastWorker)
    {
        if (gameAction == StopWorkerRequest.Migrate)
            return Results.Json(
                new ErrorResponse("This is the last running worker: the games cannot migrate anywhere, they will be paused"),
                statusCode: StatusCodes.Status409Conflict);
        gameAction = StopWorkerRequest.Pause;
    }

    var gamesMigrated = 0;
    var gamesPaused = 0;
    if (ownedGames.Count > 0 && gameAction == StopWorkerRequest.Migrate)
    {
        // Правки 18.12 №5: игры распределяются равномерно по оставшимся воркерам, а не
        // скопом на одного «самого свободного». Кандидаты — работающие воркеры кроме
        // останавливаемого; каждая следующая игра достаётся наименее загруженному кандидату
        // с учётом уже отправленных на него игр (глубина очереди + счётчик раздачи).
        var candidates = queueDiagnostics.GetPartitionStats()
            .Where(q => q.Index != partition && !routingTable.IsPartitionStopped(q.Index))
            .OrderBy(q => q.Depth)
            .ThenBy(q => q.Index)
            .Select(q => q.Index)
            .ToList();
        if (candidates.Count == 0)
            return Results.Json(
                new ErrorResponse("No other running worker to migrate the games to; use game_action \"pause\" to stop the games instead"),
                statusCode: StatusCodes.Status409Conflict);

        var assigned = new int[queueDiagnostics.PartitionCount];
        foreach (var gameId in ownedGames)
        {
            // Наименее загруженный кандидат: глубина очереди + уже назначенные игры.
            var target = candidates
                .OrderBy(i => queueDiagnostics.GetPartitionStats()[i].Depth + assigned[i])
                .ThenBy(i => i)
                .First();

            if (!access.TryResolveGame(gameId, out var session))
                continue;

            var from = routingTable.PartitionOf(session.GameKey);
            if (!session.TryBeginMigration(from, target, timeProvider.GetUtcNow()))
                continue; // already migrating to somewhere: its barrier will finish the move

            var dispatched = await dispatcher.DispatchAsync(gameId, SystemCommandTypes.MigrateGame, null, ct);
            if (dispatched.Outcome != QueueEnqueueOutcome.Enqueued)
            {
                session.AbortMigration();
                continue;
            }

            assigned[target]++;
            gamesMigrated++;
        }

        if (gamesMigrated == 0)
            return Results.Json(
                new ErrorResponse($"None of the {ownedGames.Count} game(s) of worker #{partition} could be migrated"),
                statusCode: StatusCodes.Status409Conflict);
    }
    else if (ownedGames.Count > 0 && gameAction == StopWorkerRequest.Pause)
    {
        // Pause: the games stay in the registry with their ticks off; commands still queue up
        // and will be executed once the worker is started again (or after a manual migrate).
        foreach (var gameId in ownedGames)
        {
            if (access.TryResolveGame(gameId, out var session))
            {
                session.SetAutoTick(false);
                gamesPaused++;
            }
        }
    }

    // The last command may still be executing: give the worker a moment to become idle.
    if (!await WaitWorkerIdleAsync(partition, queueDiagnostics, workerDiagnostics, TimeSpan.FromMilliseconds(500), ct))
    {
        http.Response.Headers.RetryAfter = "1";
        return Results.Json(
            new ErrorResponse($"Worker #{partition} is still executing a command; retry in a second"),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var outcome = queue.TryStopPartition(partition, request.Force, out var abandoned);
    if (outcome == PartitionStopOutcome.QueueNotEmpty)
    {
        http.Response.Headers.RetryAfter = "1";
        var depth = queueDiagnostics.GetPartitionStats()[partition].Depth;
        return Results.Json(
            new
            {
                error = $"Worker #{partition} has {depth} command(s) waiting in its queue; send {StopWorkerRequest.ForceHint} to stop it and cancel them",
                partition,
                queue_depth = depth
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    routingTable.SetPartitionStopped(partition, true);
    var cancelledAt = DateTimeOffset.UtcNow;
    foreach (var command in abandoned)
    {
        statusWriter.MarkCancelled(command.CommandId, "Worker stopped by administrator", cancelledAt);
        // A cancelled migration barrier would otherwise leave the game frozen forever.
        if (command.IsSystemCommand &&
            string.Equals(command.Envelope.Command.Type, SystemCommandTypes.MigrateGame, StringComparison.Ordinal) &&
            access.TryResolveGame(command.Envelope.GameId, out var migrating))
        {
            migrating.AbortMigration();
        }
    }

    logger.LogWarning(
        "Worker #{Partition} stopped by administrator (force: {Force}, commands cancelled: {Cancelled})",
        partition, request.Force, abandoned.Count);
    journal.ServerLine($"worker #{partition} stopped (migrated: {gamesMigrated}, paused: {gamesPaused}, cancelled commands: {abandoned.Count})");

    return Results.Ok(new
    {
        status = "stopped",
        partition,
        games_migrated = gamesMigrated,
        games_paused = gamesPaused,
        cancelled_commands = abandoned.Count
    });
});

// Counterpart of the stop endpoint: starts the loop of a stopped partition again.
app.MapPost("/admin/workers/{partition:int}/start", (
    int partition,
    ICommandQueueConsumer queue,
    ICommandQueueDiagnostics queueDiagnostics,
    IRoutingTable routingTable,
    IGameJournalWriter journal,
    ILogger<Program> logger) =>
{
    if (partition < 0 || partition >= queueDiagnostics.PartitionCount)
        return Results.Json(
            new ErrorResponse($"Partition must be between 0 and {queueDiagnostics.PartitionCount - 1}"),
            statusCode: StatusCodes.Status400BadRequest);

    if (!queue.IsPartitionStopped(partition))
        return Results.Ok(new { status = "running", partition, already_running = true });

    queue.TryStartPartition(partition);
    routingTable.SetPartitionStopped(partition, false);
    logger.LogInformation("Worker #{Partition} started again by administrator", partition);
    journal.ServerLine($"worker #{partition} started again");

    return Results.Ok(new { status = "running", partition });
});

// Dump (ТЗ 2.3): a consistent copy of every live game. While it is taken no command is
// admitted, so all queues are empty and every session is idle.
app.MapPost("/admin/dump", async (
    HttpContext http,
    GamePersistence persistence,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var records = await persistence.DumpAsync(ct);
    if (records is null)
    {
        http.Response.Headers.RetryAfter = "2";
        return Results.Json(
            new ErrorResponse("A dump or restore is already in progress"),
            statusCode: StatusCodes.Status409Conflict);
    }

    var bytes = JsonSerializer.SerializeToUtf8Bytes(records, JsonSerializerOptions.Web);
    http.Response.Headers[AdminProtocol.XDumpSizeBytesHeader] = bytes.Length.ToString(CultureInfo.InvariantCulture);
    logger.LogInformation("Dump of {Games} game(s) taken: {Bytes} bytes", records.Count, bytes.Length);

    return Results.Bytes(bytes, "application/json");
});

// Правки 18.12 №7: скачивание лога отдельной игры (история всех команд + последние события)
// в виде текстового файла. Лог можно скачать и во время игры, и после её завершения.
app.MapGet("/admin/games/{gameId}/log", (
    string gameId,
    IGameJournalReader journal,
    IGameStateReader stateReader) =>
{
    if (!stateReader.TryGetSnapshot(gameId, out var snapshot))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var text = journal.BuildGameLog(gameId, snapshot.Events);
    return Results.Bytes(
        System.Text.Encoding.UTF8.GetBytes(text),
        "text/plain; charset=utf-8",
        fileDownloadName: $"game-{gameId}-log.txt");
});

// Правки 18.12 №7: хвост серверного журнала (последние строки по всем играм и серверу).
app.MapGet("/admin/log", (
    IGameJournalReader journal) =>
{
    var text = journal.BuildServerLog();
    return Results.Bytes(
        System.Text.Encoding.UTF8.GetBytes(text),
        "text/plain; charset=utf-8",
        fileDownloadName: "server-log.txt");
});

// ===== 6) Штатная остановка сервера: дамп -> лог -> graceful stop =====
// В отличие от Ctrl+C: сначала снимается согласованный дамп всех игр (уже существующим
// механизмом /admin/dump), в ответ отдаются байты дампа, а сам процесс останавливается
// через IHostApplicationLifetime.StopApplication после отдачи ответа.
app.MapPost("/admin/shutdown", async (
    HttpContext http,
    GamePersistence persistence,
    IGameJournalReader journal,
    IHostApplicationLifetime lifetime,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var dump = await persistence.DumpAsync(ct);
    if (dump is null)
    {
        // Уже идёт дамп/восстановление — останавливаться небезопасно, пробуем позже.
        http.Response.Headers.RetryAfter = "2";
        return Results.Json(
            new ErrorResponse("A dump or restore is already in progress; retry shutdown in a moment"),
            statusCode: StatusCodes.Status409Conflict);
    }

    logger.LogInformation("Graceful shutdown requested from the admin panel: {Games} game(s) dumped", dump.Count);

    // Сервер останавливается сразу после того, как ответ (дамп + лог) уйдёт клиенту.
    _ = Task.Run(async () =>
    {
        try { await Task.Delay(500, CancellationToken.None); }
        catch { /* отмена не важна */ }
        lifetime.StopApplication();
    });

    var body = System.Text.Encoding.UTF8.GetBytes(journal.BuildServerLog());
    http.Response.Headers[AdminProtocol.XDumpSizeBytesHeader] = dump.Count.ToString(CultureInfo.InvariantCulture);
    return Results.Bytes(body, "text/plain; charset=utf-8", fileDownloadName: "server-shutdown-log.txt");
});

// Restore (ТЗ 2.3): the body is the array produced by the dump. Every record is validated
// before anything is registered; one invalid record rejects the whole dump.
app.MapPost("/admin/restore", async (
    HttpContext http,
    GamePersistence persistence,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    // A dump of many games is larger than the per-request limit of a player command.
    http.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = AdminProtocol.RestoreMaxBodyBytes;

    if (http.Request.ContentLength > AdminProtocol.RestoreMaxBodyBytes)
        return Results.Json(
            new ErrorResponse($"Restore body exceeds {AdminProtocol.RestoreMaxBodyBytes} bytes"),
            statusCode: StatusCodes.Status413PayloadTooLarge);

    GameDumpRecord[] records;
    try
    {
        using var document = await JsonDocument.ParseAsync(
            new SizeLimitedStream(http.Request.Body, AdminProtocol.RestoreMaxBodyBytes),
            cancellationToken: ct);
        var root = document.RootElement;

        // A bare array is the canonical form; {"games": [...]} is accepted for convenience.
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("games", out var wrapped))
            root = wrapped;

        if (root.ValueKind != JsonValueKind.Array)
            return Results.Json(
                new ErrorResponse("Request body must be a JSON array of game dump records"),
                statusCode: StatusCodes.Status400BadRequest);

        records = root.Deserialize<GameDumpRecord[]>(JsonSerializerOptions.Web) ?? [];
    }
    catch (Exception ex) when (ex is JsonException or InvalidDataException)
    {
        return Results.Json(
            new ErrorResponse($"Invalid dump: {ex.Message}"),
            statusCode: StatusCodes.Status400BadRequest);
    }

    var outcome = persistence.Restore(records);
    logger.LogInformation(
        "Restore of {Records} dump record(s): {Status}, restored {Restored}, skipped {Skipped}",
        records.Length,
        outcome.Status,
        outcome.Counts?.RestoredGames ?? 0,
        outcome.Counts?.SkippedExisting ?? 0);

    if (outcome.Status == RestoreStatus.Busy)
    {
        http.Response.Headers.RetryAfter = "2";
        return Results.Json(
            new ErrorResponse("A dump or restore is already in progress"),
            statusCode: StatusCodes.Status409Conflict);
    }

    if (outcome.Status == RestoreStatus.Rejected)
    {
        return Results.Json(
            new
            {
                error = $"Dump rejected: {outcome.RejectedRecords.Count} invalid record(s)",
                errors = outcome.RejectedRecords
            },
            statusCode: StatusCodes.Status400BadRequest);
    }

    return Results.Ok(new
    {
        restored_games = outcome.Counts!.RestoredGames,
        skipped_existing = outcome.Counts.SkippedExisting
    });
});

// Resharding: moves a game to another worker. The game is frozen, a migration barrier is
// queued behind everything already queued for it, and the barrier re-points the routing row.
app.MapPost("/admin/games/{gameId}/migrate", async (
    string gameId,
    MigrateGameRequest request,
    HttpContext http,
    IGameAccessValidator access,
    IRoutingTable routingTable,
    ISystemCommandDispatcher dispatcher,
    TimeProvider timeProvider,
    CancellationToken ct) =>
{
    if (!access.TryResolveGame(gameId, out var session))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    if (request.Partition < 0 || request.Partition >= routingTable.PartitionCount)
        return Results.Json(
            new ErrorResponse($"Partition must be between 0 and {routingTable.PartitionCount - 1}"),
            statusCode: StatusCodes.Status400BadRequest);

    // A stopped worker executes nothing, so a game must not be moved onto it.
    if (routingTable.IsPartitionStopped(request.Partition))
        return Results.Json(
            new ErrorResponse($"Worker #{request.Partition} is stopped"),
            statusCode: StatusCodes.Status400BadRequest);

    var from = routingTable.PartitionOf(session.GameKey);
    if (request.Partition == from)
        return Results.Ok(new { status = "unchanged", partition = from });

    var now = timeProvider.GetUtcNow();
    if (!session.TryBeginMigration(from, request.Partition, now))
        return Results.Json(new ErrorResponse("Game is already being migrated"), statusCode: StatusCodes.Status409Conflict);

    // The barrier goes to the game's current partition: it runs after every command queued before the freeze.
    var dispatched = await dispatcher.DispatchAsync(gameId, SystemCommandTypes.MigrateGame, null, ct);
    if (dispatched.Outcome != QueueEnqueueOutcome.Enqueued)
    {
        session.AbortMigration();
        http.Response.Headers.RetryAfter = "1";
        return Results.Json(new ErrorResponse("Game is migrating to another worker"), statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Accepted(
        $"/commands/{dispatched.CommandId}",
        new
        {
            status = "migrating",
            from_partition = from,
            to_partition = request.Partition,
            requested_at = now,
            command_id = dispatched.CommandId
        });
});

app.MapPost("/games/{gameId}/reset", async (
    string gameId,
    ResetArenaRequest? request,
    IGameAccessValidator access,
    IRoutingTable routingTable,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var autoTick = request?.AutoTick ?? true;
    var dispatched = await dispatcher.DispatchAsync(gameId, SystemCommandTypes.ResetArena, new { auto_tick = autoTick }, ct);
    return ToSystemCommandResult(dispatched, gameId, routingTable);
});

app.MapPost("/games/{gameId}/simulation/start", async (
    string gameId,
    IGameAccessValidator access,
    IRoutingTable routingTable,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var dispatched = await dispatcher.DispatchAsync(gameId, SystemCommandTypes.SetAutoTick, new { enabled = true }, ct);
    return ToSystemCommandResult(dispatched, gameId, routingTable);
});

app.MapPost("/games/{gameId}/simulation/stop", async (
    string gameId,
    IGameAccessValidator access,
    IRoutingTable routingTable,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var dispatched = await dispatcher.DispatchAsync(gameId, SystemCommandTypes.SetAutoTick, new { enabled = false }, ct);
    return ToSystemCommandResult(dispatched, gameId, routingTable);
});

app.MapPost("/games/{gameId}/tick", async (
    string gameId,
    IGameAccessValidator access,
    IRoutingTable routingTable,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var dispatched = await dispatcher.DispatchAsync(gameId, SystemCommandTypes.Tick, args: null, ct);
    return ToSystemCommandResult(dispatched, gameId, routingTable);
});

app.MapGet("/health", () => Results.Ok(new HealthResponse("ok")));

app.MapGet("/ready", (IReadinessReader readiness, ICommandQueueState queueState, IOptions<ServerOptions> options) =>
{
    var isReady = readiness.WorkersRunning && queueState.IsAccepting;
    var payload = new ReadinessResponse(
        isReady ? "ready" : "not_ready",
        readiness.WorkersRunning,
        queueState.IsAccepting,
        options.Value.Workers.WorkerCount);

    return Results.Json(
        payload,
        statusCode: isReady ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
});

app.MapFallback(() =>
    Results.Json(new ErrorResponse("Endpoint was not found"), statusCode: StatusCodes.Status404NotFound));

app.Run();

static IResult ToSystemCommandResult(SystemCommandDispatchResult dispatched, string gameId, IRoutingTable routingTable)
{
    if (dispatched.Outcome == QueueEnqueueOutcome.Enqueued && dispatched.CommandId is not null)
    {
        var statusUrl = $"/commands/{dispatched.CommandId}";
        return Results.Accepted(
            statusUrl,
            new CommandAcceptedResponse(
                dispatched.CommandId,
                dispatched.Ack!.Value,
                dispatched.RoutingHash!.Value,
                "queued",
                statusUrl));
    }

    var message = dispatched.Outcome switch
    {
        QueueEnqueueOutcome.ShuttingDown => "Server is shutting down",
        QueueEnqueueOutcome.Blocked => "Game is migrating to another worker",
        QueueEnqueueOutcome.PartitionStopped => $"Worker #{routingTable.Resolve(gameId)} is stopped",
        _ => "Command queue is full"
    };

    return Results.Json(new ErrorResponse(message), statusCode: StatusCodes.Status503ServiceUnavailable);
}

static IReadOnlyList<string> FindGamesOnPartition(
    int partition,
    IGameAccessValidator access,
    IGameStateReader stateReader,
    IRoutingTable routingTable)
{
    var owned = new List<string>();
    foreach (var gameId in stateReader.GetGameIds())
    {
        if (access.PartitionOfGame(gameId, routingTable) == partition)
            owned.Add(gameId);
    }

    return owned;
}

/// <summary>
/// Polls the partition until its queue is empty and every command it received was processed,
/// or until <paramref name="timeout"/> elapsed.
/// </summary>
static async Task<bool> WaitWorkerIdleAsync(
    int partition,
    ICommandQueueDiagnostics queueDiagnostics,
    IWorkerDiagnosticsReader workerDiagnostics,
    TimeSpan timeout,
    CancellationToken ct)
{
    var deadline = DateTime.UtcNow + timeout;
    while (true)
    {
        var queue = queueDiagnostics.GetPartitionStats().FirstOrDefault(q => q.Index == partition);
        var worker = workerDiagnostics.GetPartitionStats().FirstOrDefault(w => w.Index == partition);
        if (queue is not null && queue.Depth == 0 && worker is not null && queue.EnqueuedTotal == worker.ProcessedTotal)
            return true;

        if (DateTime.UtcNow >= deadline)
            return false;

        await Task.Delay(10, ct);
    }
}

/// <summary>Wraps a stream and fails with <see cref="InvalidDataException"/> past a byte limit.</summary>
public partial class Program;

/// <summary>Protocol constants of the administrative dump/restore endpoints.</summary>
internal static class AdminProtocol
{
    /// <summary>Upper bound for a restore body; a dump of thousands of games fits well below it.</summary>
    public const long RestoreMaxBodyBytes = 8L * 1024 * 1024;

    public const string XDumpSizeBytesHeader = "X-Dump-Size-Bytes";

    /// <summary>
    /// Body of the worker stop endpoint: null when there is none, or an error text when it is
    /// not valid JSON.
    /// </summary>
    public static async Task<(string? Error, StopWorkerRequest? Request)> ReadStopRequestAsync(
        HttpContext http,
        CancellationToken ct)
    {
        if (http.Request.ContentLength is null or 0 && !http.Request.Headers.ContainsKey("Content-Type"))
            return (null, null);

        try
        {
            var request = await JsonSerializer.DeserializeAsync<StopWorkerRequest>(
                http.Request.Body, JsonSerializerOptions.Web, ct);
            return (null, request);
        }
        catch (JsonException ex)
        {
            return ($"Invalid request body: {ex.Message}", null);
        }
    }
}

/// <summary>Ids of the games whose routing row points at <paramref name="partition"/>.</summary>

internal sealed class SizeLimitedStream(Stream inner, long maxBytes) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadInner(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) => ReadInner(buffer);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        Count(read);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int ReadInner(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        Count(read);
        return read;
    }

    private void Count(int read)
    {
        _read += read;
        if (_read > maxBytes)
            throw new InvalidDataException($"Restore body exceeds {maxBytes} bytes");
    }
}
