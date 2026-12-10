using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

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
        if (!argumentParser.TryParseOptionalVelocity(payload.Args, out var velocity, out error))
        {
            command = null;
            return false;
        }

        command = new DelegateCommand(() =>
        {
            if (velocity is not null)
            {
                ship.Velocity = velocity;
            }

            // Move is an intent. Position changes are applied atomically by GameSession.StepTick,
            // where arena bounds and ship-to-ship collisions are resolved for all ships together.
            ship.IsActive = true;
        });
        return true;
    }
}
