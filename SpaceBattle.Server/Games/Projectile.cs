using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public sealed class Projectile(
    string id,
    string ownerUsername,
    Vector position,
    Vector velocity,
    int remainingTicks,
    int damage) : IMoving
{
    public string Id { get; } = id;
    public string OwnerUsername { get; } = ownerUsername;
    public Vector Position { get; set; } = position;
    public Vector Velocity { get; } = velocity;
    public int RemainingTicks { get; set; } = remainingTicks;
    public int Damage { get; } = damage;

    public ProjectileSnapshot ToSnapshot() =>
        new(
            Id,
            OwnerUsername,
            [Position[0], Position[1]],
            [Velocity[0], Velocity[1]],
            RemainingTicks);
}
