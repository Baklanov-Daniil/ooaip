using System.Text.Json.Serialization;

namespace SpaceBattle.Server.Contracts;

public sealed record ArenaBoundsSnapshot(
    [property: JsonPropertyName("half_width")] int HalfWidth,
    [property: JsonPropertyName("half_height")] int HalfHeight);

public sealed record ArenaShipSnapshot(
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("ship_id")] string ShipId,
    [property: JsonPropertyName("position")] int[] Position,
    [property: JsonPropertyName("velocity")] int[] Velocity,
    [property: JsonPropertyName("angle")] string Angle,
    [property: JsonPropertyName("is_active")] bool IsActive,
    [property: JsonPropertyName("hp")] int Hp,
    [property: JsonPropertyName("max_hp")] int MaxHp,
    [property: JsonPropertyName("is_alive")] bool IsAlive,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("fuel")] int? Fuel = null,
    [property: JsonPropertyName("max_fuel")] int? MaxFuel = null)
{
    /// <summary>Heading numerator (a) of the exact fraction a/b; full turn = 1. Already reduced.</summary>
    [JsonPropertyName("angle_num")] public int AngleNumerator { get; init; }

    /// <summary>Heading denominator (b) of the exact fraction a/b; positive, already reduced.</summary>
    [JsonPropertyName("angle_den")] public int AngleDenominator { get; init; }
}

public sealed record ProjectileSnapshot(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("position")] int[] Position,
    [property: JsonPropertyName("velocity")] int[] Velocity,
    [property: JsonPropertyName("remaining_ticks")] int RemainingTicks);

public sealed record GameEventSnapshot(
    [property: JsonPropertyName("tick")] long Tick,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("actor")] string? Actor,
    [property: JsonPropertyName("target")] string? Target,
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y,
    [property: JsonPropertyName("message")] string Message);

public sealed record GameStateSnapshot(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("winner")] string? Winner,
    [property: JsonPropertyName("tick")] long Tick,
    [property: JsonPropertyName("version")] long Version,
    [property: JsonPropertyName("auto_tick")] bool AutoTick,
    [property: JsonPropertyName("fuel_enabled")] bool FuelEnabled,
    [property: JsonPropertyName("arena")] ArenaBoundsSnapshot Arena,
    [property: JsonPropertyName("ships")] IReadOnlyList<ArenaShipSnapshot> Ships,
    [property: JsonPropertyName("projectiles")] IReadOnlyList<ProjectileSnapshot> Projectiles,
    [property: JsonPropertyName("events")] IReadOnlyList<GameEventSnapshot> Events)
{
    /// <summary>Key of the game ("g.…"), assigned once at registration; may be sent instead of game_id.</summary>
    [JsonPropertyName("game_key")] public string GameKey { get; init; } = "";

    /// <summary>Canonical username → user key ("u.…"); a key may be sent instead of username.</summary>
    [JsonPropertyName("user_keys")] public IReadOnlyDictionary<string, string>? UserKeys { get; init; }
}

public sealed record CreateGameRequest(
    [property: JsonPropertyName("game_id")] string? GameId,
    [property: JsonPropertyName("participants")] string[]? Participants,
    [property: JsonPropertyName("auto_tick")] bool AutoTick = false,
    [property: JsonPropertyName("arena_spawn")] bool ArenaSpawn = true,
    [property: JsonPropertyName("rules")] string? Rules = null,
    [property: JsonPropertyName("fleet")] Dictionary<string, int>? Fleet = null,
    [property: JsonPropertyName("fleet_size")] int? FleetSize = null);

public sealed record ResetArenaRequest(
    [property: JsonPropertyName("auto_tick")] bool AutoTick = true);

public sealed record MigrateGameRequest(
    [property: JsonPropertyName("partition")] int Partition);
