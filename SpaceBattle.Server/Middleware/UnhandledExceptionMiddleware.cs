using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Middleware;

public sealed class UnhandledExceptionMiddleware(
    RequestDelegate next,
    ILogger<UnhandledExceptionMiddleware> logger) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await Next(context);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            logger.LogWarning(
                "Request {Method} {Path} rejected by HTTP server: payload exceeded maximum body size",
                context.Request.Method,
                context.Request.Path);
            await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "Request body is too large");
        }
        catch (BadHttpRequestException ex)
        {
            // A body that cannot be read as JSON (e.g. a string where a number is expected)
            // is a client error, not a server failure.
            logger.LogWarning(
                "Request {Method} {Path} rejected: unreadable request body ({Message})",
                context.Request.Method,
                context.Request.Path,
                ex.Message);
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Invalid request body");
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation(
                "Request {Method} {Path} was cancelled by client (traceId={TraceId})",
                context.Request.Method,
                context.Request.Path,
                context.TraceIdentifier);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Unhandled exception while processing {Method} {Path} (traceId={TraceId})",
                context.Request.Method,
                context.Request.Path,
                context.TraceIdentifier);

            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(
                    new ErrorResponse("Internal server error"),
                    CancellationToken.None);
            }
        }
    }
}
