namespace SpaceBattle.Server.Configuration;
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
    public SpaceBattle.Server.Cluster.ClusterOptions Cluster { get; set; } = new();
}
