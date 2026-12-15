using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.CommandProcessing.SystemHandlers;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;

/// <summary>Entity keys: one FNV-1a hash per game/user, canonical text form and parsing.</summary>
public sealed class EntityKeyTests
{
    [Fact]
    public void GameKeyIsFnv1aHashWithCanonicalText()
    {
        var key = EntityKey.ForGame("a");

        // Published FNV-1a 64 test vector for "a".
        Assert.Equal(0xaf63dc4c8601ec8c, key.Hash);
        Assert.Equal('g', key.Kind);
        Assert.Equal("a", key.Name);
        Assert.Equal("g.af63dc4c8601ec8c", key.Text);
        Assert.Equal(key.Text, key.ToString());
        Assert.Equal(0xaf63dc4c8601ec8c, EntityKey.HashOf("a"));

        Assert.True(EntityKey.TryParse(key.Text, out var parsed));
        Assert.Equal(key.Hash, parsed.Hash);
        Assert.Equal('g', parsed.Kind);
        Assert.Equal(string.Empty, parsed.Name);
        Assert.Equal(key.Text, parsed.Text);
        Assert.True(EntityKey.IsKeyText(key.Text));
    }

    [Fact]
    public void UserKeyIsDistinctFromGameKeyOfSameText()
    {
        var user = EntityKey.ForUser("player1");
        var game = EntityKey.ForGame("player1");

        Assert.Equal('u', user.Kind);
        Assert.StartsWith("u.", user.Text);
        Assert.Equal(game.Hash, user.Hash);
        Assert.NotEqual(game.Text, user.Text);

        Assert.True(EntityKey.TryParse(user.Text, out var parsed));
        Assert.Equal('u', parsed.Kind);
        Assert.Equal(string.Empty, default(EntityKey).ToString());
    }

    [Theory]
    [InlineData("g.AF63DC4C8601EC8C")] // uppercase hex is not a key
    [InlineData("g.af63dc4c8601ec8")] // 15 digits
    [InlineData("g.af63dc4c8601ec8cc")] // 17 digits
    [InlineData("x.af63dc4c8601ec8c")] // unknown kind
    [InlineData("g:af63dc4c8601ec8c")] // wrong separator
    [InlineData("g.af63dc4c8601ec8g")] // not hex
    [InlineData("g.af63dc4c8601ec80zz")]
    [InlineData(" g.af63dc4c8601ec8c")]
    [InlineData("")]
    [InlineData("match-42")]
    [InlineData("g.")]
    public void AnythingElseIsAName(string text)
    {
        Assert.False(EntityKey.TryParse(text, out _));
        Assert.False(EntityKey.IsKeyText(text));
    }

    [Fact]
    public void NullIsAName()
    {
        Assert.False(EntityKey.TryParse(null, out _));
        Assert.False(EntityKey.IsKeyText(null));
    }
}

/// <summary>Routing table: game key → worker partition, written at registration and by migrations.</summary>
public sealed class HashRoutingTableTests
{
    [Fact]
    public void PartitionCountMustBePositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HashRoutingTable(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HashRoutingTable(-1));
        Assert.Throws<ArgumentException>(() => new HashRoutingTable(2).Resolve(string.Empty));
    }

    [Fact]
    public void ResolveByNameIsStableAndEqualsHashModuloPartitionCount()
    {
        var table = new HashRoutingTable(4);

        var expected = (int)(EntityKey.HashOf("alpha") % 4UL);
        Assert.Equal(expected, table.Resolve("alpha"));
        Assert.Equal(expected, table.Resolve("alpha"));
        Assert.Equal(expected, table.PartitionOf(EntityKey.ForGame("alpha")));
        Assert.Equal((ulong)expected, EntityKey.ForGame("alpha").Hash % 4UL);
    }

    [Fact]
    public void RegisteredRowIsFoundByNameAndByKey()
    {
        var table = new HashRoutingTable(4);

        Assert.True(table.TryRegister("alpha", out var route, out var error));
        Assert.Null(error);
        Assert.Equal(1, table.Count);
        Assert.Equal("alpha", route.Key.Name);

        var key = EntityKey.ForGame("alpha");
        Assert.Equal(route.Partition, table.Resolve(key.Text));
        Assert.Equal(route.Partition, table.PartitionOf(key));

        Assert.True(table.TryGet("alpha", out var byName));
        Assert.Equal(route, byName);
        Assert.True(table.TryGet(key.Text, out var byKey));
        Assert.Equal(route, byKey);
    }

    [Fact]
    public void UnknownGameFallsBackToHashModulo()
    {
        var table = new HashRoutingTable(4);
        var key = EntityKey.ForGame("never-registered");

        Assert.Equal((int)(key.Hash % 4UL), table.Resolve(key.Text));
        Assert.False(table.TryGet(key.Text, out _));
        Assert.False(table.TryGet("nobody", out _));
        Assert.Equal(0, table.Count);
    }

    [Fact]
    public void RegisterIsIdempotentAndKeepsMigratedPartition()
    {
        var table = new HashRoutingTable(4);
        Assert.True(table.TryRegister("alpha", out var first, out _));

        var target = (first.Partition + 1) % 4;
        Assert.True(table.TryReassign(first.Key, target));
        Assert.Equal(target, table.Resolve("alpha"));
        Assert.Equal(1, table.Count);

        // Re-registering never moves a game back to its hash % partitions slot.
        Assert.True(table.TryRegister("alpha", out var again, out _));
        Assert.Equal(target, again.Partition);
    }

    [Fact]
    public void ReassignValidatesPartitionAndRegisteredKey()
    {
        var table = new HashRoutingTable(4);
        Assert.True(table.TryRegister("alpha", out var route, out _));

        Assert.Throws<ArgumentOutOfRangeException>(() => table.TryReassign(route.Key, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.TryReassign(route.Key, -1));

        Assert.False(table.TryReassign(EntityKey.ForGame("unknown"), 1));
        Assert.False(table.TryReassign(EntityKey.ForUser("alpha"), 1));
    }

    [Fact]
    public void RegistrationRejectsBlankGameId()
    {
        var table = new HashRoutingTable(4);
        Assert.Throws<ArgumentException>(() => table.TryRegister(" ", out _, out _));
    }
}

