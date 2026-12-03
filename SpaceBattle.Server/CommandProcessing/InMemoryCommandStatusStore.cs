using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.CommandProcessing;

/// <summary>
/// Bounded in-memory store tracking command lifecycle states (Queued -> Running -> Succeeded/Failed/Cancelled).
/// Implements segregated read and write interfaces and uses FIFO eviction to prevent unbounded memory growth.
/// </summary>
public sealed class InMemoryCommandStatusStore : ICommandStatusReader, ICommandStatusWriter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CommandStatusRecord> _records = new(StringComparer.Ordinal);
    private readonly Queue<string> _insertionOrder = new();
    private readonly int _maxEntries;

    [ActivatorUtilitiesConstructor]
    public InMemoryCommandStatusStore(IOptions<ServerOptions> options)
        : this(options.Value.StatusStore.MaxEntries)
    {
    }

    public InMemoryCommandStatusStore(int maxEntries)
    {
        if (maxEntries <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "MaxEntries must be positive.");

        _maxEntries = maxEntries;
    }

    public void RegisterQueued(QueuedCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var record = new CommandStatusRecord(
            command.CommandId,
            command.Sequence,
            command.Envelope.GameId,
            command.Envelope.Username,
            command.Envelope.Command.Type,
            command.Partition,
            CommandExecutionStatus.Queued,
            Error: null,
            Result: null,
            EnqueuedAt: command.EnqueuedAt,
            CompletedAt: null);

        lock (_gate)
        {
            _records[command.CommandId] = record;
            _insertionOrder.Enqueue(command.CommandId);
            EvictIfNeeded();
        }
    }

    public void Remove(string commandId)
    {
        lock (_gate)
        {
            _records.Remove(commandId);
            TrimStaleHeads();
        }
    }

    public void MarkRunning(string commandId)
    {
        lock (_gate)
        {
            if (_records.TryGetValue(commandId, out var existing))
            {
                _records[commandId] = existing with { Status = CommandExecutionStatus.Running };
            }
        }
    }

    public void MarkSucceeded(string commandId, ShipStateSnapshot? snapshot, DateTimeOffset completedAt)
    {
        lock (_gate)
        {
            if (_records.TryGetValue(commandId, out var existing))
            {
                _records[commandId] = existing with
                {
                    Status = CommandExecutionStatus.Succeeded,
                    Result = snapshot,
                    Error = null,
                    CompletedAt = completedAt
                };
            }
        }
    }

    public void MarkFailed(string commandId, string errorMessage, DateTimeOffset completedAt)
    {
        lock (_gate)
        {
            if (_records.TryGetValue(commandId, out var existing))
            {
                _records[commandId] = existing with
                {
                    Status = CommandExecutionStatus.Failed,
                    Error = errorMessage,
                    CompletedAt = completedAt
                };
            }
        }
    }

    public void MarkCancelled(string commandId, string reason, DateTimeOffset completedAt)
    {
        lock (_gate)
        {
            if (_records.TryGetValue(commandId, out var existing))
            {
                _records[commandId] = existing with
                {
                    Status = CommandExecutionStatus.Cancelled,
                    Error = reason,
                    CompletedAt = completedAt
                };
            }
        }
    }

    public bool TryGet(string commandId, [NotNullWhen(true)] out CommandStatusRecord? record)
    {
        lock (_gate)
        {
            return _records.TryGetValue(commandId, out record);
        }
    }

    private void EvictIfNeeded()
    {
        TrimStaleHeads();

        while (_records.Count > _maxEntries && _insertionOrder.TryDequeue(out var oldestId))
        {
            _records.Remove(oldestId);
        }

        TrimStaleHeads();
    }

    private void TrimStaleHeads()
    {
        while (_insertionOrder.TryPeek(out var head) && !_records.ContainsKey(head))
        {
            _insertionOrder.Dequeue();
        }
    }
}
