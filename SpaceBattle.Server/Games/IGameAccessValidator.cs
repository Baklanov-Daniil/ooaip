namespace SpaceBattle.Server.Games;

public interface IGameAccessValidator
{
    bool Exists(string gameId);
    bool IsParticipant(string gameId, string username);
}