/// <summary>Registry: games and users are stored under their keys at game start.</summary>
public sealed class GameRegistryKeyTests
{
    private static InMemoryGameRegistry NewRegistry(int partitions = 3) =>
        new(new SimulationOptions(), new HashRoutingTable(partitions));

    private static GameRules RulesWithObjects(Dictionary<string, ShipObjectRules> objects) =>
        new(null, null, null, null, null, null, objects);

    [Fact]
    public void DefaultGameIsKnownUnderItsGameKey()
    {
        var registry = NewRegistry();
        var gameKey = EntityKey.ForGame("match-42");

        Assert.True(registry.Exists("match-42"));
        Assert.True(registry.Exists(gameKey.Text));
        Assert.True(registry.TryResolveGame(gameKey.Text, out var session));
        Assert.True(registry.TryResolveGame("match-42", out var byName));
        Assert.Same(session, byName);
        Assert.False(session.IsMigrating);
        Assert.Equal(gameKey.Text, session.GameKey.Text);

        Assert.True(registry.TryGetSnapshot(gameKey.Text, out var snapshot));
        Assert.Equal(gameKey.Text, snapshot.GameKey);
        Assert.Equal("match-42", snapshot.GameId);
    }

    [Fact]
    public void ParticipantsAreRegisteredUnderUserKeys()
    {
        var registry = NewRegistry();
        Assert.True(registry.TryResolveGame("match-42", out var session));

        Assert.Equal(2, session.UserKeys.Count);
        var playerKey = session.UserKeys["player1"];
        Assert.Matches("^u\\.[0-9a-f]{16}$", playerKey);

        Assert.True(registry.IsParticipant("match-42", "player1"));
        Assert.True(registry.IsParticipant("match-42", playerKey));
        Assert.False(registry.IsParticipant("match-42", "outsider"));
        Assert.False(registry.IsParticipant("missing", "player1"));

        Assert.True(session.TryResolveParticipant(playerKey, out var username));
        Assert.Equal("player1", username);
        Assert.True(session.TryResolveParticipant("player2", out username));
        Assert.Equal("player2", username);
    }

    [Fact]
    public void KeysOfOtherKindOrUnknownAreRejected()
    {
        var registry = NewRegistry();
        Assert.True(registry.TryResolveGame("match-42", out var session));

        // A user key is not a game.
        Assert.False(registry.TryResolveGame(session.UserKeys["player1"], out _));
        // A game key is not a user of the game.
        Assert.False(session.TryResolveParticipant(session.GameKey.Text, out _));
        // A key nobody was registered under.
        Assert.False(registry.TryResolveGame(EntityKey.ForGame("missing").Text, out _));
        Assert.False(registry.TryResolveGame("missing", out _));
        Assert.False(registry.TryResolveGame(string.Empty, out _));
        Assert.False(registry.TryResolveGame(null, out _));
        Assert.False(session.TryResolveParticipant("outsider", out _));
        Assert.False(session.TryResolveParticipant(EntityKey.ForUser("player1-x").Text, out _));
    }

    [Fact]
    public void ReservedKeyShapedNamesAreRejected()
    {
        var registry = NewRegistry();

        Assert.Throws<ArgumentException>(() =>
            registry.TryRegisterGame(EntityKey.ForGame("x").Text, ["player1"]));
        Assert.Throws<ArgumentException>(() =>
            registry.TryRegisterGame("fair-game", [EntityKey.ForUser("y").Text, "player2"]));
    }

    [Fact]
    public void SameNameCannotBeRegisteredTwice()
    {
        var registry = NewRegistry();
        Assert.True(registry.TryRegisterGame("duel", ["player1", "player2"]));
        Assert.False(registry.TryRegisterGame("duel", ["player1", "player3"]));
        Assert.Contains("duel", registry.GetGameIds());
    }

    [Fact]
    public void GameWithoutRoutingTableResolvesByHash()
    {
        var registry = new InMemoryGameRegistry(new SimulationOptions());
        Assert.True(registry.TryResolveGame("match-42", out var session));
        Assert.Matches("^g\\.[0-9a-f]{16}$", session.GameKey.Text);
        Assert.True(registry.TryGetGame("match-42", out var same));
        Assert.Same(session, same);
        Assert.False(registry.TryGetGame("missing", out _));
        Assert.Empty(registry.GetAutoTickGames());
        Assert.Equal(["match-42"], registry.GetGameIds());
    }
}

