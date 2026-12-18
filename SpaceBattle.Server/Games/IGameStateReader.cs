using System.Diagnostics.CodeAnalysis;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public interface IGameStateReader
{
    bool TryGetSnapshot(string gameId, [NotNullWhen(true)] out GameStateSnapshot? snapshot);
    IReadOnlyList<string> GetGameIds();
}

public static class GameStateReaderExtensions
{
    public static IReadOnlyList<GameStateSnapshot> GetAllSnapshots(this IGameStateReader stateReader)
    {
        var snapshots = new List<GameStateSnapshot>();
        foreach (var gameId in stateReader.GetGameIds())
        {
            if (stateReader.TryGetSnapshot(gameId, out var snapshot))
                snapshots.Add(snapshot);
        }
        return snapshots;
    }
}
