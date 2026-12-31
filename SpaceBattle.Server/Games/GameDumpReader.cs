using System.Diagnostics.CodeAnalysis;
using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Games;

public static class GameDumpReader
{
    private const int MaxIdLength = 128;

    public static bool TryBuildPlan(
        GameDumpRecord game,
        SimulationOptions defaults,
        [NotNullWhen(true)] out GameSessionSpec? spec,
        [NotNullWhen(true)] out RestoredGameState? state,
        [NotNullWhen(false)] out string? error)
    {
        error = Validate(game, defaults, out spec, out state);
        return error is null;
    }

    private static string? Validate(
        GameDumpRecord game,
        SimulationOptions defaults,
        [NotNullWhen(true)] out GameSessionSpec? spec,
        [NotNullWhen(true)] out RestoredGameState? state)
    {
        spec = null;
        state = null;
        var basicError = new[]
        {
            When(IsBadId(game.GameId), "gameId must be a non-empty string of at most 128 printable characters."),
            When(EntityKey.IsKeyText(game.GameId), "gameId must not look like a key ('g.<16 hex>')."),
            When(game.Participants is not { Length: > 0 }, "participants must list at least one player."),
            When(game.Participants is { Length: > 0 } &&
                (game.Participants.Any(IsBadId) || game.Participants.Any(EntityKey.IsKeyText)),
                "participant names must be non-empty strings of at most 128 printable characters and must not look like keys."),
            When(game.Participants is { Length: > 0 } && game.Participants.Distinct(StringComparer.Ordinal).Count() != game.Participants.Length, "participants must be unique."),
            When(game.Ships is not { Length: > 0 }, "ships must list at least one ship.")
        }.FirstOrDefault(error => error is not null);
        if (basicError is not null)
            return basicError;

        var fleetShips = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var participant in game.Participants)
        {
            var fleetError = BuildFleet(game, participant, out var shipIds);
            if (fleetError is not null)
                return fleetError;
            fleetShips[participant] = shipIds;
        }

        EffectiveGameRules rules;
        if (game.Rules is { } dumpedRules)
        {
            var rulesError = TryReadRules(dumpedRules, fleetShips, out var dumpedEffective);
            if (rulesError is not null)
                return rulesError;
            rules = dumpedEffective!;
        }
        else
        {
            rules = BuildDefaultRules(game, defaults, fleetShips);
        }

