namespace SpaceBattle.Server.Configuration;

public sealed class SimulationOptions
{
    public int TickIntervalMilliseconds { get; set; } = 120;
    public int ArenaHalfWidth { get; set; } = 22;
    public int ArenaHalfHeight { get; set; } = 14;
    public int InitialShipHp { get; set; } = 100;
    public int ProjectileDamage { get; set; } = 20;
    public int ProjectileSpeed { get; set; } = 3;
    public int ProjectileTtlTicks { get; set; } = 20;
    public int FireCooldownTicks { get; set; } = 3;

    /// <summary>Damage applied to each ship on a ship-to-ship collision tick (0 disables damage).</summary>
    public int ShipCollisionDamage { get; set; } = 10;
}
