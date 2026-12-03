namespace SpaceBattle.Server.Games;

public interface IGameRegistry :
    IGameAccessValidator,
    IGameSessionReader,
    IGameStateReader,
    IAutoTickGameProvider
{
    bool TryRegisterGame(
        string gameId,
        IEnumerable<string> participants,
        bool autoTickEnabled = false,
        bool arenaSpawn = false);
}
