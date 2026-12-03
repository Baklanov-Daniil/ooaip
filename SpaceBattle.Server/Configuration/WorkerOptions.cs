namespace SpaceBattle.Server.Configuration;

public sealed class WorkerOptions
{
    public int WorkerCount { get; set; } = 8;
    public int ShutdownDrainTimeoutMilliseconds { get; set; } = 5000;
}
