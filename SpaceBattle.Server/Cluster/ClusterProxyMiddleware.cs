using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Middleware;

namespace SpaceBattle.Server.Cluster;

public sealed class ClusterProxyMiddleware(
    RequestDelegate next,
    IClusterProxy proxy,
    ILogger<ClusterProxyMiddleware> logger) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!proxy.Enabled || !IsCommandPost(context))
        {
            await Next(context);
            return;
        }
        var state = State(context);
        if (state.Envelope is null || proxy.IsLocal(state.Envelope.GameId))
        {
            await Next(context);
            return;
        }
        ClusterForwardResult? result;
        try
        {
            result = await proxy.ForwardCommandAsync(state.Body ?? [], context.RequestAborted);
        }
        catch (HttpRequestException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new ErrorResponse("Cluster peer is unavailable"), context.RequestAborted);
            return;
        }
        if (result is null)
        {
            await Next(context);
            return;
        }
        logger.LogInformation("Command for game {GameId} forwarded to cluster peer", state.Envelope.GameId);
        context.Response.StatusCode = result.StatusCode;
        if (result.ContentType is not null)
            context.Response.ContentType = result.ContentType;
        await context.Response.Body.WriteAsync(result.Body, context.RequestAborted);
    }
}
