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
    [property: JsonPropertyName("spawn_angle_steps")] int? SpawnAngleSteps);

/// <summary>Body of POST /admin/workers/{partition}/stop: an explicit confirmation, optionally forced.</summary>
public sealed record StopWorkerRequest(
    [property: JsonPropertyName("confirm")] bool Confirm,
    [property: JsonPropertyName("force")] bool Force = false)
{
    /// <summary>Body that stops a worker with a non-empty queue and cancels its commands.</summary>
    public const string ForceHint = "{\"confirm\": true, \"force\": true}";
}
