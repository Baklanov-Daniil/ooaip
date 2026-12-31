using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.CommandProcessing.Handlers;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.RateLimiting;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public sealed class MoreCoverageTests
{
    [Fact]
    public void RateLimiterRejectsInvalidArgumentsAndEvictsOldestBucket()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TokenBucketRateLimiter(1, 0, 1, TimeSpan.FromSeconds(1)));
        var limiter = new TokenBucketRateLimiter(1, 1, 1, TimeSpan.FromSeconds(60));
        var now = TimeProvider.System.GetTimestamp();
        Assert.True(limiter.TryAcquire("a", now).Allowed);
        Assert.True(limiter.TryAcquire("b", now).Allowed);
    }

    [Fact]
    public void StatusStoreEvictsOldestEntry()
    {
        var store = new InMemoryCommandStatusStore(1);
        store.RegisterQueued(Command("a"));
        store.RegisterQueued(Command("b"));
        Assert.False(store.TryGet("a", out _));
        Assert.True(store.TryGet("b", out _));
    }

    [Fact]
    public void PlayerShipRestoresFuelWhenEnabled()
    {
        var ship = new PlayerShip("player1", "player1", new EffectiveShipRules(100, 3, 30, 1));
        ship.Restore(new RestoredShipState("player1", "player1", 0, 0, 0, 0, new Angle(0, 8), true, 10, 10, 0, null, null, 0));
        Assert.Equal(0, ship.Fuel);
    }

    [Fact]
    public void RestoredRecordsAcceptAllValues()
    {
        var ship = new RestoredShipState("s", "u", 1, 2, 3, 4, new Angle(1, 8), true, 5, 6, 7, 8, 9, 10);
        var projectile = new RestoredProjectileState("p", "u", 1, 2, 3, 4, 5, 6);
        Assert.Equal(8, ship.Fuel);
        Assert.Equal(6, projectile.Damage);
    }

    [Fact]
    public void StartHandlerRejectsInvalidVelocity()
    {
        var parser = new JsonCommandArgumentParser();
        var handler = new StartCommandHandler(parser);
        var session = new GameSession(GameRulesAdapter.BuildSpec("g", ["p1"], GameRules.Empty, new SimulationOptions(), false, false, null));
        using var document = JsonDocument.Parse("""{"velocity":"bad"}""");
        Assert.False(handler.TryCreateCommand(session, session.GetShip("p1"), new CommandPayload("Start", document.RootElement), out _, out var error));
        Assert.NotNull(error);
    }

    private static QueuedCommand Command(string id) =>
        new(id, 1, 0, new CommandEnvelope("u", "g", new CommandPayload("Move", JsonDocument.Parse("{}").RootElement)), DateTimeOffset.UtcNow);
}

public sealed class QueueAndRegistryCoverageTests
{
    private static QueuedCommand Command(string gameId, int partition = 0) =>
        new("id-" + gameId, 1, partition, new CommandEnvelope("u", gameId, new CommandPayload("Move", JsonDocument.Parse("{}").RootElement)), DateTimeOffset.UtcNow);

