using System.Text.Json;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;

public sealed class SetAutoTickSystemCommandHandler : ISystemCommandHandler
{
    public string CommandType => "SetAutoTick";

    public bool TryExecute(GameSession session, CommandPayload payload, out string? error)
    {
        error = null;
        var enabled = true;

        if (payload.Args.ValueKind == JsonValueKind.Object &&
            payload.Args.TryGetProperty("enabled", out var enabledProp) &&
            (enabledProp.ValueKind == JsonValueKind.True || enabledProp.ValueKind == JsonValueKind.False))
        {
            enabled = enabledProp.GetBoolean();
        }

        session.SetAutoTick(enabled);
        return true;
    }
}
