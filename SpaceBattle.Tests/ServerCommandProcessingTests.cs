using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Lib.Tests;

public sealed class ServerCommandProcessingTests
{
    [Fact]
    public async Task WorkerProcessesDomainCommandsAndUpdatesGameState()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        });
        using var client = factory.CreateClient();

        // Reset into deterministic battle positions (player1 at (-14, 0)), manual ticks only.
        await ResetArenaAsync(client, autoTick: false);
        var state0 = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");

        // 1. Start with velocity [3, -2]: control state changes at once, position waits for a tick.
        var startAccepted = await PostCommandAsync(client, "player1", "match-42", "Start", new { velocity = new[] { 3, -2 } });
        var startStatus = await WaitForTerminalStatusAsync(client, startAccepted.CommandId);
        Assert.Equal("succeeded", startStatus.Status);
        Assert.NotNull(startStatus.Result);
        Assert.True(startStatus.Result.IsActive);
        Assert.Equal(new[] { 3, -2 }, startStatus.Result.Velocity);
        Assert.Equal(state0!.Ships[0].Position, startStatus.Result.Position);

        // 2. Move records a movement intent: the position still does not change before a tick.
        var moveAccepted = await PostCommandAsync(client, "player1", "match-42", "Move", new { });
        var moveStatus = await WaitForTerminalStatusAsync(client, moveAccepted.CommandId);
        Assert.Equal("succeeded", moveStatus.Status);
        Assert.NotNull(moveStatus.Result);
        Assert.Equal(state0.Ships[0].Position, moveStatus.Result.Position);

        // 3. The first tick applies the movement intent: Position becomes [-11, -2].
        await TickAsync(client);
        var state1 = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        var ship1 = Assert.Single(state1!.Ships, s => s.Username == "player1");
        Assert.Equal(new[] { -11, -2 }, ship1.Position);

        // 4. Rotate records a rotation intent; the second tick applies it: Angle 0/8 + 2/8 = 1/4.
        var rotateAccepted = await PostCommandAsync(client, "player1", "match-42", "Rotate", new { delta = 2 });
        var rotateStatus = await WaitForTerminalStatusAsync(client, rotateAccepted.CommandId);
        Assert.Equal("succeeded", rotateStatus.Status);

        await TickAsync(client);
        var state2 = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        var ship2 = Assert.Single(state2!.Ships, s => s.Username == "player1");
        Assert.Equal("1 / 4", ship2.Angle);
        // The ship kept moving with the same velocity on the second tick.
        Assert.Equal(new[] { -8, -4 }, ship2.Position);

        // 5. Stop deactivates ship and resets velocity immediately.
        var stopAccepted = await PostCommandAsync(client, "player1", "match-42", "Stop", new { });
        var stopStatus = await WaitForTerminalStatusAsync(client, stopAccepted.CommandId);
        Assert.Equal("succeeded", stopStatus.Status);
        Assert.NotNull(stopStatus.Result);
        Assert.False(stopStatus.Result.IsActive);
        Assert.Equal(new[] { 0, 0 }, stopStatus.Result.Velocity);
    }

    [Fact]
    public async Task CommandsForSameGameExecuteSequentiallyInFifoOrderWithoutOverlap()
    {
        var executedOrder = new ConcurrentQueue<long>();
        var activeForGame = 0;
        var overlapDetected = 0;

        var recordingProcessor = new DelegateCommandProcessor(async (cmd, ct) =>
        {
            if (Interlocked.Increment(ref activeForGame) > 1)
            {
                Interlocked.Exchange(ref overlapDetected, 1);
            }

            try
            {
                await Task.Delay(10, ct);
                executedOrder.Enqueue(cmd.Sequence);
                return CommandExecutionResult.Success(new ShipStateSnapshot([0, 0], [0, 0], "0 / 8", true, cmd.Sequence));
            }
            finally
            {
                Interlocked.Decrement(ref activeForGame);
            }
        });

        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                ["Server:Workers:WorkerCount"] = "4",
                ["Server:RateLimit:BurstCapacity"] = "100",
                ["Server:RateLimit:RefillPerSecond"] = "100"
            },
            services =>
            {
                services.RemoveAll<ICommandProcessor>();
                services.AddSingleton<ICommandProcessor>(recordingProcessor);
            });
        using var client = factory.CreateClient();

        var accepted = new List<CommandAcceptedResponse>();
        for (var i = 0; i < 8; i++)
        {
            accepted.Add(await PostCommandAsync(client, "player1", "match-42", "NoOp", new { }));
        }

        foreach (var item in accepted)
        {
            var status = await WaitForTerminalStatusAsync(client, item.CommandId);
            Assert.Equal("succeeded", status.Status);
        }

        Assert.Equal(0, Volatile.Read(ref overlapDetected));
        Assert.Equal(accepted.Select(a => a.Ack).ToArray(), executedOrder.ToArray());
    }

    [Fact]
    public async Task FailingCommandDoesNotStopWorkerFromProcessingSubsequentCommands()
    {
        var faultInjectingProcessor = new DelegateCommandProcessor((cmd, _) =>
        {
            if (cmd.Envelope.Command.Type == "Explode")
            {
                throw new InvalidOperationException("SECRET_STACK_DETAIL_DO_NOT_EXPOSE");
            }

            if (cmd.Envelope.Command.Type == "Unsupported")
            {
                return ValueTask.FromResult(CommandExecutionResult.Failure("Unsupported command type 'Unsupported'."));
            }

            return ValueTask.FromResult(CommandExecutionResult.Success(new ShipStateSnapshot([1, 2], [0, 0], "0 / 8", true, cmd.Sequence)));
        });

        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                ["Server:Workers:WorkerCount"] = "2",
                ["Server:RateLimit:BurstCapacity"] = "100",
                ["Server:RateLimit:RefillPerSecond"] = "100"
            },
            services =>
            {
                services.RemoveAll<ICommandProcessor>();
                services.AddSingleton<ICommandProcessor>(faultInjectingProcessor);
            });
        using var client = factory.CreateClient();

        var exploding = await PostCommandAsync(client, "player1", "match-42", "Explode", new { });
        var unsupported = await PostCommandAsync(client, "player1", "match-42", "Unsupported", new { });
        var healthy = await PostCommandAsync(client, "player1", "match-42", "Move", new { });

        var explodingStatus = await WaitForTerminalStatusAsync(client, exploding.CommandId);
        var unsupportedStatus = await WaitForTerminalStatusAsync(client, unsupported.CommandId);
        var healthyStatus = await WaitForTerminalStatusAsync(client, healthy.CommandId);

        Assert.Equal("failed", explodingStatus.Status);
        Assert.DoesNotContain("SECRET_STACK_DETAIL", explodingStatus.Error ?? string.Empty);

        Assert.Equal("failed", unsupportedStatus.Status);
        Assert.Contains("Unsupported", unsupportedStatus.Error ?? string.Empty);

        Assert.Equal("succeeded", healthyStatus.Status);
        Assert.NotNull(healthyStatus.Result);
        Assert.Equal(new[] { 1, 2 }, healthyStatus.Result.Position);
    }

    [Fact]
    public async Task UnsupportedDomainCommandMarksStatusFailedAndKeepsGameHealthy()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        });
        using var client = factory.CreateClient();

        // Reset first so ships start at their spawn points instead of overlapping at (0,0).
        await ResetArenaAsync(client, autoTick: false);

        var bad = await PostCommandAsync(client, "player1", "match-42", "Teleport", new { });
        var good = await PostCommandAsync(client, "player1", "match-42", "Move", new { dx = 5, dy = 7 });

        var badStatus = await WaitForTerminalStatusAsync(client, bad.CommandId);
        var goodStatus = await WaitForTerminalStatusAsync(client, good.CommandId);

        Assert.Equal("failed", badStatus.Status);
        Assert.Contains("Unsupported command type", badStatus.Error ?? string.Empty);

        // Move is a movement intent now: it succeeds but the position changes only on the tick.
        // The velocity is clamped to the physical CollisionMath.MAX_VEL = 5, hence dy: 7 -> 5.
        Assert.Equal("succeeded", goodStatus.Status);
        await TickAsync(client);

        var state = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        var ship = Assert.Single(state!.Ships, s => s.Username == "player1");
        Assert.Equal(new[] { -9, 5 }, ship.Position);
    }

    [Fact]
    public async Task CustomCommandHandlerCanBeRegisteredWithoutModifyingProcessor()
    {
        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                ["Server:Workers:WorkerCount"] = "2",
                ["Server:RateLimit:BurstCapacity"] = "100",
                ["Server:RateLimit:RefillPerSecond"] = "100"
            },
            services =>
            {
                services.AddSingleton<IGameCommandHandler, BoostCommandHandler>();
            });
        using var client = factory.CreateClient();

        var accepted = await PostCommandAsync(client, "player1", "match-42", "Boost", new { });
        var status = await WaitForTerminalStatusAsync(client, accepted.CommandId);

        Assert.Equal("succeeded", status.Status);
        Assert.NotNull(status.Result);
        Assert.Equal(new[] { 10, 0 }, status.Result.Velocity);
        Assert.Equal(new[] { 10, 0 }, status.Result.Position);
    }

    [Fact]
    public void DuplicateCommandHandlerRegistrationThrowsAtConstruction()
    {
        var registry = new InMemoryGameRegistry(new SpaceBattle.Server.Configuration.SimulationOptions());
        IGameCommandHandler[] duplicateHandlers =
        [
            new BoostCommandHandler(),
            new BoostCommandHandler()
        ];

        Assert.Throws<InvalidOperationException>(() => new GameCommandProcessor(registry, duplicateHandlers, new JsonCommandArgumentParser()));
    }

    private sealed class BoostCommandHandler : IGameCommandHandler
    {
        public string CommandType => "Boost";

        public bool TryCreateCommand(
            GameSession session,
            PlayerShip ship,
            CommandPayload payload,
            out SpaceBattle.Lib.ICommand? command,
            out string? error)
        {
            error = null;
            var move = new MoveCommand(ship);
            command = new DelegateCommand(() =>
            {
                ship.Velocity = new Vector(10, 0);
                move.Execute();
            });
            return true;
        }
    }

    private static async Task<CommandAcceptedResponse> PostCommandAsync(
        HttpClient client,
        string username,
        string gameId,
        string type,
        object args)
    {
        var response = await client.PostAsJsonAsync("/command", new
        {
            username,
            game_id = gameId,
            command = new { type, args }
        });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        Assert.NotNull(payload);
        return payload;
    }

    private static async Task<CommandStatusResponse> WaitForTerminalStatusAsync(HttpClient client, string commandId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = await client.GetFromJsonAsync<CommandStatusResponse>($"/commands/{commandId}");
            if (status is not null && status.Status is not ("queued" or "running"))
                return status;

            await Task.Delay(15);
        }

        throw new TimeoutException($"Command '{commandId}' did not reach terminal state within timeout.");
    }

    private static async Task ResetArenaAsync(HttpClient client, bool autoTick = false)
    {
        var reset = await client.PostAsJsonAsync("/games/match-42/reset", new { auto_tick = autoTick });
        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
        var ack = await reset.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await WaitForTerminalStatusAsync(client, ack!.CommandId);
    }

    private static async Task TickAsync(HttpClient client)
    {
        var tick = await client.PostAsync("/games/match-42/tick", null);
        Assert.Equal(HttpStatusCode.Accepted, tick.StatusCode);
        var ack = await tick.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await WaitForTerminalStatusAsync(client, ack!.CommandId);
    }

    private sealed class DelegateCommandProcessor(
        Func<QueuedCommand, CancellationToken, ValueTask<CommandExecutionResult>> handler) : ICommandProcessor
    {
        public ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken) =>
            handler(command, cancellationToken);
    }
}
