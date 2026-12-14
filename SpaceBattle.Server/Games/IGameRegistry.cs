using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Games;

public interface IGameRegistry :
    IGameAccessValidator,
    IGameSessionReader,
    IGameStateReader,
    IAutoTickGameProvider
{
    /// <summary>
    /// Registers a new game. Optional <paramref name="rules"/> (parsed from the uploaded rules
    /// .txt file) and <paramref name="fleet"/> (ships per participant) configure the session;
    /// anything left out falls back to the global Server:Simulation defaults.
    /// </summary>
    bool TryRegisterGame(
        string gameId,
        IReadOnlyList<string> participants,
        bool autoTickEnabled = false,
        bool arenaSpawn = false,
        GameRules? rules = null,
        IReadOnlyDictionary<string, int>? fleet = null,
        int? fleetSize = null);

    /// <summary>
    /// Registers a game brought back from an administrator dump: the session is built from the
    /// spec and then put into the dumped state. False when a game with this id already exists.
    /// </summary>
    bool TryRegisterRestoredGame(string gameId, GameSessionSpec spec, RestoredGameState state);
}
