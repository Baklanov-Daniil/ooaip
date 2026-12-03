using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Middleware;

public sealed class GameValidationMiddleware(
    RequestDelegate next,
    IGameAccessValidator games,
    ILogger<GameValidationMiddleware> logger) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPost(context))
        {
            await Next(context);
            return;
        }

        var envelope = State(context).Envelope!;
        if (!games.Exists(envelope.GameId))
        {
            logger.LogWarning("Rejected command for unknown game {GameId}", envelope.GameId);
            await WriteErrorAsync(context, StatusCodes.Status404NotFound, "Game was not found");
            return;
        }

        await Next(context);
    }
}
