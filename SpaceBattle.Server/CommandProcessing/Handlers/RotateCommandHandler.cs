using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

/// <summary>
/// Rotate records a rotation intent on the ship; the angle itself changes on the next tick.
/// Multiple Rotate commands issued before a tick accumulate into a single rotation step.
/// </summary>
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
        if (!ship.IsAlive || session.Status != GameStatus.InProgress)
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
