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
        if (!this.ShipCanAcceptIntents(session, ship))

        {
            command = null;
            error = "Ship is destroyed or match has already finished.";
            return false;
        }
        if (!argumentParser.TryParseOptionalAngleSpeed(payload.Args, out var angleSpeed, out error))
        {
            command = null;
            return false;
        }
        command = new DelegateCommand(() => ship.AddPendingRotation(angleSpeed ?? ship.AngleSpeed));
        return true;
    }

}
