using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Cluster;

public sealed class ClusterInternalMiddleware(
    RequestDelegate next,
    IOptions<ServerOptions> options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/internal"))
        {
            await next(context);
            return;
        }
        if (!options.Value.Cluster.Enabled)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (!string.Equals(context.Request.Headers["X-Cluster-Key"], options.Value.Cluster.SharedSecret, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new ErrorResponse("Forbidden"), context.RequestAborted);
            return;
        }
        await next(context);
    }
}
