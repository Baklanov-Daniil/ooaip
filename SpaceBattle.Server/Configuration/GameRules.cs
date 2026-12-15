namespace SpaceBattle.Server.Configuration;

/// <summary>
/// Raw rules as parsed from the uploaded .txt (JSON) rules file. Every section is optional;
/// sections left out fall back to the global Server:Simulation defaults.
/// </summary>
public sealed record GameRules(
    TickRules? Tick = null,
    ArenaRules? Arena = null,
    ShipRules? Ship = null,
    ProjectileRules? Projectile = null,
    FuelRules? Fuel = null,
    int? ShipCollisionDamage = null,
    IReadOnlyDictionary<string, ShipObjectRules>? Objects = null)
{
    public static GameRules Empty { get; } = new();
}

public sealed record TickRules(int IntervalMilliseconds);

public sealed record ArenaRules(int HalfWidth, int HalfHeight);

public sealed record ShipRules(int InitialHp, int FireCooldownTicks);

public sealed record ProjectileRules(int Speed, int Damage, int TtlTicks);

/// <summary>Fuel rule section: enables fuel gameplay, initial fuel and burn per movement tick.</summary>
public sealed record FuelRules(bool Enabled, int Initial, int BurnPerMove);

/// <summary>
/// Per-object overrides (by ship id, e.g. "player1" or "player1-2") on top of the common ship
/// rules: HP, fuel and the explicit spawn point (<see cref="SpawnX"/>/<see cref="SpawnY"/> are
/// always set as a pair; <see cref="SpawnAngle"/> is the start heading as an exact fraction
/// a/b — a full turn is 1, e.g. "1/2" is half a turn — already reduced).
/// </summary>
public sealed record ShipObjectRules(
    int? InitialHp,
    int? Fuel,
    int? SpawnX = null,
    int? SpawnY = null,
    (int Numerator, int Denominator)? SpawnAngle = null);

/// <summary>
/// Fully resolved rules for a single game after merging GameRules over the SimulationOptions
/// defaults. Projectile and arena settings are game-wide; ship settings are resolved per ship id.
/// </summary>
public sealed record EffectiveGameRules(
    int TickIntervalMilliseconds,
    int ArenaHalfWidth,
    int ArenaHalfHeight,
    int ShipCollisionDamage,
    ProjectileRules Projectile,
    bool FuelEnabled,
    IReadOnlyDictionary<string, EffectiveShipRules> Ships)
{
    public EffectiveShipRules ForShip(string shipId) =>
        Ships.TryGetValue(shipId, out var rules) ? rules : EffectiveShipRules.Default;
}

/// <summary>
/// Resolved per-ship rules: HP, weapon cooldown, (optionally) fuel parameters and (optionally)
/// an explicit spawn point with the start heading as an exact fraction a/b (a full turn = 1).
/// </summary>
public sealed record EffectiveShipRules(
    int InitialHp,
    int FireCooldownTicks,
    int? InitialFuel,
    int BurnPerMove,
    int? SpawnX = null,
    int? SpawnY = null,
    (int Numerator, int Denominator)? SpawnAngle = null)
{
    public static EffectiveShipRules Default { get; } = new(100, 3, null, 1);

    /// <summary>Start heading as an Angle (exact fraction); "0 / 8" (no heading) when unset.</summary>
    public SpaceBattle.Lib.Angle SpawnAngleValue =>
        SpawnAngle is { } a ? new(a.Numerator, a.Denominator) : new SpaceBattle.Lib.Angle(0, 8);
}
