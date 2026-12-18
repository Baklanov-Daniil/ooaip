using System.Diagnostics.CodeAnalysis;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Games;

public interface IGameSessionReader
{
    bool TryGetGame(string gameId, [NotNullWhen(true)] out GameSession? session);
}

public static class GameSessionReaderExtensions
{
    public static int PartitionOfGame(this IGameSessionReader sessionReader, string gameId, IRoutingTable routingTable)
    {
        if (!sessionReader.TryGetGame(gameId, out var session))
            return -1;
        return routingTable.PartitionOf(session.GameKey);
    }
}
