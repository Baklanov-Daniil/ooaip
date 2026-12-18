namespace SpaceBattle.Server.Games;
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
public sealed record RestoredProjectileState(
    string Id,
    string Owner,

    int X,
    int Y,
    int VelocityX,
    int VelocityY,
    int RemainingTicks,
    int Damage);
public sealed record RestoredGameState(
    long Tick,
    long Version,
    bool Finished,
    string? Winner,

    bool AutoTick,
    IReadOnlyList<RestoredShipState> Ships,
    IReadOnlyList<RestoredProjectileState> Projectiles);