/// <summary>Game session: participant lookup by key, migration state, per-ship spawn.</summary>
public sealed class GameSessionKeyTests
{
    private static GameRules NoRules => new(null, null, null, null, null, null, null);

    private static GameSession NewSession(string gameId = "m-1", params string[] participants) =>
        new(GameRulesAdapter.BuildSpec(
            gameId,
            participants.Length > 0 ? participants : ["player1", "player2"],
            NoRules,
            new SimulationOptions(),
            autoTickEnabled: false,
            arenaSpawn: false,
            null));

    // Snapshots are published by the registry, so spawn tests register their game there.
    private static (InMemoryGameRegistry Registry, GameStateSnapshot Snapshot) Register(
        string gameId, bool arenaSpawn, Dictionary<string, ShipObjectRules> objects)
    {
        var registry = new InMemoryGameRegistry(new SimulationOptions(), new HashRoutingTable(4));
        Assert.True(registry.TryRegisterGame(
            gameId,
            ["player1", "player2"],
            autoTickEnabled: false,
            arenaSpawn: arenaSpawn,
            rules: new GameRules(null, null, null, null, null, null, objects)));
        Assert.True(registry.TryGetSnapshot(gameId, out var snapshot));
        Assert.NotNull(snapshot);
        return (registry, snapshot);
    }

    [Fact]
    public void MigrationStateGoesFrozenThenBack()
    {
        var session = NewSession();
        var now = DateTimeOffset.UtcNow;

        Assert.Null(session.MigrationTarget);
        Assert.False(session.TryBeginMigration(2, 2, now)); // same partition is not a migration
        Assert.True(session.TryBeginMigration(2, 5, now));
        Assert.True(session.IsMigrating);
        Assert.Equal(new GameMigrationTarget(2, 5, now), session.MigrationTarget);
        Assert.False(session.TryBeginMigration(2, 1, now)); // already migrating

        session.AbortMigration();
        Assert.False(session.IsMigrating);
        Assert.Null(session.MigrationTarget);

        Assert.True(session.TryBeginMigration(2, 5, now));
        session.CompleteMigration();
        Assert.False(session.IsMigrating);
        Assert.Null(session.MigrationTarget);
    }

    [Fact]
    public void ParticipantLookupByUserKeyHashOnly()
    {
        var session = NewSession();

        Assert.True(session.TryResolveParticipant(session.UserKeys["player2"], out var username));
        Assert.Equal("player2", username);
        Assert.True(session.HasParticipant(session.UserKeys["player1"]));
        Assert.True(session.HasParticipant("player1"));
        Assert.False(session.HasParticipant(session.GameKey.Text));
        Assert.False(session.HasParticipant("player1-ghost"));

        // A user key nobody was registered under hashes to an empty row.
        Assert.False(session.TryResolveParticipant(EntityKey.ForUser("outsider").Text, out _));
    }

    [Fact]
    public void CustomSpawnIsHonouredWithoutArenaSpawn()
    {
        var (_, snapshot) = Register("spawn", arenaSpawn: false, new Dictionary<string, ShipObjectRules>
        {
            ["player1"] = new(50, null, SpawnX: 10, SpawnY: -3, SpawnAngle: (2, 8))
        });

        var custom = snapshot!.Ships.Single(s => s.ShipId == "player1");
        Assert.Equal(new[] { 10, -3 }, custom.Position);
        Assert.Equal("1/4", custom.Angle.Replace(" ", string.Empty)); // 2/8 нормализовано GCD до 1/4
        Assert.False(custom.IsActive);

        // A ship without custom spawn stays where it was.
        var plain = snapshot.Ships.Single(s => s.ShipId == "player2");
        Assert.Equal(new[] { 0, 0 }, plain.Position);
        Assert.False(plain.IsActive);
    }

    [Fact]
    public void ArenaSpawnWithCustomShipKeepsCustomCoordinates()
    {
        var (_, snapshot) = Register("arena-spawn", arenaSpawn: true, new Dictionary<string, ShipObjectRules>
        {
            ["player1"] = new(null, null, -1, 1, (6, 8))
        });

        var custom = snapshot!.Ships.Single(s => s.ShipId == "player1");
        Assert.Equal(new[] { -1, 1 }, custom.Position);
        Assert.Equal("3/4", custom.Angle.Replace(" ", string.Empty)); // 6/8 нормализовано GCD до 3/4
        Assert.True(custom.IsActive);

        // The ship without custom spawn gets the default side layout and is active.
        var plain = snapshot.Ships.Single(s => s.ShipId == "player2");
        Assert.NotEqual(new[] { 0, 0 }, plain.Position);
        Assert.True(plain.IsActive);
    }

    [Fact]
    public void ResetReturnsShipsToTheirSpawnPoints()
    {
        var (registry, _) = Register("reset", arenaSpawn: true, new Dictionary<string, ShipObjectRules>
        {
            ["player1"] = new(null, null, 5, 5)
        });
        Assert.True(registry.TryGetGame("reset", out var session));
        Assert.NotNull(session);
        session.ResetArena(enableAutoTick: true);

        Assert.True(registry.TryGetSnapshot("reset", out var snapshot));
        Assert.Equal(new[] { 5, 5 }, snapshot!.Ships.Single(s => s.ShipId == "player1").Position);
    }
}

