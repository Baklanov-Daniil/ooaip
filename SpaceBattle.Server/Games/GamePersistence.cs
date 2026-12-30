using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Workers;

namespace SpaceBattle.Server.Games;

public sealed class GamePersistence(
    IGameRegistry registry,
    IOptions<ServerOptions> options,
    ICommandQueueDiagnostics queue,
    IWorkerDiagnosticsReader workers,
    ServerMaintenanceState maintenance,
    ILogger<GamePersistence> logger)
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(10);
    private readonly SimulationOptions _simulation = options.Value.Simulation;

    public async Task<IReadOnlyList<GameDumpRecord>?> DumpAsync(CancellationToken cancellationToken)
    {
        if (!maintenance.TryEnter("dump"))
            return null;
        try
        {
            var waited = await WaitUntilWorkersIdleAsync(cancellationToken).ConfigureAwait(false);
            var sessions = registry.Sessions;
            var records = new List<GameDumpRecord>(sessions.Count);
            foreach (var session in sessions)
            {
                lock (session.ExecutionGate)
                    records.Add(session.BuildDumpRecord());
            }
            logger.LogInformation(
                "Dump taken: {GameCount} game(s), queue idle after {WaitedMs} ms",
                records.Count,
                waited);
            return records;
        }
        finally
        {
            maintenance.Exit();
        }
    }

    public RestoreOutcome Restore(IReadOnlyList<GameDumpRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var plans = new List<RestorePlan>();
        var skipped = 0;
        var rejections = new List<RestoreRejection>();
        foreach (var (index, record) in records.Index())
        {
            if (record is null)
            {
                rejections.Add(new RestoreRejection(index, "Record is null."));
                continue;
            }
            if (registry.Exists(record.GameId))
            {
                skipped++;
                continue;
            }
            if (!GameDumpReader.TryBuildPlan(record, _simulation, out var spec, out var state, out var error))
            {
                rejections.Add(new RestoreRejection(index, error));
                continue;
            }
            plans.Add(new RestorePlan(record.GameId, spec!, state!));
        }
        if (rejections.Count > 0)
        {
            logger.LogWarning("Restore rejected: {Count} invalid record(s)", rejections.Count);
            return new RestoreOutcome(RestoreStatus.Rejected, rejections, null);
        }
        if (!maintenance.TryEnter("restore"))
            return new RestoreOutcome(RestoreStatus.Busy, [], null);
        try
        {
            var restored = 0;
            foreach (var plan in plans)
            {
                if (registry.TryRegisterRestoredGame(plan.GameId, plan.Spec, plan.State))
                    restored++;
                else
                    skipped++;
            }
            logger.LogInformation(
                "Restored {Restored} game(s) from a dump, {Skipped} skipped as already existing",
                restored,
                skipped);
            return new RestoreOutcome(RestoreStatus.Restored, [], new RestoreCounts(restored, skipped));
        }
        finally
        {
            maintenance.Exit();
        }
    }

    public bool AreWorkersIdle()
    {
        var queued = queue.GetPartitionStats();
        return !queued.Any(partition => partition.Depth > 0) &&
               workers.GetPartitionStats().All(worker => queued[worker.Index].EnqueuedTotal == worker.ProcessedTotal);
    }

    private async Task<long> WaitUntilWorkersIdleAsync(CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        while (!AreWorkersIdle())
        {
            var elapsed = Environment.TickCount64 - started;
            if (elapsed >= (long)IdleTimeout.TotalMilliseconds)
            {
                logger.LogWarning(
                    "Queue still busy after {TimeoutMs} ms before a dump; each game is dumped under its own gate",
                    (long)IdleTimeout.TotalMilliseconds);
                return elapsed;
            }
            await Task.Delay(IdlePollInterval, cancellationToken).ConfigureAwait(false);
        }
        return Environment.TickCount64 - started;
    }

    private sealed record RestorePlan(string GameId, GameSessionSpec Spec, RestoredGameState State);
}
