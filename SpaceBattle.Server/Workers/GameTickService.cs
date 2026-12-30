using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Workers;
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
                    if (earliestDeadline is null)
                earliestDeadline = deadline;
            else
                earliestDeadline = Math.Min(earliestDeadline.Value, deadline);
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
