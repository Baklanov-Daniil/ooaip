using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;

public sealed class TickSystemCommandHandler : ISystemCommandHandler
{
    public string CommandType => "Tick";

    public bool TryExecute(GameSession session, CommandPayload payload, out string? error)
    {
        error = null;
        session.StepTick();
        return true;
    }
}
