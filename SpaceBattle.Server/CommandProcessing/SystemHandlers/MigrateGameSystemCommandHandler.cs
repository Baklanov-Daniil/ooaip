using Microsoft.Extensions.Logging;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;
public sealed class MigrateGameSystemCommandHandler(
    IRoutingTable routingTable,
    IGameMigrationJournal journal,
    TimeProvider timeProvider,
    ILogger<MigrateGameSystemCommandHandler>? logger = null) : ISystemCommandHandler
{
    public static readonly TimeSpan SlowMigrationThreshold = TimeSpan.FromSeconds(1);

    public string CommandType => SystemCommandTypes.MigrateGame;
    public bool TryExecute(GameSession session, CommandPayload payload, out string? error)
    {
        var target = session.MigrationTarget;
        if (target is null)
        {
            error = "Game is not being migrated.";
            return false;
        }
        try
        {
            if (!routingTable.TryReassign(session.GameKey, target.ToPartition))
            {
                session.AbortMigration();
                error = $"Game '{session.GameId}' is not registered in the routing table; migration cancelled.";
                return false;
            }
            session.CompleteMigration();
            var completedAt = timeProvider.GetUtcNow();
            journal.Record(new GameMigrationRecord(
                session.GameId,
                target.FromPartition,

                target.ToPartition,

                target.RequestedAt,
                completedAt));
            var latency = completedAt - target.RequestedAt;
            if (logger is not null)
            {
                logger.Log(
                    LogLevelFor(latency),
                    "Game {GameId} migrated from worker #{From} to worker #{To} in {LatencyMs} ms",

                    session.GameId,
                    target.FromPartition,
                    target.ToPartition,
                    latency.TotalMilliseconds);
            }
        }
        catch
        {
            session.AbortMigration();

            throw;
        }
        error = null;
        return true;
    }
    private static LogLevel LogLevelFor(TimeSpan latency)
    {
        if (latency > SlowMigrationThreshold)
            return LogLevel.Warning;
        return LogLevel.Information;
    }
}
