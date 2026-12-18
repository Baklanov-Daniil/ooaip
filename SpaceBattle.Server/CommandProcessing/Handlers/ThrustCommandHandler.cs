using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;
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
        if (!this.ShipCanAcceptIntents(session, ship))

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

            error = "Thrust requires speed/angle or legacy velocity/[dx, dy] arguments.";
            return false;
        }
        var clampedVelocity = VelocityMath.ClampMagnitude(velocity!, CollisionMath.MAX_VEL);
        command = new DelegateCommand(() =>
        {
            ship.IsActive = true;
            ship.Velocity = clampedVelocity;
        });
        return true;
    }
}
