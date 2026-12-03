using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

/// <summary>
/// Sets ship velocity intent for synchronized tick-based movement (clamped to CollisionMath.MAX_VEL).
/// Both ships can issue Thrust in parallel and move simultaneously on the next Tick.
/// </summary>
public sealed class ThrustCommandHandler(ICommandArgumentParser argumentParser) : IGameCommandHandler
{
    public string CommandType => "Thrust";

    public bool TryCreateCommand(
        GameSession session,
        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error)
    {
        if (!ship.IsAlive || session.Status != GameStatus.InProgress)
        {
            command = null;
            error = "Ship is destroyed or match has already finished.";
            return false;
        }

        if (!argumentParser.TryParseOptionalVelocity(payload.Args, out var velocity, out error))
        {
            command = null;
            return false;
        }

        if (velocity is null)
        {
            command = null;
            error = "Thrust requires 'velocity': [dx, dy] or 'dx'/'dy'.";
            return false;
        }

        var clampedX = Math.Clamp(velocity[0], -CollisionMath.MAX_VEL, CollisionMath.MAX_VEL);
        var clampedY = Math.Clamp(velocity[1], -CollisionMath.MAX_VEL, CollisionMath.MAX_VEL);
        var clampedVelocity = new Vector(clampedX, clampedY);

        command = new DelegateCommand(() =>
        {
            ship.IsActive = true;
            ship.Velocity = clampedVelocity;
        });
        return true;
    }
}
