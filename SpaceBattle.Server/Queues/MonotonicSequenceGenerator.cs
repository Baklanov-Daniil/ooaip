namespace SpaceBattle.Server.Queues;

public sealed class MonotonicSequenceGenerator : ISequenceGenerator
{
    private long _sequence;

    public long Next() => Interlocked.Increment(ref _sequence);
}
