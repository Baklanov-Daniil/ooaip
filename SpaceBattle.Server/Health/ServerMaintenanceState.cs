namespace SpaceBattle.Server.Health;

/// <summary>
/// Maintenance gate: while an administrator dump or restore runs, new player commands are
/// answered with 503 + Retry-After instead of being queued. The gate is temporary — unlike
/// queue.Complete() it is lifted as soon as the operation ends — and only one operation at a
/// time may hold it.
/// </summary>
public sealed class ServerMaintenanceState
{
    private string? _reason;
    private int _suspended;

    public bool IsSuspended => Volatile.Read(ref _suspended) == 1;

    /// <summary>What holds the gate ("dump" or "restore"); null when the server takes commands.</summary>
    public string? Reason => IsSuspended ? Volatile.Read(ref _reason) : null;

    /// <summary>Takes the gate; false when another operation already holds it.</summary>
    public bool TryEnter(string reason)
    {
        Volatile.Write(ref _reason, reason);
        return Interlocked.Exchange(ref _suspended, 1) == 0;
    }

    public void Exit()
    {
        Volatile.Write(ref _reason, null);
        Volatile.Write(ref _suspended, 0);
    }
}
