using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;

/// <summary>
/// Integration tests for key-based addressing and resharding: requests are validated against the
/// game/user keys computed at game start, and a game can be moved to another worker at runtime
/// through a migration barrier without losing or racing any command.
/// </summary>
public sealed class ServerKeysIntegrationTests
{
    private static CustomConfigServerFactory NewFactory(Dictionary<string, string?>? extra = null) => new(Config(extra));

    private static Dictionary<string, string?> Config(Dictionary<string, string?>? extra = null)
    {
        var config = new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "3",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        };
        if (extra is not null)
        {
            foreach (var (key, value) in extra)
                config[key] = value;
        }

        return config;
    }

    private static async Task<GameStateSnapshot> GetStateAsync(HttpClient client, string gameIdOrKey)
    {
        var response = await client.GetAsync($"/games/{Uri.EscapeDataString(gameIdOrKey)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = await response.Content.ReadFromJsonAsync<GameStateSnapshot>();
        Assert.NotNull(snapshot);
        return snapshot;
    }

    private static async Task<AdminStateResponse> GetAdminAsync(HttpClient client)
    {
        var admin = await client.GetFromJsonAsync<AdminStateResponse>("/admin/state");
        Assert.NotNull(admin);
        return admin;
    }

    private static async Task<CommandAcceptedResponse> PostCommandRawAsync(HttpClient client, string username, string gameId, string type, object args)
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

    private static async Task<CommandStatusResponse> WaitCommandAsync(HttpClient client, string commandId)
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

    private static async Task<CommandStatusResponse> PostAndWaitAsync(HttpClient client, string username, string gameId, string type, object args)
    {
        var accepted = await PostCommandRawAsync(client, username, gameId, type, args);
        return await WaitCommandAsync(client, accepted.CommandId);
    }

    private static async Task WaitUntilAsync(string what, Func<Task<bool>> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
                return;

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for {what}.");
    }

    private static async Task<AdminStateResponse> WaitForGameAsync(HttpClient client, string gameId, int? partition, bool migrating)
    {
        await WaitUntilAsync($"game '{gameId}' partition {partition} (migrating={migrating})", async () =>
        {
            var admin = await GetAdminAsync(client);
            var game = admin.Games.SingleOrDefault(g => g.GameId == gameId);
            return game is not null && game.MigrationState == (migrating ? "migrating" : "active")
                && (partition is null || game.Partition == partition);
        });
        return await GetAdminAsync(client);
    }

    [Fact]
    public async Task SnapshotCarriesKeysAndCommandsAcceptThem()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var snapshot = await GetStateAsync(client, "match-42");
        Assert.Matches("^g\\.[0-9a-f]{16}$", snapshot.GameKey);
        Assert.Equal(2, snapshot.UserKeys!.Count);
        Assert.Matches("^u\\.[0-9a-f]{16}$", snapshot.UserKeys["player1"]);

        // The key is the one deterministic hash of the name.
        Assert.Equal(EntityKey.ForGame("match-42").Text, snapshot.GameKey);
        Assert.Equal(EntityKey.ForUser("player2").Text, snapshot.UserKeys["player2"]);

        // State and system endpoints address the game by key.
        var byKey = await GetStateAsync(client, snapshot.GameKey);
        Assert.Equal("match-42", byKey.GameId);
        Assert.Equal(snapshot.GameKey, byKey.GameKey);

        var reset = await client.PostAsJsonAsync($"/games/{snapshot.GameKey}/reset", new { auto_tick = false });
        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
        await WaitCommandAsync(client, (await reset.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!.CommandId);

        var tick = await client.PostAsync($"/games/{snapshot.GameKey}/tick", null);
        Assert.Equal(HttpStatusCode.Accepted, tick.StatusCode);
        var tickStatus = await WaitCommandAsync(client, (await tick.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!.CommandId);
        Assert.Equal("succeeded", tickStatus.Status);

        // A player command addresses both the game and the user by key.
        var status = await PostAndWaitAsync(client, snapshot.UserKeys["player1"], snapshot.GameKey, "NoOp", new { });
        Assert.Equal("succeeded", status.Status);
        Assert.Equal("match-42", status.GameId);
        Assert.Equal("player1", status.Username);
        Assert.Equal("NoOp", status.CommandType);

        var after = await GetStateAsync(client, "match-42");
        Assert.Equal(1, after.Tick);
    }

    [Fact]
    public async Task KeysOfWrongKindOrUnknownAreRejected()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        var snapshot = await GetStateAsync(client, "match-42");

        // A game key is not a user of any game.
        var wrongKind = await client.PostAsJsonAsync("/command", new
        {
            username = snapshot.GameKey,
            game_id = "match-42",
            command = new { type = "NoOp", args = new { } }
        });
        Assert.Equal(HttpStatusCode.Forbidden, wrongKind.StatusCode);

        // A user key is not a game: the key of player1 misses the game table by kind.
        var userAsGame = await client.PostAsJsonAsync("/command", new
        {
            username = "player1",
            game_id = snapshot.UserKeys!["player1"],
            command = new { type = "NoOp", args = new { } }
        });
        Assert.Equal(HttpStatusCode.NotFound, userAsGame.StatusCode);

        // Keys nobody was registered under.
        var unknownUser = await client.PostAsJsonAsync("/command", new
        {
            username = EntityKey.ForUser("outsider").Text,
            game_id = "match-42",
            command = new { type = "NoOp", args = new { } }
        });
        Assert.Equal(HttpStatusCode.Forbidden, unknownUser.StatusCode);

        var unknownGame = await client.PostAsJsonAsync("/command", new
        {
            username = "player1",
            game_id = EntityKey.ForGame("missing").Text,
            command = new { type = "NoOp", args = new { } }
        });
        Assert.Equal(HttpStatusCode.NotFound, unknownGame.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/games/{EntityKey.ForGame("missing").Text}")).StatusCode);
    }

    [Fact]
    public async Task NamesStillWorkAndAreRewrittenToTheGame()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var byName = await PostAndWaitAsync(client, "player2", "match-42", "NoOp", new { });
        Assert.Equal("succeeded", byName.Status);
        Assert.Equal("player2", byName.Username);
    }

    [Fact]
    public async Task KeyShapedNamesAreReservedAtGameCreation()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var gameResponse = await client.PostAsJsonAsync("/games", new
        {
            game_id = EntityKey.ForGame("x").Text,
            participants = new[] { "player1", "player2" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, gameResponse.StatusCode);
        var gameError = await ReadErrorAsync(gameResponse);
        Assert.Contains("must not look like keys", gameError);

        var participantResponse = await client.PostAsJsonAsync("/games", new
        {
            game_id = "duel",
            participants = new[] { EntityKey.ForUser("y").Text, "player2" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, participantResponse.StatusCode);
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    [Fact]
    public async Task AdminStateShowsRoutingByHashAndNoMigrations()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        await PostAndWaitAsync(client, "player1", "match-42", "NoOp", new { });

        var admin = await GetAdminAsync(client);
        Assert.Equal(3, admin.Partitions.Count);
        Assert.Equal(3, admin.Queues.Count);
        // The peak lives in the "Очередь игр" section now, not in the worker row.
        Assert.All(admin.Partitions, p => Assert.Equal(AdminPartitionState.RunningState, p.WorkerState));
        // A partition that ever received a command has a peak of at least 1, even when the worker
        // took every command straight out of the writer's hands.
        var enqueuedByIndex = admin.Partitions.ToDictionary(p => p.Index, p => p.EnqueuedTotal);
        Assert.All(admin.Queues, q =>
        {
            Assert.InRange(q.PeakQueueDepth, 0, q.QueueCapacity);
            Assert.True(q.PeakQueueDepth >= 1 || enqueuedByIndex[q.Index] == 0, $"partition {q.Index}");
        });
        Assert.Contains(admin.Queues, q => q.PeakQueueDepth >= 1);
        Assert.Equal(1, admin.Queues.Sum(q => q.Games));
        Assert.All(admin.Queues, q => Assert.InRange(q.Utilization, 0, 1));

        var game = admin.Games.Single(g => g.GameId == "match-42");
        Assert.Equal((int)(EntityKey.ForGame("match-42").Hash % 3UL), game.Partition);
        Assert.Equal("active", game.MigrationState);
        Assert.Null(game.MigrationTargetPartition);
        Assert.Empty(admin.Migrations);
    }

    [Fact]
    public async Task MigrateMovesTheGameToTheRequestedWorker()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var before = await WaitForGameAsync(client, "match-42", partition: null, migrating: false);
        var from = before.Games.Single(g => g.GameId == "match-42").Partition;
        var target = (from + 1) % 3;

        var response = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = target });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("migrating", body.GetProperty("status").GetString());
        Assert.Equal(from, body.GetProperty("from_partition").GetInt32());
        Assert.Equal(target, body.GetProperty("to_partition").GetInt32());

        var barrier = await WaitCommandAsync(client, body.GetProperty("command_id").GetString()!);
        Assert.Equal("succeeded", barrier.Status);

        var after = await WaitForGameAsync(client, "match-42", partition: target, migrating: false);
        var moved = after.Games.Single(g => g.GameId == "match-42");
        Assert.Equal(target, moved.Partition);
        Assert.Equal("active", moved.MigrationState);

        var record = after.Migrations.Single();
        Assert.Equal("match-42", record.GameId);
        Assert.Equal(from, record.FromPartition);
        Assert.Equal(target, record.ToPartition);
        Assert.True(record.CompletedAt >= record.RequestedAt);

        // The game keeps working on its new worker, addressed by name or by key.
        var snapshot = await GetStateAsync(client, "match-42");
        Assert.Equal("migrated", snapshot.Events.Last().Type);
        var status = await PostAndWaitAsync(client, "player1", snapshot.GameKey, "NoOp", new { });
        Assert.Equal("succeeded", status.Status);
        Assert.Equal(target, (await GetAdminAsync(client)).Games.Single(g => g.GameId == "match-42").Partition);

        // And back again, addressed by game key this time.
        var back = await client.PostAsJsonAsync($"/admin/games/{snapshot.GameKey}/migrate", new { partition = from });
        Assert.Equal(HttpStatusCode.Accepted, back.StatusCode);
        var backBody = await back.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("succeeded", (await WaitCommandAsync(client, backBody.GetProperty("command_id").GetString()!)).Status);

        var home = await WaitForGameAsync(client, "match-42", partition: from, migrating: false);
        Assert.Equal(["match-42", "match-42"], home.Migrations.Select(m => m.GameId));
        Assert.Equal(from, home.Migrations[0].ToPartition);
        Assert.Equal(target, home.Migrations[0].FromPartition);

        // The admin page reads the wire names, not the record's property names.
        using var raw = JsonDocument.Parse(await client.GetStringAsync("/admin/state"));
        var recordJson = raw.RootElement.GetProperty("migrations")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[] { "completed_at", "from_partition", "game_id", "requested_at", "to_partition" },
            recordJson);
        // The worker row no longer carries the peak: it moved to the "Очередь игр" section.
        var partitionJson = raw.RootElement.GetProperty("partitions")[0].EnumerateObject().Select(p => p.Name).ToArray();
        Assert.DoesNotContain("peak_queue_depth", partitionJson);
        Assert.Contains("worker_state", partitionJson);
        var queueJson = raw.RootElement.GetProperty("queues")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[] { "games", "index", "peak_queue_depth", "queue_capacity", "queue_depth", "queue_fill", "utilization", "worker_state" },
            queueJson);
        var gameJson = raw.RootElement.GetProperty("games")[0].EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Contains("migration_state", gameJson);
        Assert.Contains("migration_target_partition", gameJson);
    }

    [Fact]
    public async Task MigrateEndpointValidatesTargetAndGame()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/admin/games/missing/migrate", new { partition = 1 })).StatusCode);

        var current = (await GetAdminAsync(client)).Games.Single(g => g.GameId == "match-42").Partition;
        var below = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, below.StatusCode);
        var above = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = 3 });
        Assert.Equal(HttpStatusCode.BadRequest, above.StatusCode);

        // Same partition: nothing to do, the game is never frozen.
        var same = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = current });
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var body = await same.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unchanged", body.GetProperty("status").GetString());
        Assert.Equal(current, body.GetProperty("partition").GetInt32());
        Assert.Empty((await GetAdminAsync(client)).Migrations);
    }

    /// <summary>
    /// A processor decorator that parks the first command of one game inside the worker. With the
    /// worker busy, the game's queue keeps everything queued behind that command.
    /// </summary>
    public sealed class GameGateProcessor : ICommandProcessor
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? _gatedGameId;
        private int _armed;

        public ICommandProcessor Inner { get; set; } = null!;

        public Task Entered => _entered.Task;

        public void Arm(string gameId)
        {
            _gatedGameId = gameId;
            Volatile.Write(ref _armed, 1);
        }

        public void Release() => _release.TrySetResult();

        public async ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _armed) == 1 &&
                Interlocked.Exchange(ref _armed, 0) == 1 &&
                string.Equals(command.Envelope.GameId, _gatedGameId, StringComparison.Ordinal))
            {
                _entered.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }

            return await Inner.ProcessAsync(command, cancellationToken);
        }
    }

    private static CustomConfigServerFactory NewGatedFactory(GameGateProcessor gate, Dictionary<string, string?>? extra = null) => new(
        Config(extra),
        services =>
        {
            // The worker service gets the gate, the gate forwards to the real processor.
            services.AddSingleton<GameCommandProcessor>();
            services.Replace(ServiceDescriptor.Singleton<ICommandProcessor>(sp =>
            {
                gate.Inner = sp.GetRequiredService<GameCommandProcessor>();
                return gate;
            }));
        });

    [Fact]
    public async Task GameIsFrozenWhileItsMigrationBarrierIsQueued()
    {
        var gate = new GameGateProcessor();
        using var factory = NewGatedFactory(gate);
        using var client = factory.CreateClient();

        var before = await GetAdminAsync(client);
        var from = before.Games.Single(g => g.GameId == "match-42").Partition;
        var target = (from + 1) % 3;

        // Worker of the game is parked on a player command of the game.
        gate.Arm("match-42");
        var noop = await PostCommandRawAsync(client, "player1", "match-42", "NoOp", new { });
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5));

        var migrate = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = target });
        Assert.Equal(HttpStatusCode.Accepted, migrate.StatusCode);
        var barrierId = (await migrate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("command_id").GetString()!;

        // Frozen: player and system commands are refused until the barrier has run.
        var player = await client.PostAsJsonAsync("/command", new
        {
            username = "player1",
            game_id = "match-42",
            command = new { type = "NoOp", args = new { } }
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, player.StatusCode);
        Assert.Equal("1", player.Headers.RetryAfter?.ToString());
        Assert.Equal("Game is migrating to another worker", await ReadErrorAsync(player));

        var tick = await client.PostAsync("/games/match-42/tick", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, tick.StatusCode);
        Assert.Equal("Game is migrating to another worker", await ReadErrorAsync(tick));

        // A second migration request is refused while the first one is pending.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = (from + 2) % 3 })).StatusCode);

        var frozen = await WaitForGameAsync(client, "match-42", partition: from, migrating: true);
        var frozenGame = frozen.Games.Single(g => g.GameId == "match-42");
        Assert.Equal("migrating", frozenGame.MigrationState);
        Assert.Equal(target, frozenGame.MigrationTargetPartition);

        // Let the parked command go: it finishes, then the barrier runs and unfreezes the game.
        gate.Release();
        Assert.Equal("succeeded", (await WaitCommandAsync(client, noop.CommandId)).Status);
        Assert.Equal("succeeded", (await WaitCommandAsync(client, barrierId)).Status);

        await WaitForGameAsync(client, "match-42", partition: target, migrating: false);
        var resumed = await PostAndWaitAsync(client, "player1", "match-42", "NoOp", new { });
        Assert.Equal("succeeded", resumed.Status);
        Assert.Single((await GetAdminAsync(client)).Migrations);
    }

    [Fact]
    public async Task MigrationIsAbortedWhenTheBarrierCannotBeQueued()
    {
        var gate = new GameGateProcessor();
        using var factory = NewGatedFactory(gate, new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:Queue:CapacityPerWorker"] = "2"
        });
        using var client = factory.CreateClient();

        var before = await GetAdminAsync(client);
        var from = before.Games.Single(g => g.GameId == "match-42").Partition;

        // One command parks the worker, two more fill the queue of its partition to capacity.
        gate.Arm("match-42");
        var parked = await PostCommandRawAsync(client, "player1", "match-42", "NoOp", new { });
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5));
        var queued = new List<CommandAcceptedResponse>
        {
            await PostCommandRawAsync(client, "player1", "match-42", "NoOp", new { }),
            await PostCommandRawAsync(client, "player2", "match-42", "NoOp", new { })
        };
        var overflow = await client.PostAsJsonAsync("/command", new
        {
            username = "player1",
            game_id = "match-42",
            command = new { type = "NoOp", args = new { } }
        });
        Assert.NotEqual(HttpStatusCode.Accepted, overflow.StatusCode);

        // The barrier does not fit either: the game is unfrozen and nothing is moved.
        var migrate = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = (from + 1) % 2 });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, migrate.StatusCode);
        Assert.Equal("1", migrate.Headers.RetryAfter?.ToString());

        var aborted = await WaitForGameAsync(client, "match-42", partition: from, migrating: false);
        Assert.Empty(aborted.Migrations);

        // Everything queued earlier still runs, and a retry succeeds once the queue has room.
        gate.Release();
        foreach (var command in new[] { parked }.Concat(queued))
            Assert.Equal("succeeded", (await WaitCommandAsync(client, command.CommandId)).Status);

        var retry = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = (from + 1) % 2 });
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal("succeeded", (await WaitCommandAsync(client, (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("command_id").GetString()!)).Status);
        await WaitForGameAsync(client, "match-42", partition: (from + 1) % 2, migrating: false);
    }

    [Fact]
    public async Task SpawnRulesPlaceShipsAndResetReturnsThem()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        const string rules = """
            {
              "objects": {
                "player1": { "initial_hp": 60, "spawn": [-10, 4], "angle": "5/8" },
                "player1-2": { "spawn": [-10, -4] }
              }
            }
            """;

        var created = await client.PostAsJsonAsync("/games", new
        {
            game_id = "spawn-1",
            participants = new[] { "player1", "player2" },
            auto_tick = false,
            arena_spawn = false,
            rules,
            fleet_size = 2
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var snapshot = await created.Content.ReadFromJsonAsync<GameStateSnapshot>();
        Assert.NotNull(snapshot);

        var first = snapshot.Ships.Single(s => s.ShipId == "player1");
        Assert.Equal(new[] { -10, 4 }, first.Position);
        Assert.Equal("5/8", first.Angle.Replace(" ", string.Empty));
        Assert.Equal(60, first.MaxHp);
        Assert.False(first.IsActive);

        var second = snapshot.Ships.Single(s => s.ShipId == "player1-2");
        Assert.Equal(new[] { -10, -4 }, second.Position);
        Assert.Equal("0/1", second.Angle.Replace(" ", string.Empty));
        Assert.Equal(0, second.AngleNumerator);
        Assert.Equal(1, second.AngleDenominator);

        // A ship without a spawn point is left where it was.
        Assert.Equal(new[] { 0, 0 }, snapshot.Ships.Single(s => s.ShipId == "player2").Position);

        // Play a bit, then reset: the ship returns to its own spawn point, not to (0, 0).
        await PostAndWaitAsync(client, "player1", "spawn-1", "Start", new { });
        await PostAndWaitAsync(client, "player1", "spawn-1", "Thrust", new { velocity = new[] { 2, 0 } });
        for (var i = 0; i < 2; i++)
            await WaitCommandAsync(client, (await PostSystemAsync(client, "spawn-1", "Tick")).CommandId);

        var moved = await GetStateAsync(client, "spawn-1");
        Assert.NotEqual(-10, moved.Ships.Single(s => s.ShipId == "player1").Position[0]);

        var reset = await client.PostAsJsonAsync("/games/spawn-1/reset", new { auto_tick = false });
        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
        await WaitCommandAsync(client, (await reset.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!.CommandId);

        var restored = await GetStateAsync(client, "spawn-1");
        Assert.Equal(new[] { -10, 4 }, restored.Ships.Single(s => s.ShipId == "player1").Position);
    }

    private static async Task<CommandAcceptedResponse> PostSystemAsync(HttpClient client, string gameId, string type)
    {
        var route = type switch
        {
            "Tick" => $"/games/{gameId}/tick",
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        var response = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!;
    }

    [Theory]
    [InlineData("""{"objects":{"player1":{"spawn":[50,0]}}}""", "outside the arena")]
    [InlineData("""{"objects":{"player1":{"spawn":[0,-14]}}}""", "outside the arena")]
    [InlineData("""{"objects":{"player1":{"spawn":"10,0"}}}""", "'spawn' must be an array of two 32-bit integers")]
    [InlineData("""{"objects":{"player1":{"angle":"9/x"}}}""", "'angle' must be a non-negative")]
    [InlineData("""{"objects":{"player1":{"spawn":[1,2],"heading":"n"}}}""", "Unknown property 'heading'")]
    public async Task InvalidSpawnRulesAreReportedAtGameCreation(string rules, string expectedError)
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = "bad-spawn",
            participants = new[] { "player1", "player2" },
            rules
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expectedError, await ReadErrorAsync(response));
    }
}
