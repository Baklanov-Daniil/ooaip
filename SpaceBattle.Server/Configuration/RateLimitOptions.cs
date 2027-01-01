namespace SpaceBattle.Server.Configuration;

public sealed class RateLimitOptions
{
    public double RefillPerSecond { get; set; } = 2.0;
    public double BurstCapacity { get; set; } = 5.0;
    public int MaxEntries { get; set; } = 10000;
    public int EntryTtlSeconds { get; set; } = 3600;
}
