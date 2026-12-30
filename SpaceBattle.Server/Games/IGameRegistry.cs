using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Games;

public interface IGameRegistry :
    IGameAccessValidator,
    IGameSessionReader,
    IGameStateReader,
    IAutoTickGameProvider
{
    bool TryRegisterGame(
        string gameId,
        IReadOnlyList<string> participants,
        bool autoTickEnabled = false,
        bool arenaSpawn = false,
        GameRules? rules = null,
        IReadOnlyDictionary<string, int>? fleet = null,
        int? fleetSize = null);
    bool TryRegisterRestoredGame(string gameId, GameSessionSpec spec, RestoredGameState state);
    DateTimeOffset? CreatedAt(string gameId);
    IReadOnlyList<GameSession> Sessions { get; }
}
