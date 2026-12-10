using System.Text.Json;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Middleware;

public sealed class StrictJsonMiddleware(
    RequestDelegate next,
    ILogger<StrictJsonMiddleware> logger) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPost(context))
        {
            await Next(context);
            return;
        }

        try
        {
            var body = State(context).Body;
            if (body is null || body.Length == 0)
                throw new JsonException("Empty request body.");

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            RequireObject(root, "request");
            RequireExactProperties(root, "username", "game_id", "command");

            var usernameElement = root.GetProperty("username");
            var gameIdElement = root.GetProperty("game_id");
            if (usernameElement.ValueKind != JsonValueKind.String || gameIdElement.ValueKind != JsonValueKind.String)
                throw new JsonException("username and game_id must be strings.");

            var username = usernameElement.GetString();
            var gameId = gameIdElement.GetString();

            var commandElement = root.GetProperty("command");
            RequireObject(commandElement, "command");
            RequireExactProperties(commandElement, "type", "args");

            var typeElement = commandElement.GetProperty("type");
            var argsElement = commandElement.GetProperty("args");
            if (typeElement.ValueKind != JsonValueKind.String)
                throw new JsonException("command.type must be a string.");

            RequireObject(argsElement, "args");

            var commandType = typeElement.GetString();
            if (string.IsNullOrWhiteSpace(username) ||
                string.IsNullOrWhiteSpace(gameId) ||
                string.IsNullOrWhiteSpace(commandType))
            {
                throw new JsonException("Required string fields must be non-empty.");
            }

            // Clone args so the JsonElement remains valid after JsonDocument is disposed.
            var envelope = new CommandEnvelope(
                username,
                gameId,
                new CommandPayload(commandType, argsElement.Clone()));

            State(context).Envelope = envelope;
        }
        catch (JsonException)
        {
            logger.LogWarning("Rejected {Method} {Path}: invalid strict JSON command", context.Request.Method, context.Request.Path);
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Invalid strict JSON command");
            return;
        }

        await Next(context);
    }

    private static void RequireObject(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new JsonException($"{name} must be a JSON object.");
    }

    private static void RequireExactProperties(JsonElement element, params string[] expectedNames)
    {
        var expected = new HashSet<string>(expectedNames, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in element.EnumerateObject())
        {
            if (!expected.Contains(property.Name) || !seen.Add(property.Name))
                throw new JsonException($"Unexpected or duplicate property '{property.Name}'.");
        }

        if (seen.Count != expected.Count)
            throw new JsonException("Missing required property.");
    }
}
