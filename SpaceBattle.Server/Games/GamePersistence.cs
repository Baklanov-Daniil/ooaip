using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Options;
using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;

namespace SpaceBattle.Server.Games;

/// <summary>Outcome of POST /admin/restore.</summary>
/// <param name="RejectedRecords">Validation errors, with the index of the offending record.</param>
/// <param name="Counts">How many games were registered; only set on success.</param>
public sealed record RestoreOutcome(
    RestoreStatus Status,
    IReadOnlyList<RestoreRejection> RejectedRecords,
    RestoreCounts? Counts);

public enum RestoreStatus
{
    Restored,
    Busy,
    Rejected
}

public sealed record RestoreRejection(int Index, string Error);

public sealed record RestoreCounts(int RestoredGames, int SkippedExisting);

/// <summary>
/// Administrator dump and restore. A dump is taken while player commands are held off
/// (<see cref="ServerMaintenanceState"/>) and the queues are idle, each game under its
/// execution gate, so it is a consistent picture. A restore first validates every record and
/// registers nothing when any of them is broken; existing games are never overwritten.
/// </summary>
public sealed class GamePersistence(
    InMemoryGameRegistry registry,
    IOptions<ServerOptions> options,
    ICommandQueueDiagnostics queue,
    IWorkerDiagnosticsReader workers,
    ServerMaintenanceState maintenance,
    ILogger<GamePersistence> logger)
{
    /// <summary>How long a dump waits for busy workers before it serializes each game under its gate.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(10);

    private readonly SimulationOptions _simulation = options.Value.Simulation;

    /// <summary>Null when another dump or restore is already running.</summary>
    public async Task<IReadOnlyList<GameDumpRecord>?> DumpAsync(CancellationToken cancellationToken)
    {
        if (!maintenance.TryEnter("dump"))
            return null;

        try
        {
            var waited = await WaitUntilWorkersIdleAsync(cancellationToken).ConfigureAwait(false);
            var sessions = registry.Sessions;
            var records = new List<GameDumpRecord>(sessions.Count);
            foreach (var session in sessions)
            {
                lock (session.ExecutionGate)
                {
                    records.Add(session.BuildDumpRecord());
                }
            }

            logger.LogInformation(
                "Dump taken: {GameCount} game(s), queue idle after {WaitedMs} ms",
                records.Count,
                waited);
            return records;
        }
        finally
        {
            maintenance.Exit();
        }
    }

    public RestoreOutcome Restore(IReadOnlyList<GameDumpRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        // Everything is validated before anything is registered: a broken dump changes nothing.
        var plans = new List<(string GameId, GameSessionSpec Spec, RestoredGameState State)>();
        var skipped = 0;
        var rejections = new List<RestoreRejection>();
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            if (record is null)
            {
                rejections.Add(new RestoreRejection(index, "Record is null."));
                continue;
            }

            if (registry.Exists(record.GameId))
            {
                skipped++;
                continue;
            }

            if (!GameDumpReader.TryBuildPlan(record, _simulation, out var spec, out var state, out var error))
            {
                rejections.Add(new RestoreRejection(index, error));
                continue;
            }

            plans.Add((record.GameId, spec, state));
        }

        if (rejections.Count > 0)
        {
            logger.LogWarning("Restore rejected: {Count} invalid record(s)", rejections.Count);
            return new RestoreOutcome(RestoreStatus.Rejected, rejections, null);
        }

        if (!maintenance.TryEnter("restore"))
            return new RestoreOutcome(RestoreStatus.Busy, [], null);

        try
        {
            var restored = 0;
            foreach (var (gameId, spec, state) in plans)
            {
                if (registry.TryRegisterRestoredGame(gameId, spec, state))
                    restored++;
                else
                    skipped++;
            }

            logger.LogInformation(
                "Restored {Restored} game(s) from a dump, {Skipped} skipped as already existing",
                restored,
                skipped);
            return new RestoreOutcome(RestoreStatus.Restored, [], new RestoreCounts(restored, skipped));
        }
        finally
        {
            maintenance.Exit();
        }
    }

    /// <summary>A worker is idle when nothing waits in its buffer and it finished every command it took.</summary>
    public bool AreWorkersIdle()
    {
        var queued = queue.GetPartitionStats();
        if (queued.Any(p => p.Depth > 0))
            return false;

        return workers.GetPartitionStats().All(w => queued[w.Index].EnqueuedTotal == w.ProcessedTotal);
    }

    private async Task<long> WaitUntilWorkersIdleAsync(CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        while (!AreWorkersIdle())
        {
            var elapsed = Environment.TickCount64 - started;
            if (elapsed >= (long)IdleTimeout.TotalMilliseconds)
            {
                logger.LogWarning(
                    "Queue still busy after {TimeoutMs} ms before a dump; each game is dumped under its own gate",
                    (long)IdleTimeout.TotalMilliseconds);
                return elapsed;
            }

            await Task.Delay(IdlePollInterval, cancellationToken).ConfigureAwait(false);
        }

        return Environment.TickCount64 - started;
    }
}