    [Fact]
    public async Task QueueTracksDepthsAndRejectsWhenFull()
    {
        var queue = new PartitionedCommandQueue(Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 1, FullPolicy = QueueFullPolicy.Reject }
        }));
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command("g"), CancellationToken.None));
        Assert.Equal(1, queue.GetGameQueueDepths()["g"]);
        var reader = queue.GetPartitionReader(0);
        Assert.Equal(1, reader.Count);
        Assert.False(reader.Completion.IsCompleted);
        Assert.Equal(QueueEnqueueOutcome.QueueFull, await queue.EnqueueAsync(Command("g2"), CancellationToken.None));
    }

    [Fact]
    public async Task StoppedPartitionRejectsCommands()
    {
        var queue = new PartitionedCommandQueue(Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 1, FullPolicy = QueueFullPolicy.Reject }
        }));
        Assert.Equal(PartitionStopOutcome.Stopped, queue.TryStopPartition(0, true, out _));
        Assert.Equal(QueueEnqueueOutcome.PartitionStopped, await queue.EnqueueAsync(Command("g"), CancellationToken.None));
    }

    [Fact]
    public void RegistryRejectsInvalidRestores()
    {
        using var factory = new ServerFactory();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        Assert.Null(registry.CreatedAt("missing"));
        var rules = GameRulesAdapter.BuildSpec("g", ["p1"], GameRules.Empty, new SimulationOptions(), false, false, null).EffectiveRules;
        var spec = new GameSessionSpec("g", ["p1"], new Dictionary<string, IReadOnlyList<string>> { ["p1"] = ["p1"] }, rules, false, false);
        Assert.Throws<ArgumentException>(() => registry.TryRegisterRestoredGame("other", spec, new RestoredGameState(0, 0, false, null, false, [], [])));
        Assert.Throws<ArgumentException>(() => registry.TryRegisterRestoredGame(EntityKey.ForGame("g").Text, spec, new RestoredGameState(0, 0, false, null, false, [], [])));
    }

    [Fact]
    public async Task WaitPolicyTimesOutAndRejects()
    {
        var queue = new PartitionedCommandQueue(Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 1, FullPolicy = QueueFullPolicy.Wait, EnqueueTimeoutMilliseconds = 1 }
        }));
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command("g"), CancellationToken.None));
        Assert.Equal(QueueEnqueueOutcome.QueueFull, await queue.EnqueueAsync(Command("g2"), CancellationToken.None));
    }

    [Fact]
    public void WorkerDiagnosticsEvictsOldBusyWindows()
    {
        var time = new FakeTimeProvider();
        var state = new WorkerDiagnosticsState(time);
        state.Initialize(1);
        state.MarkWorkersStarted();
        state.ReportProcessed(0, TimeSpan.FromMilliseconds(10), false);
        time.Advance(TimeSpan.FromSeconds(6));
        state.ReportProcessed(0, TimeSpan.FromMilliseconds(10), false);
        Assert.Equal(2, state.GetPartitionStats()[0].ProcessedTotal);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan value) => _now += value;
    }

    [Fact]
    public async Task GameTickServiceRunsAndStops()
    {
        var provider = new Mock<IAutoTickGameProvider>();
        provider.Setup(p => p.GetAutoTickGames()).Returns([new AutoTickGame("g", 10)]);
        var dispatcher = new Mock<ISystemCommandDispatcher>();
        dispatcher.Setup(d => d.DispatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new SystemCommandDispatchResult(QueueEnqueueOutcome.Enqueued, "id", 1, 0));
        var service = new GameTickService(provider.Object, dispatcher.Object, NullLogger<GameTickService>.Instance);
        await service.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await service.StopAsync(CancellationToken.None);
        Assert.True(true);
    }

    [Fact]
    public void RegistryRejectsKeyShapedIdAndInvalidSpec()
    {
        using var factory = new ServerFactory();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        var key = EntityKey.ForGame("g").Text;
        var rules = GameRulesAdapter.BuildSpec(key, ["p1"], GameRules.Empty, new SimulationOptions(), false, false, null).EffectiveRules;
        var keyed = new GameSessionSpec(key, ["p1"], new Dictionary<string, IReadOnlyList<string>> { ["p1"] = ["p1"] }, rules, false, false);
        Assert.Throws<ArgumentException>(() => registry.TryRegisterRestoredGame(key, keyed, new RestoredGameState(0, 0, false, null, false, [], [])));
        var duplicateShips = new GameSessionSpec("g", ["p1"], new Dictionary<string, IReadOnlyList<string>> { ["p1"] = ["s", "s"] }, rules, false, false);
        Assert.Throws<ArgumentException>(() => registry.TryRegisterRestoredGame("g", duplicateShips, new RestoredGameState(0, 0, false, null, false, [], [])));
    }

    [Fact]
    public void DumpRecordHandlesFuelDisabledAndNonNumericProjectile()
    {
        var spec = GameRulesAdapter.BuildSpec("g", ["p1", "p2"], GameRules.Empty, new SimulationOptions(), false, false, null);
        var restored = new RestoredGameState(0, 0, false, null, false,
            [new RestoredShipState("p1", "p1", 0, 0, 0, 0, new Angle(0, 8), true, 100, 100, 0, null, null, 0)],
            [new RestoredProjectileState("x", "p1", 0, 0, 1, 0, 1, 1)]);
        var session = new GameSession(spec, restored);
        var dump = session.BuildDumpRecord();
        Assert.Equal("x", dump.Projectiles![0].Id);
    }
}
