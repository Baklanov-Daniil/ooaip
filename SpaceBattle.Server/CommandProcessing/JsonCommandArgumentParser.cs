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
            return Fail("Command args must be a JSON object.", out error);
        var polar = args.TryGetProperty("speed", out _) || args.TryGetProperty("angle", out _);
        var legacy = args.TryGetProperty("velocity", out _) || args.TryGetProperty("dx", out _) || args.TryGetProperty("dy", out _);
        if (polar && !legacy)
            return TryParsePolarVector(args, out velocity, out error);
        return TryParseOptionalVector(args, "velocity", out velocity, out error);
    }

    public bool TryParseOptionalDirection(JsonElement args, out Vector? direction, out string? error)
    {
        direction = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
            return Fail("Command args must be a JSON object.", out error);
        if (!args.TryGetProperty("angle", out var angle))
            return TryParseOptionalVector(args, "direction", out direction, out error);
        if (args.TryGetProperty("speed", out _))
            return TryParsePolarVector(args, out direction, out error);
        return TryParseDirectionDegrees(angle, out direction, out error);
    }

    public bool TryParseOptionalAngleSpeed(JsonElement args, out Angle? angleSpeed, out string? error)
    {
        angleSpeed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
            return Fail("Command args must be a JSON object.", out error);
        if (args.TryGetProperty("delta", out var delta))
            return TryParseDelta(delta, out angleSpeed, out error);
        return TryParseFraction(args, out angleSpeed, out error);
    }

    public bool TryParseOptionalShipId(JsonElement args, out string? shipId, out string? error)
    {
        shipId = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
            return Fail("Command args must be a JSON object.", out error);
        if (!args.TryGetProperty("ship_id", out var element))
            return true;
        if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            return Fail("Argument 'ship_id' must be a non-empty string.", out error);
        shipId = element.GetString()!.Trim();
        return true;
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static bool TryParseDirectionDegrees(JsonElement angle, out Vector? direction, out string? error)
    {
        direction = null;
        error = null;
        if (angle.ValueKind != JsonValueKind.Number || !angle.TryGetDouble(out var degrees) || !double.IsFinite(degrees))
            return Fail("Argument 'angle' must be a finite number of degrees.", out error);
        var radians = degrees * Math.PI / 180.0;
        direction = new Vector((int)Math.Round(Math.Cos(radians) * 1000), (int)Math.Round(Math.Sin(radians) * 1000));
        return true;
    }

    private static bool TryParseDelta(JsonElement element, out Angle? angleSpeed, out string? error)
    {
        angleSpeed = null;
        error = null;
        if (!TryGetInt32Value(element, out var delta))
            return Fail("Argument 'delta' must be a 32-bit integer.", out error);
        angleSpeed = new Angle(delta, 8);
        return true;
    }

    private static bool TryParseFraction(JsonElement args, out Angle? angleSpeed, out string? error)
    {
        angleSpeed = null;
        error = null;
        var hasNumerator = args.TryGetProperty("numerator", out var numerator);
        var hasDenominator = args.TryGetProperty("denominator", out var denominator);
        if (!hasNumerator && !hasDenominator)
            return true;
        if (!hasNumerator || !hasDenominator ||
            !TryGetInt32Value(numerator, out var numeratorValue) ||
            !TryGetInt32Value(denominator, out var denominatorValue) ||
            denominatorValue <= 0)
        {
            return Fail("Arguments 'numerator' and positive 'denominator' must both be provided as 32-bit integers.", out error);
        }
        angleSpeed = new Angle(numeratorValue, denominatorValue);
        return true;
    }

    private static bool TryParsePolarVector(JsonElement args, out Vector? vector, out string? error)
    {
        vector = null;
        error = null;
        var hasSpeed = args.TryGetProperty("speed", out var speedElement);
        var hasAngle = args.TryGetProperty("angle", out var angleElement);
        if (!hasSpeed || !hasAngle ||
            speedElement.ValueKind != JsonValueKind.Number || !speedElement.TryGetDouble(out var speed) || !double.IsFinite(speed) || speed < 0 ||
            angleElement.ValueKind != JsonValueKind.Number || !angleElement.TryGetDouble(out var degrees) || !double.IsFinite(degrees))
        {
            return Fail("Arguments 'speed' (non-negative number) and 'angle' (degrees) must both be finite numbers.", out error);
        }
        var radians = degrees * Math.PI / 180.0;
        var x = speed * Math.Cos(radians);
        var y = speed * Math.Sin(radians);
        if (!double.IsFinite(x) || !double.IsFinite(y) || x > int.MaxValue || x < int.MinValue || y > int.MaxValue || y < int.MinValue)
            return Fail("Polar velocity is outside the supported range.", out error);
        vector = new Vector((int)Math.Round(x), (int)Math.Round(y));
        return true;
    }

    private static bool TryParseOptionalVector(JsonElement args, string name, out Vector? vector, out string? error)
    {
        vector = null;
        error = null;
        if (args.TryGetProperty(name, out var element))
            return TryParseInt2Array(element, name, out vector, out error);
        return TryParseDxDy(args, out vector, out error);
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
            return Fail($"Argument '{name}' must be a 2-element integer array [x, y].", out error);
        if (!TryGetInt32Value(element[0], out var x) || !TryGetInt32Value(element[1], out var y))
            return Fail($"Argument '{name}' elements must be 32-bit integers.", out error);
        vector = new Vector(x, y);
        return true;
    }

    private static bool TryParseDxDy(JsonElement args, out Vector? vector, out string? error)
    {
        vector = null;
        error = null;
        var hasDx = args.TryGetProperty("dx", out var dxElement);
        var hasDy = args.TryGetProperty("dy", out var dyElement);
        if (!hasDx && !hasDy)
            return true;
        if (!hasDx || !hasDy || !TryGetInt32Value(dxElement, out var dx) || !TryGetInt32Value(dyElement, out var dy))
            return Fail("Arguments 'dx' and 'dy' must both be provided as 32-bit integers.", out error);
        vector = new Vector(dx, dy);
        return true;
    }
}
