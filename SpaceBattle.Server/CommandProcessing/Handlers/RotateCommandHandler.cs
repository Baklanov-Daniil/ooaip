using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

public sealed class RotateCommandHandler(ICommandArgumentParser argumentParser) : IGameCommandHandler
{
    public string CommandType => "Rotate";

    public bool TryCreateCommand(
        GameSession session,
        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error)
    {
        if (!argumentParser.TryParseOptionalAngleSpeed(payload.Args, out var angleSpeed, out error))
        {
            command = null;
            return false;
        }

        var rotateCommand = new RotateCommand(ship);
        command = new DelegateCommand(() =>
        {
            if (angleSpeed is not null)
            {
                ship.AngleSpeed = angleSpeed;
            }

            rotateCommand.Execute();
        });
        return true;
    }
}
