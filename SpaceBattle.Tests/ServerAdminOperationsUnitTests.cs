using SpaceBattle.Lib;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;
public sealed class PartitionStopStartTests

{
    private static PartitionedCommandQueue NewQueue(int capacity, QueueFullPolicy policy = QueueFullPolicy.Reject) =>
        new(Options.Create(new ServerOptions
        {
            Workers = { WorkerCount = 2 },
            Queue = { CapacityPerWorker = capacity, FullPolicy = policy }
        }));
    private static QueuedCommand Command(int partition, string id) => new(
        id, 1, partition, new CommandEnvelope("player1", "match-42", new CommandPayload("NoOp", JsonDocument.Parse("{}").RootElement.Clone())),

        DateTimeOffset.UtcNow);
    [Fact]
    public async Task StopOfANonEmptyQueueIsRefusedUnlessForced()

    {
        var queue = NewQueue(capacity: 16);
        await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None);
        await queue.EnqueueAsync(Command(0, "b"), CancellationToken.None);
        var outcome = queue.TryStopPartition(0, force: false, out var abandoned);
        Assert.Equal(PartitionStopOutcome.QueueNotEmpty, outcome);

        Assert.Empty(abandoned);

        Assert.False(queue.IsPartitionStopped(0));
        Assert.Equal(2, queue.GetPartitionStats()[0].Depth);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(0, "c"), CancellationToken.None));
    }
    [Fact]

    public async Task ForcedStopAbandonsTheQueuedCommands()
    {
        var queue = NewQueue(capacity: 16);

        await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None);
        await queue.EnqueueAsync(Command(0, "b"), CancellationToken.None);
        await queue.EnqueueAsync(Command(1, "d"), CancellationToken.None);
        var outcome = queue.TryStopPartition(0, force: true, out var abandoned);
        Assert.Equal(PartitionStopOutcome.Stopped, outcome);
        Assert.Equal(["a", "b"], abandoned.Select(c => c.CommandId));
        Assert.True(queue.IsPartitionStopped(0));

        Assert.Equal(1, queue.StoppedPartitionCount);

        var stats = queue.GetPartitionStats();
        Assert.True(stats[0].Stopped);
        Assert.Equal(0, stats[0].Depth);
        Assert.Equal(2, stats[0].EnqueuedTotal);

        Assert.Equal(QueueEnqueueOutcome.PartitionStopped, await queue.EnqueueAsync(Command(0, "c"), CancellationToken.None));
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(1, "e"), CancellationToken.None));
        Assert.False(stats[1].Stopped);
    }
    [Fact]

    public async Task StopOfAnEmptyPartitionIsIdempotent()
    {
        var queue = NewQueue(capacity: 16);
        Assert.Equal(PartitionStopOutcome.Stopped, queue.TryStopPartition(1, force: false, out var abandoned));
        Assert.Empty(abandoned);

        Assert.Equal(PartitionStopOutcome.AlreadyStopped, queue.TryStopPartition(1, force: true, out abandoned));
        Assert.Empty(abandoned);
    }
    [Fact]

    public async Task StartGivesTheStoppedPartitionAFreshQueue()
    {
        var queue = NewQueue(capacity: 16);
        queue.TryStopPartition(0, force: true, out _);
        var restarted = queue.WaitForPartitionRestartAsync(0, CancellationToken.None);

        Assert.False(restarted.IsCompleted);
        Assert.True(queue.TryStartPartition(0));
        await restarted;
        Assert.False(queue.TryStartPartition(0));
        Assert.False(queue.IsPartitionStopped(0));
        Assert.False(queue.GetPartitionStats()[0].Stopped);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None));

    }
    [Fact]
    public async Task WriterWaitingOnAStoppedPartitionIsReleased()

    {
        var queue = NewQueue(capacity: 1, policy: QueueFullPolicy.Wait);
        await queue.EnqueueAsync(Command(0, "first"), CancellationToken.None);
        var waiting = queue.EnqueueAsync(Command(0, "second"), CancellationToken.None).AsTask();

        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        Assert.Equal(PartitionStopOutcome.Stopped, queue.TryStopPartition(0, force: true, out _));
        Assert.Equal(QueueEnqueueOutcome.PartitionStopped, await waiting);
    }
    [Fact]

    public async Task StoppedPartitionStopsCountingRejections()
    {
        var queue = NewQueue(capacity: 1);
        await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None);

        Assert.Equal(QueueEnqueueOutcome.QueueFull, await queue.EnqueueAsync(Command(0, "b"), CancellationToken.None));

        queue.TryStopPartition(0, force: true, out _);
        Assert.Equal(QueueEnqueueOutcome.PartitionStopped, await queue.EnqueueAsync(Command(0, "c"), CancellationToken.None));

        Assert.Equal(1, queue.GetPartitionStats()[0].RejectedTotal);
    }
    [Fact]
    public void PartitionIndexIsChecked()
    {
        var queue = NewQueue(capacity: 16);

        Assert.Throws<ArgumentOutOfRangeException>(() => queue.TryStopPartition(2, force: false, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.TryStopPartition(-1, force: false, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.TryStartPartition(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.TryStartPartition(-1));

        Assert.False(queue.IsPartitionStopped(2));
    }
}
public sealed class RoutingTableStoppedPartitionTests

{
    [Fact]
    public void NewRowsAvoidStoppedPartitions()
    {
        var table = new HashRoutingTable(3);
        var oldPartition = table.Resolve("registered-before-stop");
        table.SetPartitionStopped(1, true);
        Assert.True(table.IsPartitionStopped(1));

        Assert.Equal(2, table.RunningPartitionCount);
        Assert.Equal(oldPartition, table.Resolve("registered-before-stop"));
        Assert.Equal(oldPartition, table.PartitionOf(EntityKey.ForGame("registered-before-stop")));
        for (var i = 0; i < 300; i++)
        {
            var name = $"fresh-{i}";
            Assert.NotEqual(1, table.Resolve(name));
            Assert.True(table.TryRegister(name, out var route, out _));
            Assert.NotEqual(1, route.Partition);
            Assert.Equal(route.Partition, table.Resolve(name));

        }

        Assert.Throws<ArgumentOutOfRangeException>(() => table.SetPartitionStopped(3, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.SetPartitionStopped(-1, true));

    }
    [Fact]
    public void StartedPartitionReceivesRowsAgain()

    {
        var table = new HashRoutingTable(2);
        table.SetPartitionStopped(0, true);
        Assert.Equal(1, table.RunningPartitionCount);
        Assert.Equal(1, table.Resolve("any-fresh-game"));
        table.SetPartitionStopped(0, false);
        Assert.Equal(2, table.RunningPartitionCount);
        var restartedHash = EntityKey.HashOf("game-registered-after-the-restart");
        Assert.Equal((int)(restartedHash % 2UL), table.Resolve("game-registered-after-the-restart"));

    }
    [Fact]
    public void WhenEverythingIsStoppedThePlainHashIsUsed()

    {
        var table = new HashRoutingTable(2);
        table.SetPartitionStopped(0, true);
        table.SetPartitionStopped(1, true);
        Assert.Equal(0, table.RunningPartitionCount);
        Assert.Equal((int)(EntityKey.HashOf("x") % 2UL), table.Resolve("x"));
    }

}
public sealed class ForceEndTests
{
    private static GameSession NewSession(params string[] participants) =>
        new(GameRulesAdapter.BuildSpec(

            "duel",
            participants,
            GameRules.Empty,
            new SimulationOptions(),
            autoTickEnabled: false,
            arenaSpawn: true,
            fleet: null));

    [Fact]
    public void LevelParticipantsMakeADraw()
    {
        var session = NewSession("player1", "player2");

        Assert.Null(session.DetermineLeader());
        Assert.Null(NewSession("solo").DetermineLeader());
    }
    [Fact]
    public void LeaderIsTheParticipantWithMoreShipsAliveThenMoreHealth()
    {
        var byShips = NewSession("player1", "player2");
        byShips.GetShip("player2").Hp = 0;
        Assert.Equal("player1", byShips.DetermineLeader());
        var byHealth = NewSession("player1", "player2");
        var wounded = byHealth.GetShip("player2");
        wounded.Hp = wounded.MaxHp / 2;

        Assert.Equal("player1", byHealth.DetermineLeader());
        var fleets = new GameSession(GameRulesAdapter.BuildSpec(
            "fleets", ["player1", "player2"], GameRules.Empty, new SimulationOptions(), false, true,
            fleet: new Dictionary<string, int> { ["player1"] = 2, ["player2"] = 2 }));

        fleets.GetShip("player1").Hp = 0;
        fleets.GetShip("player2").Hp = 0;
        Assert.True(fleets.TryResolveShip("player2", "player2-2", out var secondShip, out _));

        secondShip!.Hp = 0;
        Assert.Equal("player1", fleets.DetermineLeader());
    }
    [Fact]
    public void ForceEndFinishesTheGameAndStopsAutoTick()
    {
        var session = new GameSession(GameRulesAdapter.BuildSpec(

            "auto", ["player1", "player2"], GameRules.Empty, new SimulationOptions(), autoTickEnabled: true, arenaSpawn: true, fleet: null));
        session.StepTick();
        Assert.True(session.AutoTickEnabled);
        var version = session.Version;

        session.ForceEnd(null, "Administrator force end");
        Assert.Equal(GameStatus.Finished, session.Status);
        Assert.Null(session.WinnerUsername);
        Assert.False(session.AutoTickEnabled);
        Assert.Equal(version + 1, session.Version);
        var forced = Assert.Single(session.LatestSnapshot.Events, e => e.Type == "forced_end");
        Assert.Contains("Administrator force end", forced.Message);
        Assert.Equal("finished", session.LatestSnapshot.Status);
    }
    [Fact]

    public void ForceEndWithAWinnerNamesItInTheSnapshot()
    {
        var session = NewSession("player1", "player2");
        var leader = session.DetermineLeader();
        session.ForceEnd(leader, "Administrator force end");
        Assert.Equal("finished", session.LatestSnapshot.Status);
        Assert.Equal(leader, session.LatestSnapshot.Winner);
    }

}

public sealed class GameDumpReaderTests
{
    private static readonly SimulationOptions Defaults = new();
    private static GameDumpRecord MinimalRecord(string gameId = "restored", string[]? participants = null) => new(
        gameId,
        participants ?? ["player1", "player2"],
        participants is null
            ? [new GameDumpShip("player1", "player1"), new GameDumpShip("player2", "player2")]

            : participants.Select(p => new GameDumpShip(p, p)).ToArray());
    [Fact]
    public void MinimalRecordRestoresADefaultGame()
    {
        var record = MinimalRecord();
        Assert.True(GameDumpReader.TryBuildPlan(record, Defaults, out var spec, out var state, out var error));

        Assert.Null(error);

        Assert.Equal("restored", spec.GameId);
        Assert.False(state.Finished);
        Assert.Equal(0, state.Tick);
        var session = new GameSession(spec, state);

        Assert.Equal(2, session.LatestSnapshot.Ships.Count);
        Assert.All(session.LatestSnapshot.Ships, ship => Assert.Equal(ship.MaxHp, ship.Hp));
    }
    [Fact]

    public void RecordWithFullStateRestoresEveryField()
    {
        var record = MinimalRecord("full") with
        {
            Tick = 77,
            Version = 5,

            Ships =
            [
                new GameDumpShip("player1", "player1", [3, -4], [1, 2], "2 / 8", true, 12, 40, 3, 30, 50) { LastFireTick = 9 },
                new GameDumpShip("player2", "player2", [-5, 6], [0, 0], "0 / 8", false, 7, 40, 1)

            ],

            Projectiles = [new GameDumpProjectile("p-1", "player1", [10, 11], [2, 0], 5, 3)]
        };
        Assert.True(GameDumpReader.TryBuildPlan(record, Defaults, out var spec, out var state, out var error));
        Assert.Equal(77, state.Tick);
        Assert.Equal(5, state.Version);
        Assert.Equal(12, state.Ships[0].Hp);
        Assert.Equal(3, state.Ships[0].X);
        Assert.Equal(new Angle(2, 8).ToString(), state.Ships[0].Angle.ToString());

        Assert.Equal(9, state.Ships[0].LastFireTick);
        Assert.Equal(30, state.Ships[0].Fuel);
        Assert.Equal("p-1", Assert.Single(state.Projectiles).Id);
        Assert.False(state.AutoTick);
        var dumped = MinimalRecord("full");
        var session = new GameSession(GameRulesAdapter.BuildSpec(
            "full", ["player1", "player2"], GameRules.Empty, Defaults, false, true, null));
        session.GetShip("player1").Hp = 11;
        session.SpawnProjectile("player1", new Vector(4, 5), new Vector(1, 1), 3, 2);
        session.PublishSnapshot();
        var wire = JsonSerializer.Deserialize<GameDumpRecord>(JsonSerializer.Serialize(session.BuildDumpRecord()));
        Assert.NotNull(wire);
        Assert.Equal(11, wire.Ships.Single(s => s.ShipId == "player1").Hp);
        Assert.True(GameDumpReader.TryBuildPlan(wire, Defaults, out var spec2, out var state2, out var error2), error2);
        var restored = new GameSession(spec2, state2);

        Assert.Equal(session.Tick, restored.Tick);

        Assert.Equal(session.Version, restored.Version);
        Assert.Equal(
            session.LatestSnapshot.Ships.Select(s => (s.ShipId, s.Hp, s.Position[0], s.Position[1], s.Angle)),
            restored.LatestSnapshot.Ships.Select(s => (s.ShipId, s.Hp, s.Position[0], s.Position[1], s.Angle)));
        Assert.Equal("p-1", Assert.Single(restored.LatestSnapshot.Projectiles).Id);
    }
    [Theory]
    [InlineData("gameId")]
    [InlineData("keyShapedId")]

    [InlineData("participants")]
    [InlineData("duplicateParticipants")]
    [InlineData("noShips")]
    [InlineData("shipOfStranger")]
    [InlineData("noDefaultShip")]
    [InlineData("hpAboveMax")]
    [InlineData("negativeTick")]
    [InlineData("badStatus")]

    [InlineData("foreignWinner")]
    [InlineData("strangerProjectile")]
    [InlineData("negativeDamage")]
    public void InvalidRecordIsRejected(string kind)
    {
        var record = kind switch
        {
            "gameId" => MinimalRecord(""),
            "keyShapedId" => MinimalRecord(EntityKey.ForGame("x").Text),
            "participants" => MinimalRecord(participants: []),
            "duplicateParticipants" => MinimalRecord("dup", ["player1", "player1"]),

            "noShips" => MinimalRecord() with { Ships = [] },
            "shipOfStranger" => MinimalRecord() with { Ships = [new GameDumpShip("player1", "stranger"), new GameDumpShip("player2", "player2")] },
            "noDefaultShip" => MinimalRecord() with { Ships = [new GameDumpShip("player1-2", "player1"), new GameDumpShip("player2", "player2")] },
            "hpAboveMax" => MinimalRecord() with { Ships = [new GameDumpShip("player1", "player1") { Hp = 99, MaxHp = 10 }, new GameDumpShip("player2", "player2")] },
            "negativeTick" => MinimalRecord() with { Tick = -1 },
            "badStatus" => MinimalRecord() with { Status = "paused" },
            "foreignWinner" => MinimalRecord() with { WinnerUsername = "someone-else" },
            "strangerProjectile" => MinimalRecord() with { Projectiles = [new GameDumpProjectile("p-1", "stranger", null, null, 3, 1)] },
            _ => MinimalRecord() with { Projectiles = [new GameDumpProjectile("p-1", "player1", null, null, 3, -1)] }
        };
        Assert.False(GameDumpReader.TryBuildPlan(record, Defaults, out var spec, out var state, out var error));
        Assert.NotNull(error);
        Assert.Null(spec);
        Assert.Null(state);
    }
    [Fact]
    public void FinishedGameNeedsNoWinnerButKeepsIt()
    {
        var finished = MinimalRecord() with { Status = "finished", WinnerUsername = "player2" };
        Assert.True(GameDumpReader.TryBuildPlan(finished, Defaults, out _, out var state, out var error));
        Assert.True(state.Finished);
        Assert.Equal("player2", state.Winner);
        var ticking = finished with { AutoTick = true };
        Assert.True(GameDumpReader.TryBuildPlan(ticking, Defaults, out var spec, out var restoredState, out _));
        Assert.True(new GameSession(spec, restoredState).AutoTickEnabled is false);
    }
    [Fact]
    public void DumpedRulesAreValidatedAndApplied()
    {
        var rules = new GameDumpRules(100, 100, 100, 5, new GameDumpProjectileRules(5, 1, 10), false,
            new Dictionary<string, GameDumpShipRules>
            {

                ["player1"] = new GameDumpShipRules(60, 3, null, 1, 3, 4, 16, 8),
                ["player2"] = new GameDumpShipRules(25, 2, null, 1, null, null, null, null)

            });
        var record = MinimalRecord("rules") with { Rules = rules };
        Assert.True(GameDumpReader.TryBuildPlan(record, Defaults, out var spec, out _, out var error), error);
        Assert.Equal(60, spec.EffectiveRules.ForShip("player1").InitialHp);

        Assert.Equal(3, spec.EffectiveRules.ForShip("player1").SpawnX);
        Assert.Equal(100, spec.EffectiveRules.ArenaHalfWidth);
        var missingShip = record with { Rules = rules with { Ships = new Dictionary<string, GameDumpShipRules> { ["player1"] = new(60, 3, null, 1, null, null, null, null) } } };
        Assert.False(GameDumpReader.TryBuildPlan(missingShip, Defaults, out _, out _, out var missingError));
        Assert.Contains("player2", missingError);
        var outsideArena = record with
        {

            Rules = rules with
            {
                Ships = new Dictionary<string, GameDumpShipRules>
                {
                    ["player1"] = new GameDumpShipRules(60, 3, null, 1, 100, 4, 16, 8),

                    ["player2"] = new GameDumpShipRules(25, 2, null, 1, null, null, null, null)
                }
            }
        };
        Assert.False(GameDumpReader.TryBuildPlan(outsideArena, Defaults, out _, out _, out var spawnError));
        Assert.Contains("outside the arena", spawnError);
    }

    [Fact]
    public void DumpReaderHandlesOrderedShipsRulesAndFuel()
    {
        var ordered = MinimalRecord("ordered") with
        {
            Ships =
            [
                new GameDumpShip("player1-2", "player1"),
                new GameDumpShip("player1", "player1"),
                new GameDumpShip("player2", "player2")
            ]
        };
        Assert.True(GameDumpReader.TryBuildPlan(ordered, Defaults, out _, out _, out _));

        var emptyRules = MinimalRecord("empty-rules") with
        {
            Rules = new GameDumpRules(1, 1, 1, 0, new GameDumpProjectileRules(1, 1, 1), false, new Dictionary<string, GameDumpShipRules>())
        };
        Assert.False(GameDumpReader.TryBuildPlan(emptyRules, Defaults, out _, out _, out var emptyError));
        Assert.Contains("rules.ships", emptyError);

        var outOfRange = MinimalRecord("range") with
        {
            Rules = new GameDumpRules(0, 1, 1, 0, new GameDumpProjectileRules(1, 1, 1), false,
                new Dictionary<string, GameDumpShipRules>
                {
                    ["player1"] = new(100, 3, null, 1, null, null, null, null),
                    ["player2"] = new(100, 3, null, 1, null, null, null, null)
                })
        };
        Assert.False(GameDumpReader.TryBuildPlan(outOfRange, Defaults, out _, out _, out var rangeError));
        Assert.Contains("out of range", rangeError);

        var noFuel = MinimalRecord("fuel") with
        {
            Rules = new GameDumpRules(120, 22, 14, 10, new GameDumpProjectileRules(3, 20, 20), false,
                new Dictionary<string, GameDumpShipRules>
                {
                    ["player1"] = new(100, 3, null, 1, null, null, null, null),
                    ["player2"] = new(100, 3, null, 1, null, null, null, null)
                })
        };
        Assert.True(GameDumpReader.TryBuildPlan(noFuel, Defaults, out _, out _, out _));

        var zeroAngle = MinimalRecord("angle") with
        {
            Ships = [new GameDumpShip("player1", "player1") { Angle = "1/0" }, new GameDumpShip("player2", "player2")]
        };
        Assert.False(GameDumpReader.TryBuildPlan(zeroAngle, Defaults, out _, out _, out var angleError));
        Assert.NotNull(angleError);
    }
}
