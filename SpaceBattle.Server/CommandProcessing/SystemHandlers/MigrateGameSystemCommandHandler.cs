using Microsoft.Extensions.Logging;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.CommandProcessing.SystemHandlers;

/// <summary>
/// Migration barrier. It is queued into the game's <em>old</em> partition after the game has
/// been frozen, so when a worker reaches it every command of that game queued earlier on that
/// partition has already been processed. The handler re-points the game's routing row and
/// unfreezes the game: the next command goes to the new partition and can never run concurrently
/// with anything left on the old one.
/// </summary>
public sealed class MigrateGameSystemCommandHandler(
    IRoutingTable routingTable,
    IGameMigrationJournal journal,
    TimeProvider timeProvider,
    ILogger<MigrateGameSystemCommandHandler>? logger = null) : ISystemCommandHandler
{
    /// <summary>
    /// A migration slower than this is logged as a warning: the game stayed frozen all that
    /// time and its commands were answered with 503.
    /// </summary>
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

            // Migration latency monitoring: from the request to the unfreezing of the game.
            var latency = completedAt - target.RequestedAt;
            if (logger is not null)
            {
                logger.Log(
                    latency > SlowMigrationThreshold ? LogLevel.Warning : LogLevel.Information,
                    "Game {GameId} migrated from worker #{From} to worker #{To} in {LatencyMs} ms",
                    session.GameId,
                    target.FromPartition,
                    target.ToPartition,
                    latency.TotalMilliseconds);
            }
        }
        catch
        {
            // Never leave the game frozen after a failed migration; whether or not the row was
            // already re-pointed, the game is consistent with "active" once unfrozen.
            session.AbortMigration();
            throw;
        }

        error = null;
        return true;
    }
}
