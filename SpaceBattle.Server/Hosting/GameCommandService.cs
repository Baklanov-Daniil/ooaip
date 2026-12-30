using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Hosting;

public sealed class GameCommandService(
    IGameRegistry registry,
    IGameAccessValidator access,
    IGameStateReader states,
    ISystemCommandDispatcher dispatcher,
    IRoutingTable routing,
    IGameJournalWriter journalWriter,
    TimeProvider timeProvider,
    ILogger<GameCommandService> logger)
{
    public ApiOperationResult<GameStateSnapshot> CreateGame(CreateGameRequest request)
    {
        var id = request.GameId?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(id))
            id = NewGameId();
        var participants = BuildParticipants(request.Participants);
        if (participants.Length == 0)
            return ApiOperationResult<GameStateSnapshot>.Failure(400, "At least one valid participant is required");
        if (EntityKey.IsKeyText(id) || participants.Any(EntityKey.IsKeyText))
            return ApiOperationResult<GameStateSnapshot>.Failure(400, "Game id and participant names must not look like keys ('g.<16 hex>' or 'u.<16 hex>')");
        var (rules, rulesError) = TryBuildRules(request, participants);
        if (rulesError is not null)
            return ApiOperationResult<GameStateSnapshot>.Failure(400, rulesError);
        try
        {
            if (!registry.TryRegisterGame(id, participants, request.AutoTick, request.ArenaSpawn, rules, request.Fleet, request.FleetSize))
                return ApiOperationResult<GameStateSnapshot>.Failure(409, $"Game '{id}' already exists");
        }
        catch (ArgumentException ex)
        {
            return ApiOperationResult<GameStateSnapshot>.Failure(400, ex.Message);
        }
        states.TryGetSnapshot(id, out var snapshot);
        journalWriter.ServerLine($"game created: {id}; participants={string.Join(",", participants)}");
        return ApiOperationResult<GameStateSnapshot>.Success(snapshot!, 201, $"/games/{id}");
    }

    public ApiOperationResult<CreateDefaultGameResponse> CreateDefaultGame()
    {
        var id = NewGameId();
        if (!registry.TryRegisterGame(id, ["player1", "player2"], autoTickEnabled: false))
            return ApiOperationResult<CreateDefaultGameResponse>.Failure(409, $"Game '{id}' already exists");
        logger.LogInformation("Default game {GameId} created from the admin panel", id);
        journalWriter.ServerLine($"game created: {id} (default, admin panel)");
        return ApiOperationResult<CreateDefaultGameResponse>.Success(
            new CreateDefaultGameResponse(id, $"/games/{id}"), 201, $"/games/{id}");
    }

    public Task<ApiOperationResult<object>> ResetAsync(string id, ResetArenaRequest? request, CancellationToken ct) =>
        DispatchSystemCommand(id, SystemCommandTypes.ResetArena, new { auto_tick = request?.AutoTick ?? true }, ct);

    public Task<ApiOperationResult<object>> SetAutoTickAsync(string id, bool enabled, CancellationToken ct) =>
        DispatchSystemCommand(id, SystemCommandTypes.SetAutoTick, new { enabled }, ct);

    public Task<ApiOperationResult<object>> TickAsync(string id, CancellationToken ct) =>
        DispatchSystemCommand(id, SystemCommandTypes.Tick, null, ct);

    public ApiOperationResult<object> ForceEndGame(string id)
    {
        if (!access.TryResolveGame(id, out var session))
            return ApiOperationResult<object>.Failure(404, "Game was not found");
        long tick;
        string? winner;
        lock (session.ExecutionGate)
        {
            if (session.Status != GameStatus.InProgress)
                return ApiOperationResult<object>.Failure(409, $"Game is already finished (winner: {session.WinnerUsername ?? "none"})");
            if (session.IsMigrating)
                return ApiOperationResult<object>.Failure(409, "Game is being migrated to another worker");
            winner = session.DetermineLeader();
            tick = session.Tick;
            session.ForceEnd(winner, "Administrator force end");
        }
        logger.LogInformation("Game {GameId} force-ended by administrator at tick {Tick}, winner: {Winner}", id, tick, winner ?? "none");
        return ApiOperationResult<object>.Success(new { status = "finished", winner, tick });
    }

    public async Task<ApiOperationResult<object>> MigrateAsync(string id, MigrateGameRequest request, CancellationToken ct)
    {
        if (!access.TryResolveGame(id, out var session))
            return ApiOperationResult<object>.Failure(404, "Game was not found");
        var partitionError = ValidateTargetPartition(request.Partition);
        if (partitionError is not null)
            return ApiOperationResult<object>.Failure(400, partitionError);
        var from = routing.PartitionOf(session.GameKey);
        if (from == request.Partition)
            return ApiOperationResult<object>.Success(new { status = "unchanged", partition = from });
        var at = timeProvider.GetUtcNow();
        if (!session.TryBeginMigration(from, request.Partition, at))
            return ApiOperationResult<object>.Failure(409, "Game is already being migrated");
        var dispatch = await dispatcher.DispatchAsync(id, SystemCommandTypes.MigrateGame, null, ct);
        if (dispatch.Outcome != QueueEnqueueOutcome.Enqueued)
        {
            session.AbortMigration();
            return ApiOperationResult<object>.Failure(503, "Game is migrating to another worker", retryAfterSeconds: 1);
        }
        journalWriter.ServerLine($"migration requested game={id} from_worker=#{from} to_worker=#{request.Partition} command={dispatch.CommandId}");
        return ApiOperationResult<object>.Success(
            new { status = "migrating", from_partition = from, to_partition = request.Partition, requested_at = at, command_id = dispatch.CommandId },
            202,
            $"/commands/{dispatch.CommandId}");
    }

    private static string NewGameId() => $"match-{Guid.NewGuid():N}"[..14];

    private static string[] BuildParticipants(IReadOnlyList<string>? participants)
    {
        if (participants is not { Count: > 0 })
            return ["player1", "player2"];
        return participants.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static (GameRules? Rules, string? Error) TryBuildRules(CreateGameRequest request, string[] participants)
    {
        if (string.IsNullOrWhiteSpace(request.Rules))
            return (null, null);
        if (!GameRulesParser.TryParse(request.Rules, out var rules, out var error))
            return (null, error ?? "Invalid rules file.");
        if (rules?.Objects is not { Count: > 0 } objects)
            return (rules, null);
        var validIds = BuildValidShipIds(request, participants);
        var unknown = objects.Keys.FirstOrDefault(key => !validIds.Contains(key));
        if (unknown is not null)
            return (rules, $"Rules object '{unknown}' does not match any ship of the requested fleet.");
        return (rules, null);
    }

    private static HashSet<string> BuildValidShipIds(CreateGameRequest request, string[] participants)
    {
        var validIds = new HashSet<string>(participants, StringComparer.Ordinal);
        foreach (var participant in participants)
        {
            var fleetCount = request.FleetSize ?? 1;
            if (request.Fleet is not null && request.Fleet.TryGetValue(participant, out var configuredCount))
                fleetCount = configuredCount;
            for (var index = 2; index <= Math.Clamp(fleetCount, 1, GameRulesAdapter.MaxShipsPerParticipant); index++)
                validIds.Add($"{participant}-{index}");
        }
        return validIds;
    }

    private string? ValidateTargetPartition(int partition)
    {
        if (partition < 0 || partition >= routing.PartitionCount)
            return $"Partition must be between 0 and {routing.PartitionCount - 1}";
        if (routing.IsPartitionStopped(partition))
            return $"Worker #{partition} is stopped";
        return null;
    }

    private async Task<ApiOperationResult<object>> DispatchSystemCommand(string id, string type, object? args, CancellationToken ct)
    {
        if (!access.Exists(id))
            return ApiOperationResult<object>.Failure(404, "Game was not found");
        var result = await dispatcher.DispatchAsync(id, type, args, ct);
        if (result.Outcome == QueueEnqueueOutcome.Enqueued)
        {
            var url = $"/commands/{result.CommandId}";
            return ApiOperationResult<object>.Success(
                new CommandAcceptedResponse(result.CommandId!, result.Ack!.Value, result.RoutingHash!.Value, "queued", url),
                202,
                url);
        }
        return ApiOperationResult<object>.Failure(503, EnqueueError(result.Outcome, id), retryAfterSeconds: 1);
    }

    private string EnqueueError(QueueEnqueueOutcome outcome, string id)
    {
        if (outcome == QueueEnqueueOutcome.ShuttingDown)
            return "Server is shutting down";
        if (outcome == QueueEnqueueOutcome.Blocked)
            return "Game is migrating to another worker";
        if (outcome == QueueEnqueueOutcome.PartitionStopped)
            return $"Worker #{routing.Resolve(id)} is stopped";
        return "Command queue is full";
    }
}
