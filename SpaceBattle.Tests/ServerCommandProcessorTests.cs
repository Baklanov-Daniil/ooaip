using System.Text.Json;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.CommandProcessing.Handlers;
using SpaceBattle.Server.CommandProcessing.SystemHandlers;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;

/// <summary>
/// The command processor's own checks: everything the HTTP pipeline filters out is still verified
/// here, because the queue may deliver a command for a game or player that changed under it.
/// </summary>
public sealed class GameCommandProcessorTests
{
    private static QueuedCommand Command(
        string gameId = "match-42",
        string username = "player1",
        string type = "Start",
        string argsJson = "{}",
        bool system = false) => new(
        "cmd-1", 1, 0,
        new CommandEnvelope(username, gameId, new CommandPayload(type, JsonDocument.Parse(argsJson).RootElement.Clone())),
        DateTimeOffset.UtcNow,
        system);

    private static (GameCommandProcessor Processor, InMemoryGameRegistry Registry) NewProcessor(
        IEnumerable<ISystemCommandHandler>? systemHandlers = null)
    {
        var parser = new JsonCommandArgumentParser();
        var registry = new InMemoryGameRegistry(new SimulationOptions(), new HashRoutingTable(2));
        IGameCommandHandler[] handlers =
        [
            new StartCommandHandler(parser),
            new RotateCommandHandler(parser),
            new ThrustCommandHandler(parser),
            new MoveCommandHandler(parser),
            new FireCommandHandler(parser)
        ];

        return (new GameCommandProcessor(registry, handlers, parser, systemHandlers), registry);
    }

    private static async Task<CommandExecutionResult> ProcessAsync(GameCommandProcessor processor, QueuedCommand command)
    {
        var result = await processor.ProcessAsync(command, CancellationToken.None);
        Assert.NotNull(result);
        return result;
    }

    [Fact]
    public async Task ValidPlayerCommandIsExecuted()
    {
        var (processor, _) = NewProcessor();

        var started = await ProcessAsync(processor, Command());
        Assert.True(started.Succeeded);
        Assert.Equal("player1", started.Snapshot!.ShipId);

        var rotated = await ProcessAsync(processor, Command(type: "Rotate", argsJson: """{"delta":1}"""));
        Assert.True(rotated.Succeeded);

        // Explicit ship_id addresses that ship.
        var explicitShip = await ProcessAsync(processor, Command(type: "NoOp", argsJson: """{"ship_id":"player1"}"""));
        Assert.False(explicitShip.Succeeded); // NoOp has no handler in this fixture
        Assert.Equal("Unsupported command type 'NoOp'.", explicitShip.ErrorMessage);
    }

