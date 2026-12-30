namespace SpaceBattle.Server.Configuration;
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
public sealed record FuelRules(bool Enabled, int Initial, int BurnPerMove);
public sealed record ShipObjectRules(
    int? InitialHp,
    int? Fuel,
    int? SpawnX = null,

    int? SpawnY = null,
    (int Numerator, int Denominator)? SpawnAngle = null);
public sealed record EffectiveGameRules(
    int TickIntervalMilliseconds,
    int ArenaHalfWidth,
    int ArenaHalfHeight,
    int ShipCollisionDamage,

    ProjectileRules Projectile,

    bool FuelEnabled,

    IReadOnlyDictionary<string, EffectiveShipRules> Ships)

{
    public EffectiveShipRules ForShip(string shipId)
    {
        if (Ships.TryGetValue(shipId, out var rules))
            return rules;
        return EffectiveShipRules.Default;
    }
}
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
    public SpaceBattle.Lib.Angle SpawnAngleValue
    {
        get
        {
            if (SpawnAngle is { } angle)
                return new(angle.Numerator, angle.Denominator);
            return new SpaceBattle.Lib.Angle(0, 8);
        }
    }
}
