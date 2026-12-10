using System.Text.Json;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;

public sealed class ResetArenaSystemCommandHandler : ISystemCommandHandler
{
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

        // Per-game rules (defaults or the uploaded rules file) live inside the session.
        session.ResetArena(enableAutoTick);
        return true;
    }
}
