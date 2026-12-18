using SpaceBattle.Server.RateLimiting;

namespace SpaceBattle.Server.Middleware;

public sealed class RateLimitMiddleware(
    RequestDelegate next,
    IRateLimiter limiter,
    ILogger<RateLimitMiddleware> logger) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPost(context))
        {
            await Next(context);
            return;
        }

        var envelope = State(context).Envelope!;
        var decision = limiter.TryAcquire(envelope.Username, limiter.TimeProvider.GetTimestamp());
        if (!decision.Allowed)
        {
            var retryAfter = Math.Max(1, (int)Math.Ceiling(decision.RetryAfter.TotalSeconds));
            logger.LogWarning(
                "Rate limit exceeded for user {Username} on game {GameId}; retry after {RetryAfterSeconds}s",
                envelope.Username,
                envelope.GameId,
                retryAfter);
            await WriteErrorAsync(context, StatusCodes.Status429TooManyRequests, "Rate limit exceeded", retryAfter);
            return;
        }

        await Next(context);
    }
}
