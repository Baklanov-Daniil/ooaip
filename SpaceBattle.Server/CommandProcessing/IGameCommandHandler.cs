using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing;
public interface IGameCommandHandler
{
    string CommandType { get; }
    bool TryCreateCommand(
        GameSession session,

        PlayerShip ship,
        CommandPayload payload,
        out SpaceBattle.Lib.ICommand? command,
        out string? error);
}
public static class GameCommandHandlerGuards
{
    public static bool ShipCanAcceptIntents(this IGameCommandHandler _, GameSession session, PlayerShip ship)

    {
        if (!ship.IsAlive || session.Status != GameStatus.InProgress)
            return false;
        return true;
    }
}
