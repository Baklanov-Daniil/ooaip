namespace SpaceBattle.Server.Workers;
public sealed record PartitionWorkerStats(

    int Index,
    long ProcessedTotal,
    long FailedTotal,
    long BusyMilliseconds,
    DateTimeOffset? LastProcessedAt,
    double Utilization,
    double ThroughputPerSecond);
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

    private const int UtilizationWindowMs = 5000;
    private readonly Lock _lock = new();

    private long[] _processedTotals = [];
    private long[] _failedTotals = [];
    private long[] _busyMilliseconds = [];
    private DateTimeOffset?[] _lastProcessedAt = [];
    private Queue<long[]>[] _busyWindows = [];

    private long[] _busyWindowTotals = [];

    private Queue<long>[] _processedInWindow = [];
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
            var arrays = _busyWindows;
            Array.Resize(ref arrays, partitionCount);
            for (var i = 0; i < partitionCount; i++)
                arrays[i] ??= new Queue<long[]>();
            _busyWindows = arrays;
            var marks = _processedInWindow;

            Array.Resize(ref marks, partitionCount);

            for (var i = 0; i < partitionCount; i++)

                marks[i] ??= new Queue<long>();
            _processedInWindow = marks;
            _busyWindowTotals = new long[partitionCount];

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
        var nowMs = timeProvider.GetUtcNow().UtcDateTime.Ticks / TimeSpan.TicksPerMillisecond;
        var durationMs = Math.Max(0, (long)busyDuration.TotalMilliseconds);

        lock (_lock)
        {
            if ((uint)partition >= (uint)_busyWindows.Length)
                return;
            var queue = _busyWindows[partition];

            queue.Enqueue([nowMs - durationMs, nowMs]);
            _busyWindowTotals[partition] += durationMs;
            var marks = _processedInWindow[partition];
            marks.Enqueue(nowMs);
            while (queue.Count > 0 && queue.Peek()[1] < nowMs - UtilizationWindowMs)

            {
                var dropped = queue.Dequeue();
                _busyWindowTotals[partition] -= Math.Min(dropped[1] - dropped[0], Math.Max(0, dropped[1] - (nowMs - UtilizationWindowMs)));
            }
            while (marks.Count > 0 && marks.Peek() < nowMs - UtilizationWindowMs)
                marks.Dequeue();
        }

    }
    public IReadOnlyList<PartitionWorkerStats> GetPartitionStats()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var nowMs = now.UtcDateTime.Ticks / TimeSpan.TicksPerMillisecond;
            var stats = new PartitionWorkerStats[Math.Max(0, _partitionCount)];
            for (var i = 0; i < stats.Length; i++)
            {
                var windowMs = Math.Min(UtilizationWindowMs, _startedAt is { } started
                    ? Math.Max(1, nowMs - started.UtcDateTime.Ticks / TimeSpan.TicksPerMillisecond)
                    : UtilizationWindowMs);
                var busyInWindow = Math.Min(_busyWindowTotals[i], windowMs);
                var windowSeconds = Math.Max(0.001, windowMs / 1000.0);
                var throughput = 0.0;
            if (_processedInWindow.Length > i)
                throughput = _processedInWindow[i].Count / windowSeconds;
                stats[i] = new PartitionWorkerStats(
                    i,
                    Volatile.Read(ref _processedTotals[i]),
                    Volatile.Read(ref _failedTotals[i]),
                    Volatile.Read(ref _busyMilliseconds[i]),
                    _lastProcessedAt[i],
                    Math.Min(1.0, (double)busyInWindow / windowMs),
                    Math.Min(1000.0, throughput));
            }

            return stats;
        }
    }
}
