using System.Text.Json;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public sealed class GameAndQueueCoverageTests
{
    private static EffectiveGameRules Rules() =>
        GameRulesAdapter.BuildSpec("g", ["p1"], GameRules.Empty, new SimulationOptions(), false, false, null).EffectiveRules;

    [Fact]
    public void GameSessionRejectsInvalidFleet()
    {
        var empty = new GameSessionSpec("g", [], new Dictionary<string, IReadOnlyList<string>>(), Rules(), false, false);
        Assert.Throws<ArgumentException>(() => new GameSession(empty));

        var noShips = new GameSessionSpec("g", ["p1"], new Dictionary<string, IReadOnlyList<string>>(), Rules(), false, false);
        Assert.Throws<ArgumentException>(() => new GameSession(noShips));

        var duplicate = new GameSessionSpec("g", ["p1"], new Dictionary<string, IReadOnlyList<string>> { ["p1"] = ["s", "s"] }, Rules(), false, false);
        Assert.Throws<ArgumentException>(() => new GameSession(duplicate));
    }

    [Fact]
    public void GameSessionHandlesMissingShipsAndMigration()
    {
        var session = new GameSession(GameRulesAdapter.BuildSpec("g", ["p1"], GameRules.Empty, new SimulationOptions(), false, false, null));
        Assert.Throws<InvalidOperationException>(() => session.GetShip("unknown"));
        Assert.False(session.TryResolveShip("unknown", null, out _, out _));
        session.CompleteMigration();
        Assert.False(session.IsMigrating);
    }

    [Fact]
    public void GameSessionSpawnsThreeParticipantsAndFleetLane()
    {
        var spec = GameRulesAdapter.BuildSpec(
            "g",
            ["p1", "p2", "p3"],
            GameRules.Empty,
            new SimulationOptions(),
            false,
            true,
            new Dictionary<string, int> { ["p1"] = 2, ["p2"] = 1, ["p3"] = 1 });
        var session = new GameSession(spec);
        Assert.Equal(4, session.LatestSnapshot.Ships.Count);
    }

    [Fact]
    public async Task PartitionedQueueRejectsInvalidPartitionsAndTracksDepths()
    {
        var options = Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 2 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 2, FullPolicy = QueueFullPolicy.Reject }
        });
        var queue = new PartitionedCommandQueue(options);
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.GetPartitionReader(9));
        var command = new QueuedCommand(
            "id",
            1,
            9,
            new CommandEnvelope("u", "g", new CommandPayload("Move", JsonDocument.Parse("{}").RootElement)),
            DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await queue.EnqueueAsync(command, CancellationToken.None));
        Assert.Empty(queue.GetGameQueueDepths());
    }

    [Fact]
    public void PartitionedQueueStopsAndRestartsPartition()
    {
        var options = Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 2, FullPolicy = QueueFullPolicy.Reject }
        });
        var queue = new PartitionedCommandQueue(options);
        Assert.Equal(PartitionStopOutcome.Stopped, queue.TryStopPartition(0, false, out _));
        Assert.Equal(PartitionStopOutcome.AlreadyStopped, queue.TryStopPartition(0, false, out _));
        Assert.True(queue.TryStartPartition(0));
        Assert.False(queue.TryStartPartition(0));
    }
}

public sealed class SimulationCoverageTests
{
    private static GameRules Rules(int cooldown = 3, int ttl = 1) =>
        new(
            new TickRules(120),
            new ArenaRules(22, 14),
            new ShipRules(100, cooldown),
            new ProjectileRules(3, 20, ttl),
            new FuelRules(false, 0, 0),
            10);

    private static GameSession NewSession(GameRules rules) =>
        new(GameRulesAdapter.BuildSpec("g", ["player1", "player2"], rules, new SimulationOptions(), false, true, null));

    [Fact]
    public void FireCooldownRecordsEvent()
    {
        var session = NewSession(Rules());
        var ship = session.GetShip("player1");
        ship.PendingFireVelocity = new Vector(1, 0);
        session.StepTick();
        ship.PendingFireVelocity = new Vector(1, 0);
        session.StepTick();
        Assert.Contains(session.GetEventHistory(), e => e.Event.Type == "cooldown");
    }

    [Fact]
    public void ProjectileExpiresAfterTtl()
    {
        var session = NewSession(Rules());
        session.SpawnProjectile("player1", new Vector(0, 0), new Vector(0, 0), 1, 1);
        session.StepTick();
        Assert.Empty(session.LatestSnapshot.Projectiles);
    }

    [Fact]
    public void ShipBouncesOffLeftBoundary()
    {
        var session = NewSession(Rules());
        var ship = session.GetShip("player1");
        ship.Position = new Vector(-22, 0);
        ship.Velocity = new Vector(-5, 0);
        session.StepTick();
        Assert.True(ship.Velocity[0] > 0);
    }

    [Fact]
    public void CollisionDamageZeroDoesNotDestroyShips()
    {
        var rules = new GameRules(new TickRules(120), new ArenaRules(22, 14), new ShipRules(100, 3), new ProjectileRules(3, 20, 1), new FuelRules(false, 0, 0), 0);
        var session = NewSession(rules);
        var a = session.GetShip("player1");
        var b = session.GetShip("player2");
        a.Position = new Vector(-2, 0);
        b.Position = new Vector(2, 0);
        a.Velocity = new Vector(2, 0);
        b.Velocity = new Vector(-2, 0);
        session.StepTick();
        Assert.True(a.Hp > 0);
        Assert.True(b.Hp > 0);
    }

    [Fact]
    public void CollisionDamageDestroysBothShips()
    {
        var rules = new GameRules(new TickRules(120), new ArenaRules(22, 14), new ShipRules(100, 3), new ProjectileRules(3, 20, 1), new FuelRules(false, 0, 0), 200);
        var session = NewSession(rules);
        var a = session.GetShip("player1");
        var b = session.GetShip("player2");
        a.Position = new Vector(-2, 0);
        b.Position = new Vector(2, 0);
        a.Velocity = new Vector(2, 0);
        b.Velocity = new Vector(-2, 0);
        session.StepTick();
        Assert.False(a.IsAlive && b.IsAlive);
    }

    [Fact]
    public void CollisionSkipsDeadShips()
    {
        var session = NewSession(Rules());
        var a = session.GetShip("player1");
        var b = session.GetShip("player2");
        b.Hp = 0;
        a.Position = new Vector(-2, 0);
        b.Position = new Vector(2, 0);
        a.Velocity = new Vector(2, 0);
        b.Velocity = new Vector(-2, 0);
        session.StepTick();
        Assert.True(a.IsAlive);
    }

    [Fact]
    public void ShipBouncesOffRightBoundary()
    {
        var session = NewSession(Rules());
        var ship = session.GetShip("player1");
        ship.Position = new Vector(22, 0);
        ship.Velocity = new Vector(5, 0);
        session.StepTick();
        Assert.True(ship.Velocity[0] < 0);
    }

    [Fact]
    public void GameSessionSpawnsFourPlayersAndThreeShipFleet()
    {
        var spec = GameRulesAdapter.BuildSpec(
            "g",
            ["p1", "p2", "p3", "p4"],
            GameRules.Empty,
            new SimulationOptions(),
            false,
            true,
            new Dictionary<string, int> { ["p1"] = 3, ["p2"] = 1, ["p3"] = 1, ["p4"] = 1 });
        var session = new GameSession(spec);
        Assert.Equal(6, session.LatestSnapshot.Ships.Count);
    }
}