/// <summary>Migration journal: newest first, bounded capacity.</summary>
public class InMemoryGameMigrationJournalTests
{
    [Fact]
    public void RecordsAreNewestFirstAndTrimmed()
    {
        var journal = new InMemoryGameMigrationJournal(capacity: 2);
        Assert.Empty(journal.GetRecent());

        var t0 = DateTimeOffset.UtcNow;
        journal.Record(new GameMigrationRecord("a", 0, 1, t0, t0));
        journal.Record(new GameMigrationRecord("b", 1, 2, t0.AddSeconds(1), t0.AddSeconds(1)));
        journal.Record(new GameMigrationRecord("c", 2, 0, t0.AddSeconds(2), t0.AddSeconds(2)));

        var recent = journal.GetRecent();
        Assert.Equal(["c", "b"], recent.Select(r => r.GameId));
        Assert.Equal(2, recent[0].FromPartition);
    }

    [Fact]
    public void InvalidCapacityIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryGameMigrationJournal(0));
        Assert.Equal(InMemoryGameMigrationJournal.DefaultCapacity,
            new InMemoryGameMigrationJournal().GetRecent().Count + InMemoryGameMigrationJournal.DefaultCapacity);
    }
}

/// <summary>Migration barrier handler: re-points the routing row and unfreezes the game.</summary>
public sealed class MigrateGameSystemCommandHandlerTests
{
    private const string GameId = "m-1";
    private static readonly DateTimeOffset CompletedAt = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private static CommandPayload Payload => new(SystemCommandTypes.MigrateGame, JsonDocument.Parse("{}").RootElement.Clone());

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => CompletedAt;
    }

    // Keeps the level of what was logged, to tell a slow migration from a normal one.
    private sealed class LevelLogger : ILogger<MigrateGameSystemCommandHandler>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }

    [Theory]
    [InlineData(200, LogLevel.Information)]
    [InlineData(5_000, LogLevel.Warning)]
    public void LatencyOfTheMigrationIsLogged(double latencyMs, LogLevel expectedLevel)
    {
        var (session, table, journal, _) = NewFixture();
        Assert.True(table.TryGet(GameId, out var route));
        Assert.True(session.TryBeginMigration(route.Partition, (route.Partition + 1) % 4, CompletedAt.AddMilliseconds(-latencyMs)));
        var logger = new LevelLogger();
        var handler = new MigrateGameSystemCommandHandler(table, journal, new FixedTimeProvider(), logger);

        Assert.True(handler.TryExecute(session, Payload, out var error));

        Assert.Null(error);
        Assert.Equal([expectedLevel], logger.Levels);
    }

    // A session that was registered through a registry and therefore owns a routing row.
    private static (GameSession Session, HashRoutingTable Table, InMemoryGameMigrationJournal Journal, MigrateGameSystemCommandHandler Handler)
        NewFixture()
    {
        var table = new HashRoutingTable(4);
        var journal = new InMemoryGameMigrationJournal();
        var registry = new InMemoryGameRegistry(new SimulationOptions(), table);
        Assert.True(registry.TryRegisterGame(GameId, ["player1", "player2"]));
        Assert.True(registry.TryGetGame(GameId, out var session));
        return (session!, table, journal, new MigrateGameSystemCommandHandler(table, journal, new FixedTimeProvider()));
    }

    // A session built by hand: the routing table has no row for it.
    private static GameSession NewLooseSession() => new(GameRulesAdapter.BuildSpec(
        GameId, ["player1"], new GameRules(null, null, null, null, null, null, null), new SimulationOptions(), false, false, null));

    private static MigrateGameSystemCommandHandler LooseHandler(IRoutingTable table, InMemoryGameMigrationJournal journal) =>
        new(table, journal, new FixedTimeProvider());

    [Fact]
    public void CommandTypeIsMigrateGame()
    {
        var handler = NewFixture().Handler;
        Assert.Equal(SystemCommandTypes.MigrateGame, handler.CommandType);
    }

    [Fact]
    public void WithoutMigrationTargetFailsWithoutTouchingState()
    {
        var (session, _, journal, handler) = NewFixture();

        Assert.False(handler.TryExecute(session, Payload, out var error));
        Assert.Equal("Game is not being migrated.", error);
        Assert.Empty(journal.GetRecent());
        Assert.False(session.IsMigrating);
        Assert.Null(session.MigrationTarget);
    }

    [Fact]
    public void MissingRoutingRowAbortsMigration()
    {
        var session = NewLooseSession();
        Assert.True(session.TryBeginMigration(0, 2, CompletedAt));
        var journal = new InMemoryGameMigrationJournal();
        var handler = LooseHandler(new HashRoutingTable(4), journal);

        Assert.False(handler.TryExecute(session, Payload, out var error));
        Assert.Contains("not registered in the routing table", error);
        Assert.False(session.IsMigrating);
        Assert.Null(session.MigrationTarget);
        Assert.Empty(journal.GetRecent());
    }

    [Fact]
    public void SuccessRepointsRowUnfreezesAndJournals()
    {
        var (session, table, journal, handler) = NewFixture();
        Assert.True(table.TryGet(GameId, out var route));
        var requestedAt = CompletedAt.AddHours(-1);
        var target = (route.Partition + 1) % 4;
        Assert.True(session.TryBeginMigration(route.Partition, target, requestedAt));

        Assert.True(handler.TryExecute(session, Payload, out var error));
        Assert.Null(error);

        Assert.Equal(target, table.Resolve(GameId));
        Assert.Equal(target, table.PartitionOf(session.GameKey));
        Assert.Equal(2, table.Count); // the registry's own match-42 and the game under test
        Assert.False(session.IsMigrating);
        Assert.Null(session.MigrationTarget);

        var record = journal.GetRecent().Single();
        Assert.Equal(GameId, record.GameId);
        Assert.Equal(route.Partition, record.FromPartition);
        Assert.Equal(target, record.ToPartition);
        Assert.Equal(requestedAt, record.RequestedAt);
        Assert.Equal(CompletedAt, record.CompletedAt);
    }

    [Fact]
    public void FailureInRoutingTableUnfreezesAndRethrows()
    {
        var session = NewLooseSession();
        Assert.True(session.TryBeginMigration(0, 1, CompletedAt));
        var handler = LooseHandler(new ThrowingRoutingTable(), new InMemoryGameMigrationJournal());

        Assert.Throws<InvalidOperationException>(() => handler.TryExecute(session, Payload, out _));
        Assert.False(session.IsMigrating);
        Assert.Null(session.MigrationTarget);
    }

    private sealed class ThrowingRoutingTable : IRoutingTable
    {
        public int PartitionCount => 4;
        public int Count => 0;

        public int Resolve(string gameIdOrKey) => 0;

        public int PartitionOf(in EntityKey key) => 0;

        public bool TryGet(string gameIdOrKey, [NotNullWhen(true)] out GameRoute? route)
        {
            route = null;
            return false;
        }

        public bool TryRegister(string gameId, [NotNullWhen(true)] out GameRoute? route, [NotNullWhen(false)] out string? error)
        {
            route = null;
            error = "not supported";
            return false;
        }

        public bool TryReassign(in EntityKey key, int partition) => throw new InvalidOperationException("routing table is down");

        public bool IsPartitionStopped(int partition) => false;

        public void SetPartitionStopped(int partition, bool stopped) => throw new InvalidOperationException("routing table is down");

        public int RunningPartitionCount => PartitionCount;
    }
}

