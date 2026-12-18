using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;

namespace SpaceBattle.Lib.Tests;

/// <summary>
/// Administrative operations of the server: force end, worker stop/start, dump and restore
/// (tz-admin-fixes.md, items 1.1–1.5 and 2.1–2.3).
/// </summary>
public sealed class ServerAdminOperationsTests
{
    private static Dictionary<string, string?> Config() => new()
    {
        ["Server:Workers:WorkerCount"] = "3",
        ["Server:RateLimit:BurstCapacity"] = "200",
        ["Server:RateLimit:RefillPerSecond"] = "200"
    };

    private static CustomConfigServerFactory NewFactory(Action<IServiceCollection>? testServices = null) =>
        new(Config(), testServices);

    private static HttpClient JsonClient(CustomConfigServerFactory factory) => factory.CreateClient();

    private static async Task<string> ErrorOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    private static async Task<GameStateSnapshot> GetStateAsync(HttpClient client, string gameId)
    {
        var response = await client.GetAsync($"/games/{Uri.EscapeDataString(gameId)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GameStateSnapshot>())!;
    }

    private static async Task<AdminStateResponse> GetAdminAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AdminStateResponse>("/admin/state"))!;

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

    private static async Task<HttpResponseMessage> PostCommandAsync(HttpClient client, string username, string gameId, string type, object? args = null) =>
        await client.PostAsJsonAsync("/command", new { username, game_id = gameId, command = new { type, args = args ?? new { } } });

    private static async Task<CommandStatusResponse> WaitCommandAsync(HttpClient client, string commandId)
    {
        CommandStatusResponse? status = null;
        await WaitUntilAsync($"command '{commandId}' to finish", async () =>
        {
            status = await client.GetFromJsonAsync<CommandStatusResponse>($"/commands/{commandId}");
            return status is not null && status.Status is not ("queued" or "running");
        });
        return status!;
    }

