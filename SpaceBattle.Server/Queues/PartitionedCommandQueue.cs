using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

/// <summary>
/// Bounded partitioned command queue backed by one Channel&lt;QueuedCommand&gt; per worker.
/// Implements segregated interfaces for readiness checks, HTTP producers, background consumers
/// and admin-panel diagnostics.
///
/// Besides the global shutdown (Complete), a single partition can be stopped by an administrator
/// and started again: stopping completes that partition's channel (its worker drains what is left
/// and exits), starting gives it a fresh channel and wakes the worker loop.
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
    // Per-game depth of the command queue, updated on the same tracks as the partition depth.
    // Games of a stopped-tick session accumulate commands here — the admin "Состояние игр" table.
    private readonly ConcurrentDictionary<string, int> _gameDepths = new(StringComparer.Ordinal);
    private readonly ChannelReader<QueuedCommand>[] _readers;
    private readonly int[] _stopped;
    private readonly TaskCompletionSource[] _restartSignals;
    private int _completed;

    public PartitionedCommandQueue(IOptions<ServerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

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
        _stopped = new int[workerCount];
        _restartSignals = new TaskCompletionSource[workerCount];
        CapacityPerWorker = capacity;

        for (var i = 0; i < workerCount; i++)
        {
            _partitions[i] = CreatePartitionChannel(capacity);
            _readers[i] = new DepthTrackingReader(_partitions[i].Reader, this, i);
            _restartSignals[i] = NewSignal();
        }
    }

    public int PartitionCount => _partitions.Length;

    public int CapacityPerWorker { get; }

    public bool IsAccepting => Volatile.Read(ref _completed) == 0;

    public bool IsPartitionStopped(int partition) =>
        (uint)partition < (uint)_stopped.Length && Volatile.Read(ref _stopped[partition]) == 1;

    public int StoppedPartitionCount => _stopped.Count(IsPartitionStopped);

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
                Volatile.Read(ref _peakDepths[i]),
                IsPartitionStopped(i));
        }

        return stats;
    }

    public IReadOnlyDictionary<string, int> GetGameQueueDepths() =>
        new Dictionary<string, int>(
            from pair in _gameDepths
            where pair.Value > 0
            select KeyValuePair.Create(pair.Key, pair.Value),
            StringComparer.Ordinal);

    // High-water mark of the queue depth since server start. The admin panel polls once a second
    // and a fast worker drains the queue between polls, so the current depth alone reads 0/1024.
    // The depth is this queue's own counter ("written, not yet taken out"), not Channel.Reader.Count:
    // a command handed straight to a worker that already awaits ReadAsync never sits in the buffer.
    // A reader counts a command as taken before it touches the channel, and a writer counts it only
    // after the write has succeeded: the order can never come out wrong, and an attempt that was
    // rejected (full buffer, timeout, shutdown) is not counted at all.
    private void TrackEnqueued(int partition, string gameId)
    {
        Interlocked.Increment(ref _enqueuedTotals[partition]);
        _gameDepths.AddOrUpdate(gameId, 1, static (_, depth) => depth + 1);

        // May read 0 when the worker is already taking this command: the queue still held it.
        TrackPeak(partition, Math.Max(Interlocked.Increment(ref _depths[partition]), 1));
    }

    private void TrackGameDequeued(string gameId) =>
        _gameDepths.AddOrUpdate(gameId, 0, static (_, depth) => depth - 1);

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

    /// <summary>
    /// Stops one partition. Without <paramref name="force"/> it refuses while commands are still
    /// waiting in the buffer; with it, those commands are taken out and returned in
    /// <paramref name="abandoned"/> so the caller can cancel them. A command the worker is already
    /// executing is never touched: the worker finishes it before it leaves.
    /// </summary>
    public PartitionStopOutcome TryStopPartition(int partition, bool force, out IReadOnlyList<QueuedCommand> abandoned)
    {
        if ((uint)partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(partition));

        abandoned = [];
        if (Volatile.Read(ref _stopped[partition]) == 1)
            return PartitionStopOutcome.AlreadyStopped;

        // Refused before anything is touched: a command that slips in after this check is still
        // drained by the worker (a completed channel yields everything it already holds).
        if (!force && Volatile.Read(ref _depths[partition]) > 0)
            return PartitionStopOutcome.QueueNotEmpty;

        if (Interlocked.Exchange(ref _stopped[partition], 1) == 1)
            return PartitionStopOutcome.AlreadyStopped;

        // A fresh, uncompleted signal is installed before the channel is completed: the worker
        // reads it only after its loop has ended and waits on it until a later StartPartition.
        _restartSignals[partition] = NewSignal();
        _partitions[partition].Writer.TryComplete();

        if (!force)
            return PartitionStopOutcome.Stopped;

        var left = new List<QueuedCommand>();
        while (_readers[partition].TryRead(out var command))
        {
            // Drained through the tracking reader, so the partition depth is already in step;
            // the per-game depths follow it, leaving no phantom entries behind the cancellation.
            left.Add(command);
        }

        abandoned = left;
        return PartitionStopOutcome.Stopped;
    }

    /// <summary>Gives a stopped partition a new empty queue and wakes its worker. False when it runs.</summary>
    public bool TryStartPartition(int partition)
    {
        if ((uint)partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(partition));

        if (Interlocked.Exchange(ref _stopped[partition], 0) == 0)
            return false;

        _partitions[partition] = CreatePartitionChannel(CapacityPerWorker);
        _readers[partition] = new DepthTrackingReader(_partitions[partition].Reader, this, partition);
        Volatile.Read(ref _restartSignals[partition]).TrySetResult();
        return true;
    }

    /// <summary>Completes when the partition is (re)started; used by its worker loop between stop and start.</summary>
    public Task WaitForPartitionRestartAsync(int partition, CancellationToken cancellationToken = default) =>
        Volatile.Read(ref _restartSignals[partition]).Task.WaitAsync(cancellationToken);

    public async ValueTask<QueueEnqueueOutcome> EnqueueAsync(QueuedCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if ((uint)command.Partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(command), $"Invalid partition {command.Partition}.");

        if (cancellationToken.IsCancellationRequested)
            return QueueEnqueueOutcome.ClientCancelled;

        // A partition that is stopped and started again while a request is in flight leaves this
        // request holding a completed channel: one retry with the current channel is enough.
        var outcome = await TryEnqueueAsync(command, cancellationToken).ConfigureAwait(false);
        if (outcome == EnqueueAttempt.StaleChannel)
            outcome = await TryEnqueueAsync(command, cancellationToken).ConfigureAwait(false);

        return outcome switch
        {
            EnqueueAttempt.Enqueued => QueueEnqueueOutcome.Enqueued,
            EnqueueAttempt.PartitionStopped => QueueEnqueueOutcome.PartitionStopped,
            EnqueueAttempt.ShuttingDown => QueueEnqueueOutcome.ShuttingDown,
            EnqueueAttempt.ClientCancelled => QueueEnqueueOutcome.ClientCancelled,
            _ => QueueEnqueueOutcome.QueueFull
        };
    }

    private enum EnqueueAttempt
    {
        Enqueued,
        QueueFull,
        ShuttingDown,
        ClientCancelled,
        PartitionStopped,
        StaleChannel
    }

    private async ValueTask<EnqueueAttempt> TryEnqueueAsync(QueuedCommand command, CancellationToken cancellationToken)
    {
        var partition = command.Partition;
        if (!IsAccepting)
            return EnqueueAttempt.ShuttingDown;

        if (IsPartitionStopped(partition))
            return EnqueueAttempt.PartitionStopped;

        var writer = _partitions[partition].Writer;
        if (writer.TryWrite(command))
        {
            TrackEnqueued(partition, command.Envelope.GameId);
            return EnqueueAttempt.Enqueued;
        }

        if (IsPartitionStopped(partition))
            return EnqueueAttempt.PartitionStopped;

        // A completed channel of a partition that already runs again is the stale case, not a full buffer.
        if (_partitions[partition].Reader.Completion.IsCompleted)
            return EnqueueAttempt.StaleChannel;

        if (_fullPolicy == QueueFullPolicy.Reject)
        {
            Interlocked.Increment(ref _rejectedTotals[partition]);
            return IsAccepting ? EnqueueAttempt.QueueFull : EnqueueAttempt.ShuttingDown;
        }

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(_enqueueTimeout);

        try
        {
            await writer.WriteAsync(command, waitCts.Token).ConfigureAwait(false);
            TrackEnqueued(partition, command.Envelope.GameId);
            return EnqueueAttempt.Enqueued;
        }
        catch (ChannelClosedException)
        {
            if (IsPartitionStopped(partition))
                return EnqueueAttempt.PartitionStopped;

            return !IsAccepting ? EnqueueAttempt.ShuttingDown : EnqueueAttempt.StaleChannel;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return EnqueueAttempt.ClientCancelled;
        }
        catch (OperationCanceledException)
        {
            if (!IsAccepting)
                return EnqueueAttempt.ShuttingDown;

            Interlocked.Increment(ref _rejectedTotals[partition]);
            return EnqueueAttempt.QueueFull;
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

    private Channel<QueuedCommand> CreatePartitionChannel(int capacity) =>
        Channel.CreateBounded<QueuedCommand>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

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
            var taken = inner.TryRead(out var command);
            item = command!;

            if (!taken)
                owner.TrackTakeAbandoned(partition);
            else if (command is not null)
                owner.TrackGameDequeued(command.Envelope.GameId);

            return taken;
        }

        public override async ValueTask<QueuedCommand> ReadAsync(CancellationToken cancellationToken = default)
        {
            owner.TrackDequeued(partition);
            try
            {
                var command = await inner.ReadAsync(cancellationToken).ConfigureAwait(false);
                owner.TrackGameDequeued(command.Envelope.GameId);
                return command;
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
