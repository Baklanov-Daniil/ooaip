using System.Globalization;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Middleware;

public abstract class ServerMiddlewareBase(RequestDelegate next)
{
    protected static readonly PathString CommandPath = new("/command");

    protected readonly RequestDelegate Next = next;

    protected static bool IsCommandPath(HttpContext context) =>
        context.Request.Path == CommandPath;

    protected static bool IsCommandPost(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method) && context.Request.Path == CommandPath;

    protected static RequestState State(HttpContext context) =>
        context.Items.TryGetValue(typeof(RequestState), out var value) && value is RequestState state
            ? state
            : throw new InvalidOperationException("Request state was not initialized.");

    protected static Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string message,
        int? retryAfterSeconds = null)
    {
        if (context.Response.HasStarted)
            return Task.CompletedTask;

        context.Response.StatusCode = statusCode;
        if (retryAfterSeconds.HasValue)
        {
            context.Response.Headers.RetryAfter = retryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
        }

        return context.Response.WriteAsJsonAsync(new ErrorResponse(message), context.RequestAborted);
    }
}
