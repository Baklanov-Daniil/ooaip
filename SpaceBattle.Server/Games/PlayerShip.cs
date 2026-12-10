using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public sealed class PlayerShip(string playerId, int initialHp = 100, string? shipId = null) : IMoving, IRotating
{
    public string PlayerId { get; } = playerId;
    public string ShipId { get; } = string.IsNullOrWhiteSpace(shipId) ? "ship-1" : shipId;
    public Vector Position { get; set; } = new(0, 0);
    public Vector Velocity { get; set; } = new(0, 0);
    public Angle CurrentAngle { get; set; } = new(0, 8);
    public Angle AngleSpeed { get; set; } = new(0, 8);
    public bool IsActive { get; set; }
    public int MaxHp { get; private set; } = initialHp;
    public int Hp { get; set; } = initialHp;
    public long LastFireTick { get; set; } = -1000;
    public int Score { get; set; }

    public bool IsAlive => Hp > 0;

    public void ResetForArena(Vector startPosition, Angle startAngle, int maxHp)
    {
        Position = startPosition;
        Velocity = new Vector(0, 0);
        CurrentAngle = startAngle;
        AngleSpeed = new Angle(0, 8);
        IsActive = true;
        MaxHp = maxHp;
        Hp = maxHp;
        LastFireTick = -1000;
        Score = 0;
    }

    public ShipStateSnapshot ToSnapshot(long gameVersion) =>
        new(
            [Position[0], Position[1]],
            [Velocity[0], Velocity[1]],
            CurrentAngle.ToString(),
            IsActive,
            gameVersion);

    public ArenaShipSnapshot ToArenaSnapshot() =>
        new(
            PlayerId,
            [Position[0], Position[1]],
            [Velocity[0], Velocity[1]],
            CurrentAngle.ToString(),
            IsActive,
            Hp,
            MaxHp,
            IsAlive,
            Score);
}
