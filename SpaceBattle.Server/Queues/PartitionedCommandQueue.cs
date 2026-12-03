using System.Threading.Channels;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Queues;

/// <summary>
/// Bounded partitioned command queue backed by one Channel&lt;QueuedCommand&gt; per worker.
/// Implements segregated interfaces for readiness checks, HTTP producers, and background consumers.
/// </summary>
public sealed class PartitionedCommandQueue : ICommandEnqueuer, ICommandQueueConsumer
{
    private readonly Channel<QueuedCommand>[] _partitions;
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
                return QueueEnqueueOutcome.Enqueued;

            return IsAccepting
                ? QueueEnqueueOutcome.QueueFull
                : QueueEnqueueOutcome.ShuttingDown;
        }

        if (writer.TryWrite(command))
            return QueueEnqueueOutcome.Enqueued;

        if (!IsAccepting)
            return QueueEnqueueOutcome.ShuttingDown;

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(_enqueueTimeout);

        try
        {
            await writer.WriteAsync(command, waitCts.Token).ConfigureAwait(false);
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