/// <summary>
/// Turns one dump record into a session spec and a restored state, validating it on the way.
/// Lenient on purpose: a hand-written record may omit everything except the ids, and gets
/// default rules and full-health ships; anything that is present must be well-formed.
/// </summary>
public static class GameDumpReader
{
    private const int MaxIdLength = 128;

    public static bool TryBuildPlan(
        GameDumpRecord game,
        SimulationOptions defaults,
        [NotNullWhen(true)] out GameSessionSpec? spec,
        [NotNullWhen(true)] out RestoredGameState? state,
        [NotNullWhen(false)] out string? error)
    {
        error = Validate(game, defaults, out spec, out state);
        return error is null;
    }

    /// <summary>Returns the error text of the record, or null when the record is valid.</summary>
    private static string? Validate(
        GameDumpRecord game,
        SimulationOptions defaults,
        [NotNullWhen(true)] out GameSessionSpec? spec,
        [NotNullWhen(true)] out RestoredGameState? state)
    {
        spec = null;
        state = null;
        if (IsBadId(game.GameId))
            return "gameId must be a non-empty string of at most 128 printable characters.";
        if (EntityKey.IsKeyText(game.GameId))
            return "gameId must not look like a key ('g.<16 hex>').";
        if (game.Participants is not { Length: > 0 })
            return "participants must list at least one player.";
        if (game.Participants.Any(IsBadId) || game.Participants.Any(EntityKey.IsKeyText))
            return "participant names must be non-empty strings of at most 128 printable characters and must not look like keys.";
        if (game.Participants.Distinct(StringComparer.Ordinal).Count() != game.Participants.Length)
            return "participants must be unique.";
        if (game.Ships is not { Length: > 0 })
            return "ships must list at least one ship.";

        var participants = game.Participants;

        // Fleet layout: each participant's ships from the dump, its default ship (named after it) first.
        var fleetShips = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var participant in participants)
        {
            var shipIds = game.Ships.Where(s => s.Username == participant).Select(s => s.ShipId).ToList();
            if (shipIds.Count == 0)
                return $"participant '{participant}' has no ship.";
            if (shipIds.Count > GameRulesAdapter.MaxShipsPerParticipant)
                return $"participant '{participant}' has {shipIds.Count} ships; at most {GameRulesAdapter.MaxShipsPerParticipant} are allowed.";

            var defaultIndex = shipIds.FindIndex(id => string.Equals(id, participant, StringComparison.Ordinal));
            if (defaultIndex < 0)
                return $"every participant needs a ship named after it; '{participant}' has none.";
            if (defaultIndex > 0)
                (shipIds[0], shipIds[defaultIndex]) = (shipIds[defaultIndex], shipIds[0]);

            fleetShips[participant] = shipIds;
        }

