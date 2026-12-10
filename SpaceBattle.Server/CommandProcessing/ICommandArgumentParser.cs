using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Server.CommandProcessing;

public interface ICommandArgumentParser
{
    bool TryParseOptionalVelocity(JsonElement args, out Vector? velocity, out string? error);
    bool TryParseOptionalAngleSpeed(JsonElement args, out Angle? angleSpeed, out string? error);
    bool TryParseOptionalDirection(JsonElement args, out Vector? direction, out string? error);

    /// <summary>
    /// Resolves the optional ship_id argument: when present, the command addresses that
    /// specific ship of the player's fleet; when absent, the player's default ship.
    /// </summary>
    bool TryParseOptionalShipId(JsonElement args, out string? shipId, out string? error);
}
