using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;
public sealed class FireCommandHandler(ICommandArgumentParser argumentParser) : IGameCommandHandler
{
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
        if (!this.ShipCanAcceptIntents(session, ship))

        {
            error = "Ship is destroyed or match has already finished.";
            return false;
        }
        var cooldown = session.Rules.ForShip(ship.ShipId).FireCooldownTicks;
        if (cooldown > 0 &&
            session.Tick > 0 &&
            session.Tick - ship.LastFireTick < cooldown)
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

            projectileVelocity = NormalizeDirection(dx, dy, session.Rules.Projectile.Speed);
        }
        else
        {
            projectileVelocity = VelocityFromAngle(ship.CurrentAngle, session.Rules.Projectile.Speed);
        }
        command = new DelegateCommand(() => ship.PendingFireVelocity = projectileVelocity);
        return true;
    }
    private static Vector NormalizeDirection(int dx, int dy, int speed)

    {
        var length = Math.Sqrt(dx * dx + dy * dy);
        var vx = (int)Math.Round(dx / length * speed);
        var vy = (int)Math.Round(dy / length * speed);
        if (vx == 0 && vy == 0)
        {

            vx = Math.Sign(dx) * speed;
            vy = Math.Sign(dy) * speed;
        }

        return new Vector(vx, vy);
    }
    private static Vector VelocityFromAngle(Angle angle, int speed)
    {
        var rad = angle.ToRadians();
        var vx = (int)Math.Round(Math.Cos(rad) * speed);
        var vy = (int)Math.Round(Math.Sin(rad) * speed);
        if (vx == 0 && vy == 0)
        {
            vx = speed;
        }
        return new Vector(vx, vy);

    }
}