/// <summary>System command dispatcher as the admission gate during a migration.</summary>
public sealed class SystemCommandDispatcherTests
{
    private sealed class Fixture
    {
        public PartitionedCommandQueue Queue { get; }
        public HashRoutingTable RoutingTable { get; } = new(2);
        public InMemoryCommandStatusStore StatusStore { get; } = new(1024);
        public InMemoryGameRegistry Games { get; }

        public Fixture(int capacityPerWorker = 4)
        {
            var options = Options.Create(new ServerOptions
            {
                Workers = { WorkerCount = 2 },
                Queue = { CapacityPerWorker = capacityPerWorker, FullPolicy = QueueFullPolicy.Reject }
            });
            Queue = new PartitionedCommandQueue(options);
            Games = new InMemoryGameRegistry(options.Value.Simulation, RoutingTable);
        }

        public SystemCommandDispatcher NewDispatcher() => new(
            Queue,
            new MonotonicSequenceGenerator(),
            RoutingTable,
            StatusStore,
            Games,
            TimeProvider.System);

        public async Task<SystemCommandDispatchResult> Dispatch(string type, object? args = null, bool trackStatus = true) =>
            await NewDispatcher().DispatchAsync("match-42", type, args, CancellationToken.None, trackStatus);
    }

    [Fact]
    public async Task TickIsQueuedIntoTheGamesPartitionAndTracked()
    {
        var fixture = new Fixture();
        var partition = fixture.RoutingTable.Resolve("match-42");

        var dispatched = await fixture.Dispatch("Tick");
        Assert.Equal(QueueEnqueueOutcome.Enqueued, dispatched.Outcome);
        Assert.NotNull(dispatched.CommandId);
        Assert.Equal(partition, dispatched.RoutingHash);

        Assert.True(fixture.Queue.GetPartitionReader(partition).TryRead(out var queued));
        Assert.True(queued.IsSystemCommand);
        Assert.Equal("__system__", queued.Envelope.Username);
        Assert.Equal("match-42", queued.Envelope.GameId);
        Assert.Equal("Tick", queued.Envelope.Command.Type);
        Assert.Equal("{}", queued.Envelope.Command.Args.GetRawText());

        Assert.True(fixture.StatusStore.TryGet(dispatched.CommandId, out var record));
        Assert.Equal(CommandExecutionStatus.Queued, record.Status);
    }

