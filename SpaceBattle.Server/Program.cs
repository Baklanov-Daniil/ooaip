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

builder.Services.AddSingleton<InMemoryGameRegistry>();
builder.Services.AddSingleton<IGameRegistry>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameAccessValidator>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameSessionReader>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IGameStateReader>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
builder.Services.AddSingleton<IAutoTickGameProvider>(sp => sp.GetRequiredService<InMemoryGameRegistry>());

builder.Services.AddSingleton<ISequenceGenerator, MonotonicSequenceGenerator>();
builder.Services.AddSingleton<IRoutingTable, HashRoutingTable>();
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
builder.Services.AddSingleton<ISystemCommandDispatcher, SystemCommandDispatcher>();

builder.Services.AddSingleton<ICommandProcessor, GameCommandProcessor>();

builder.Services.AddHostedService<CommandWorkerService>();
builder.Services.AddHostedService<GameTickService>();

var app = builder.Build();

// Serve visual battle dashboard from wwwroot/index.html on GET /.
app.UseDefaultFiles();
app.UseStaticFiles();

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
    var snapshots = stateReader.GetGameIds()
        .Select(id => stateReader.TryGetSnapshot(id, out var snap) ? snap : null)
        .Where(snap => snap is not null)
        .ToArray();

    return Results.Ok(new { games = snapshots });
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

    if (!registry.TryRegisterGame(gameId, participants, request.AutoTick, request.ArenaSpawn, rules, request.Fleet, request.FleetSize))
        return Results.Json(new ErrorResponse($"Game '{gameId}' already exists"), statusCode: StatusCodes.Status409Conflict);

    registry.TryGetSnapshot(gameId, out var snapshot);
    return Results.Created($"/games/{gameId}", snapshot);
});

app.MapGet("/admin/state", (
    ICommandQueueDiagnostics queueDiagnostics,
    IWorkerDiagnosticsReader workerDiagnostics,
    IGameStateReader stateReader,
    IGameSessionReader sessionReader,
    IRoutingTable routingTable,
    IReadinessReader readiness,
    TimeProvider timeProvider) =>
{
    var now = timeProvider.GetUtcNow();
    var queueStats = queueDiagnostics.GetPartitionStats();
    var workerStats = workerDiagnostics.GetPartitionStats();
    var workerByIndex = workerStats.ToDictionary(static s => s.Index);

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
            w?.LastProcessedAt);
    }).ToArray();

    var games = stateReader.GetGameIds()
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
                snapshot?.Ships.Count ?? 0);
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
        games));
});

app.MapPost("/games/{gameId}/reset", async (
    string gameId,
    ResetArenaRequest? request,
    IGameAccessValidator access,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var autoTick = request?.AutoTick ?? true;
    var dispatched = await dispatcher.DispatchAsync(gameId, "ResetArena", new { auto_tick = autoTick }, ct);
    return ToSystemCommandResult(dispatched);
});

app.MapPost("/games/{gameId}/simulation/start", async (
    string gameId,
    IGameAccessValidator access,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var dispatched = await dispatcher.DispatchAsync(gameId, "SetAutoTick", new { enabled = true }, ct);
    return ToSystemCommandResult(dispatched);
});

app.MapPost("/games/{gameId}/simulation/stop", async (
    string gameId,
    IGameAccessValidator access,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var dispatched = await dispatcher.DispatchAsync(gameId, "SetAutoTick", new { enabled = false }, ct);
    return ToSystemCommandResult(dispatched);
});

app.MapPost("/games/{gameId}/tick", async (
    string gameId,
    IGameAccessValidator access,
    ISystemCommandDispatcher dispatcher,
    CancellationToken ct) =>
{
    if (!access.Exists(gameId))
        return Results.Json(new ErrorResponse("Game was not found"), statusCode: StatusCodes.Status404NotFound);

    var dispatched = await dispatcher.DispatchAsync(gameId, "Tick", args: null, ct);
    return ToSystemCommandResult(dispatched);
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

static IResult ToSystemCommandResult(SystemCommandDispatchResult dispatched)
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

    var message = dispatched.Outcome == QueueEnqueueOutcome.ShuttingDown
        ? "Server is shutting down"
        : "Command queue is full";

    return Results.Json(new ErrorResponse(message), statusCode: StatusCodes.Status503ServiceUnavailable);
}

public partial class Program;
