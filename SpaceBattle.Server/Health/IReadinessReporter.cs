namespace SpaceBattle.Server.Health;

public interface IReadinessReporter
{
    void MarkWorkersRunning();
    void MarkWorkersStopped();
}
