using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

public sealed class StopCommandHandler : IGameCommandHandler
{
    public string CommandType => "Stop";

    public bool TryCreateCommand(
        GameSession session,
        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error)
    {
        error = null;
        command = new DelegateCommand(() =>
        {
            ship.IsActive = false;
            ship.Velocity = new Vector(0, 0);
            ship.AngleSpeed = new Angle(0, 8);
            ship.ClearIntents();
        });
        return true;
    }
}
