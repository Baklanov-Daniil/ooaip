using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Middleware;

public sealed class RequestBodyMiddleware(
    RequestDelegate next,
    IOptions<ServerOptions> options,
    ILogger<RequestBodyMiddleware> logger) : ServerMiddlewareBase(next)
{
    private readonly int _maxBodyBytes = options.Value.Http.MaxBodyBytes;
    private readonly int _readTimeoutMs = options.Value.Http.ReadTimeoutMilliseconds;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsCommandPost(context))
        {
            await Next(context);
            return;
        }

        if (context.Request.ContentLength is long contentLength && contentLength > _maxBodyBytes)
        {
            logger.LogWarning(
                "Rejected {Method} {Path}: Content-Length {ContentLength} exceeds limit {MaxBodyBytes}",
                context.Request.Method,
                context.Request.Path,
                contentLength,
                _maxBodyBytes);
            await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "Request body is too large");
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeoutCts.CancelAfter(_readTimeoutMs);

        using var memoryStream = new MemoryStream();
        var buffer = new byte[Math.Min(4096, _maxBodyBytes + 1)];
        var total = 0;

        try
        {
            while (true)
            {
                var remainingToDetectOverflow = (_maxBodyBytes + 1) - total;
                if (remainingToDetectOverflow <= 0)
                    break;

                var toRead = Math.Min(buffer.Length, remainingToDetectOverflow);
                var read = await context.Request.Body.ReadAsync(buffer.AsMemory(0, toRead), timeoutCts.Token);
                if (read == 0)
                    break;

                total += read;
                if (total > _maxBodyBytes)
                {
                    logger.LogWarning(
                        "Rejected {Method} {Path}: streamed request body exceeded limit {MaxBodyBytes}",
                        context.Request.Method,
                        context.Request.Path,
                        _maxBodyBytes);
                    await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "Request body is too large");
                    return;
                }

                memoryStream.Write(buffer, 0, read);
            }
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(
                "Rejected {Method} {Path}: request body read timed out after {TimeoutMs} ms",
                context.Request.Method,
                context.Request.Path,
                _readTimeoutMs);
            await WriteErrorAsync(context, StatusCodes.Status408RequestTimeout, "Request body read timed out");
            return;
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation(
                "Request {Method} {Path} aborted by client while reading body",
                context.Request.Method,
                context.Request.Path);
            return;
        }

        State(context).Body = memoryStream.ToArray();
        await Next(context);
    }
}