    [Fact]
    public async Task ArgsAreSerializedIntoTheCommandPayload()
    {
        var fixture = new Fixture();
        var dispatched = await fixture.Dispatch("SetAutoTick", new { enabled = true });

        Assert.Equal(QueueEnqueueOutcome.Enqueued, dispatched.Outcome);
        Assert.True(fixture.Queue.GetPartitionReader(dispatched.RoutingHash!.Value).TryRead(out var queued));
        Assert.True(queued.Envelope.Command.Args.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task SystemCommandsAreBlockedWhileTheGameIsMigrating()
    {
        var fixture = new Fixture();
        Assert.True(fixture.Games.TryResolveGame("match-42", out var session));
        var from = fixture.RoutingTable.PartitionOf(session.GameKey);
        Assert.True(session.TryBeginMigration(from, (from + 1) % 2, DateTimeOffset.UtcNow));

        var blocked = await fixture.Dispatch("Tick");
        Assert.Equal(QueueEnqueueOutcome.Blocked, blocked.Outcome);
        Assert.Null(blocked.CommandId);
        Assert.Equal(0, fixture.Queue.GetPartitionStats().Sum(s => s.Depth));

        var reset = await fixture.Dispatch("ResetArena", new { auto_tick = true });
        Assert.Equal(QueueEnqueueOutcome.Blocked, reset.Outcome);
        Assert.Null(reset.RoutingHash);
        Assert.Null(reset.Ack);

        // The barrier itself is the only system command that may be queued, and it goes to the
        // game's current partition.
        var barrier = await fixture.Dispatch(SystemCommandTypes.MigrateGame);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, barrier.Outcome);
        Assert.Equal(from, barrier.RoutingHash);
    }

    [Fact]
    public async Task ShuttingDownQueueRejectsEverything()
    {
        var fixture = new Fixture();
        fixture.Queue.Complete();

        var dispatched = await fixture.Dispatch("Tick");
        Assert.Equal(QueueEnqueueOutcome.ShuttingDown, dispatched.Outcome);
        Assert.Null(dispatched.CommandId);
    }

    [Fact]
    public async Task FullQueueReportsQueueFullAndDropsStatus()
    {
        var fixture = new Fixture(capacityPerWorker: 1);
        var partition = fixture.RoutingTable.Resolve("match-42");

        var first = await fixture.Dispatch("Tick");
        Assert.Equal(QueueEnqueueOutcome.Enqueued, first.Outcome);
        var second = await fixture.Dispatch("Tick");
        Assert.Equal(QueueEnqueueOutcome.QueueFull, second.Outcome);
        Assert.Null(second.CommandId);
        Assert.False(fixture.StatusStore.TryGet("sys-unknown", out _));

        fixture.Queue.GetPartitionReader(partition).TryRead(out _);
        var untracked = await fixture.Dispatch("Tick", trackStatus: false);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, untracked.Outcome);
    }

    [Fact]
    public async Task CancelledRequestReportsClientCancelled()
    {
        var fixture = new Fixture();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var dispatched = await fixture.NewDispatcher().DispatchAsync("match-42", "Tick", null, cts.Token);
        Assert.Equal(QueueEnqueueOutcome.ClientCancelled, dispatched.Outcome);
        Assert.Null(dispatched.CommandId);
    }
}

/// <summary>Per-ship spawn coordinates and heading in the rules file.</summary>
public sealed class SpawnRulesTests
{
    private const string RulesWithSpawn = """
        {
          "objects": {
            "player1": { "initial_hp": 50, "spawn": [-5, 3], "angle": "6/8" },
            "player1-2": { "spawn": [0, 0] },
            "player2": { "fuel": 40, "angle": "3/8" }
          }
        }
        """;

    [Fact]
    public void SpawnAndAngleAreParsed()
    {
        Assert.True(GameRulesParser.TryParse(RulesWithSpawn, out var parsedRules, out var error));
        Assert.Null(error);
        var rules = parsedRules ?? throw new InvalidOperationException("Rules must parse.");
#pragma warning disable CS8602 // Assert.True guarantees the TryParse contract; the compiler cannot track it through the assert.

        var player1 = rules.Objects["player1"];
        Assert.Equal(50, player1.InitialHp);
        Assert.Equal(-5, player1.SpawnX);
        Assert.Equal(3, player1.SpawnY);
        Assert.Equal((6, 8), player1.SpawnAngle);

        var second = rules.Objects["player1-2"];
        Assert.Null(second.InitialHp);
        Assert.Equal(0, second.SpawnX);
        Assert.Equal(0, second.SpawnY);
        Assert.Null(second.SpawnAngle);

        var player2 = rules.Objects["player2"];
        Assert.Equal(40, player2.Fuel);
        Assert.Null(player2.SpawnX);
        Assert.Equal((3, 8), player2.SpawnAngle);
#pragma warning restore CS8602
    }

    [Fact]
    public void AngleToleratesSpacesAroundTheSlash()
    {
        Assert.True(GameRulesParser.TryParse("""{"objects":{"p1":{"angle":" 4 / 8 "}}}""", out var parsed, out _));
        var rules = parsed ?? throw new InvalidOperationException("Rules must parse.");
#pragma warning disable CS8602
        Assert.Equal((4, 8), rules.Objects["p1"].SpawnAngle);
#pragma warning restore CS8602
    }

