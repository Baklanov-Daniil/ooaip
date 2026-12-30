using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Games;
public static class GameRulesAdapter
{
    public const int MaxShipsPerParticipant = 8;
    public static GameSessionSpec BuildSpec(
        string gameId,
        IReadOnlyList<string> participants,

        GameRules rules,
        SimulationOptions defaults,
        bool autoTickEnabled,
        bool arenaSpawn,
        IReadOnlyDictionary<string, int>? fleet)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(rules);

        ArgumentNullException.ThrowIfNull(defaults);
        var fleetShips = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var participant in participants)
        {
            var count = ResolveFleetSize(participant, fleet);
            var shipIds = new string[count];
            shipIds[0] = participant;
            for (var i = 1; i < count; i++)
            {
                shipIds[i] = $"{participant}-{i + 1}";
            }
            fleetShips[participant] = shipIds;
        }
        var effective = BuildEffectiveRules(rules, defaults, fleetShips);
        return new GameSessionSpec(gameId, participants, fleetShips, effective, autoTickEnabled, arenaSpawn);
    }
    private static int ResolveFleetSize(string participant, IReadOnlyDictionary<string, int>? fleet)
    {
        if (fleet is not null && fleet.TryGetValue(participant, out var perParticipant))
        {
            return Math.Clamp(perParticipant, 1, MaxShipsPerParticipant);
        }
        return 1;

    }
    private static EffectiveGameRules BuildEffectiveRules(

        GameRules rules,
        SimulationOptions defaults,
        IReadOnlyDictionary<string, IReadOnlyList<string>> fleetShips)

    {
        var shipRules = rules.Ship;
        var fuelRules = rules.Fuel;
        var fuelEnabled = fuelRules?.Enabled == true;
        var halfWidth = rules.Arena?.HalfWidth ?? defaults.ArenaHalfWidth;
        var halfHeight = rules.Arena?.HalfHeight ?? defaults.ArenaHalfHeight;

        var perShip = new Dictionary<string, EffectiveShipRules>(StringComparer.Ordinal);
        foreach (var (participant, shipIds) in fleetShips)

        {
            foreach (var shipId in shipIds)
            {
                var overrides = rules.Objects is not null && rules.Objects.TryGetValue(shipId, out var obj)
                    ? obj
                    : null;
                var initialHp = overrides?.InitialHp ?? shipRules?.InitialHp ?? defaults.InitialShipHp;
                var cooldown = shipRules?.FireCooldownTicks ?? defaults.FireCooldownTicks;
                int? initialFuel = null;
                if (fuelEnabled)
                {

                    int? fuelFromSection = null;
        if (fuelRules is { } fr && fr.Initial > 0)
            fuelFromSection = fr.Initial;
                    initialFuel = overrides?.Fuel ?? fuelFromSection ?? 0;
                }
                if (overrides is { SpawnX: int spawnX, SpawnY: int spawnY } &&
                    (Math.Abs((long)spawnX) >= halfWidth || Math.Abs((long)spawnY) >= halfHeight))
                {
                    throw new ArgumentException(
                        $"Ship '{shipId}' spawn point ({spawnX}, {spawnY}) is outside the arena: |x| must be less than {halfWidth} and |y| less than {halfHeight}.");
                }

                perShip[shipId] = new EffectiveShipRules(
                    initialHp,
                    cooldown,

                    initialFuel,
                    fuelRules?.BurnPerMove ?? 1,
                    overrides?.SpawnX,
                    overrides?.SpawnY,
                    overrides?.SpawnAngle);
            }

        }
        return new EffectiveGameRules(
            rules.Tick?.IntervalMilliseconds ?? defaults.TickIntervalMilliseconds,
            halfWidth,
            halfHeight,
            rules.ShipCollisionDamage ?? defaults.ShipCollisionDamage,
            rules.Projectile is { } p

                ? new ProjectileRules(p.Speed, p.Damage, p.TtlTicks)
                : new ProjectileRules(defaults.ProjectileSpeed, defaults.ProjectileDamage, defaults.ProjectileTtlTicks),
            fuelEnabled,
            perShip);
    }
}
