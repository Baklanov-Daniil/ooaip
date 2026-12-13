using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Games;

/// <summary>
/// Adapter that turns a raw parsed rules file (plus the global SimulationOptions defaults,
/// the participant list and the requested fleet sizes) into a fully resolved
/// <see cref="GameSessionSpec"/>: per-object rules are merged per ship id, fleet ship ids are
/// generated deterministically, and the effective game-wide rules are computed once.
/// </summary>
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
            shipIds[0] = participant; // default ship keeps the participant's own id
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
                // Per-object overrides win over the common ship section, which wins over defaults.
                var overrides = rules.Objects is not null && rules.Objects.TryGetValue(shipId, out var obj)
                    ? obj
                    : null;

                var initialHp = overrides?.InitialHp ?? shipRules?.InitialHp ?? defaults.InitialShipHp;
                var cooldown = shipRules?.FireCooldownTicks ?? defaults.FireCooldownTicks;

                int? initialFuel = null;
                if (fuelEnabled)
                {
                    int? fuelFromSection = fuelRules is { } fr && fr.Initial > 0 ? fr.Initial : null;
                    initialFuel = overrides?.Fuel ?? fuelFromSection ?? 0;
                }

                // An explicit spawn point must be strictly inside the arena that this game will use.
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
                    overrides?.SpawnAngleSteps);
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
