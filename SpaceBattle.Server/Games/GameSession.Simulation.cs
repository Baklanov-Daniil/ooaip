using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public sealed partial class GameSession
{
    public void StepTick()
    {
        if (Status != GameStatus.InProgress)
            return;

        Tick++;
        var previousPositions = _shipOrder.ToDictionary(
            shipId => shipId,
            shipId => _ships[shipId].Position,
            StringComparer.Ordinal);

        ProcessPendingFires();
        ProcessPendingRotations();
        ProcessMovement();
        ResolveShipToShipCollisions(previousPositions);
        ProcessProjectiles(previousPositions);
        EvaluateVictory();

        RecordEvent("tick", null, null, 0, 0, $"Simulation tick {Tick} completed.");
        Version++;
        PublishSnapshot();
    }

    private void ProcessPendingFires()
    {
        foreach (var shipId in _shipOrder)
        {
            var ship = _ships[shipId];
            if (ship.PendingFireVelocity is not { } fireVelocity || !ship.IsAlive)
                continue;
            var cooldown = _rules.ForShip(shipId).FireCooldownTicks;
            if (cooldown > 0 && Tick - ship.LastFireTick < cooldown)
            {
                ship.PendingFireVelocity = null;
                RecordEvent(
                    "cooldown",
                    ship.Username,
                    null,
                    ship.Position[0],
                    ship.Position[1],
                    $"{ship.ShipId} could not fire: weapons are cooling down.");
                continue;
            }
            ship.PendingFireVelocity = null;
            ship.LastFireTick = Tick;
            SpawnProjectile(
                ship.Username,
                new Vector(ship.Position[0], ship.Position[1]),
                fireVelocity,
                _rules.Projectile.TtlTicks,
                _rules.Projectile.Damage);
        }
    }

    private void ProcessPendingRotations()
    {
        foreach (var ship in _shipOrder.Select(shipId => _ships[shipId]).Where(ship => ship.IsAlive && ship.HasPendingRotation))
            ship.CurrentAngle = ship.CurrentAngle + ship.ConsumePendingRotation();
    }

    private void ProcessMovement()
    {
        foreach (var shipId in _shipOrder)
        {
            var ship = _ships[shipId];
            if (!ship.IsAlive || !ship.IsActive)
                continue;
            if (!ship.IsStationary)
                MoveShip(ship);
            BounceAtArenaBounds(ship);
        }
    }

    private void MoveShip(PlayerShip ship)
    {
        if (!ship.FuelEnabled || ship.BurnPerMove <= 0)
        {
            new MoveCommand(ship).Execute();
            return;
        }
        if (ship.Fuel < ship.BurnPerMove)
        {
            NotifyOutOfFuel(ship);
            return;
        }
        new MacroCommand(
        [
            new MoveCommand(ship),
            new DelegateCommand(() => ship.Fuel -= ship.BurnPerMove)
        ]).Execute();
    }

    private void NotifyOutOfFuel(PlayerShip ship)
    {
        if (ship.OutOfFuelNotified)
            return;
        ship.OutOfFuelNotified = true;
        RecordEvent(
            "out_of_fuel",
            ship.Username,
            null,
            ship.Position[0],
            ship.Position[1],
            $"{ship.ShipId} is out of fuel and cannot move.");
    }

    private void ProcessProjectiles(Dictionary<string, Vector> previousPositions)
    {
        for (var index = _projectiles.Count - 1; index >= 0; index--)
        {
            var projectile = _projectiles[index];
            var oldPosition = projectile.Position;
            new MoveCommand(projectile).Execute();
            projectile.RemainingTicks--;
            var hitTarget = FindCollidingEnemyShip(projectile, oldPosition, previousPositions);
            if (hitTarget is not null)
            {
                ApplyProjectileHit(projectile, hitTarget);
                _projectiles.RemoveAt(index);
            }
            if (hitTarget is null && IsProjectileExpired(projectile))
                _projectiles.RemoveAt(index);
        }
    }

    private void ApplyProjectileHit(Projectile projectile, PlayerShip target)
    {
        target.Hp = Math.Max(0, target.Hp - projectile.Damage);
        RecordEvent(
            "hit",
            projectile.OwnerUsername,
            target.ShipId,
            target.Position[0],
            target.Position[1],
            $"{projectile.OwnerUsername} hit {target.ShipId} for {projectile.Damage} dmg (HP: {target.Hp}).");
        if (!target.IsAlive)
            DestroyShip(target, projectile.OwnerUsername);
        if (_ships.TryGetValue(projectile.OwnerUsername, out var shooter))
            shooter.Score += projectile.Damage;
    }

    private bool IsProjectileExpired(Projectile projectile) =>
        projectile.RemainingTicks <= 0 ||
        Math.Abs(projectile.Position[0]) > _rules.ArenaHalfWidth + 2 ||
        Math.Abs(projectile.Position[1]) > _rules.ArenaHalfHeight + 2;

    private void DestroyShip(PlayerShip target, string byUsername)
    {
        target.IsActive = false;
        target.Velocity = new Vector(0, 0);
        RecordEvent(
            "destroyed",
            byUsername,
            target.ShipId,
            target.Position[0],
            target.Position[1],
            $"{target.ShipId} was destroyed!");
    }

    private void EvaluateVictory()
    {
        var aliveParticipants = _participantOrder
            .Where(participant => _fleetShips[participant].Any(shipId => _ships[shipId].IsAlive))
            .ToList();
        if (_participantOrder.Count < 2 || aliveParticipants.Count > 1)
            return;

        Status = GameStatus.Finished;
        WinnerUsername = null;
        if (aliveParticipants.Count == 1)
            WinnerUsername = aliveParticipants[0];
        Volatile.Write(ref _autoTickEnabled, 0);
        var message = "Match ended in a draw.";
        if (WinnerUsername is not null)
            message = $"{WinnerUsername} won the match!";
        RecordEvent("victory", WinnerUsername, null, 0, 0, message);
    }

    private void BounceAtArenaBounds(PlayerShip ship)
    {
        var (x, vx) = BounceAxis(ship.Position[0], ship.Velocity[0], _rules.ArenaHalfWidth);
        var (y, vy) = BounceAxis(ship.Position[1], ship.Velocity[1], _rules.ArenaHalfHeight);
        ship.Position = new Vector(x, y);
        ship.Velocity = new Vector(vx, vy);
    }

    private static (int Position, int Velocity) BounceAxis(int position, int velocity, int bound)
    {
        if (position > bound)
            return (bound, -Math.Abs(velocity));
        if (position < -bound)
            return (-bound, Math.Abs(velocity));
        return (position, velocity);
    }
}
