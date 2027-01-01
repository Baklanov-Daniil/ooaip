using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing;
public interface ISystemCommandHandler
{
    string CommandType { get; }
    bool TryExecute(GameSession session, CommandPayload payload, out string? error);

}
