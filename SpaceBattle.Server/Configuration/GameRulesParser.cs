using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace SpaceBattle.Server.Configuration;

public static class GameRulesParser
{
    private static readonly string[] RootProperties =
    [
        "tick", "arena", "ship", "projectile", "fuel", "ship_collision_damage", "objects"
    ];

    public static bool TryParse(
        string rulesText,
        [NotNullWhen(true)] out GameRules? rules,
        [NotNullWhen(false)] out string? error)
    {
        rules = null;
        error = null;
        if (string.IsNullOrWhiteSpace(rulesText))
        {
            error = "Rules file is empty.";
            return false;
        }
        using var document = TryParseJson(rulesText, out error);
        if (document is null)
        {
            error ??= "Rules file is not valid JSON.";
            return false;
        }
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            error = "Rules must be a JSON object.";
            return false;
        }
        if (!HasOnlyProperties(root, out var unknown, RootProperties))
        {
            error = $"Unknown rules property '{unknown}'.";
            return false;
        }
        if (!TryReadSection(root, "tick", ReadTick, out TickRules? tick, out error) ||
            !TryReadSection(root, "arena", ReadArena, out ArenaRules? arena, out error) ||
            !TryReadSection(root, "ship", ReadShip, out ShipRules? ship, out error) ||
            !TryReadSection(root, "projectile", ReadProjectile, out ProjectileRules? projectile, out error) ||
            !TryReadSection(root, "fuel", ReadFuel, out FuelRules? fuel, out error) ||
            !TryReadSection(root, "ship_collision_damage", ReadCollisionDamage, out int? shipCollisionDamage, out error) ||
            !TryReadObjects(root, out IReadOnlyDictionary<string, ShipObjectRules>? objects, out error))
        {
            error ??= "Invalid rules file.";
            return false;
        }
        rules = new GameRules(tick, arena, ship, projectile, fuel, shipCollisionDamage, objects);
        return true;
    }

    private static bool TryReadSection<T>(
        JsonElement root,
        string name,
        Func<JsonElement, (T? Value, string? Error)> reader,
        out T? value,
        out string? error)
    {
        value = default;
        error = null;
        if (!root.TryGetProperty(name, out var element))
            return true;
        (value, error) = reader(element);
        return error is null;
    }

    private static (T? Value, string? Error) Result<T>(bool ok, T value, string error)
    {
        if (ok)
            return (value, null);
        return (default, error);
    }

    private static (TickRules?, string?) ReadTick(JsonElement element)
    {
        var intervalMs = 0;
        var ok = RequireProperties(element, "interval_ms") &&
            TryGetInt32Value(element.GetProperty("interval_ms"), out intervalMs) &&
            intervalMs > 0;
        return Result(ok, new TickRules(intervalMs), "tick.interval_ms must be a positive 32-bit integer.");
    }

    private static (ArenaRules?, string?) ReadArena(JsonElement element)
    {
        var halfWidth = 0;
        var halfHeight = 0;
        var ok = RequireProperties(element, "half_width", "half_height") &&
            TryGetInt32Value(element.GetProperty("half_width"), out halfWidth) && halfWidth > 0 &&
            TryGetInt32Value(element.GetProperty("half_height"), out halfHeight) && halfHeight > 0;
        return Result(ok, new ArenaRules(halfWidth, halfHeight), "arena.half_width and arena.half_height must be positive 32-bit integers.");
    }

    private static (ShipRules?, string?) ReadShip(JsonElement element)
    {
        var initialHp = 0;
        var cooldown = 0;
        var ok = RequireProperties(element, "initial_hp", "fire_cooldown_ticks") &&
            TryGetInt32Value(element.GetProperty("initial_hp"), out initialHp) && initialHp > 0 &&
            TryGetInt32Value(element.GetProperty("fire_cooldown_ticks"), out cooldown) && cooldown >= 0;
        return Result(ok, new ShipRules(initialHp, cooldown), "ship.initial_hp must be positive and ship.fire_cooldown_ticks must be a non-negative 32-bit integer.");
    }

    private static (ProjectileRules?, string?) ReadProjectile(JsonElement element)
    {
        var speed = 0;
        var damage = 0;
        var ttl = 0;
        var ok = RequireProperties(element, "speed", "damage", "ttl_ticks") &&
            TryGetInt32Value(element.GetProperty("speed"), out speed) && speed > 0 &&
            TryGetInt32Value(element.GetProperty("damage"), out damage) && damage > 0 &&
            TryGetInt32Value(element.GetProperty("ttl_ticks"), out ttl) && ttl > 0;
        return Result(ok, new ProjectileRules(speed, damage, ttl), "projectile.speed, projectile.damage and projectile.ttl_ticks must be positive 32-bit integers.");
    }

    private static (FuelRules?, string?) ReadFuel(JsonElement element)
    {
        var initial = 0;
        var burn = 0;
        var ok = RequireProperties(element, "enabled", "initial", "burn_per_move") &&
            element.GetProperty("enabled").ValueKind is (JsonValueKind.True or JsonValueKind.False) &&
            TryGetInt32Value(element.GetProperty("initial"), out initial) && initial >= 0 &&
            TryGetInt32Value(element.GetProperty("burn_per_move"), out burn) && burn >= 0;
        if (!ok)
            return (null, "fuel.enabled must be a boolean; fuel.initial and fuel.burn_per_move must be non-negative 32-bit integers.");
        return (new FuelRules(element.GetProperty("enabled").GetBoolean(), initial, burn), null);
    }

    private static (int?, string?) ReadCollisionDamage(JsonElement element)
    {
        var damage = 0;
        var ok = TryGetInt32Value(element, out damage) && damage >= 0;
        return Result(ok, damage, "ship_collision_damage must be a non-negative 32-bit integer.");
    }

    private static JsonDocument? TryParseJson(string text, [NotNullWhen(false)] out string? error)
    {
        try
        {
            error = null;
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            error = "Rules file is not valid JSON.";
            return null;
        }
    }

    private static bool TryReadObjects(
        JsonElement root,
        out IReadOnlyDictionary<string, ShipObjectRules>? objects,
        out string? error)
    {
        objects = null;
        error = null;
        if (!root.TryGetProperty("objects", out var element))
            return true;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "objects must be a JSON object keyed by ship id.";
            return false;
        }
        var parsed = new Dictionary<string, ShipObjectRules>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(property.Name))
            {
                error = "objects keys must be non-empty ship ids.";
                return false;
            }
            if (!TryReadObject(property.Value, property.Name, out var value, out error))
                return false;
            parsed[property.Name.Trim()] = value;
        }
        objects = parsed;
        return true;
    }

    private static bool TryReadObject(
        JsonElement obj,
        string propertyName,
        out ShipObjectRules value,
        out string? error)
    {
        value = null!;
        var isObject = obj.ValueKind == JsonValueKind.Object;
        string? unknown = null;
        int? initialHp = null;
        int? fuel = null;
        (int X, int Y)? spawn = null;
        (int Numerator, int Denominator)? angle = null;
        string? spawnError = null;
        string? angleError = null;
        var propertiesValid = isObject && HasOnlyProperties(obj, out unknown, "initial_hp", "fuel", "spawn", "angle");
        var valuesValid = propertiesValid &&
            TryGetOptionalPositiveInt(obj, "initial_hp", out initialHp) &&
            TryGetOptionalPositiveInt(obj, "fuel", out fuel);
        var spawnValid = valuesValid && TryGetOptionalSpawn(obj, out spawn, out spawnError);
        var angleValid = spawnValid && TryGetOptionalAngle(obj, out angle, out angleError);
        error = new[]
        {
            When(!isObject, $"objects.{propertyName} must be an object with optional positive 'initial_hp' and 'fuel'."),
            When(isObject && !propertiesValid, $"Unknown property '{unknown}' in objects.{propertyName}."),
            When(propertiesValid && !valuesValid, $"objects.{propertyName} 'initial_hp' and 'fuel' must be positive 32-bit integers when present."),
            When(valuesValid && !spawnValid, $"objects.{propertyName} {spawnError}"),
            When(spawnValid && !angleValid, $"objects.{propertyName} {angleError}")
        }.FirstOrDefault(item => item is not null);
        if (error is not null)
            return false;
        value = new ShipObjectRules(initialHp, fuel, spawn?.X, spawn?.Y, angle);
        return true;
    }

    private static string? When(bool condition, string message)
    {
        if (condition)
            return message;
        return null;
    }

    private static bool HasOnlyProperties(JsonElement element, out string? firstUnknown, params string[] allowed)
    {
        var allowedSet = allowed.ToHashSet(StringComparer.Ordinal);
        firstUnknown = element.EnumerateObject()
            .Select(property => property.Name)
            .FirstOrDefault(name => !allowedSet.Contains(name));
        return firstUnknown is null;
    }

    private static bool RequireProperties(JsonElement element, params string[] expected) =>
        element.EnumerateObject()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal)
            .SetEquals(expected);

    private static bool TryGetInt32Value(JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }

    private static bool TryGetOptionalPositiveInt(JsonElement element, string name, out int? value)
    {
        value = null;
        if (!element.TryGetProperty(name, out var property))
            return true;
        if (!TryGetInt32Value(property, out var parsed) || parsed <= 0)
            return false;
        value = parsed;
        return true;
    }

    private static bool TryGetOptionalSpawn(JsonElement obj, out (int X, int Y)? spawn, out string? error)
    {
        spawn = null;
        error = null;
        if (!obj.TryGetProperty("spawn", out var property))
            return true;
        if (property.ValueKind != JsonValueKind.Array ||
            property.GetArrayLength() != 2 ||
            !TryGetInt32Value(property[0], out var x) ||
            !TryGetInt32Value(property[1], out var y))
        {
            error = "'spawn' must be an array of two 32-bit integers [x, y].";
            return false;
        }
        spawn = (x, y);
        return true;
    }

    private static bool TryGetOptionalAngle(JsonElement obj, out (int Numerator, int Denominator)? angle, out string? error)
    {
        angle = null;
        error = null;
        if (!obj.TryGetProperty("angle", out var property))
            return true;
        if (property.ValueKind == JsonValueKind.String &&
            property.GetString()!.Trim().Split('/', StringSplitOptions.TrimEntries) is [var numeratorText, var denominatorText] &&
            int.TryParse(numeratorText, NumberStyles.None, CultureInfo.InvariantCulture, out var numerator) &&
            int.TryParse(denominatorText, NumberStyles.None, CultureInfo.InvariantCulture, out var denominator) &&
            numerator >= 0 && denominator > 0)
        {
            angle = (numerator, denominator);
            return true;
        }
        error = "'angle' must be a non-negative fraction \"a/b\" with a positive denominator b.";
        return false;
    }
}
