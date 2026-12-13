using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Middleware;

/// <summary>
/// Step 6 of the command pipeline: finds the game by name or by key ("g.…") — one hash-table
/// probe, no string comparison — and rejects commands for a frozen (migrating) game, so that no
/// command can be queued behind the migration barrier on the old worker.
/// </summary>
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

        var state = State(context);
        if (!games.TryResolveGame(state.Envelope!.GameId, out var session))
        {
            logger.LogWarning("Rejected command for unknown game {GameId}", state.Envelope.GameId);
            await WriteErrorAsync(context, StatusCodes.Status404NotFound, "Game was not found");
            return;
        }

        state.Game = session;
        if (session.IsMigrating)
        {
            logger.LogWarning(
                "Rejected command for game {GameId}: it is migrating to worker #{Partition}",
                session.GameId,
                session.MigrationTarget?.ToPartition);
            await WriteErrorAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "Game is migrating to another worker",
                retryAfterSeconds: 1);
            return;
        }

        await Next(context);
    }
}
