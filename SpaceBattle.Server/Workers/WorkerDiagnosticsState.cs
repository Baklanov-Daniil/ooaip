namespace SpaceBattle.Server.Workers;

/// <summary>Per-partition worker statistics for the admin panel.</summary>
public sealed record PartitionWorkerStats(
    int Index,
    long ProcessedTotal,
    long FailedTotal,
    long BusyMilliseconds,
    DateTimeOffset? LastProcessedAt,
    double Utilization);

/// <summary>
/// Thread-safe collector of per-partition worker statistics, reported by
/// CommandWorkerService around every processed command.
/// </summary>
public interface IWorkerDiagnosticsReporter
{
    void Initialize(int partitionCount);

    void MarkWorkersStarted();

    void ReportProcessed(int partition, TimeSpan busyDuration, bool failed);
}

public interface IWorkerDiagnosticsReader
{
    bool WorkersRunning { get; }

    DateTimeOffset? StartedAt { get; }

    IReadOnlyList<PartitionWorkerStats> GetPartitionStats();
}

public sealed class WorkerDiagnosticsState(TimeProvider timeProvider) : IWorkerDiagnosticsReporter, IWorkerDiagnosticsReader
{
    private readonly Lock _lock = new();
    private long[] _processedTotals = [];
    private long[] _failedTotals = [];
    private long[] _busyMilliseconds = [];
    private DateTimeOffset?[] _lastProcessedAt = [];
    private int _partitionCount;
    private volatile bool _workersRunning;
    private DateTimeOffset? _startedAt;

    public bool WorkersRunning => _workersRunning;

    public DateTimeOffset? StartedAt => _startedAt;

    public void Initialize(int partitionCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitionCount);

        lock (_lock)
        {
            _partitionCount = partitionCount;
            _processedTotals = new long[partitionCount];
            _failedTotals = new long[partitionCount];
            _busyMilliseconds = new long[partitionCount];
            _lastProcessedAt = new DateTimeOffset?[partitionCount];
        }
    }

    public void MarkWorkersStarted()
    {
        _workersRunning = true;
        _startedAt = timeProvider.GetUtcNow();
    }

    public void ReportProcessed(int partition, TimeSpan busyDuration, bool failed)
    {
        if ((uint)partition >= (uint)_partitionCount)
            return;

        Interlocked.Increment(ref _processedTotals[partition]);
        Interlocked.Add(ref _busyMilliseconds[partition], (long)busyDuration.TotalMilliseconds);
        _lastProcessedAt[partition] = timeProvider.GetUtcNow();
        if (failed)
        {
            Interlocked.Increment(ref _failedTotals[partition]);
        }
    }

    public IReadOnlyList<PartitionWorkerStats> GetPartitionStats()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var uptimeMs = _startedAt is { } started ? Math.Max(1, (now - started).TotalMilliseconds) : 1;

            var stats = new PartitionWorkerStats[Math.Max(0, _partitionCount)];
            for (var i = 0; i < stats.Length; i++)
            {
                var busyMs = Volatile.Read(ref _busyMilliseconds[i]);
                stats[i] = new PartitionWorkerStats(
                    i,
                    Volatile.Read(ref _processedTotals[i]),
                    Volatile.Read(ref _failedTotals[i]),
                    busyMs,
                    _lastProcessedAt[i],
                    Math.Min(1.0, busyMs / uptimeMs));
            }

            return stats;
        }
    }
}
