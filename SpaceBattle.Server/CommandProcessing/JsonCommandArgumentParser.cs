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
        var hasPolarSpeed = args.TryGetProperty("speed", out _);
        var hasPolarAngle = args.TryGetProperty("angle", out _);
        var hasLegacyVelocity = args.TryGetProperty("velocity", out _);

        var hasLegacyDxDy = args.TryGetProperty("dx", out _) || args.TryGetProperty("dy", out _);
        if ((hasPolarSpeed || hasPolarAngle) && !hasLegacyVelocity && !hasLegacyDxDy)
        {

            if (!TryParsePolarVector(args, out velocity, out error))
                return false;
            return true;
        }
        return TryParseOptionalVector(args, "velocity", out velocity, out error);
    }
    public bool TryParseOptionalDirection(JsonElement args, out Vector? direction, out string? error)
    {
        direction = null;
        error = null;

        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("angle", out var angleElement))
        {
            if (args.TryGetProperty("speed", out _))
                return TryParsePolarVector(args, out direction, out error);

            if (angleElement.ValueKind != JsonValueKind.Number || !angleElement.TryGetDouble(out var degrees) || !double.IsFinite(degrees))
            {
                error = "Argument 'angle' must be a finite number of degrees.";
                return false;
            }

            var radians = degrees * Math.PI / 180.0;
            direction = new Vector((int)Math.Round(Math.Cos(radians) * 1000), (int)Math.Round(Math.Sin(radians) * 1000));
            return true;
        }
        return TryParseOptionalVector(args, "direction", out direction, out error);

    }
    private static bool TryParsePolarVector(JsonElement args, out Vector? vector, out string? error)
    {

        vector = null;
        error = null;
        if (!args.TryGetProperty("speed", out var speedElement) ||
            !args.TryGetProperty("angle", out var angleElement) ||

            speedElement.ValueKind != JsonValueKind.Number || !speedElement.TryGetDouble(out var speed) || !double.IsFinite(speed) || speed < 0 ||
            angleElement.ValueKind != JsonValueKind.Number || !angleElement.TryGetDouble(out var degrees) || !double.IsFinite(degrees))
        {
            error = "Arguments 'speed' (non-negative number) and 'angle' (degrees) must both be finite numbers.";
            return false;
        }
        var radians = degrees * Math.PI / 180.0;
        var x = speed * Math.Cos(radians);
        var y = speed * Math.Sin(radians);

        if (!double.IsFinite(x) || !double.IsFinite(y) || x > int.MaxValue || x < int.MinValue || y > int.MaxValue || y < int.MinValue)
        {

            error = "Polar velocity is outside the supported range.";
            return false;
        }
        vector = new Vector((int)Math.Round(x), (int)Math.Round(y));
        return true;
    }
    private static bool TryParseOptionalVector(JsonElement args, string name, out Vector? vector, out string? error)
    {
        vector = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Command args must be a JSON object.";
            return false;
        }
        if (args.TryGetProperty(name, out var vectorElement))
            return TryParseInt2Array(vectorElement, name, out vector, out error);
        return TryParseDxDy(args, out vector, out error);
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
            error = $"Argument '{name}' must be a 2-element integer array [x, y].";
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
