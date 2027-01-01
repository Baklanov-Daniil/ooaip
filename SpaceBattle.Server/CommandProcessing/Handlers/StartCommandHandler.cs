using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

public sealed class StartCommandHandler(ICommandArgumentParser argumentParser) : IGameCommandHandler
{
    public string CommandType => "Start";

    public bool TryCreateCommand(
        GameSession session,
        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error)
    {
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
                ship.Velocity = VelocityMath.ClampMagnitude(velocity, CollisionMath.MAX_VEL);
            }
        });
        return true;
    }
}
