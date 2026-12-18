using System.Text.Json.Serialization;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Contracts;

/// <summary>
/// One game of an administrator dump (POST /admin/dump): the full state needed to restore the
/// game exactly as it was. The first eight fields are the contract of the dump format; the rest
/// are optional and let a minimal record restore a game with default rules and full-health ships.
/// </summary>
public sealed record GameDumpRecord(
    [property: JsonPropertyName("gameId")] string GameId,
    [property: JsonPropertyName("participants")] string[] Participants,
    [property: JsonPropertyName("ships")] GameDumpShip[] Ships,
    [property: JsonPropertyName("projectiles")] GameDumpProjectile[]? Projectiles = null,
    [property: JsonPropertyName("tick")] long? Tick = null,
    [property: JsonPropertyName("version")] long? Version = null,
    [property: JsonPropertyName("status")] string? Status = null,
    [property: JsonPropertyName("winner_username")] string? WinnerUsername = null,
    [property: JsonPropertyName("auto_tick")] bool AutoTick = false,
    [property: JsonPropertyName("rules")] GameDumpRules? Rules = null);

public sealed record GameDumpShip(
    [property: JsonPropertyName("ship_id")] string ShipId,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("position")] int[]? Position = null,
    [property: JsonPropertyName("velocity")] int[]? Velocity = null,
    [property: JsonPropertyName("angle")] string? Angle = null,
    [property: JsonPropertyName("is_active")] bool IsActive = false,
    [property: JsonPropertyName("hp")] int? Hp = null,
    [property: JsonPropertyName("max_hp")] int MaxHp = 0,
    [property: JsonPropertyName("score")] int Score = 0,
    [property: JsonPropertyName("fuel")] int? Fuel = null,
    [property: JsonPropertyName("max_fuel")] int? MaxFuel = null,
    [property: JsonPropertyName("last_fire_tick")] long LastFireTick = -1000);

public sealed record GameDumpProjectile(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("position")] int[]? Position = null,
    [property: JsonPropertyName("velocity")] int[]? Velocity = null,
    [property: JsonPropertyName("remaining_ticks")] int RemainingTicks = 0,
    [property: JsonPropertyName("damage")] int Damage = 0);

/// <summary>
/// Effective rules of a dumped game, as resolved at its creation; null in a dump written by hand
/// means "the server defaults".
/// </summary>
public sealed record GameDumpRules(
    [property: JsonPropertyName("tick_interval_ms")] int TickIntervalMilliseconds,
    [property: JsonPropertyName("arena_half_width")] int ArenaHalfWidth,
    [property: JsonPropertyName("arena_half_height")] int ArenaHalfHeight,
    [property: JsonPropertyName("ship_collision_damage")] int ShipCollisionDamage,
    [property: JsonPropertyName("projectile")] GameDumpProjectileRules Projectile,
    [property: JsonPropertyName("fuel_enabled")] bool FuelEnabled,
    [property: JsonPropertyName("ships")] Dictionary<string, GameDumpShipRules> Ships);

/// <summary>Projectile rules of a dump, in the snake_case form of the rules file.</summary>
public sealed record GameDumpProjectileRules(
    [property: JsonPropertyName("speed")] int Speed,
    [property: JsonPropertyName("damage")] int Damage,
    [property: JsonPropertyName("ttl_ticks")] int TtlTicks);

public sealed record GameDumpShipRules(
    [property: JsonPropertyName("initial_hp")] int InitialHp,
    [property: JsonPropertyName("fire_cooldown_ticks")] int FireCooldownTicks,
    [property: JsonPropertyName("initial_fuel")] int? InitialFuel,
    [property: JsonPropertyName("burn_per_move")] int BurnPerMove,
    [property: JsonPropertyName("spawn_x")] int? SpawnX,
    [property: JsonPropertyName("spawn_y")] int? SpawnY,
    [property: JsonPropertyName("spawn_angle_num")] int? SpawnAngleNumerator,
    [property: JsonPropertyName("spawn_angle_den")] int? SpawnAngleDenominator,
    [property: JsonPropertyName("spawn_angle_steps")] int? LegacySpawnAngleSteps = null)
{
    /// <summary>
    /// Start heading as an exact fraction (a full turn = 1). Dumps written before the fraction
    /// refactor stored it as eighth-turn steps, so the legacy field still maps onto the fraction
    /// ("steps" n becomes n/8) to keep old dumps restorable.
    /// </summary>
    public (int Numerator, int Denominator)? SpawnAngle =>
        SpawnAngleNumerator is int num && SpawnAngleDenominator is int den && den > 0
            ? (num, den)
            : LegacySpawnAngleSteps is int steps
                ? (steps, 8)
                : null;
}

/// <summary>Body of POST /admin/workers/{partition}/stop: an explicit confirmation, optionally forced.</summary>
public sealed record StopWorkerRequest(
    [property: JsonPropertyName("confirm")] bool Confirm,
    [property: JsonPropertyName("force")] bool Force = false,
    [property: JsonPropertyName("game_action")] string? GameAction = null)
{
    /// <summary>Body that stops a worker with a non-empty queue and cancels its commands.</summary>
    public const string ForceHint = "{\"confirm\": true, \"force\": true}";

    /// <summary>Stop with live games: move each of them to the least loaded other worker.</summary>
    public const string Migrate = "migrate";

    /// <summary>Stop with live games: pause each of them (AutoTick off) and keep it in the registry.</summary>
    public const string Pause = "pause";

    /// <summary>
    /// Stop with live games and let the server choose: migrate to the least loaded other worker,
    /// and pause the games only when no other worker is running (the last worker cannot be stopped
    /// anyway, so this is the "no free worker" branch of the admin's one-click rule).
    /// </summary>
    public const string Auto = "auto";
}

/// <summary>Row of GET /admin/games/state: one live game with its tick, command queue depth and status.</summary>
public sealed record AdminGameStateResponse(
    [property: JsonPropertyName("games")] IReadOnlyList<AdminGameStateRow> Games);

public sealed record AdminGameStateRow(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("current_tick")] long CurrentTick,
    [property: JsonPropertyName("queue_depth")] int QueueDepth,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("auto_tick")] bool AutoTick = false)
{
    /// <summary>Время создания игры; сортировка «Состояния игр» идёт по нему (правки 18.12 №8).</summary>
    [property: JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt { get; init; }
}

/// <summary>Result of POST /admin/games/create-default: the id of the freshly created default game.</summary>
public sealed record CreateDefaultGameResponse(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("status_url")] string StatusUrl);
