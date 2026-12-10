using System.Threading.Channels;
using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

/// <summary>
/// Bounded partitioned command queue backed by one Channel&lt;QueuedCommand&gt; per worker.
/// Implements segregated interfaces for readiness checks, HTTP producers, and background consumers.
/// </summary>
public sealed class PartitionedCommandQueue : ICommandEnqueuer, ICommandQueueConsumer, IQueueDiagnostics
{
    private readonly Channel<QueuedCommand>[] _partitions;
    private readonly ConcurrentDictionary<(int Partition, string GameId), int> _pendingByGame = new();
    private readonly long[] _enqueuedByPartition;
    private readonly long[] _dequeuedByPartition;
    private readonly QueueFullPolicy _fullPolicy;
    private readonly TimeSpan _enqueueTimeout;
    private int _completed;

    public PartitionedCommandQueue(IOptions<ServerOptions> options)
    {
        var serverOptions = options.Value;
        var workerCount = serverOptions.Workers.WorkerCount;
        var capacity = serverOptions.Queue.CapacityPerWorker;

        _fullPolicy = serverOptions.Queue.FullPolicy;
        _enqueueTimeout = TimeSpan.FromMilliseconds(serverOptions.Queue.EnqueueTimeoutMilliseconds);
        _partitions = new Channel<QueuedCommand>[workerCount];
        _enqueuedByPartition = new long[workerCount];
        _dequeuedByPartition = new long[workerCount];

        for (var i = 0; i < workerCount; i++)
        {
            _partitions[i] = Channel.CreateBounded<QueuedCommand>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        }
    }

    public int PartitionCount => _partitions.Length;

    public IReadOnlyList<QueuePartitionDiagnostics> GetDiagnostics()
    {
        var result = new QueuePartitionDiagnostics[PartitionCount];
        for (var partition = 0; partition < PartitionCount; partition++)
        {
            result[partition] = new QueuePartitionDiagnostics(
                partition,
                Math.Max(0, Volatile.Read(ref _enqueuedByPartition[partition]) - Volatile.Read(ref _dequeuedByPartition[partition])),
                _partitions[partition].Reader.CanCount ? _partitions[partition].Reader.Count : null,
                _pendingByGame
                    .Where(pair => pair.Key.Partition == partition && pair.Value > 0)
                    .Select(pair => new QueueGameDiagnostics(pair.Key.GameId, pair.Value))
                    .ToArray());
        }

        return result;
    }

    public void MarkDequeued(QueuedCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        Interlocked.Increment(ref _dequeuedByPartition[command.Partition]);
        _pendingByGame.AddOrUpdate((command.Partition, command.Envelope.GameId), 0, static (_, count) => Math.Max(0, count - 1));
    }

    public bool IsAccepting => Volatile.Read(ref _completed) == 0;

    public ChannelReader<QueuedCommand> GetPartitionReader(int partition)
    {
        if ((uint)partition >= (uint)_partitions.Length)
            throw new ArgumentOutOfRangeException(nameof(partition));

        return _partitions[partition].Reader;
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
                TrackEnqueued(command);
                return QueueEnqueueOutcome.Enqueued;
            }

            return IsAccepting
                ? QueueEnqueueOutcome.QueueFull
                : QueueEnqueueOutcome.ShuttingDown;
        }

        if (writer.TryWrite(command))
        {
            TrackEnqueued(command);
            return QueueEnqueueOutcome.Enqueued;
        }

        if (!IsAccepting)
            return QueueEnqueueOutcome.ShuttingDown;

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(_enqueueTimeout);

        try
        {
            await writer.WriteAsync(command, waitCts.Token).ConfigureAwait(false);
            TrackEnqueued(command);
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
            return IsAccepting
                ? QueueEnqueueOutcome.QueueFull
                : QueueEnqueueOutcome.ShuttingDown;
        }
    }

    private void TrackEnqueued(QueuedCommand command)
    {
        Interlocked.Increment(ref _enqueuedByPartition[command.Partition]);
        _pendingByGame.AddOrUpdate((command.Partition, command.Envelope.GameId), 1, static (_, count) => count + 1);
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
        foreach (var channel in _partitions)
        {
            while (channel.Reader.TryRead(out var cmd))
            {
                remaining.Add(cmd);
            }
        }

        return remaining;
    }
}
