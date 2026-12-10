using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Middleware;

public sealed class RequestStateMiddleware(RequestDelegate next) : ServerMiddlewareBase(next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        context.Items[typeof(RequestState)] = new RequestState();
        await Next(context);
    }
}
