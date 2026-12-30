using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;
public sealed class PartitionedCommandQueue : ICommandEnqueuer, ICommandQueueConsumer, ICommandQueueDiagnostics
{
    private readonly Channel<QueuedCommand>[] _partitions;
    private readonly QueueFullPolicy _fullPolicy;
    private readonly TimeSpan _enqueueTimeout;
    private readonly long[] _enqueuedTotals;
    private readonly long[] _rejectedTotals;
    private readonly long[] _peakDepths;
    private readonly long[] _depths;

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

    private void TrackEnqueued(int partition, string gameId)
    {
        Interlocked.Increment(ref _enqueuedTotals[partition]);
        _gameDepths.AddOrUpdate(gameId, 1, static (_, depth) => depth + 1);
        TrackPeak(partition, Math.Max(Interlocked.Increment(ref _depths[partition]), 1));
    }
    private void TrackGameDequeued(string gameId) =>
        _gameDepths.AddOrUpdate(gameId, 0, static (_, depth) => depth - 1);
    private void TrackDequeued(int partition) => Interlocked.Decrement(ref _depths[partition]);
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
    public PartitionStopOutcome TryStopPartition(int partition, bool force, out IReadOnlyList<QueuedCommand> abandoned)
    {
        if ((uint)partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(partition));
        abandoned = [];
        if (Volatile.Read(ref _stopped[partition]) == 1)
            return PartitionStopOutcome.AlreadyStopped;

        if (!force && Volatile.Read(ref _depths[partition]) > 0)
            return PartitionStopOutcome.QueueNotEmpty;
        if (Interlocked.Exchange(ref _stopped[partition], 1) == 1)
            return PartitionStopOutcome.AlreadyStopped;
        _restartSignals[partition] = NewSignal();
        _partitions[partition].Writer.TryComplete();
        abandoned = [];
        if (force)
            abandoned = DrainPartition(partition);
        return PartitionStopOutcome.Stopped;
    }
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
    public Task WaitForPartitionRestartAsync(int partition, CancellationToken cancellationToken = default) =>
        Volatile.Read(ref _restartSignals[partition]).Task.WaitAsync(cancellationToken);
    public async ValueTask<QueueEnqueueOutcome> EnqueueAsync(QueuedCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if ((uint)command.Partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(command), $"Invalid partition {command.Partition}.");
        if (cancellationToken.IsCancellationRequested)
            return QueueEnqueueOutcome.ClientCancelled;
        var outcome = await TryEnqueueAsync(command, cancellationToken).ConfigureAwait(false);
        if (outcome == EnqueueAttempt.StaleChannel)
            outcome = await TryEnqueueAsync(command, cancellationToken).ConfigureAwait(false);

        if (outcome == EnqueueAttempt.Enqueued)
            return QueueEnqueueOutcome.Enqueued;
        if (outcome == EnqueueAttempt.PartitionStopped)
            return QueueEnqueueOutcome.PartitionStopped;
        if (outcome == EnqueueAttempt.ShuttingDown)
            return QueueEnqueueOutcome.ShuttingDown;
        if (outcome == EnqueueAttempt.ClientCancelled)
            return QueueEnqueueOutcome.ClientCancelled;
        return QueueEnqueueOutcome.QueueFull;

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
        if (_partitions[partition].Reader.Completion.IsCompleted)
            return EnqueueAttempt.StaleChannel;

        if (_fullPolicy == QueueFullPolicy.Reject)
        {

            Interlocked.Increment(ref _rejectedTotals[partition]);
            if (IsAccepting)
            return EnqueueAttempt.QueueFull;
        return EnqueueAttempt.ShuttingDown;
        }
        return await EnqueueWithWaitAsync(command, writer, partition, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<EnqueueAttempt> EnqueueWithWaitAsync(
        QueuedCommand command,
        ChannelWriter<QueuedCommand> writer,
        int partition,
        CancellationToken cancellationToken)
    {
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
            return ClassifyClosedChannel(partition);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return EnqueueAttempt.ClientCancelled;
        }
        catch (OperationCanceledException)
        {
            return ClassifyTimeout(partition);
        }
    }

    private EnqueueAttempt ClassifyClosedChannel(int partition)
    {
        if (IsPartitionStopped(partition))
            return EnqueueAttempt.PartitionStopped;
        if (!IsAccepting)
            return EnqueueAttempt.ShuttingDown;
        return EnqueueAttempt.StaleChannel;
    }

    private EnqueueAttempt ClassifyTimeout(int partition)
    {
        if (!IsAccepting)
            return EnqueueAttempt.ShuttingDown;
        Interlocked.Increment(ref _rejectedTotals[partition]);
        return EnqueueAttempt.QueueFull;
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
    private List<QueuedCommand> DrainPartition(int partition)
    {
        var left = new List<QueuedCommand>();
        while (_readers[partition].TryRead(out var command))
            left.Add(command);
        return left;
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
    private sealed class DepthTrackingReader(
        ChannelReader<QueuedCommand> inner,

        PartitionedCommandQueue owner,
        int partition) : ChannelReader<QueuedCommand>

    {
        public override int Count => inner.Count;
        public override Task Completion => inner.Completion;
        public override bool TryRead(out QueuedCommand item)
        {
            owner.TrackDequeued(partition);
            var taken = inner.TryRead(out var command);
            item = command!;
            if (!taken)
                owner.TrackTakeAbandoned(partition);
            if (taken && command is not null)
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