    private static async Task<CommandStatusResponse> PostAndWaitAsync(HttpClient client, string username, string gameId, string type, object? args = null)
    {
        var response = await PostCommandAsync(client, username, gameId, type, args);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = (await response.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!;
        return await WaitCommandAsync(client, accepted.CommandId);
    }

    private static async Task<CommandStatusResponse> PostSystemAsync(HttpClient client, string path)
    {
        var response = await client.PostAsync(path, new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await WaitCommandAsync(client, (await response.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!.CommandId);
    }

    /// <summary>Creates an arena game with both ships started and not ticking by itself.</summary>
    private static async Task CreateGameAsync(HttpClient client, string gameId, bool autoTick = false)
    {
        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = gameId,
            participants = new[] { "player1", "player2" },
            auto_tick = autoTick,
            arena_spawn = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await PostAndWaitAsync(client, "player1", gameId, "Start");
        await PostAndWaitAsync(client, "player2", gameId, "Start");
    }

    private static GameSession Session(CustomConfigServerFactory factory, string gameId)
    {
        Assert.True(factory.Services.GetRequiredService<IGameAccessValidator>().TryResolveGame(gameId, out var session));
        return session;
    }

    private static int PartitionOf(AdminStateResponse admin, string gameId) =>
        admin.Games.Single(g => g.GameId == gameId).Partition;

    /// <summary>The first partition that owns no game.</summary>
    private static int FreePartition(AdminStateResponse admin) =>
        Enumerable.Range(0, admin.Queues.Count).First(p => admin.Queues[p].Games == 0);

    // ---------------------------------------------------------------------------------------------
    // 1.3. Force end
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ForceEnd_FinishesAnInProgressGameStopsItsTicksAndRejectsFurtherCommands()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        await CreateGameAsync(client, "force-me", autoTick: true);
        await WaitUntilAsync("the first tick", async () => (await GetStateAsync(client, "force-me")).Tick >= 1);

        var response = await client.PostAsync("/admin/games/force-me/force-end", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("finished", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("winner").ValueKind);
        var finishedAt = body.GetProperty("tick").GetInt64();

        var snapshot = await GetStateAsync(client, "force-me");
        Assert.Equal("finished", snapshot.Status);
        Assert.Null(snapshot.Winner);
        Assert.False(snapshot.AutoTick);
        Assert.InRange(finishedAt, 1, snapshot.Tick);
        Assert.Equal("forced_end", snapshot.Events.Last().Type);

        // No tick is scheduled for a finished game any more.
        await Task.Delay(300);
        Assert.Equal(snapshot.Tick, (await GetStateAsync(client, "force-me")).Tick);

        var after = await PostCommandAsync(client, "player1", "force-me", "Thrust", new { velocity = new[] { 2, 0 } });
        Assert.Equal(HttpStatusCode.Accepted, after.StatusCode);
        var status = await WaitCommandAsync(client, (await after.Content.ReadFromJsonAsync<CommandAcceptedResponse>())!.CommandId);
        Assert.NotEqual("succeeded", status.Status);
        Assert.Equal(snapshot.Version, (await GetStateAsync(client, "force-me")).Version);

        var admin = await GetAdminAsync(client);
        Assert.Equal("finished", admin.Games.Single(g => g.GameId == "force-me").Status);
    }

    [Fact]
    public async Task ForceEnd_NamesTheLeaderAsWinner()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        await CreateGameAsync(client, "leader");
        Session(factory, "leader").GetShip("player2").Hp = 1;

        var response = await client.PostAsync("/admin/games/leader/force-end", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("finished", body.GetProperty("status").GetString());
        Assert.Equal("player1", body.GetProperty("winner").GetString());
        Assert.Equal("player1", (await GetStateAsync(client, "leader")).Winner);
    }

    [Fact]
    public async Task ForceEnd_Returns404ForAnUnknownGame()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);

        var response = await client.PostAsync("/admin/games/no-such-game/force-end", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Game was not found", await ErrorOfAsync(response));
    }

    [Fact]
    public async Task ForceEnd_Returns409ForAFinishedGame()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        await CreateGameAsync(client, "twice");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/admin/games/twice/force-end", null)).StatusCode);

        // By key the second time: the game is addressed either way.
        var key = (await GetStateAsync(client, "twice")).GameKey;
        var second = await client.PostAsync($"/admin/games/{key}/force-end", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("already finished", await ErrorOfAsync(second));
    }

    [Fact]
    public async Task ForceEnd_Returns409WhileTheGameIsMigrating()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        await CreateGameAsync(client, "moving");
        var session = Session(factory, "moving");
        var from = PartitionOf(await GetAdminAsync(client), "moving");
        Assert.True(session.TryBeginMigration(from, (from + 1) % 3, DateTimeOffset.UtcNow));
        try
        {
            var response = await client.PostAsync("/admin/games/moving/force-end", new StringContent("{}", Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("migrated", await ErrorOfAsync(response));
            Assert.Equal("in_progress", (await GetStateAsync(client, "moving")).Status);
        }
        finally
        {
            session.AbortMigration();
        }

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/admin/games/moving/force-end", null)).StatusCode);
    }

    // ---------------------------------------------------------------------------------------------
    // 1.1 / 1.2. Worker stop and start
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task StopWorker_RequiresExplicitConfirmation()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var free = FreePartition(await GetAdminAsync(client));

        var missing = await client.PostAsync($"/admin/workers/{free}/stop", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("confirm", await ErrorOfAsync(missing));

        var refused = await client.PostAsJsonAsync($"/admin/workers/{free}/stop", new { confirm = false });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var noBody = await client.PostAsync($"/admin/workers/{free}/stop", null);
        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);

        var wrongType = await client.PostAsync($"/admin/workers/{free}/stop", new StringContent("{\"confirm\": \"yes\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);

        var notJson = await client.PostAsync($"/admin/workers/{free}/stop", new StringContent("stop it", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        Assert.StartsWith("Invalid request body", await ErrorOfAsync(notJson));

        var outOfRange = await client.PostAsJsonAsync("/admin/workers/3/stop", new { confirm = true });
        Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);
        Assert.Contains("between 0 and 2", await ErrorOfAsync(outOfRange));

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/admin/workers/x/stop", new { confirm = true })).StatusCode);

        // Nothing was stopped by all these attempts.
        Assert.All((await GetAdminAsync(client)).Partitions, p => Assert.Equal(AdminPartitionState.RunningState, p.WorkerState));
    }

    [Fact]
    public async Task StopWorker_RefusesAWorkerThatOwnsGamesAndStopsItOnceTheyAreMigrated()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var owner = PartitionOf(await GetAdminAsync(client), "match-42");

        var refused = await client.PostAsJsonAsync($"/admin/workers/{owner}/stop", new { confirm = true });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("match-42", Assert.Single(body.GetProperty("games").EnumerateArray()).GetString());
        Assert.Equal(owner, body.GetProperty("partition").GetInt32());

        // Move the game to another worker, then the worker can be stopped.
        var target = (owner + 1) % 3;
        var migrate = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = target });
        Assert.Equal(HttpStatusCode.Accepted, migrate.StatusCode);
        await WaitUntilAsync("the migration to finish", async () =>
        {
            var admin = await GetAdminAsync(client);
            var game = admin.Games.Single(g => g.GameId == "match-42");
            return game.Partition == target && game.MigrationState == "active";
        });

        var stopped = await client.PostAsJsonAsync($"/admin/workers/{owner}/stop", new { confirm = true });

        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        var stoppedBody = await stopped.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("stopped", stoppedBody.GetProperty("status").GetString());
        Assert.Equal(owner, stoppedBody.GetProperty("partition").GetInt32());
        Assert.Equal(0, stoppedBody.GetProperty("cancelled_commands").GetInt32());

        var admin = await GetAdminAsync(client);
        Assert.Equal(AdminPartitionState.StoppedState, admin.Partitions[owner].WorkerState);
        Assert.Equal(AdminPartitionState.StoppedState, admin.Queues[owner].WorkerState);
        Assert.All(admin.Partitions.Where(p => p.Index != owner), p => Assert.Equal(AdminPartitionState.RunningState, p.WorkerState));

        // Only this worker stopped: the others keep processing commands.
        Assert.Equal("succeeded", (await PostAndWaitAsync(client, "player1", "match-42", "NoOp")).Status);

        // And a new game is placed on a worker that runs.
        await CreateGameAsync(client, "fresh-game");
        Assert.NotEqual(owner, PartitionOf(await GetAdminAsync(client), "fresh-game"));

        var again = await client.PostAsJsonAsync($"/admin/workers/{owner}/stop", new { confirm = true });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True((await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("already_stopped").GetBoolean());
    }

    [Fact]
    public async Task StoppedWorkerRejectsTheCommandsOfGamesRoutedToIt()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var owner = PartitionOf(await GetAdminAsync(client), "match-42");

        // The stop guard never lets a game sit on a stopped worker; a game can still be routed
        // there by a stop that raced with a registration, so the queue itself refuses too.
        var queue = factory.Services.GetRequiredService<ICommandQueueConsumer>();
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        Assert.Equal(PartitionStopOutcome.Stopped, queue.TryStopPartition(owner, force: false, out _));
        routing.SetPartitionStopped(owner, true);

        var command = await PostCommandAsync(client, "player1", "match-42", "NoOp");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, command.StatusCode);
        Assert.Equal($"Worker #{owner} is stopped", await ErrorOfAsync(command));
        Assert.Equal("1", command.Headers.RetryAfter?.ToString());

        var tick = await client.PostAsync("/games/match-42/tick", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, tick.StatusCode);
        Assert.Equal($"Worker #{owner} is stopped", await ErrorOfAsync(tick));

        var migrate = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = (owner + 1) % 3 });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, migrate.StatusCode);

        var started = await client.PostAsync($"/admin/workers/{owner}/start", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var startedBody = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("running", startedBody.GetProperty("status").GetString());
        Assert.Equal(owner, startedBody.GetProperty("partition").GetInt32());
        Assert.Equal(AdminPartitionState.RunningState, (await GetAdminAsync(client)).Partitions[owner].WorkerState);

        Assert.Equal("succeeded", (await PostAndWaitAsync(client, "player1", "match-42", "NoOp")).Status);
    }

    [Fact]
    public async Task MigrateToAStoppedWorkerIsRejected()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var admin = await GetAdminAsync(client);
        var free = FreePartition(admin);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/admin/workers/{free}/stop", new { confirm = true })).StatusCode);

        var response = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = free });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal($"Worker #{free} is stopped", await ErrorOfAsync(response));
        Assert.Equal("active", (await GetAdminAsync(client)).Games.Single().MigrationState);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/admin/workers/{free}/start", null)).StatusCode);
        var again = await client.PostAsync($"/admin/workers/{free}/start", null);
        Assert.True((await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("already_running").GetBoolean());
        var migrate = await client.PostAsJsonAsync("/admin/games/match-42/migrate", new { partition = free });
        Assert.Equal(HttpStatusCode.Accepted, migrate.StatusCode);
    }

    [Fact]
    public async Task StartRejectsAnUnknownPartition()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);

        var response = await client.PostAsJsonAsync("/admin/workers/3/start", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/admin/workers/nine/start", new { })).StatusCode);
    }

    [Fact]
    public async Task LastRunningWorkerCannotBeStopped()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var admin = await GetAdminAsync(client);
        var free = FreePartition(admin);

        // The two other workers are marked stopped behind the endpoint's back.
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        foreach (var index in Enumerable.Range(0, 3).Where(p => p != free))
            routing.SetPartitionStopped(index, true);
        try
        {
            // Правки 18.12 №4: последний воркер останавливается, его игры замораживаются
            // (мигрировать некуда). Блокировки «Cannot stop the last running worker» больше нет.
            var response = await client.PostAsJsonAsync($"/admin/workers/{free}/stop", new { confirm = true, game_action = "auto" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var after = await GetAdminAsync(client);
            Assert.Equal(AdminPartitionState.StoppedState, after.Partitions[free].WorkerState);
        }
        finally
        {
            foreach (var index in Enumerable.Range(0, 3))
                routing.SetPartitionStopped(index, false);
        }
    }

    [Fact]
    public async Task StopWorker_Returns503WhileCommandsAreWaitingAndForceStops()
    {
        ScriptedConsumer? scripted = null;
        using var factory = NewFactory(services =>
        {
            services.RemoveAll<ICommandQueueConsumer>();
            services.AddSingleton<ICommandQueueConsumer>(sp => scripted = new ScriptedConsumer(sp.GetRequiredService<PartitionedCommandQueue>()) { RefuseFirstStop = true });
        });
        using var client = JsonClient(factory);
        var free = FreePartition(await GetAdminAsync(client));

        var busy = await client.PostAsJsonAsync($"/admin/workers/{free}/stop", new { confirm = true });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.Equal("1", busy.Headers.RetryAfter?.ToString());
        var busyBody = await busy.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("force", busyBody.GetProperty("error").GetString());
        Assert.Equal(free, busyBody.GetProperty("partition").GetInt32());
        Assert.NotNull(scripted);
        Assert.Equal([(free, false)], scripted!.Stops);

        // With force the administrator accepts that the waiting commands are cancelled.
        var forced = await client.PostAsJsonAsync($"/admin/workers/{free}/stop", new { confirm = true, force = true });

        Assert.Equal(HttpStatusCode.OK, forced.StatusCode);
        Assert.Equal([(free, false), (free, true)], scripted.Stops);
        Assert.Equal(AdminPartitionState.StoppedState, (await GetAdminAsync(client)).Partitions[free].WorkerState);
    }

    [Fact]
    public async Task StopWorker_CancelsAbandonedCommandsAndAbortsTheirMigration()
    {
        var migration = new QueuedCommand(
            "sys-migrate", 1, 0, new CommandEnvelope("__system__", "match-42", new CommandPayload(SystemCommandTypes.MigrateGame, JsonDocument.Parse("{}").RootElement.Clone())),
            DateTimeOffset.UtcNow, IsSystemCommand: true);
        var player = new QueuedCommand(
            "cmd-player", 2, 0, new CommandEnvelope("player1", "match-42", new CommandPayload("NoOp", JsonDocument.Parse("{}").RootElement.Clone())),
            DateTimeOffset.UtcNow);
        ScriptedConsumer? scripted = null;
        using var factory = NewFactory(services =>
        {
            services.RemoveAll<ICommandQueueConsumer>();
            services.AddSingleton<ICommandQueueConsumer>(sp =>
            {
                var queue = sp.GetRequiredService<PartitionedCommandQueue>();
                var statuses = sp.GetRequiredService<ICommandStatusWriter>();
                statuses.RegisterQueued(migration);
                statuses.RegisterQueued(player);
                return scripted = new ScriptedConsumer(queue) { Abandoned = [migration, player] };
            });
        });
        using var client = JsonClient(factory);
        var free = FreePartition(await GetAdminAsync(client));
        var session = Session(factory, "match-42");
        Assert.True(session.TryBeginMigration(0, 1, DateTimeOffset.UtcNow));

        var response = await client.PostAsJsonAsync($"/admin/workers/{free}/stop", new { confirm = true, force = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, body.GetProperty("cancelled_commands").GetInt32());
        Assert.False(session.IsMigrating);
        Assert.Equal("cancelled", (await client.GetFromJsonAsync<CommandStatusResponse>("/commands/cmd-player"))!.Status);
        Assert.Equal(AdminPartitionState.StoppedState, (await GetAdminAsync(client)).Partitions[free].WorkerState);

        // The start endpoint wakes the partition again and the command path works.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/admin/workers/{free}/start", null)).StatusCode);
        Assert.Equal("succeeded", (await PostAndWaitAsync(client, "player1", "match-42", "NoOp")).Status);
    }

    // ---------------------------------------------------------------------------------------------
    // 2.3. Dump and restore
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Dump_ReturnsEveryGameAndRestoreRecreatesThemOnAFreshServer()
    {
        using var source = NewFactory();
        using var sourceClient = JsonClient(source);
        await CreateGameAsync(sourceClient, "dump-1");
        Assert.Equal("succeeded", (await PostAndWaitAsync(sourceClient, "player1", "dump-1", "Thrust", new { velocity = new[] { 2, 0 } })).Status);
        for (var i = 0; i < 3; i++)
            Assert.Equal("succeeded", (await PostSystemAsync(sourceClient, "/games/dump-1/tick")).Status);

        var dumpResponse = await sourceClient.PostAsync("/admin/dump", null);

        Assert.Equal(HttpStatusCode.OK, dumpResponse.StatusCode);
        Assert.Equal("application/json", dumpResponse.Content.Headers.ContentType?.MediaType);
        var bytes = await dumpResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(bytes.LongLength.ToString(), dumpResponse.Headers.GetValues("X-Dump-Size-Bytes").Single());
        using var dump = JsonDocument.Parse(bytes);
        Assert.Equal(JsonValueKind.Array, dump.RootElement.ValueKind);
        var record = dump.RootElement.EnumerateArray().Single(r => r.GetProperty("gameId").GetString() == "dump-1");
        foreach (var field in new[] { "gameId", "participants", "ships", "projectiles", "tick", "version", "status", "winner_username" })
            Assert.True(record.TryGetProperty(field, out _), $"dump record has no '{field}'");
        Assert.Equal(2, record.GetProperty("participants").GetArrayLength());
        Assert.Equal(2, record.GetProperty("ships").GetArrayLength());

        var before = await GetStateAsync(sourceClient, "dump-1");
        Assert.Equal(before.Tick, record.GetProperty("tick").GetInt64());
        Assert.Equal(before.Version, record.GetProperty("version").GetInt64());
        Assert.Equal("in_progress", record.GetProperty("status").GetString());
        var dumpedShip = record.GetProperty("ships").EnumerateArray().Single(s => s.GetProperty("ship_id").GetString() == "player1");
        Assert.Equal(before.Ships.Single(s => s.ShipId == "player1").Position, dumpedShip.GetProperty("position").EnumerateArray().Select(v => v.GetInt32()).ToArray());

        // Restoring on the same server overrides nothing: every game already exists.
        var same = await sourceClient.PostAsync("/admin/restore", new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") } });
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var sameBody = await same.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, sameBody.GetProperty("restored_games").GetInt32());
        Assert.Equal(dump.RootElement.GetArrayLength(), sameBody.GetProperty("skipped_existing").GetInt32());
        Assert.Equal(before.Tick, (await GetStateAsync(sourceClient, "dump-1")).Tick);

        // A fresh server gets the dumped games back as they were.
        using var target = NewFactory();
        using var targetClient = JsonClient(target);
        var restore = await targetClient.PostAsync("/admin/restore", new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") } });

        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var restoreBody = await restore.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, restoreBody.GetProperty("restored_games").GetInt32());
        Assert.Equal(1, restoreBody.GetProperty("skipped_existing").GetInt32());

        var restored = await GetStateAsync(targetClient, "dump-1");
        Assert.Equal(Shape(before), Shape(restored));
        Assert.Equal("restored", restored.Events.Last().Type);

        // The restored game is live: it takes commands and continues from its tick.
        Assert.Equal("succeeded", (await PostAndWaitAsync(targetClient, "player2", "dump-1", "NoOp")).Status);
        Assert.Equal("succeeded", (await PostSystemAsync(targetClient, "/games/dump-1/tick")).Status);
        Assert.Equal(before.Tick + 1, (await GetStateAsync(targetClient, "dump-1")).Tick);
        Assert.Contains("dump-1", (await GetAdminAsync(targetClient)).Games.Select(g => g.GameId));
    }

    [Fact]
    public async Task Dump_HoldsOffNewCommandsWhileItIsTaken()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var session = Session(factory, "match-42");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() =>
        {
            lock (session.ExecutionGate)
            {
                held.Set();
                release.Wait();
            }
        });
        held.Wait();

        // The dump is taken game by game under its gate: it waits for the held one.
        var dump = client.PostAsync("/admin/dump", null);
        await WaitUntilAsync("the dump to start", async () => (await GetAdminAsync(client)).Maintenance == "dump");
        var heldOff = await PostCommandAsync(client, "player1", "match-42", "NoOp");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, heldOff.StatusCode);
        Assert.Contains("maintenance", await ErrorOfAsync(heldOff));
        Assert.Equal("1", heldOff.Headers.RetryAfter?.ToString());
        Assert.Equal("dump", (await GetAdminAsync(client)).Maintenance);
        Assert.False(dump.IsCompleted);

        var secondDump = await client.PostAsync("/admin/dump", null);
        Assert.Equal(HttpStatusCode.Conflict, secondDump.StatusCode);

        release.Set();
        await holder;
        Assert.Equal(HttpStatusCode.OK, (await dump).StatusCode);

        Assert.Null((await GetAdminAsync(client)).Maintenance);
        Assert.Equal("succeeded", (await PostAndWaitAsync(client, "player1", "match-42", "NoOp")).Status);
    }

    [Fact]
    public async Task Restore_IsRefusedWhileADumpIsInProgress()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        var session = Session(factory, "match-42");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() =>
        {
            lock (session.ExecutionGate)
            {
                held.Set();
                release.Wait();
            }
        });
        held.Wait();
        var dump = client.PostAsync("/admin/dump", null);

        // The dump takes the maintenance gate only when it reaches the held game: wait for it
        // before racing the restore, otherwise the restore may win the gate and answer 200.
        await WaitUntilAsync("the dump to start", async () => (await GetAdminAsync(client)).Maintenance == "dump");

        var restore = await client.PostAsync("/admin/restore", new StringContent("[]", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Conflict, restore.StatusCode);
        Assert.Equal("A dump or restore is already in progress", await ErrorOfAsync(restore));

        release.Set();
        await holder;
        Assert.Equal(HttpStatusCode.OK, (await dump).StatusCode);
    }

    [Fact]
    public async Task Restore_RejectsTheWholeDumpWhenOneRecordIsInvalid()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);
        const string validRecord = """
            {"gameId": "ok-game", "participants": ["player1", "player2"], "ships": [
              {"ship_id": "player1", "username": "player1"},
              {"ship_id": "player2", "username": "player2"}]}
            """;
        const string invalidRecord = """
            {"gameId": "bad-game", "participants": ["player1", "player2"], "ships": [
              {"ship_id": "player1", "username": "player1", "hp": 90, "max_hp": 100},
              {"ship_id": "player2", "username": "player2"}],
              "tick": -1}
            """;
        var body = $"[{validRecord},{invalidRecord}]";

        var response = await client.PostAsync("/admin/restore", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("1 invalid record", error.GetProperty("error").GetString());
        var rejection = Assert.Single(error.GetProperty("errors").EnumerateArray());
        Assert.Equal(1, rejection.GetProperty("index").GetInt32());
        Assert.Contains("tick", rejection.GetProperty("error").GetString());

        // Nothing was registered by the rejected dump.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/games/ok-game")).StatusCode);
        Assert.Null((await GetAdminAsync(client)).Maintenance);

        // The valid half alone is accepted.
        var valid = await client.PostAsync("/admin/restore", new StringContent($"[{validRecord}]", Encoding.UTF8, "application/json"));
        var validBody = await valid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal(1, validBody.GetProperty("restored_games").GetInt32());
        Assert.Equal("in_progress", (await GetStateAsync(client, "ok-game")).Status);
    }

    [Fact]
    public async Task Restore_Returns400ForABodyThatIsNotADump()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);

        var notAnArray = await client.PostAsync("/admin/restore", new StringContent("{\"dump\": 1}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, notAnArray.StatusCode);
        Assert.Contains("JSON array", await ErrorOfAsync(notAnArray));

        var broken = await client.PostAsync("/admin/restore", new StringContent("[{\"tick\": \"soon\"}]", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Contains("Invalid dump", await ErrorOfAsync(broken));

        var empty = await client.PostAsync("/admin/restore", new StringContent("[]", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);

        // A wrapper with the array under "games" is accepted for convenience.
        var wrapped = await client.PostAsync("/admin/restore", new StringContent("{\"games\": []}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, wrapped.StatusCode);
    }

    // ---------------------------------------------------------------------------------------------
    // 2.1 / 2.2. Pages
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task RootServesTheArenaAndTheAdminPanelHasTheNewControls()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);

        var arena = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, arena.StatusCode);
        Assert.Equal("text/html", arena.Content.Headers.ContentType?.MediaType);
        var arenaHtml = await arena.Content.ReadAsStringAsync();
        Assert.Contains("<html", arenaHtml);
        Assert.Contains("/?game=<game_id>", arenaHtml);

        var admin = await client.GetAsync("/admin.html");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        var html = await admin.Content.ReadAsStringAsync();

        // Every navigation opens a new tab instead of leaving the panel.
        Assert.Contains("window.open(url, '_blank')", html);
        Assert.Contains("openPage('/')", html);
        Assert.Contains("openPage('/?game=", html);
        Assert.DoesNotContain("location.href", html);

        // 1.2: the worker table has controls and no "Пик очереди" column any more.
        var workersTable = html[html.IndexOf("Воркеры и очереди команд", StringComparison.Ordinal)..html.IndexOf("Состояние игр", StringComparison.Ordinal)];
        Assert.DoesNotContain("Пик очереди", workersTable);
        Assert.Contains("<th>Управление</th>", workersTable);
        Assert.Contains("stopWorkerSmart(${p.index})", html);
        Assert.Contains("startWorker(${p.index})", html);
        Assert.DoesNotContain("p.peak_queue_depth", html);

        // правки 15.12 §2.4: "Очередь игр" is now "Состояние игр" and still sits between the
        // worker and game tables; its rows come from GET /admin/games/state.
        Assert.True(
            html.IndexOf("Воркеры и очереди команд", StringComparison.Ordinal) <
            html.IndexOf("Состояние игр", StringComparison.Ordinal) &&
            html.IndexOf("Состояние игр", StringComparison.Ordinal) < html.IndexOf("Игры по воркерам", StringComparison.Ordinal),
            "«Состояние игр» must sit between the worker and game tables");
        Assert.Contains("/admin/games/state", html);
        Assert.Contains("renderGameState", html);
        // правки 18.12 №1: «пик»-подсказка у полоски удалена как артефакт; «Загруженность»
        // заменена на «Активность» (throughput).
        Assert.DoesNotContain("q.peak_queue_depth", html);
        Assert.DoesNotContain("p.utilization", html);
        Assert.Contains("p.throughput", html);

        // 1.5 / 1.3 / 2.3: migration select, force end and dump/restore.
        Assert.Contains("/admin/dump", html);
        Assert.Contains("/admin/restore", html);
        Assert.Contains("/force-end", html);
        Assert.Contains("Завершить игру ${gameId}? Это действие необратимо.", html);
        Assert.Contains("Перенести</button>", html);
        Assert.Contains("<select class=\"migrate\"", html);
        Assert.Contains("/admin/workers/${partition}/stop", html);
        Assert.Contains("/admin/workers/${partition}/start", html);

        // правки 15.12 + ревью 17.12: кнопка шаблонной игры, один умный «Стоп» (game_action=auto),
        // без колонки топлива.
        Assert.Contains("createDefaultGame()", html);
        Assert.Contains("/admin/games/create-default", html);
        Assert.Contains("stopWorkerSmart(${p.index})", html);
        Assert.Contains("game_action: 'auto'", html);
        Assert.DoesNotContain("Топливо", html);

        // правки 18.12: полоска «Активность» (cmd/s), Пауза/Запуск тиков в «Состоянии игр»,
        // логи (сервер/игра), штатная остановка, сортировка по времени создания.
        Assert.Contains("p.throughput", html);
        Assert.Contains("setGameAutoTick", html);
        Assert.Contains("simulation/${enabled", html);
        Assert.Contains("/admin/log", html);
        Assert.Contains("/admin/games/${encodeURIComponent(gameId)}/log", html);
        Assert.Contains("/admin/shutdown", html);
        Assert.Contains("downloadServerLog", html);
        Assert.Contains("downloadGameLog", html);
        Assert.Contains("Остановка сервера", html);
        Assert.Contains("game-finished", html);
        Assert.DoesNotContain("p.utilization", html);
    }

    [Fact]
    public async Task MalformedJsonFieldIs400Not500()
    {
        using var factory = NewFactory();
        using var client = JsonClient(factory);

        var response = await client.PostAsync("/games", new StringContent("{\"game_id\": \"bad\", \"participants\": \"not-an-array\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Invalid request body", await ErrorOfAsync(response));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/games/bad")).StatusCode);
    }

    private static string Shape(GameStateSnapshot snapshot) =>
        JsonSerializer.Serialize(new
        {
            snapshot.Status,
            snapshot.Winner,
            snapshot.Tick,
            snapshot.Version,
            snapshot.AutoTick,
            snapshot.Arena,
            ships = snapshot.Ships.OrderBy(s => s.ShipId, StringComparer.Ordinal),
            projectiles = snapshot.Projectiles.OrderBy(p => p.Id, StringComparer.Ordinal)
        });

    /// <summary>
    /// The real queue behind a script: the first stop can be answered with "queue not empty",
    /// and a stop can hand back a fixed list of abandoned commands.
    /// </summary>
    private sealed class ScriptedConsumer(PartitionedCommandQueue inner) : ICommandQueueConsumer
    {
        public bool RefuseFirstStop { get; set; }

        public IReadOnlyList<QueuedCommand>? Abandoned { get; set; }

        public List<(int Partition, bool Force)> Stops { get; } = [];

        public int PartitionCount => inner.PartitionCount;

        public ChannelReader<QueuedCommand> GetPartitionReader(int partition) => inner.GetPartitionReader(partition);

        public void Complete() => inner.Complete();

        public bool IsAccepting => inner.IsAccepting;

        public IReadOnlyList<QueuedCommand> DrainRemaining() => inner.DrainRemaining();

        public bool IsPartitionStopped(int partition) => inner.IsPartitionStopped(partition);

        public PartitionStopOutcome TryStopPartition(int partition, bool force, out IReadOnlyList<QueuedCommand> abandoned)
        {
            Stops.Add((partition, force));
            if (RefuseFirstStop)
            {
                RefuseFirstStop = false;
                abandoned = [];
                return PartitionStopOutcome.QueueNotEmpty;
            }

            var outcome = inner.TryStopPartition(partition, force, out abandoned);
            abandoned = Abandoned ?? abandoned;
            return outcome;
        }

        public bool TryStartPartition(int partition) => inner.TryStartPartition(partition);

        public Task WaitForPartitionRestartAsync(int partition, CancellationToken cancellationToken = default) =>
            inner.WaitForPartitionRestartAsync(partition, cancellationToken);
    }
}
