namespace SpaceBattle.Server.Configuration;

/// <summary>
/// Root server configuration loaded once at startup via ASP.NET Core Options pattern.
/// Configuration changes require a server restart because Kestrel listeners,
/// queue partitions, worker count, simulation parameters, and rate limiter settings are fixed at startup.
/// </summary>
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    public HttpServerOptions Http { get; set; } = new();
    public WorkerOptions Workers { get; set; } = new();
    public CommandQueueOptions Queue { get; set; } = new();
    public RateLimitOptions RateLimit { get; set; } = new();
    public RoutingOptions Routing { get; set; } = new();
    public CommandStatusStoreOptions StatusStore { get; set; } = new();
    public SimulationOptions Simulation { get; set; } = new();
}
