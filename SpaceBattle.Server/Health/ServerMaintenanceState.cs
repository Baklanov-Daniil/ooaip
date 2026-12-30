namespace SpaceBattle.Server.Health;
public sealed class ServerMaintenanceState
{
    private string? _reason;
    private int _suspended;
    public bool IsSuspended => Volatile.Read(ref _suspended) == 1;
    public string? Reason
    {
        get
        {
            if (IsSuspended)
                return Volatile.Read(ref _reason);
            return null;
        }
    }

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
