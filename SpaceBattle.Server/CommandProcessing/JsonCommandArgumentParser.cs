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
            if (!TryGetInt32Value(deltaElement, out var delta))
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
                !TryGetInt32Value(numElement, out var numerator) ||
                !TryGetInt32Value(denElement, out var denominator) ||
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

    /// <summary>
    /// Safe wrapper: JsonElement.TryGetInt32 throws InvalidOperationException when the element is
    /// not a JSON number (e.g. a string), so the kind must be checked first. Untrusted command
    /// arguments must produce a validation error, never an unhandled exception.
    /// </summary>
    private static bool TryGetInt32Value(JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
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

        if (!TryGetInt32Value(element[0], out var x) || !TryGetInt32Value(element[1], out var y))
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
            if (!hasDx || !hasDy || !TryGetInt32Value(dxElement, out var dx) || !TryGetInt32Value(dyElement, out var dy))
            {
                error = "Arguments 'dx' and 'dy' must both be provided as 32-bit integers.";
                return false;
            }

            vector = new Vector(dx, dy);
        }

        return true;
    }
}
