using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;

public sealed class TickSystemCommandHandler(IOptions<ServerOptions> options) : ISystemCommandHandler
{
    private readonly SimulationOptions _simulation = options.Value.Simulation;

    public string CommandType => "Tick";

    public bool TryExecute(GameSession session, CommandPayload payload, out string? error)
    {
        error = null;
        session.StepTick(_simulation);
        return true;
    }
}
