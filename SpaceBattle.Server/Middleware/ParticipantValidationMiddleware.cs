using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Middleware;

/// <summary>
/// Step 7 of the command pipeline: checks the sender against the game's participant table by
/// key hash (the username may be a name or a user key "u.…"). On success the envelope is rewritten
/// to the canonical game id and username, so everything downstream — rate-limit bucket, queue
/// entry, status record, logs — addresses the same entity whichever form the client used.
/// </summary>
public sealed class ParticipantValidationMiddleware(
    RequestDelegate next,
    ILogger<ParticipantValidationMiddleware> logger) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPost(context))
        {
            await Next(context);
            return;
        }

        var state = State(context);
        var envelope = state.Envelope!;
        var session = state.Game!;

        if (!session.TryResolveParticipant(envelope.Username, out var username))
        {
            logger.LogWarning(
                "Rejected command for game {GameId}: user {Username} is not a participant",
                envelope.GameId,
                envelope.Username);
            await WriteErrorAsync(context, StatusCodes.Status403Forbidden, "Sender is not a game participant");
            return;
        }

        state.Envelope = envelope with { GameId = session.GameId, Username = username };
        await Next(context);
    }
}
