using System.Threading.Channels;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

/// <summary>
/// Bounded partitioned command queue backed by one Channel&lt;QueuedCommand&gt; per worker.
/// Implements segregated interfaces for readiness checks, HTTP producers, background consumers
/// and admin-panel diagnostics.
/// </summary>
public sealed class PartitionedCommandQueue : ICommandEnqueuer, ICommandQueueConsumer, ICommandQueueDiagnostics
{
    private readonly Channel<QueuedCommand>[] _partitions;
    private readonly QueueFullPolicy _fullPolicy;
    private readonly TimeSpan _enqueueTimeout;
    private readonly long[] _enqueuedTotals;
    private readonly long[] _rejectedTotals;
    private readonly long[] _peakDepths;
    private readonly long[] _depths;
    private readonly ChannelReader<QueuedCommand>[] _readers;
    private int _completed;

    public PartitionedCommandQueue(IOptions<ServerOptions> options)
    {
        var serverOptions = options.Value;
        var workerCount = serverOptions.Workers.WorkerCount;
        var capacity = serverOptions.Queue.CapacityPerWorker;

        _fullPolicy = serverOptions.Queue.FullPolicy;
        _enqueueTimeout = TimeSpan.FromMilliseconds(serverOptions.Queue.EnqueueTimeoutMilliseconds);
        _partitions = new Channel<QueuedCommand>[workerCount];
        _enqueuedTotals = new long[workerCount];
        _rejectedTotals = new long[workerCount];
        _peakDepths = new long[workerCount];
        _depths = new long[workerCount];
        _readers = new ChannelReader<QueuedCommand>[workerCount];
        CapacityPerWorker = capacity;

        for (var i = 0; i < workerCount; i++)
        {
            _partitions[i] = Channel.CreateBounded<QueuedCommand>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
            _readers[i] = new DepthTrackingReader(_partitions[i].Reader, this, i);
        }
    }

    public int PartitionCount => _partitions.Length;

    public int CapacityPerWorker { get; }

    public bool IsAccepting => Volatile.Read(ref _completed) == 0;

    public IReadOnlyList<PartitionQueueStats> GetPartitionStats()
    {
        var stats = new PartitionQueueStats[_partitions.Length];
        for (var i = 0; i < _partitions.Length; i++)
        {
            stats[i] = new PartitionQueueStats(
                i,
                (int)Math.Max(0L, Volatile.Read(ref _depths[i])),
                CapacityPerWorker,
                Volatile.Read(ref _enqueuedTotals[i]),
                Volatile.Read(ref _rejectedTotals[i]),
                Volatile.Read(ref _peakDepths[i]));
        }

        return stats;
    }

    // High-water mark of the queue depth since server start. The admin panel polls once a second
    // and a fast worker drains the queue between polls, so the current depth alone reads 0/1024.
    // The depth is this queue's own counter ("written, not yet taken out"), not Channel.Reader.Count:
    // a command handed straight to a worker that already awaits ReadAsync never sits in the buffer.
    // A reader counts a command as taken before it touches the channel, and a writer counts it only
    // after the write has succeeded: the order can never come out wrong, and an attempt that was
    // rejected (full buffer, timeout, shutdown) is not counted at all.
    private void TrackEnqueued(int partition)
    {
        Interlocked.Increment(ref _enqueuedTotals[partition]);

        // May read 0 when the worker is already taking this command: the queue still held it.
        TrackPeak(partition, Math.Max(Interlocked.Increment(ref _depths[partition]), 1));
    }

    /// <summary>Called by a reader right before it takes a command out.</summary>
    private void TrackDequeued(int partition) => Interlocked.Decrement(ref _depths[partition]);

    /// <summary>Called when a reader that counted a command as taken found nothing to read.</summary>
    private void TrackTakeAbandoned(int partition) => Interlocked.Increment(ref _depths[partition]);

