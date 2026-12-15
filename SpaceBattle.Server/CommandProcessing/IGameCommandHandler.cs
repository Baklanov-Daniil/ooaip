using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing;

/// <summary>
/// Extension point (OCP) for mapping a player command type to a SpaceBattle.Lib.ICommand.
/// New game commands are added by implementing this interface and registering it in DI
/// without modifying GameCommandProcessor.
/// </summary>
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
    /// <summary>
    /// Shared admission check of every intent-logging handler: a destroyed ship or a finished
    /// match accepts no new intents. Returns false with a uniform error message.
    /// </summary>
    public static bool ShipCanAcceptIntents(this IGameCommandHandler _, GameSession session, PlayerShip ship)
    {
        if (!ship.IsAlive || session.Status != GameStatus.InProgress)
            return false;

        return true;
    }
}
