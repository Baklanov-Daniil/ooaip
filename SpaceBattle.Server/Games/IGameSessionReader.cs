using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Server.Games;

public interface IGameSessionReader
{
    bool TryGetGame(string gameId, [NotNullWhen(true)] out GameSession? session);
}
