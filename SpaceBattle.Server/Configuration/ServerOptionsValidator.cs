using Microsoft.Extensions.Options;
using SpaceBattle.Server.Queues;

namespace SpaceBattle.Server.Configuration;

public sealed class ServerOptionsValidator : IValidateOptions<ServerOptions>
{
    private static readonly Func<ServerOptions, IEnumerable<string>>[] Rules =
    [
        options => Required(options.Http, "Server:Http", http =>
            Range(http.Port, "Server:Http:Port", 1, 65535)
                .Concat(Positive(http.MaxBodyBytes, "Server:Http:MaxBodyBytes"))
                .Concat(Positive(http.ReadTimeoutMilliseconds, "Server:Http:ReadTimeoutMilliseconds"))
                .Concat(Positive(http.MaxConcurrentParsing, "Server:Http:MaxConcurrentParsing"))),
        options => Required(options.Workers, "Server:Workers", workers =>
            Positive(workers.WorkerCount, "Server:Workers:WorkerCount")
                .Concat(Positive(workers.ShutdownDrainTimeoutMilliseconds, "Server:Workers:ShutdownDrainTimeoutMilliseconds"))),
        options => Required(options.Queue, "Server:Queue", queue =>
            Positive(queue.CapacityPerWorker, "Server:Queue:CapacityPerWorker")
                .Concat(Supported(queue.FullPolicy, "Server:Queue:FullPolicy"))
                .Concat(Positive(queue.EnqueueTimeoutMilliseconds, "Server:Queue:EnqueueTimeoutMilliseconds"))),
        options => Required(options.RateLimit, "Server:RateLimit", rate =>
            FinitePositive(rate.RefillPerSecond, "Server:RateLimit:RefillPerSecond")
                .Concat(FiniteAtLeast(rate.BurstCapacity, "Server:RateLimit:BurstCapacity", 1.0, "finite and at least 1.0"))
                .Concat(Positive(rate.MaxEntries, "Server:RateLimit:MaxEntries"))
                .Concat(Positive(rate.EntryTtlSeconds, "Server:RateLimit:EntryTtlSeconds"))),
        options => Required(options.Routing, "Server:Routing", routing =>
            Equal(routing.Algorithm, "Server:Routing:Algorithm", "Hash")),
        options => Required(options.StatusStore, "Server:StatusStore", store =>
            Positive(store.MaxEntries, "Server:StatusStore:MaxEntries")),
        options => Required(options.Simulation, "Server:Simulation", simulation =>
            Positive(simulation.TickIntervalMilliseconds, "Server:Simulation:TickIntervalMilliseconds")
                .Concat(Positive(simulation.ArenaHalfWidth, "Server:Simulation:ArenaHalfWidth"))
                .Concat(Positive(simulation.ArenaHalfHeight, "Server:Simulation:ArenaHalfHeight"))
                .Concat(Positive(simulation.InitialShipHp, "Server:Simulation:InitialShipHp"))
                .Concat(Positive(simulation.ProjectileDamage, "Server:Simulation:ProjectileDamage"))
                .Concat(Positive(simulation.ProjectileSpeed, "Server:Simulation:ProjectileSpeed"))
                .Concat(Positive(simulation.ProjectileTtlTicks, "Server:Simulation:ProjectileTtlTicks"))
                .Concat(NonNegative(simulation.FireCooldownTicks, "Server:Simulation:FireCooldownTicks")))
    ];

    public ValidateOptionsResult Validate(string? name, ServerOptions options)
    {
        var failures = Rules.SelectMany(rule => rule(options)).ToArray();
        if (failures.Length == 0)
            return ValidateOptionsResult.Success;
        return ValidateOptionsResult.Fail(failures);
    }

    private static IEnumerable<string> Required<T>(
        T? section,
        string name,
        Func<T, IEnumerable<string>> validate) where T : class
    {
        if (section is null)
            return [$"{name} section is required."];
        return validate(section);
    }

    private static IEnumerable<string> Positive(int value, string name)
    {
        if (value > 0)
            return [];
        return [$"{name} must be positive, got {value}."];
    }

    private static IEnumerable<string> NonNegative(int value, string name)
    {
        if (value >= 0)
            return [];
        return [$"{name} cannot be negative, got {value}."];
    }

    private static IEnumerable<string> Range(int value, string name, int min, int max)
    {
        if (value >= min && value <= max)
            return [];
        return [$"{name} must be between {min} and {max}, got {value}."];
    }

    private static IEnumerable<string> FiniteAtLeast(double value, string name, double min, string expectation)
    {
        if (double.IsFinite(value) && value >= min)
            return [];
        return [$"{name} must be {expectation}, got {value}."];
    }

    private static IEnumerable<string> FinitePositive(double value, string name)
    {
        if (double.IsFinite(value) && value > 0)
            return [];
        return [$"{name} must be a finite positive number, got {value}."];
    }

    private static IEnumerable<string> Supported<TEnum>(TEnum value, string name) where TEnum : struct, Enum
    {
        if (Enum.IsDefined(value))
            return [];
        return [$"{name} value '{value}' is not supported."];
    }

    private static IEnumerable<string> Equal(string? value, string name, string expected)
    {
        if (string.Equals(value, expected, StringComparison.OrdinalIgnoreCase))
            return [];
        return [$"{name} '{value}' is not supported. Supported values: {expected}."];
    }
}
