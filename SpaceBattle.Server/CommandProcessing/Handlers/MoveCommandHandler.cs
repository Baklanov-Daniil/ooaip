using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

/// <summary>
/// Move records a movement intent: velocity (clamped to CollisionMath.MAX_VEL) plus activation.
/// The actual position change happens on the next tick inside GameSession.StepTick, together
/// with arena bounds and collision checks, so manual control can never bypass game physics.
/// </summary>
public sealed class MoveCommandHandler(ICommandArgumentParser argumentParser) : IGameCommandHandler
{
    public string CommandType => "Move";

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

        command = new DelegateCommand(() =>
        {
            ship.IsActive = true;
            if (velocity is not null)
            {
                ship.Velocity = new Vector(
                    Math.Clamp(velocity[0], -CollisionMath.MAX_VEL, CollisionMath.MAX_VEL),
                    Math.Clamp(velocity[1], -CollisionMath.MAX_VEL, CollisionMath.MAX_VEL));
            }
        });
        return true;
    }
}