        EffectiveGameRules rules;
        if (game.Rules is { } dumpedRules)
        {
            var rulesError = TryReadRules(dumpedRules, fleetShips, out var dumpedEffective);
            if (rulesError is not null)
                return rulesError;

            rules = dumpedEffective!;
        }
        else
        {
            // Defaults, resolved once for the fleet's default ship ids and re-keyed to the dump's ids.
            var counts = fleetShips.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.Ordinal);
            var byDefaultIds = GameRulesAdapter.BuildSpec(game.GameId, participants, GameRules.Empty, defaults, false, false, counts).EffectiveRules;
            var perShip = new Dictionary<string, EffectiveShipRules>(StringComparer.Ordinal);
            foreach (var (participant, shipIds) in fleetShips)
            {
                for (var slot = 0; slot < shipIds.Count; slot++)
                {
                    perShip[shipIds[slot]] = byDefaultIds.ForShip(slot == 0 ? participant : $"{participant}-{slot + 1}");
                }
            }

            rules = byDefaultIds with { Ships = perShip };
        }

        var shipStates = new List<RestoredShipState>(game.Ships.Length);
        var shipIdsSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ship in game.Ships)
        {
            if (IsBadId(ship.ShipId) || !shipIdsSeen.Add(ship.ShipId))
                return $"ship id '{ship.ShipId}' is empty, too long or repeated.";
            if (!participants.Contains(ship.Username, StringComparer.Ordinal))
                return $"ship '{ship.ShipId}' belongs to '{ship.Username}', who is not a participant.";
            if (!IsPair(ship.Position) || !IsPair(ship.Velocity))
                return $"ship '{ship.ShipId}' has a malformed position or velocity; expected [x, y].";
            if (!TryReadAngle(ship.Angle, out var angle))
                return $"ship '{ship.ShipId}' has a malformed angle '{ship.Angle}'; expected '<numerator> / <denominator>'.";

            var initialHp = rules.ForShip(ship.ShipId).InitialHp;
            var maxHp = ship.MaxHp > 0 ? ship.MaxHp : initialHp;
            var hp = ship.Hp ?? maxHp;
            if (maxHp <= 0 || hp < 0 || hp > maxHp || ship.Score < 0)
                return $"ship '{ship.ShipId}' has an impossible state: hp {hp}, max_hp {maxHp}, score {ship.Score}.";
            if (ship.Fuel < 0 || ship.MaxFuel < 0 || ship.Fuel > ship.MaxFuel)
                return $"ship '{ship.ShipId}' has an impossible fuel state: fuel {ship.Fuel}, max_fuel {ship.MaxFuel}.";

            shipStates.Add(new RestoredShipState(
                ship.ShipId,
                ship.Username,
                At(ship.Position, 0),
                At(ship.Position, 1),
                At(ship.Velocity, 0),
                At(ship.Velocity, 1),
                angle,
                ship.IsActive,
                hp,
                maxHp,
                ship.Score,
                ship.Fuel,
                ship.MaxFuel,
                ship.LastFireTick));
        }

        var projectileStates = new List<RestoredProjectileState>();
        var projectileIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var projectile in game.Projectiles ?? [])
        {
            if (IsBadId(projectile.Id) || !projectileIds.Add(projectile.Id))
                return $"projectile id '{projectile.Id}' is empty, too long or repeated.";
            if (projectile.Owner is null || !participants.Contains(projectile.Owner, StringComparer.Ordinal))
                return $"projectile '{projectile.Id}' is owned by '{projectile.Owner}', who is not a participant.";
            if (!IsPair(projectile.Position) || !IsPair(projectile.Velocity))
                return $"projectile '{projectile.Id}' has a malformed position or velocity; expected [x, y].";
            if (projectile.Damage < 0)
                return $"projectile '{projectile.Id}' has a negative damage.";

            projectileStates.Add(new RestoredProjectileState(
                projectile.Id,
                projectile.Owner,
                At(projectile.Position, 0),
                At(projectile.Position, 1),
                At(projectile.Velocity, 0),
                At(projectile.Velocity, 1),
                projectile.RemainingTicks,
                projectile.Damage));
        }

        var tick = game.Tick ?? 0;
        var version = game.Version ?? 0;
        if (tick < 0 || version < 0)
            return "tick and version must not be negative.";

        var status = game.Status ?? "in_progress";
        if (status is not ("in_progress" or "finished"))
            return $"status '{status}' is not one of 'in_progress', 'finished'.";

        var winner = string.IsNullOrEmpty(game.WinnerUsername) ? null : game.WinnerUsername;
        if (winner is not null && !participants.Contains(winner, StringComparer.Ordinal))
            return $"winner_username '{winner}' is not a participant.";

        spec = new GameSessionSpec(game.GameId, participants, fleetShips, rules, false, false);
        state = new RestoredGameState(tick, version, status == "finished", winner, game.AutoTick, shipStates, projectileStates);
        return null;
    }

    /// <summary>Reads the dumped rules; returns the error text, or null with the rules set.</summary>
    private static string? TryReadRules(
        GameDumpRules dumped,
        IReadOnlyDictionary<string, IReadOnlyList<string>> fleetShips,
        out EffectiveGameRules? rules)
    {
        rules = null;
        if (dumped.Ships is not { Count: > 0 })
            return "rules.ships must list the rules of every ship.";

        if (dumped.TickIntervalMilliseconds < 1 ||
            dumped.ArenaHalfWidth < 1 ||
            dumped.ArenaHalfHeight < 1 ||
            dumped.ShipCollisionDamage < 0 ||
            dumped.Projectile is null ||
            dumped.Projectile.Speed < 0 ||
            dumped.Projectile.Damage < 0 ||
            dumped.Projectile.TtlTicks < 0)
            return "rules are incomplete or out of range.";

        var perShip = new Dictionary<string, EffectiveShipRules>(StringComparer.Ordinal);
        foreach (var (_, shipIds) in fleetShips)
        {
            foreach (var shipId in shipIds)
            {
                if (!dumped.Ships.TryGetValue(shipId, out var shipRules) || shipRules is null)
                return $"rules.ships has no entry for ship '{shipId}'.";

                if (shipRules.InitialHp < 1 || shipRules.FireCooldownTicks < 0 || shipRules.BurnPerMove < 0 || shipRules.InitialFuel < 0)
                return $"rules of ship '{shipId}' are out of range.";

                if ((shipRules.SpawnX is null) != (shipRules.SpawnY is null))
                return $"rules of ship '{shipId}': spawn_x and spawn_y go together.";

                if (shipRules.SpawnX is int spawnX &&
                    (Math.Abs((long)spawnX) >= dumped.ArenaHalfWidth ||
                     Math.Abs((long)shipRules.SpawnY!.Value) >= dumped.ArenaHalfHeight))
                return $"rules of ship '{shipId}': spawn point ({spawnX}, {shipRules.SpawnY}) is outside the arena.";

                perShip[shipId] = new EffectiveShipRules(
                    shipRules.InitialHp,
                    shipRules.FireCooldownTicks,
                    dumped.FuelEnabled ? shipRules.InitialFuel : null,
                    shipRules.BurnPerMove,
                    shipRules.SpawnX,
                    shipRules.SpawnY,
                    shipRules.SpawnAngleSteps);
            }
        }

        rules = new EffectiveGameRules(
            dumped.TickIntervalMilliseconds,
            dumped.ArenaHalfWidth,
            dumped.ArenaHalfHeight,
            dumped.ShipCollisionDamage,
            new ProjectileRules(dumped.Projectile.Speed, dumped.Projectile.Damage, dumped.Projectile.TtlTicks),
            dumped.FuelEnabled,
            perShip);
        return null;
    }

    private static bool IsBadId(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > MaxIdLength || value.Any(char.IsControl);

    private static bool IsPair(int[]? value) => value is null || value.Length == 2;

    private static int At(int[]? value, int index) => value is { Length: 2 } ? value[index] : 0;

    private static bool TryReadAngle(string? text, out Angle angle)
    {
        angle = new Angle(0, 8);
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var parts = text.Split('/');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0].Trim(), out var numerator) ||
            !int.TryParse(parts[1].Trim(), out var denominator) ||
            denominator == 0)
        {
            return false;
        }

        angle = new Angle(numerator, denominator);
        return true;
    }
}
