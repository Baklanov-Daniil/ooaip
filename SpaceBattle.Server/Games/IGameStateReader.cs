using System.Diagnostics.CodeAnalysis;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public interface IGameStateReader
{
    bool TryGetSnapshot(string gameId, [NotNullWhen(true)] out GameStateSnapshot? snapshot);
    IReadOnlyList<string> GetGameIds();
}
