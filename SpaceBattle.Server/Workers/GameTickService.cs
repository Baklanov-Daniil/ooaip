using Microsoft.Extensions.Options;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Workers;

/// <summary>
/// Background hosted service driving synchronized simulation ticks for games with AutoTickEnabled.
/// Ticks are enqueued into the same partitioned command queue as player commands so simultaneous
/// player intents and world physics execute atomically without locks on GameSession.
/// </summary>
public sealed class GameTickService(
    IAutoTickGameProvider autoTickGames,
    ISystemCommandDispatcher dispatcher,
    IOptions<ServerOptions> options,
    ILogger<GameTickService> logger) : BackgroundService
{
    private readonly TimeSpan _interval =
        TimeSpan.FromMilliseconds(options.Value.Simulation.TickIntervalMilliseconds);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        logger.LogInformation("GameTickService started with {TickIntervalMs} ms interval", _interval.TotalMilliseconds);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var activeGames = autoTickGames.GetAutoTickGameIds();
                foreach (var gameId in activeGames)
                {
                    await dispatcher.DispatchAsync(
                        gameId,
                        "Tick",
                        args: null,
                        stoppingToken,
                        trackStatus: false).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("GameTickService stopped");
        }
    }
}
