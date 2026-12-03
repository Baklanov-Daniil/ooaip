using Microsoft.Extensions.Options;
using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

public sealed class FireCommandHandler(
    ICommandArgumentParser argumentParser,
    IOptions<ServerOptions> options) : IGameCommandHandler
{
    private readonly SimulationOptions _sim = options.Value.Simulation;

    public string CommandType => "Fire";

    public bool TryCreateCommand(
        GameSession session,
        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error)
    {
        command = null;
        error = null;

        if (!ship.IsAlive || session.Status != GameStatus.InProgress)
        {
            error = "Ship is destroyed or match has already finished.";
            return false;
        }

        if (_sim.FireCooldownTicks > 0 &&
            session.Tick > 0 &&
            session.Tick - ship.LastFireTick < _sim.FireCooldownTicks)
        {
            error = "Weapons are cooling down.";
            return false;
        }

        if (!argumentParser.TryParseOptionalDirection(payload.Args, out var customDir, out error))
            return false;

        Vector projectileVelocity;
        if (customDir is not null)
        {
            var dx = customDir[0];
            var dy = customDir[1];
            if (dx == 0 && dy == 0)
            {
                error = "Fire direction vector cannot be [0, 0].";
                return false;
            }

            var length = Math.Sqrt(dx * dx + dy * dy);
            var vx = (int)Math.Round(dx / length * _sim.ProjectileSpeed);
            var vy = (int)Math.Round(dy / length * _sim.ProjectileSpeed);
            if (vx == 0 && vy == 0)
            {
                vx = Math.Sign(dx) * _sim.ProjectileSpeed;
                vy = Math.Sign(dy) * _sim.ProjectileSpeed;
            }

            projectileVelocity = new Vector(vx, vy);
        }
        else
        {
            projectileVelocity = VelocityFromAngle(ship.CurrentAngle, _sim.ProjectileSpeed);
        }

        command = new DelegateCommand(() =>
        {
            ship.LastFireTick = session.Tick;
            var spawnPosition = new Vector(ship.Position[0], ship.Position[1]);
            session.SpawnProjectile(
                ship.PlayerId,
                spawnPosition,
                projectileVelocity,
                _sim.ProjectileTtlTicks,
                _sim.ProjectileDamage);
        });

        return true;
    }

    private static Vector VelocityFromAngle(Angle angle, int speed)
    {
        var parts = angle.ToString().Split('/');
        var rad = 0.0;
        if (parts.Length == 2 &&
            double.TryParse(parts[0].Trim(), out var num) &&
            double.TryParse(parts[1].Trim(), out var den) &&
            den != 0)
        {
            rad = num / den * Math.PI * 2.0;
        }

        var vx = (int)Math.Round(Math.Cos(rad) * speed);
        var vy = (int)Math.Round(Math.Sin(rad) * speed);
        if (vx == 0 && vy == 0)
        {
            vx = speed;
        }

        return new Vector(vx, vy);
    }
}