        var shipStates = new List<RestoredShipState>(game.Ships.Length);
        var shipIdsSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ship in game.Ships)
        {
            var shipError = ValidateShip(ship, game.Participants, rules, shipIdsSeen, out var shipState);
            if (shipError is not null)
                return shipError;
            shipStates.Add(shipState);
        }

        var projectileStates = new List<RestoredProjectileState>();
        var projectileIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var projectile in game.Projectiles ?? [])
        {
            var projectileError = ValidateProjectile(projectile, game.Participants, projectileIds, out var projectileState);
            if (projectileError is not null)
                return projectileError;
            projectileStates.Add(projectileState);
        }

        var tick = game.Tick ?? 0;
        var version = game.Version ?? 0;
        var status = game.Status ?? "in_progress";
        var winner = game.WinnerUsername;
        if (string.IsNullOrEmpty(winner))
            winner = null;
        var outcomeError = new[]
        {
            When(tick < 0 || version < 0, "tick and version must not be negative."),
            When(status is not ("in_progress" or "finished"), $"status '{status}' is not one of 'in_progress', 'finished'."),
            When(winner is not null && !game.Participants.Contains(winner, StringComparer.Ordinal),
                $"winner_username '{winner}' is not a participant.")
        }.FirstOrDefault(error => error is not null);
        if (outcomeError is not null)
            return outcomeError;

        state = new RestoredGameState(tick, version, status == "finished", winner, game.AutoTick, shipStates, projectileStates);
        spec = new GameSessionSpec(game.GameId, game.Participants, fleetShips, rules, false, false);
        return null;
    }

    private static string? BuildFleet(GameDumpRecord game, string participant, out IReadOnlyList<string> shipIds)
    {
        shipIds = [];
        var ids = game.Ships.Where(ship => ship.Username == participant).Select(ship => ship.ShipId).ToList();
        var defaultIndex = ids.FindIndex(id => string.Equals(id, participant, StringComparison.Ordinal));
        var error = new[]
        {
            When(ids.Count == 0, $"participant '{participant}' has no ship."),
            When(ids.Count > GameRulesAdapter.MaxShipsPerParticipant,
                $"participant '{participant}' has {ids.Count} ships; at most {GameRulesAdapter.MaxShipsPerParticipant} are allowed."),
            When(defaultIndex < 0, $"every participant needs a ship named after it; '{participant}' has none.")
        }.FirstOrDefault(item => item is not null);
        if (error is not null)
            return error;
        if (defaultIndex > 0)
            (ids[0], ids[defaultIndex]) = (ids[defaultIndex], ids[0]);
        shipIds = ids;
        return null;
    }

    private static EffectiveGameRules BuildDefaultRules(
        GameDumpRecord game,
        SimulationOptions defaults,
        IReadOnlyDictionary<string, IReadOnlyList<string>> fleetShips)
    {
        var counts = fleetShips.ToDictionary(pair => pair.Key, pair => pair.Value.Count, StringComparer.Ordinal);
        var byDefaultIds = GameRulesAdapter.BuildSpec(game.GameId, game.Participants, GameRules.Empty, defaults, false, false, counts).EffectiveRules;
        var perShip = new Dictionary<string, EffectiveShipRules>(StringComparer.Ordinal);
        foreach (var (participant, shipIds) in fleetShips)
        {
            for (var slot = 0; slot < shipIds.Count; slot++)
            {
                var defaultId = participant;
                if (slot != 0)
                    defaultId = $"{participant}-{slot + 1}";
                perShip[shipIds[slot]] = byDefaultIds.ForShip(defaultId);
            }
        }
        return byDefaultIds with { Ships = perShip };
    }

    private static string? ValidateShip(
        GameDumpShip ship,
        IReadOnlyList<string> participants,
        EffectiveGameRules rules,
        HashSet<string> shipIdsSeen,
        out RestoredShipState state)
    {
        state = null!;
        var initialHp = rules.ForShip(ship.ShipId).InitialHp;
        var maxHp = initialHp;
        if (ship.MaxHp > 0)
            maxHp = ship.MaxHp;
        var hp = ship.Hp ?? maxHp;
        var angleValid = TryReadAngle(ship.Angle, out var angle);
        var error = new[]
        {
            When(IsBadId(ship.ShipId) || !shipIdsSeen.Add(ship.ShipId),
                $"ship id '{ship.ShipId}' is empty, too long or repeated."),
            When(!participants.Contains(ship.Username, StringComparer.Ordinal),
                $"ship '{ship.ShipId}' belongs to '{ship.Username}', who is not a participant."),
            When(!IsPair(ship.Position) || !IsPair(ship.Velocity),
                $"ship '{ship.ShipId}' has a malformed position or velocity; expected [x, y]."),
            When(!angleValid,
                $"ship '{ship.ShipId}' has a malformed angle '{ship.Angle}'; expected '<numerator> / <denominator>'."),
            When(maxHp <= 0 || hp < 0 || hp > maxHp || ship.Score < 0,
                $"ship '{ship.ShipId}' has an impossible state: hp {hp}, max_hp {maxHp}, score {ship.Score}."),
            When(ship.Fuel < 0 || ship.MaxFuel < 0 || ship.Fuel > ship.MaxFuel,
                $"ship '{ship.ShipId}' has an impossible fuel state: fuel {ship.Fuel}, max_fuel {ship.MaxFuel}.")
        }.FirstOrDefault(item => item is not null);
        if (error is not null)
            return error;
        state = new RestoredShipState(
            ship.ShipId,
            ship.Username,
            At(ship.Position, 0),
            At(ship.Position, 1),
            At(ship.Velocity, 0),
            At(ship.Velocity, 1),
            angle,
            ship.IsActive,
            hp,
            maxHp,
            ship.Score,
            ship.Fuel,
            ship.MaxFuel,
            ship.LastFireTick);
        return null;
    }

    private static string? ValidateProjectile(
        GameDumpProjectile projectile,
        IReadOnlyList<string> participants,
        HashSet<string> projectileIds,
        out RestoredProjectileState state)
    {
        state = null!;
        var error = new[]
        {
            When(IsBadId(projectile.Id) || !projectileIds.Add(projectile.Id),
                $"projectile id '{projectile.Id}' is empty, too long or repeated."),
            When(projectile.Owner is null || !participants.Contains(projectile.Owner, StringComparer.Ordinal),
                $"projectile '{projectile.Id}' is owned by '{projectile.Owner}', who is not a participant."),
            When(!IsPair(projectile.Position) || !IsPair(projectile.Velocity),
                $"projectile '{projectile.Id}' has a malformed position or velocity; expected [x, y]."),
            When(projectile.Damage < 0, $"projectile '{projectile.Id}' has a negative damage.")
        }.FirstOrDefault(item => item is not null);
        if (error is not null)
            return error;
        state = new RestoredProjectileState(
            projectile.Id,
            projectile.Owner!,
            At(projectile.Position, 0),
            At(projectile.Position, 1),
            At(projectile.Velocity, 0),
            At(projectile.Velocity, 1),
            projectile.RemainingTicks,
            projectile.Damage);
        return null;
    }

    private static string? TryReadRules(
        GameDumpRules dumped,
        IReadOnlyDictionary<string, IReadOnlyList<string>> fleetShips,
        out EffectiveGameRules? rules)
    {
        rules = null;
        if (dumped.Ships is not { Count: > 0 })
            return "rules.ships must list the rules of every ship.";
        var rangeError = new[]
        {
            When(dumped.TickIntervalMilliseconds < 1 || dumped.ArenaHalfWidth < 1 || dumped.ArenaHalfHeight < 1,
                "rules are incomplete or out of range."),
            When(dumped.ShipCollisionDamage < 0, "rules are incomplete or out of range."),
            When(dumped.Projectile is null || dumped.Projectile.Speed < 0 || dumped.Projectile.Damage < 0 || dumped.Projectile.TtlTicks < 0,
                "rules are incomplete or out of range.")
        }.FirstOrDefault(item => item is not null);
        if (rangeError is not null)
            return rangeError;
        var perShip = new Dictionary<string, EffectiveShipRules>(StringComparer.Ordinal);
        foreach (var (_, shipIds) in fleetShips)
        {
            foreach (var shipId in shipIds)
            {
                var shipError = TryReadShipRules(dumped, shipId, out var shipRules);
                if (shipError is not null)
                    return shipError;
                perShip[shipId] = shipRules!;
            }
        }
        rules = new EffectiveGameRules(
            dumped.TickIntervalMilliseconds,
            dumped.ArenaHalfWidth,
            dumped.ArenaHalfHeight,
            dumped.ShipCollisionDamage,
            new ProjectileRules(dumped.Projectile!.Speed, dumped.Projectile.Damage, dumped.Projectile.TtlTicks),
            dumped.FuelEnabled,
            perShip);
        return null;
    }

    private static string? TryReadShipRules(GameDumpRules dumped, string shipId, out EffectiveShipRules? rules)
    {
        rules = null;
        if (!dumped.Ships.TryGetValue(shipId, out var shipRules) || shipRules is null)
            return $"rules.ships has no entry for ship '{shipId}'.";
        var error = new[]
        {
            When(shipRules.InitialHp < 1 || shipRules.FireCooldownTicks < 0 || shipRules.BurnPerMove < 0 || shipRules.InitialFuel < 0,
                $"rules of ship '{shipId}' are out of range."),
            When((shipRules.SpawnX is null) != (shipRules.SpawnY is null),
                $"rules of ship '{shipId}': spawn_x and spawn_y go together."),
            When(shipRules.SpawnX is int spawnX &&
                (Math.Abs((long)spawnX) >= dumped.ArenaHalfWidth || Math.Abs((long)shipRules.SpawnY!.Value) >= dumped.ArenaHalfHeight),
                $"rules of ship '{shipId}': spawn point ({shipRules.SpawnX}, {shipRules.SpawnY}) is outside the arena.")
        }.FirstOrDefault(item => item is not null);
        if (error is not null)
            return error;
        var initialFuel = InitialFuel(dumped.FuelEnabled, shipRules.InitialFuel);
        rules = new EffectiveShipRules(
            shipRules.InitialHp,
            shipRules.FireCooldownTicks,
            initialFuel,
            shipRules.BurnPerMove,
            shipRules.SpawnX,
            shipRules.SpawnY,
            shipRules.SpawnAngle);
        return null;
    }

    private static int? InitialFuel(bool fuelEnabled, int? initialFuel)
    {
        if (fuelEnabled)
            return initialFuel;
        return null;
    }

    private static string? When(bool condition, string message)
    {
        if (condition)
            return message;
        return null;
    }

    private static bool IsBadId(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > MaxIdLength || value.Any(char.IsControl);

    private static bool IsPair(int[]? value) => value is null || value.Length == 2;

    private static int At(int[]? value, int index)
    {
        if (value is { Length: 2 })
            return value[index];
        return 0;
    }

    private static bool TryReadAngle(string? text, out Angle angle)
    {
        angle = new Angle(0, 8);
        if (string.IsNullOrWhiteSpace(text))
            return true;
        var parts = text.Split('/');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0].Trim(), out var numerator) ||
            !int.TryParse(parts[1].Trim(), out var denominator) ||
            denominator == 0)
        {
            return false;
        }
        angle = new Angle(numerator, denominator);
        return true;
    }
}
