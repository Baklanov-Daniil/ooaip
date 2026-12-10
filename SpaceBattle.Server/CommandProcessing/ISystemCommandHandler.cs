using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing;

/// <summary>
/// Extension point (OCP) for server-originated commands (such as simulation Tick or ResetArena)
/// that execute inside the game's partition worker to preserve strict single-writer thread safety.
/// </summary>
public interface ISystemCommandHandler
{
    string CommandType { get; }

    bool TryExecute(GameSession session, CommandPayload payload, out string? error);
}