    [Theory]
    [InlineData("""{"objects":{"p1":{"spawn":[1,2,3]}}}""")]
    [InlineData("""{"objects":{"p1":{"spawn":[1]}}}""")]
    [InlineData("""{"objects":{"p1":{"spawn":["1",2]}}}""")]
    [InlineData("""{"objects":{"p1":{"spawn":[1.5,2]}}}""")]
    [InlineData("""{"objects":{"p1":{"spawn":"1,2"}}}""")]
    [InlineData("""{"objects":{"p1":{"spawn":null}}}""")]
    public void MalformedSpawnIsRejected(string text)
    {
        Assert.False(GameRulesParser.TryParse(text, out _, out var error));
        Assert.Equal("objects.p1 'spawn' must be an array of two 32-bit integers [x, y].", error);
    }

    [Theory]
    [InlineData("""{"objects":{"p1":{"angle":4}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"4/8/8"}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"-1/8"}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"1/0"}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"x/4"}}}""")]
    public void MalformedAngleIsRejected(string text)
    {
        Assert.False(GameRulesParser.TryParse(text, out _, out var error));
        Assert.Equal("objects.p1 'angle' must be a non-negative fraction \"a/b\" with a positive denominator b.", error);
    }

    [Theory]
    [InlineData("""{"objects":{"p1":{"angle":"8/8"}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"2/4"}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"4 / 4"}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"3/2"}}}""")]
    public void FractionalAngleIsAccepted(string text)
    {
        // Дробные углы: полный оборот = 1, так что 8/8 и 2/4 (= 1/2) — валидные заголовки.
        Assert.True(GameRulesParser.TryParse(text, out var rules, out _));
        Assert.NotNull(rules);
    }


    [Theory]
    [InlineData("""{"objects":{"p1":{"spawn":[1,2],"speed":5}}}""")]
    [InlineData("""{"objects":{"p1":{"angle":"1/8","heading":"n"}}}""")]
    public void UnknownObjectPropertyIsNamedInTheError(string text)
    {
        Assert.False(GameRulesParser.TryParse(text, out _, out var error));
        Assert.StartsWith("Unknown property '", error);
        Assert.EndsWith("in objects.p1.", error);
    }
    [Fact]
    public void NonObjectEntryKeepsItsMessage()
    {
        Assert.False(GameRulesParser.TryParse("""{"objects":{"p1":5}}""", out _, out var error));
        Assert.Equal("objects.p1 must be an object with optional positive 'initial_hp' and 'fuel'.", error);

        Assert.False(GameRulesParser.TryParse("""{"objects":{"p1":{"spawn":[1,2],"fuel":-3}}}""", out _, out error));
        Assert.Equal("objects.p1 'initial_hp' and 'fuel' must be positive 32-bit integers when present.", error);
    }

    [Fact]
    public void AdapterCarriesSpawnIntoEffectiveRules()
    {
        Assert.True(GameRulesParser.TryParse(RulesWithSpawn, out var rules, out _));

        var spec = GameRulesAdapter.BuildSpec(
            "fleet", ["player1", "player2"], rules!, new SimulationOptions(), false, arenaSpawn: false,
            new Dictionary<string, int> { ["player1"] = 2 });

        var first = spec.EffectiveRules.ForShip("player1");
        Assert.Equal((-5, 3, (6, 8)), (first.SpawnX, first.SpawnY, first.SpawnAngle));
        Assert.Equal(50, first.InitialHp);

        var second = spec.EffectiveRules.ForShip("player1-2");
        Assert.Equal((0, 0, null), (second.SpawnX, second.SpawnY, second.SpawnAngle));

        var player2 = spec.EffectiveRules.ForShip("player2");
        Assert.Null(player2.SpawnX);
        Assert.Equal((3, 8), player2.SpawnAngle);
        Assert.Equal(1, spec.EffectiveRules.ForShip("no-such-ship").BurnPerMove);
    }

    [Theory]
    [InlineData(22, 0)]
    [InlineData(-22, 0)]
    [InlineData(0, 14)]
    [InlineData(0, -14)]
    [InlineData(50, 50)]
    public void SpawnOutsideArenaIsRejected(int x, int y)
    {
        var rules = new GameRules(null, null, null, null, null, null, new Dictionary<string, ShipObjectRules>
        {
            ["player1"] = new(null, null, x, y)
        });

        var error = Assert.Throws<ArgumentException>(() =>
            GameRulesAdapter.BuildSpec("fleet", ["player1"], rules, new SimulationOptions(), false, false, null));
        Assert.Contains("outside the arena", error.Message);
        Assert.Contains($"({x}, {y})", error.Message);
    }

    [Theory]
    [InlineData(21, -13)]
    [InlineData(-21, 13)]
    [InlineData(0, 0)]
    public void SpawnJustInsideTheArenaIsAccepted(int x, int y)
    {
        var rules = new GameRules(null, null, null, null, null, null, new Dictionary<string, ShipObjectRules>
        {
            ["player1"] = new(null, null, x, y)
        });

        var spec = GameRulesAdapter.BuildSpec("fleet", ["player1"], rules, new SimulationOptions(), false, false, null);
        Assert.Equal(x, spec.EffectiveRules.ForShip("player1").SpawnX);
    }

}

/// <summary>Peak queue depth: the high-water mark the admin panel shows next to the live depth.</summary>
public sealed class QueuePeakDepthTests
{
    private static PartitionedCommandQueue NewQueue(int capacity, QueueFullPolicy policy = QueueFullPolicy.Reject) =>
        new(Options.Create(new ServerOptions
        {
            Workers = { WorkerCount = 2 },
            Queue = { CapacityPerWorker = capacity, FullPolicy = policy }
        }));

