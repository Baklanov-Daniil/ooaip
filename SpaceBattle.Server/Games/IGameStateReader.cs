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
    /// <summary>
    /// Snapshots of every live game. GetGameIds is derived from the registry's own game table,
    /// so a game that disappears mid-enumeration is simply skipped rather than nulled out.
    /// </summary>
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