    private void TrackPeak(int partition, long depth)
    {
        long peak;
        do
        {
            peak = Volatile.Read(ref _peakDepths[partition]);
        }
        while (depth > peak && Interlocked.CompareExchange(ref _peakDepths[partition], depth, peak) != peak);
    }

    public ChannelReader<QueuedCommand> GetPartitionReader(int partition)
    {
        if ((uint)partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(partition));

        return _readers[partition];
    }

    public async ValueTask<QueueEnqueueOutcome> EnqueueAsync(QueuedCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if ((uint)command.Partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(command), $"Invalid partition {command.Partition}.");

        if (cancellationToken.IsCancellationRequested)
            return QueueEnqueueOutcome.ClientCancelled;

        if (!IsAccepting)
            return QueueEnqueueOutcome.ShuttingDown;

        var writer = _partitions[command.Partition].Writer;

        if (_fullPolicy == QueueFullPolicy.Reject)
        {
            if (writer.TryWrite(command))
            {
                TrackEnqueued(command.Partition);
                return QueueEnqueueOutcome.Enqueued;
            }

            Interlocked.Increment(ref _rejectedTotals[command.Partition]);
            return IsAccepting
                ? QueueEnqueueOutcome.QueueFull
                : QueueEnqueueOutcome.ShuttingDown;
        }

        if (writer.TryWrite(command))
        {
            TrackEnqueued(command.Partition);
            return QueueEnqueueOutcome.Enqueued;
        }

        if (!IsAccepting)
            return QueueEnqueueOutcome.ShuttingDown;

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(_enqueueTimeout);

        try
        {
            await writer.WriteAsync(command, waitCts.Token).ConfigureAwait(false);
            TrackEnqueued(command.Partition);
            return QueueEnqueueOutcome.Enqueued;
        }
        catch (ChannelClosedException)
        {
            return QueueEnqueueOutcome.ShuttingDown;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return QueueEnqueueOutcome.ClientCancelled;
        }
        catch (OperationCanceledException)
        {
            if (!IsAccepting)
                return QueueEnqueueOutcome.ShuttingDown;

            Interlocked.Increment(ref _rejectedTotals[command.Partition]);
            return QueueEnqueueOutcome.QueueFull;
        }
    }

    public void Complete()
    {
        if (Interlocked.Exchange(ref _completed, 1) == 1)
            return;

        foreach (var channel in _partitions)
        {
            channel.Writer.TryComplete();
        }
    }

    public IReadOnlyList<QueuedCommand> DrainRemaining()
    {
        var remaining = new List<QueuedCommand>();
        foreach (var reader in _readers)
        {
            while (reader.TryRead(out var cmd))
            {
                remaining.Add(cmd);
            }
        }

        return remaining;
    }

    /// <summary>
    /// Gives a worker the partition's channel while keeping the queue's depth in step: every
    /// command taken out through this reader is counted as dequeued. <see cref="ReadAllAsync"/>
    /// (used by the workers) is built on <see cref="WaitToReadAsync"/> and <see cref="TryRead"/>.
    /// </summary>
    private sealed class DepthTrackingReader(
        ChannelReader<QueuedCommand> inner,
        PartitionedCommandQueue owner,
        int partition) : ChannelReader<QueuedCommand>
    {
        public override int Count => inner.Count;

        public override Task Completion => inner.Completion;

        public override bool TryRead(out QueuedCommand item)
        {
            // Counted before the channel is touched: a writer blocked on a full buffer resumes inside
            // TryRead and must not see the command being taken as still waiting.
            owner.TrackDequeued(partition);
            if (inner.TryRead(out item))
            {
                return true;
            }

            owner.TrackTakeAbandoned(partition);
            return false;
        }

        public override async ValueTask<QueuedCommand> ReadAsync(CancellationToken cancellationToken = default)
        {
            owner.TrackDequeued(partition);
            try
            {
                return await inner.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                owner.TrackTakeAbandoned(partition);
                throw;
            }
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            inner.WaitToReadAsync(cancellationToken);
    }
}