    private static QueuedCommand Command(int partition, string id = "c") => new(
        id, 1, partition, new CommandEnvelope("player1", "match-42", new CommandPayload("NoOp", JsonDocument.Parse("{}").RootElement.Clone())),
        DateTimeOffset.UtcNow);

    [Fact]
    public async Task PeakDepthKeepsTheMaximumUntilRestart()
    {
        var queue = NewQueue(capacity: 16);

        await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None);
        await queue.EnqueueAsync(Command(0, "b"), CancellationToken.None);
        await queue.EnqueueAsync(Command(0, "c"), CancellationToken.None);
        await queue.EnqueueAsync(Command(1, "d"), CancellationToken.None);

        var stats = queue.GetPartitionStats();
        Assert.Equal(3, stats[0].PeakDepth);
        Assert.Equal(3, stats[0].Depth);
        Assert.Equal(3, stats[0].EnqueuedTotal);
        Assert.Equal(1, stats[1].PeakDepth);
        Assert.Equal(1, stats[1].EnqueuedTotal);

        // A fast worker empties the queue between two polls: the peak survives, the depth does not.
        Assert.Equal(4, queue.DrainRemaining().Count);
        stats = queue.GetPartitionStats();
        Assert.Equal(0, stats[0].Depth);
        Assert.Equal(3, stats[0].PeakDepth);
        Assert.Equal(0, stats[1].Depth);
        Assert.Equal(1, stats[1].PeakDepth);
        Assert.Equal(0, stats[0].RejectedTotal);
    }

    [Fact]
    public async Task CommandHandedStraightToAWaitingWorkerIsStillCounted()
    {
        var queue = NewQueue(capacity: 16);

        // The worker is already waiting: the channel hands the command over directly, bypassing its buffer.
        var read = queue.GetPartitionReader(0).ReadAsync(CancellationToken.None).AsTask();
        Assert.False(read.IsCompleted);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None));
        await read;

        var stats = queue.GetPartitionStats();
        Assert.Equal(1, stats[0].EnqueuedTotal);
        Assert.Equal(1, stats[0].PeakDepth);
        Assert.Equal(0, stats[0].Depth);
        Assert.Equal(0, stats[1].PeakDepth);
    }

    [Fact]
    public async Task FullPartitionCountsRejectionsButNotBlockedCommands()
    {
        var queue = NewQueue(capacity: 1);

        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(0), CancellationToken.None));
        Assert.Equal(QueueEnqueueOutcome.QueueFull, await queue.EnqueueAsync(Command(0), CancellationToken.None));

        var stats = queue.GetPartitionStats();
        Assert.Equal(1, stats[0].PeakDepth);
        Assert.Equal(1, stats[0].RejectedTotal);
        Assert.Equal(0, stats[1].PeakDepth);
    }

    [Fact]
    public async Task WaitPolicyRecordsPeakAfterWaitingWriter()
    {
        var queue = NewQueue(capacity: 1, QueueFullPolicy.Wait);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None));

        // The partition is full: this writer waits until the reader takes one command.
        var waiting = queue.EnqueueAsync(Command(0, "b"), CancellationToken.None).AsTask();
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        Assert.True(queue.GetPartitionReader(0).TryRead(out _));

        Assert.Equal(QueueEnqueueOutcome.Enqueued, await waiting);
        var stats = queue.GetPartitionStats();
        Assert.Equal(1, stats[0].Depth);
        Assert.Equal(1, stats[0].PeakDepth);
        Assert.Equal(2, stats[0].EnqueuedTotal);
    }

    [Fact]
    public async Task ReleasedWaiterNeverOvercountsThePeak()
    {
        // The writer that was blocked on the full buffer resumes inside TryRead; the command being
        // taken must not be seen as waiting at that moment (peak would read 2 for a queue of 1).
        for (var round = 0; round < 200; round++)
        {
            var queue = NewQueue(capacity: 1, QueueFullPolicy.Wait);
            Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(Command(0, "a"), CancellationToken.None));
            var waiting = queue.EnqueueAsync(Command(0, "b"), CancellationToken.None).AsTask();
            while (!waiting.IsCompleted)
            {
                queue.GetPartitionReader(0).TryRead(out _);
            }

            Assert.Equal(QueueEnqueueOutcome.Enqueued, await waiting);
            queue.DrainRemaining();
            var stats = queue.GetPartitionStats();
            Assert.Equal(0, stats[0].Depth);
            Assert.Equal(1, stats[0].PeakDepth);
        }
    }

}

//// <summary>Wiring sanity: the admission gate outcomes of migrations and of stopped workers exist.</summary>
public sealed class QueueOutcomeTests
{
    [Fact]
    public void MigrationAndStoppedWorkerOutcomesExist()
    {
        Assert.Equal("Blocked", QueueEnqueueOutcome.Blocked.ToString());
        Assert.Equal("PartitionStopped", QueueEnqueueOutcome.PartitionStopped.ToString());
        Assert.Equal(6, Enum.GetValues<QueueEnqueueOutcome>().Length);
    }
}
