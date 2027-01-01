namespace SpaceBattle.Server.Health;

public interface IReadinessReader
{
    bool WorkersRunning { get; }
}
