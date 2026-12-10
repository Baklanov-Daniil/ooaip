namespace SpaceBattle.Server.Health;

public sealed class ServerReadinessState : IReadinessReader, IReadinessReporter
{
    private int _workersRunning;

    public bool WorkersRunning => Volatile.Read(ref _workersRunning) == 1;

    public void MarkWorkersRunning() => Volatile.Write(ref _workersRunning, 1);

    public void MarkWorkersStopped() => Volatile.Write(ref _workersRunning, 0);
}
