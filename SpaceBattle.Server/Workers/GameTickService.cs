using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Workers;

/// <summary>
/// Background hosted service driving synchronized simulation ticks for games with AutoTickEnabled.
/// Ticks are enqueued into the same partitioned command queue as player commands so simultaneous
/// player intents and world physics execute atomically without locks on GameSession.
/// Each game runs on its own interval (from its rules; the global default when no rules file
/// was uploaded), so a single timer loop dispatches only the games whose deadline has passed.
/// </summary>
public sealed class GameTickService(
    IAutoTickGameProvider autoTickGames,
    ISystemCommandDispatcher dispatcher,
    ILogger<GameTickService> logger) : BackgroundService
{
    private const int MinIntervalMs = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("GameTickService started");
        var nextDueAt = new Dictionary<string, long>(StringComparer.Ordinal);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = Environment.TickCount64;
                var activeGames = autoTickGames.GetAutoTickGames();

                // Forget games that were finished or removed.
                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var game in activeGames)
                {
                    activeIds.Add(game.GameId);
                }

                foreach (var staleId in nextDueAt.Keys.Where(id => !activeIds.Contains(id)).ToList())
                {
                    nextDueAt.Remove(staleId);
                }

                long? earliestDeadline = null;
                foreach (var game in activeGames)
                {
                    var interval = Math.Max(MinIntervalMs, game.TickIntervalMilliseconds);
                    if (!nextDueAt.TryGetValue(game.GameId, out var deadline))
                    {
                        deadline = now + interval;
                        nextDueAt[game.GameId] = deadline;
                    }

                    if (now >= deadline)
                    {
                        await dispatcher.DispatchAsync(
                            game.GameId,
                            "Tick",
                            args: null,
                            stoppingToken,
                            trackStatus: false).ConfigureAwait(false);
                        nextDueAt[game.GameId] = now + interval;
                        deadline = now + interval;
                    }

                    earliestDeadline = earliestDeadline is null ? deadline : Math.Min(earliestDeadline.Value, deadline);
                }

                var delayMs = earliestDeadline is null
                    ? 100
                    : (int)Math.Min(1000, Math.Max(1, earliestDeadline.Value - Environment.TickCount64));
                await Task.Delay(delayMs, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("GameTickService stopped");
        }
    }
}
