using System.Text.Json;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;

public sealed class ResetArenaSystemCommandHandler(IOptions<ServerOptions> options) : ISystemCommandHandler
{
    private readonly SimulationOptions _simulation = options.Value.Simulation;

    public string CommandType => "ResetArena";

    public bool TryExecute(GameSession session, CommandPayload payload, out string? error)
    {
        error = null;
        var enableAutoTick = true;

        if (payload.Args.ValueKind == JsonValueKind.Object &&
            payload.Args.TryGetProperty("auto_tick", out var autoTickProp) &&
            (autoTickProp.ValueKind == JsonValueKind.True || autoTickProp.ValueKind == JsonValueKind.False))
        {
            enableAutoTick = autoTickProp.GetBoolean();
        }

        session.ResetArena(_simulation.InitialShipHp, enableAutoTick);
        return true;
    }
}
