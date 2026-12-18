using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Server.Games;
public interface IGameAccessValidator : IGameSessionReader

{
    bool Exists(string gameId);
    bool IsParticipant(string gameId, string username);
    bool IsMigrating(string gameId);
    bool TryResolveGame(string? gameIdOrKey, [NotNullWhen(true)] out GameSession? session);
}
