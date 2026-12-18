using System.Text.Json.Serialization;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Contracts;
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
public sealed record GameDumpRules(
    [property: JsonPropertyName("tick_interval_ms")] int TickIntervalMilliseconds,
    [property: JsonPropertyName("arena_half_width")] int ArenaHalfWidth,

    [property: JsonPropertyName("arena_half_height")] int ArenaHalfHeight,
    [property: JsonPropertyName("ship_collision_damage")] int ShipCollisionDamage,
    [property: JsonPropertyName("projectile")] GameDumpProjectileRules Projectile,
    [property: JsonPropertyName("fuel_enabled")] bool FuelEnabled,
    [property: JsonPropertyName("ships")] Dictionary<string, GameDumpShipRules> Ships);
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
    public (int Numerator, int Denominator)? SpawnAngle =>
        SpawnAngleNumerator is int num && SpawnAngleDenominator is int den && den > 0
            ? (num, den)
            : LegacySpawnAngleSteps is int steps

                ? (steps, 8)
                : null;
}
public sealed record StopWorkerRequest(
    [property: JsonPropertyName("confirm")] bool Confirm,

    [property: JsonPropertyName("force")] bool Force = false,
    [property: JsonPropertyName("game_action")] string? GameAction = null)
{
    public const string ForceHint = "{\"confirm\": true, \"force\": true}";
    public const string Migrate = "migrate";
    public const string Pause = "pause";
    public const string Auto = "auto";
}
public sealed record AdminGameStateResponse(
    [property: JsonPropertyName("games")] IReadOnlyList<AdminGameStateRow> Games);
public sealed record AdminGameStateRow(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("current_tick")] long CurrentTick,
    [property: JsonPropertyName("queue_depth")] int QueueDepth,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("auto_tick")] bool AutoTick = false)
{
    [property: JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt { get; init; }
}
public sealed record CreateDefaultGameResponse(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("status_url")] string StatusUrl);
