namespace SpaceBattle.Server.RateLimiting;

public interface IRateLimiter
{
    TimeProvider TimeProvider { get; }
    RateLimitDecision TryAcquire(string username, long now);
}
