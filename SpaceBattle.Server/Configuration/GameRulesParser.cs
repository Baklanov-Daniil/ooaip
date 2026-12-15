using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace SpaceBattle.Server.Configuration;

/// <summary>
/// Strict parser for the rules .txt file uploaded at game creation. The file content must be a
/// JSON object; every section is optional but must be well-formed when present. Unknown
/// properties are rejected so typos cannot silently disable a rule.
/// Per-ship objects accept optional 'initial_hp', 'fuel', 'spawn' ([x, y]) and 'angle' ("n/8").
/// </summary>
public static class GameRulesParser
{
    public static bool TryParse(string rulesText, [NotNullWhen(true)] out GameRules? rules, [NotNullWhen(false)] out string? error)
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
            // TryParseJson sets the error on every failure path; the assert keeps the compiler's
            // "error is not null when false" contract honest without changing behaviour.
            error ??= "Rules file is not valid JSON.";
            return false;
        }

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            error = "Rules must be a JSON object.";
            return false;
        }

        if (!HasOnlyProperties(root, out var unknown, "tick", "arena", "ship", "projectile", "fuel", "ship_collision_damage", "objects"))
        {
            error = $"Unknown rules property '{unknown}'.";
            return false;
        }

        TickRules? tick = null;
        if (root.TryGetProperty("tick", out var tickElement))
        {
            if (!RequireProperties(tickElement, "interval_ms") ||
                !TryGetInt32Value(tickElement.GetProperty("interval_ms"), out var intervalMs) || intervalMs <= 0)
            {
                error ??= "tick.interval_ms must be a positive 32-bit integer.";
                return false;
            }

            tick = new TickRules(intervalMs);
        }

        ArenaRules? arena = null;
        if (root.TryGetProperty("arena", out var arenaElement))
        {
            if (!RequireProperties(arenaElement, "half_width", "half_height") ||
                !TryGetInt32Value(arenaElement.GetProperty("half_width"), out var halfWidth) || halfWidth <= 0 ||
                !TryGetInt32Value(arenaElement.GetProperty("half_height"), out var halfHeight) || halfHeight <= 0)
            {
                error ??= "arena.half_width and arena.half_height must be positive 32-bit integers.";
                return false;
            }

            arena = new ArenaRules(halfWidth, halfHeight);
        }

        ShipRules? ship = null;
        if (root.TryGetProperty("ship", out var shipElement))
        {
            if (!RequireProperties(shipElement, "initial_hp", "fire_cooldown_ticks") ||
                !TryGetInt32Value(shipElement.GetProperty("initial_hp"), out var initialHp) || initialHp <= 0 ||
                !TryGetInt32Value(shipElement.GetProperty("fire_cooldown_ticks"), out var cooldown) || cooldown < 0)
            {
                error ??= "ship.initial_hp must be positive and ship.fire_cooldown_ticks must be a non-negative 32-bit integer.";
                return false;
            }

            ship = new ShipRules(initialHp, cooldown);
        }

        ProjectileRules? projectile = null;
        if (root.TryGetProperty("projectile", out var projectileElement))
        {
            if (!RequireProperties(projectileElement, "speed", "damage", "ttl_ticks") ||
                !TryGetInt32Value(projectileElement.GetProperty("speed"), out var speed) || speed <= 0 ||
                !TryGetInt32Value(projectileElement.GetProperty("damage"), out var damage) || damage <= 0 ||
                !TryGetInt32Value(projectileElement.GetProperty("ttl_ticks"), out var ttl) || ttl <= 0)
            {
                error ??= "projectile.speed, projectile.damage and projectile.ttl_ticks must be positive 32-bit integers.";
                return false;
            }

            projectile = new ProjectileRules(speed, damage, ttl);
        }

        FuelRules? fuel = null;
        if (root.TryGetProperty("fuel", out var fuelElement))
        {
            if (!RequireProperties(fuelElement, "enabled", "initial", "burn_per_move") ||
                fuelElement.GetProperty("enabled").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !TryGetInt32Value(fuelElement.GetProperty("initial"), out var initial) || initial < 0 ||
                !TryGetInt32Value(fuelElement.GetProperty("burn_per_move"), out var burn) || burn < 0)
            {
                error ??= "fuel.enabled must be a boolean; fuel.initial and fuel.burn_per_move must be non-negative 32-bit integers.";
                return false;
            }

            fuel = new FuelRules(fuelElement.GetProperty("enabled").GetBoolean(), initial, burn);
        }

        int? shipCollisionDamage = null;
        if (root.TryGetProperty("ship_collision_damage", out var collisionElement))
        {
            if (!TryGetInt32Value(collisionElement, out var collisionDamage) || collisionDamage < 0)
            {
                error = "ship_collision_damage must be a non-negative 32-bit integer.";
                return false;
            }

            shipCollisionDamage = collisionDamage;
        }

        IReadOnlyDictionary<string, ShipObjectRules>? objects = null;
        if (root.TryGetProperty("objects", out var objectsElement))
        {
            if (objectsElement.ValueKind != JsonValueKind.Object)
            {
                error = "objects must be a JSON object keyed by ship id.";
                return false;
            }

            var parsedObjects = new Dictionary<string, ShipObjectRules>(StringComparer.Ordinal);
            foreach (var property in objectsElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name))
                {
                    error = "objects keys must be non-empty ship ids.";
                    return false;
                }

                var obj = property.Value;
                if (obj.ValueKind != JsonValueKind.Object)
                {
                    error = $"objects.{property.Name} must be an object with optional positive 'initial_hp' and 'fuel'.";
                    return false;
                }

                if (!HasOnlyProperties(obj, out unknown, "initial_hp", "fuel", "spawn", "angle"))
                {
                    error = $"Unknown property '{unknown}' in objects.{property.Name}.";
                    return false;
                }

                if (!TryGetOptionalPositiveInt(obj, "initial_hp", out var objHp) ||
                    !TryGetOptionalPositiveInt(obj, "fuel", out var objFuel))
                {
                    error = $"objects.{property.Name} 'initial_hp' and 'fuel' must be positive 32-bit integers when present.";
                    return false;
                }

                if (!TryGetOptionalSpawn(obj, out var spawn, out error))
                {
                    error = $"objects.{property.Name} {error}";
                    return false;
                }

                if (!TryGetOptionalAngle(obj, out var angle, out error))
                {
                    error = $"objects.{property.Name} {error}";
                    return false;
                }

                parsedObjects[property.Name.Trim()] = new ShipObjectRules(
                    objHp,
                    objFuel,
                    spawn?.X,
                    spawn?.Y,
                    angle);
            }

            objects = parsedObjects;
        }

        rules = new GameRules(tick, arena, ship, projectile, fuel, shipCollisionDamage, objects);
        return true;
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

    private static bool HasOnlyProperties(JsonElement element, out string? firstUnknown, params string[] allowed)
    {
        firstUnknown = null;
        var allowedSet = new HashSet<string>(allowed, StringComparer.Ordinal);

        foreach (var property in element.EnumerateObject())
        {
            if (!allowedSet.Contains(property.Name))
            {
                firstUnknown = property.Name;
                return false;
            }
        }

        return true;
    }

    private static bool RequireProperties(JsonElement element, params string[] expected)
    {
        var expectedSet = new HashSet<string>(expected, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!expectedSet.Contains(property.Name))
                return false;
        }

        return expectedSet.IsSubsetOf(element.EnumerateObject().Select(p => p.Name));
    }


    /// <summary>
    /// Safe wrapper: JsonElement.TryGetInt32 throws InvalidOperationException when the element is
    /// not a JSON number (e.g. a string), so the kind must be checked first. An uploaded rules
    /// file must produce a validation error, never an unhandled exception.
    /// </summary>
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

    /// <summary>
    /// Optional per-ship start position <c>spawn</c>: [x, y], two 32-bit integers of either sign.
    /// Being inside the arena is checked later against the effective arena size.
    /// </summary>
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
            error = $"'spawn' must be an array of two 32-bit integers [x, y].";
            return false;
        }

        spawn = (x, y);
        return true;
    }

    /// <summary>
    /// Optional start heading <c>angle</c>: an exact fraction "a/b" (a full turn = 1, e.g. "1/2"
    /// is half a turn; the eight compass directions are "0/8".."7/8"). Stored unreduced is fine:
    /// the Angle itself normalizes through the GCD.
    /// </summary>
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

        error = $"'angle' must be a non-negative fraction \"a/b\" with a positive denominator b.";
        return false;
    }
}
