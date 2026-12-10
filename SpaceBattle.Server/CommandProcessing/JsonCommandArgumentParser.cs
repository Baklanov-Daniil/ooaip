using System.Text.Json;
using SpaceBattle.Lib;

namespace SpaceBattle.Server.CommandProcessing;

public sealed class JsonCommandArgumentParser : ICommandArgumentParser
{
    public bool TryParseOptionalVelocity(JsonElement args, out Vector? velocity, out string? error)
    {
        velocity = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Command args must be a JSON object.";
            return false;
        }

        if (args.TryGetProperty("velocity", out var velocityElement))
        {
            return TryParseInt2Array(velocityElement, "velocity", out velocity, out error);
        }

        return TryParseDxDy(args, out velocity, out error);
    }

    public bool TryParseOptionalDirection(JsonElement args, out Vector? direction, out string? error)
    {
        direction = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Command args must be a JSON object.";
            return false;
        }

        if (args.TryGetProperty("direction", out var dirElement))
        {
            return TryParseInt2Array(dirElement, "direction", out direction, out error);
        }

        return TryParseDxDy(args, out direction, out error);
    }

    public bool TryParseOptionalAngleSpeed(JsonElement args, out Angle? angleSpeed, out string? error)
    {
        angleSpeed = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Command args must be a JSON object.";
            return false;
        }

        if (args.TryGetProperty("delta", out var deltaElement))
        {
            if (!deltaElement.TryGetInt32(out var delta))
            {
                error = "Argument 'delta' must be a 32-bit integer.";
                return false;
            }

            angleSpeed = new Angle(delta, 8);
            return true;
        }

        var hasNumerator = args.TryGetProperty("numerator", out var numElement);
        var hasDenominator = args.TryGetProperty("denominator", out var denElement);
        if (hasNumerator || hasDenominator)
        {
            if (!hasNumerator || !hasDenominator ||
                !numElement.TryGetInt32(out var numerator) ||
                !denElement.TryGetInt32(out var denominator) ||
                denominator <= 0)
            {
                error = "Arguments 'numerator' and positive 'denominator' must both be provided as 32-bit integers.";
                return false;
            }

            angleSpeed = new Angle(numerator, denominator);
        }

        return true;
    }

    public bool TryParseOptionalShipId(JsonElement args, out string? shipId, out string? error)
    {
        shipId = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Command args must be a JSON object.";
            return false;
        }

        if (!args.TryGetProperty("ship_id", out var shipIdElement))
            return true;

        if (shipIdElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(shipIdElement.GetString()))
        {
            error = "Argument 'ship_id' must be a non-empty string.";
            return false;
        }

        shipId = shipIdElement.GetString()!.Trim();
        return true;
    }

    private static bool TryParseInt2Array(JsonElement element, string name, out Vector? vector, out string? error)
    {
        vector = null;
        error = null;

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 2)
        {
            error = $"Argument '{name}' must be a 2-element integer array [dx, dy].";
            return false;
        }

        if (!element[0].TryGetInt32(out var x) || !element[1].TryGetInt32(out var y))
        {
            error = $"Argument '{name}' elements must be 32-bit integers.";
            return false;
        }

        vector = new Vector(x, y);
        return true;
    }

    private static bool TryParseDxDy(JsonElement args, out Vector? vector, out string? error)
    {
        vector = null;
        error = null;

        var hasDx = args.TryGetProperty("dx", out var dxElement);
        var hasDy = args.TryGetProperty("dy", out var dyElement);
        if (hasDx || hasDy)
        {
            if (!hasDx || !hasDy || !dxElement.TryGetInt32(out var dx) || !dyElement.TryGetInt32(out var dy))
            {
                error = "Arguments 'dx' and 'dy' must both be provided as 32-bit integers.";
                return false;
            }

            vector = new Vector(dx, dy);
        }

        return true;
    }
}
