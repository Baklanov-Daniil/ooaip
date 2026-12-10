using System.Text.Json;

namespace SpaceBattle.Server.Configuration;

/// <summary>
/// Strict parser for the rules .txt file uploaded at game creation. The file content must be a
/// JSON object; every section is optional but must be well-formed when present. Unknown
/// properties are rejected so typos cannot silently disable a rule.
/// </summary>
public static class GameRulesParser
{
    public static bool TryParse(string rulesText, out GameRules? rules, out string? error)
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
            return false;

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
                !tickElement.GetProperty("interval_ms").TryGetInt32(out var intervalMs) || intervalMs <= 0)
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
                !arenaElement.GetProperty("half_width").TryGetInt32(out var halfWidth) || halfWidth <= 0 ||
                !arenaElement.GetProperty("half_height").TryGetInt32(out var halfHeight) || halfHeight <= 0)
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
                !shipElement.GetProperty("initial_hp").TryGetInt32(out var initialHp) || initialHp <= 0 ||
                !shipElement.GetProperty("fire_cooldown_ticks").TryGetInt32(out var cooldown) || cooldown < 0)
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
                !projectileElement.GetProperty("speed").TryGetInt32(out var speed) || speed <= 0 ||
                !projectileElement.GetProperty("damage").TryGetInt32(out var damage) || damage <= 0 ||
                !projectileElement.GetProperty("ttl_ticks").TryGetInt32(out var ttl) || ttl <= 0)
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
                !fuelElement.GetProperty("initial").TryGetInt32(out var initial) || initial < 0 ||
                !fuelElement.GetProperty("burn_per_move").TryGetInt32(out var burn) || burn < 0)
            {
                error ??= "fuel.enabled must be a boolean; fuel.initial and fuel.burn_per_move must be non-negative 32-bit integers.";
                return false;
            }

            fuel = new FuelRules(fuelElement.GetProperty("enabled").GetBoolean(), initial, burn);
        }

        int? shipCollisionDamage = null;
        if (root.TryGetProperty("ship_collision_damage", out var collisionElement))
        {
            if (!collisionElement.TryGetInt32(out var collisionDamage) || collisionDamage < 0)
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
                if (obj.ValueKind != JsonValueKind.Object ||
                    !HasOnlyProperties(obj, out unknown, "initial_hp", "fuel") ||
                    !TryGetOptionalPositiveInt(obj, "initial_hp", out var objHp) ||
                    !TryGetOptionalPositiveInt(obj, "fuel", out var objFuel))
                {
                    error = $"objects.{property.Name} must be an object with optional positive 'initial_hp' and 'fuel'.";
                    return false;
                }

                parsedObjects[property.Name.Trim()] = new ShipObjectRules(objHp, objFuel);
            }

            objects = parsedObjects;
        }

        rules = new GameRules(tick, arena, ship, projectile, fuel, shipCollisionDamage, objects);
        return true;
    }

    private static JsonDocument? TryParseJson(string text, out string? error)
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

    private static bool TryGetOptionalPositiveInt(JsonElement element, string name, out int? value)
    {
        value = null;
        if (!element.TryGetProperty(name, out var property))
            return true;

        if (!property.TryGetInt32(out var parsed) || parsed <= 0)
            return false;

        value = parsed;
        return true;
    }
}
