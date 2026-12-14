namespace SpaceBattle.Server.Games;

/// <summary>A ship as read from a dump, ready to be applied to a freshly built session.</summary>
public sealed record RestoredShipState(
    string ShipId,
    string Username,
    int X,
    int Y,
    int VelocityX,
    int VelocityY,
    SpaceBattle.Lib.Angle Angle,
    bool IsActive,
    int Hp,
    int MaxHp,
    int Score,
    int? Fuel,
    int? MaxFuel,
    long LastFireTick);

/// <summary>A projectile as read from a dump, ready to be applied to a freshly built session.</summary>
public sealed record RestoredProjectileState(
    string Id,
    string Owner,
    int X,
    int Y,
    int VelocityX,
    int VelocityY,
    int RemainingTicks,
    int Damage);

/// <summary>The part of a dump that <see cref="GameSession"/> applies to its freshly built ships.</summary>
public sealed record RestoredGameState(
    long Tick,
    long Version,
    bool Finished,
    string? Winner,
    bool AutoTick,
    IReadOnlyList<RestoredShipState> Ships,
    IReadOnlyList<RestoredProjectileState> Projectiles);
