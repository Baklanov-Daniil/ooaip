using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public sealed partial class GameSession
{
    public GameDumpRecord BuildDumpRecord() =>
        new(

            GameId,
            _participantOrder.ToArray(),
            _shipOrder.Select(id =>
            {
                var ship = _ships[id];
                return new GameDumpShip(
                    ship.ShipId,
                    ship.Username,
                    [ship.Position[0], ship.Position[1]],
                    [ship.Velocity[0], ship.Velocity[1]],
                    ship.CurrentAngle.ToString(),
                    ship.IsActive,
                    ship.Hp,
                    ship.MaxHp,
                    ship.Score,
                    FuelOf(ship),
                    MaxFuelOf(ship),
                    ship.LastFireTick);

            }).ToArray(),
            _projectiles.Select(p =>
                new GameDumpProjectile(
                    p.Id,
                    p.OwnerUsername,
                    [p.Position[0], p.Position[1]],
                    [p.Velocity[0], p.Velocity[1]],
                    p.RemainingTicks,
                    p.Damage)).ToArray(),
            Tick,
            Version,
            StatusText,
            WinnerUsername,
            Volatile.Read(ref _autoTickEnabled) == 1,
            new GameDumpRules(
                _rules.TickIntervalMilliseconds,
                _rules.ArenaHalfWidth,
                _rules.ArenaHalfHeight,
                _rules.ShipCollisionDamage,
                new GameDumpProjectileRules(_rules.Projectile.Speed, _rules.Projectile.Damage, _rules.Projectile.TtlTicks),

                _rules.FuelEnabled,
                _shipOrder.ToDictionary(
                    id => id,
                    id => ToDumpRules(_rules.ForShip(id)),

                    StringComparer.Ordinal)));
    private static int? FuelOf(PlayerShip ship)
    {
        if (ship.FuelEnabled)
            return ship.Fuel;
        return null;
    }

    private static int? MaxFuelOf(PlayerShip ship)
    {
        if (ship.FuelEnabled)
            return ship.MaxFuel;
        return null;
    }

    private static int ProjectileNumber(string id)
    {
        if (id.Length > 2 && int.TryParse(id.AsSpan(2), out var number))
            return number;
        return 0;
    }

    private static GameDumpShipRules ToDumpRules(EffectiveShipRules ship) =>

        new(
            ship.InitialHp,
            ship.FireCooldownTicks,
            ship.InitialFuel,
            ship.BurnPerMove,
            ship.SpawnX,
            ship.SpawnY,
            ship.SpawnAngle?.Numerator,
            ship.SpawnAngle?.Denominator);
    private void ApplyRestoredState(RestoredGameState state)
    {
        foreach (var shipState in state.Ships)
        {
            _ships[shipState.ShipId].Restore(shipState);
        }
        _projectiles.Clear();
        foreach (var projectile in state.Projectiles)
        {
            _projectiles.Add(new Projectile(
                projectile.Id,
                projectile.Owner,

                new Vector(projectile.X, projectile.Y),
                new Vector(projectile.VelocityX, projectile.VelocityY),
                projectile.RemainingTicks,
                projectile.Damage));
        }
        _projectileCounter = _projectiles
            .Select(p => ProjectileNumber(p.Id))
            .DefaultIfEmpty(0)
            .Max();
        Tick = Math.Max(0, state.Tick);
        Version = Math.Max(0, state.Version);
        Status = GameStatus.InProgress;
        if (state.Finished)
            Status = GameStatus.Finished;
        WinnerUsername = state.Winner;
        Volatile.Write(ref _autoTickEnabled, Flag(!state.Finished && state.AutoTick));
        RecordEvent("restored", null, null, 0, 0, $"Game restored from a dump at tick {Tick}.");
    }
}
