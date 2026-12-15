using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Server.Games;

/// <summary>Session lookup plus the admission checks a command or admin request must pass.</summary>
public interface IGameAccessValidator : IGameSessionReader
{
    bool Exists(string gameId);
    bool IsParticipant(string gameId, string username);

    /// <summary>True while the game is frozen: its routing row is being moved to another worker.</summary>
    bool IsMigrating(string gameId);

    /// <summary>Finds a session by game name or by game key ("g.…"); the key is matched by hash.</summary>
    bool TryResolveGame(string? gameIdOrKey, [NotNullWhen(true)] out GameSession? session);
}