    [Fact]
    public async Task UnknownGameIsReported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(gameId: "missing"));

        Assert.False(result.Succeeded);
        Assert.Equal("Game 'missing' was not found.", result.ErrorMessage);
    }

    [Fact]
    public async Task PlayerOutsideTheGameIsReported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(username: "outsider"));

        Assert.False(result.Succeeded);
        Assert.Equal("Player 'outsider' is not a participant.", result.ErrorMessage);
    }

    [Fact]
    public async Task UnknownCommandTypeIsReported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(type: "Teleport"));

        Assert.False(result.Succeeded);
        Assert.Equal("Unsupported command type 'Teleport'.", result.ErrorMessage);
    }

    [Fact]
    public async Task MalformedShipIdIsReported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(argsJson: """{"ship_id":7}"""));

        Assert.False(result.Succeeded);
        Assert.Equal("Argument 'ship_id' must be a non-empty string.", result.ErrorMessage);
    }

    [Fact]
    public async Task ShipOfAnotherPlayerIsReported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(argsJson: """{"ship_id":"player2"}"""));

        Assert.False(result.Succeeded);
        Assert.Equal("Ship 'player2' was not found for player 'player1' in game 'match-42'.", result.ErrorMessage);
    }

    [Fact]
    public async Task InvalidArgumentsAreReported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(type: "Rotate", argsJson: """{"delta":"fast"}"""));

        Assert.False(result.Succeeded);
        Assert.Equal("Argument 'delta' must be a 32-bit integer.", result.ErrorMessage);
    }

    [Fact]
    public async Task SystemCommandsGoToTheirHandler()
    {
        var (processor, _) = NewProcessor(systemHandlers:
        [
            new MigrateGameSystemCommandHandler(new HashRoutingTable(2), new InMemoryGameMigrationJournal(), TimeProvider.System)
        ]);

        // Known system command: the migration handler itself decides.
        var barrier = await ProcessAsync(processor, Command(username: "__system__", type: SystemCommandTypes.MigrateGame, system: true));
        Assert.False(barrier.Succeeded);
        Assert.Equal("Game is not being migrated.", barrier.ErrorMessage);
        Assert.Null(barrier.Snapshot);

        // Unknown system command.
        var unknown = await ProcessAsync(processor, Command(username: "__system__", type: "Pause", system: true));
        Assert.False(unknown.Succeeded);
        Assert.Equal("Unsupported system command type 'Pause'.", unknown.ErrorMessage);
    }

    [Fact]
    public async Task WithoutSystemHandlersEverySystemCommandIsUnsupported()
    {
        var (processor, _) = NewProcessor();

        var result = await ProcessAsync(processor, Command(username: "__system__", type: "Tick", system: true));
        Assert.False(result.Succeeded);
        Assert.Equal("Unsupported system command type 'Tick'.", result.ErrorMessage);
    }

    [Fact]
    public async Task CancelledTokenStopsProcessingBeforeAnyWork()
    {
        var (processor, _) = NewProcessor();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            processor.ProcessAsync(Command(), cts.Token).AsTask());
    }

    [Fact]
    public void ConstructorRejectsMissingDependencies()
    {
        var parser = new JsonCommandArgumentParser();
        var registry = new InMemoryGameRegistry(new SimulationOptions(), new HashRoutingTable(2));

        Assert.Throws<ArgumentNullException>(() => new GameCommandProcessor(null!, [], parser, null));
        Assert.Throws<ArgumentNullException>(() => new GameCommandProcessor(registry, null!, parser, null));
        Assert.Throws<ArgumentNullException>(() => new GameCommandProcessor(registry, [], null!, null));
    }

    [Fact]
    public void HandlerMapRejectsEmptyAndDuplicateCommandTypes()
    {
        var parser = new JsonCommandArgumentParser();
        var registry = new InMemoryGameRegistry(new SimulationOptions(), new HashRoutingTable(2));

        var empty = Assert.Throws<InvalidOperationException>(() =>
            new GameCommandProcessor(registry, [new StubHandler(" ")], parser, null));
        Assert.Contains("has an empty CommandType", empty.Message);

        var duplicate = Assert.Throws<InvalidOperationException>(() =>
            new GameCommandProcessor(registry, [new StubHandler("Teleport"), new StubHandler("teleport")], parser, null));
        Assert.Contains("Duplicate command handler registered for command type 'teleport'", duplicate.Message);

        var duplicateSystem = Assert.Throws<InvalidOperationException>(() =>
            new GameCommandProcessor(registry, [], parser, [new StubHandler("Tick"), new StubHandler("TICK")]));
        Assert.Contains("'TICK'", duplicateSystem.Message);
    }

    private sealed class StubHandler(string commandType) : IGameCommandHandler, ISystemCommandHandler
    {
        public string CommandType => commandType;

        public bool TryCreateCommand(GameSession session, PlayerShip ship, CommandPayload payload, out SpaceBattle.Lib.ICommand? command, out string? error)
        {
            command = null;
            error = "not supported";
            return false;
        }

        public bool TryExecute(GameSession session, CommandPayload payload, out string? error)
        {
            error = "not supported";
            return false;
        }
    }
}
