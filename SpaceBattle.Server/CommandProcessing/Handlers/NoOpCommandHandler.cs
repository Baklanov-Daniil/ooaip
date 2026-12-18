using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.Handlers;

public sealed class NoOpCommandHandler : IGameCommandHandler
{
    public string CommandType => "NoOp";

    public bool TryCreateCommand(
        GameSession session,
        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error)
    {
        error = null;
        command = new NullCommand();
        return true;
    }
}
