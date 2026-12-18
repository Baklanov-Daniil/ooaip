using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Middleware;

public sealed class ParsingConcurrencyMiddleware(
    RequestDelegate next,
    IOptions<ServerOptions> options,
    ILogger<ParsingConcurrencyMiddleware> logger) : ServerMiddlewareBase(next)
{
    private readonly int _maxConcurrentParsing = options.Value.Http.MaxConcurrentParsing;
    private int _active;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPost(context))
        {
            await Next(context);
            return;
        }

        var count = Interlocked.Increment(ref _active);
        if (count > _maxConcurrentParsing)
        {
            Interlocked.Decrement(ref _active);
            context.Response.Headers.Connection = "close";
            logger.LogWarning(
                "Rejected {Method} {Path}: parsing concurrency limit ({Limit}) exhausted",
                context.Request.Method,
                context.Request.Path,
                _maxConcurrentParsing);
            await WriteErrorAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "Parsing capacity exhausted",
                retryAfterSeconds: 1);
            return;
        }

        try
        {
            await Next(context);
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }
}
