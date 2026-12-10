using Microsoft.Extensions.Options;
using SpaceBattle.Server.Queues;

namespace SpaceBattle.Server.Configuration;

public sealed class ServerOptionsValidator : IValidateOptions<ServerOptions>
{
    public ValidateOptionsResult Validate(string? name, ServerOptions options)
    {
        var failures = new List<string>();

        if (options.Http is null)
        {
            failures.Add("Server:Http section is required.");
        }
        else
        {
            if (options.Http.Port is < 1 or > 65535)
                failures.Add($"Server:Http:Port must be between 1 and 65535, got {options.Http.Port}.");

            if (options.Http.MaxBodyBytes <= 0)
                failures.Add($"Server:Http:MaxBodyBytes must be positive, got {options.Http.MaxBodyBytes}.");

            if (options.Http.ReadTimeoutMilliseconds <= 0)
                failures.Add($"Server:Http:ReadTimeoutMilliseconds must be positive, got {options.Http.ReadTimeoutMilliseconds}.");

            if (options.Http.MaxConcurrentParsing <= 0)
                failures.Add($"Server:Http:MaxConcurrentParsing must be positive, got {options.Http.MaxConcurrentParsing}.");
        }

        if (options.Workers is null)
        {
            failures.Add("Server:Workers section is required.");
        }
        else
        {
            if (options.Workers.WorkerCount <= 0)
                failures.Add($"Server:Workers:WorkerCount must be positive, got {options.Workers.WorkerCount}.");

            if (options.Workers.ShutdownDrainTimeoutMilliseconds <= 0)
                failures.Add($"Server:Workers:ShutdownDrainTimeoutMilliseconds must be positive, got {options.Workers.ShutdownDrainTimeoutMilliseconds}.");
        }

        if (options.Queue is null)
        {
            failures.Add("Server:Queue section is required.");
        }
        else
        {
            if (options.Queue.CapacityPerWorker <= 0)
                failures.Add($"Server:Queue:CapacityPerWorker must be positive, got {options.Queue.CapacityPerWorker}.");

            if (!Enum.IsDefined(options.Queue.FullPolicy))
                failures.Add($"Server:Queue:FullPolicy value '{options.Queue.FullPolicy}' is not supported.");

            if (options.Queue.EnqueueTimeoutMilliseconds <= 0)
                failures.Add($"Server:Queue:EnqueueTimeoutMilliseconds must be positive, got {options.Queue.EnqueueTimeoutMilliseconds}.");
        }

        if (options.RateLimit is null)
        {
            failures.Add("Server:RateLimit section is required.");
        }
        else
        {
            if (!double.IsFinite(options.RateLimit.RefillPerSecond) || options.RateLimit.RefillPerSecond <= 0)
                failures.Add($"Server:RateLimit:RefillPerSecond must be a finite positive number, got {options.RateLimit.RefillPerSecond}.");

            if (!double.IsFinite(options.RateLimit.BurstCapacity) || options.RateLimit.BurstCapacity < 1.0)
                failures.Add($"Server:RateLimit:BurstCapacity must be finite and at least 1.0, got {options.RateLimit.BurstCapacity}.");

            if (options.RateLimit.MaxEntries <= 0)
                failures.Add($"Server:RateLimit:MaxEntries must be positive, got {options.RateLimit.MaxEntries}.");

            if (options.RateLimit.EntryTtlSeconds <= 0)
                failures.Add($"Server:RateLimit:EntryTtlSeconds must be positive, got {options.RateLimit.EntryTtlSeconds}.");
        }

        if (options.Routing is null)
        {
            failures.Add("Server:Routing section is required.");
        }
        else if (!string.Equals(options.Routing.Algorithm, "Hash", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"Server:Routing:Algorithm '{options.Routing.Algorithm}' is not supported. Supported values: Hash.");
        }

        if (options.StatusStore is null)
        {
            failures.Add("Server:StatusStore section is required.");
        }
        else if (options.StatusStore.MaxEntries <= 0)
        {
            failures.Add($"Server:StatusStore:MaxEntries must be positive, got {options.StatusStore.MaxEntries}.");
        }

        if (options.Simulation is null)
        {
            failures.Add("Server:Simulation section is required.");
        }
        else
        {
            if (options.Simulation.TickIntervalMilliseconds <= 0)
                failures.Add($"Server:Simulation:TickIntervalMilliseconds must be positive, got {options.Simulation.TickIntervalMilliseconds}.");

            if (options.Simulation.ArenaHalfWidth <= 0)
                failures.Add($"Server:Simulation:ArenaHalfWidth must be positive, got {options.Simulation.ArenaHalfWidth}.");

            if (options.Simulation.ArenaHalfHeight <= 0)
                failures.Add($"Server:Simulation:ArenaHalfHeight must be positive, got {options.Simulation.ArenaHalfHeight}.");

            if (options.Simulation.InitialShipHp <= 0)
                failures.Add($"Server:Simulation:InitialShipHp must be positive, got {options.Simulation.InitialShipHp}.");

            if (options.Simulation.ProjectileDamage <= 0)
                failures.Add($"Server:Simulation:ProjectileDamage must be positive, got {options.Simulation.ProjectileDamage}.");

            if (options.Simulation.ProjectileSpeed <= 0)
                failures.Add($"Server:Simulation:ProjectileSpeed must be positive, got {options.Simulation.ProjectileSpeed}.");

            if (options.Simulation.ProjectileTtlTicks <= 0)
                failures.Add($"Server:Simulation:ProjectileTtlTicks must be positive, got {options.Simulation.ProjectileTtlTicks}.");

            if (options.Simulation.FireCooldownTicks < 0)
                failures.Add($"Server:Simulation:FireCooldownTicks cannot be negative, got {options.Simulation.FireCooldownTicks}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
