using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;
public class ServerFixes1812Tests

{
    private static CustomConfigServerFactory NewFactory(Dictionary<string, string?>? extra = null) =>
        new(ServerFixes1512Tests.Config(extra));
    private static async Task<GameStateSnapshot> CreateGameAsync(HttpClient client, string gameId)
    {

        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = gameId,
            participants = new[] { "player1", "player2" },
            auto_tick = false,
            arena_spawn = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<GameStateSnapshot>()
            ?? throw new InvalidOperationException($"game {gameId} was not created");
    }
    private static async Task<AdminStateResponse> GetAdminAsync(HttpClient client) =>
        await client.GetFromJsonAsync<AdminStateResponse>("/admin/state") ?? throw new InvalidOperationException("no state");

    [Fact]
    public async Task MigrationSpreadsGamesAcrossWorkers()

    {
        using var factory = NewFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "4" });
        using var client = factory.CreateClient();
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        var byPartition = new Dictionary<int, List<string>>();
        for (var i = 0; i < 24 && (byPartition.Count == 0 || byPartition.Values.Max(l => l.Count) < 2); i++)
        {
            var id = $"spread-{i}";
            await CreateGameAsync(client, id);
            Assert.True(registry.TryResolveGame(id, out var session));
            var partition = routing.PartitionOf(session.GameKey);
            if (!byPartition.TryGetValue(partition, out var list))

                byPartition[partition] = list = new List<string>();
            list.Add(id);

        }
        Assert.True(byPartition.Values.Any(l => l.Count >= 2), "ни на одном воркере не набралось 2 игр");
        var from = byPartition.First(kv => kv.Value.Count >= 2);
        var gameIds = byPartition[from.Key];
        var response = await client.PostAsJsonAsync($"/admin/workers/{from.Key}/stop", new { confirm = true, game_action = "migrate" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<WorkerStopResult1812>();
        Assert.True(result?.GamesMigrated >= gameIds.Count,
            $"мигрировано {result?.GamesMigrated}, наших игр {gameIds.Count}");
        var after = await GetAdminAsync(client);
        var byId = after.Games.ToDictionary(g => g.GameId);
        var targetPartitions = gameIds.Select(id => byId[id].Partition).Distinct().ToList();
        Assert.True(targetPartitions.Count > 1,
            $"{gameIds.Count} игр(ы) должны уехать на разные воркеры, а оказались на {targetPartitions.Count}: {string.Join(",", targetPartitions)}");

        Assert.DoesNotContain(from.Key, targetPartitions);
    }
    [Fact]

    public async Task LastWorkerStopPausesItsGamesInsteadOfBlocking()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        var routing = factory.Services.GetRequiredService<IRoutingTable>();

        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        await CreateGameAsync(client, "freeze-me");
        Assert.True(registry.TryResolveGame("freeze-me", out var session));
        var partition = routing.PartitionOf(session.GameKey);
        var partitionCount = 8;
        var adminBefore = await GetAdminAsync(client);
        partitionCount = Math.Max(partition + 1, adminBefore.Partitions.Count);
        foreach (var index in Enumerable.Range(0, partitionCount).Where(p => p != partition))
            routing.SetPartitionStopped(index, true);

        try
        {
            var response = await client.PostAsJsonAsync($"/admin/workers/{partition}/stop", new { confirm = true, game_action = "auto" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<WorkerStopResult1812>();
            Assert.NotNull(result);
            Assert.Equal(0, result!.GamesMigrated);

            Assert.True(result.GamesPaused >= 1, $"expected the worker's games to pause, got {result.GamesPaused}");
            Assert.False(session.AutoTickEnabled, "game must be frozen (AutoTick off)");
        }
        finally
        {
            foreach (var index in Enumerable.Range(0, partitionCount))
                routing.SetPartitionStopped(index, false);
        }

    }
    [Fact]
    public async Task GameLogEndpointReturnsCommandHistory()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        await CreateGameAsync(client, "logged");
        var command = await client.PostAsJsonAsync("/command", new
        {
            game_id = "logged",
            username = "player1",
            command = new { type = "Fire", args = new { ship_id = "player1", direction = new[] { 1, 2 } } }
        });
        Assert.True(command.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK, $"fire status {command.StatusCode}");
        await Task.Delay(100);
        var log = await client.GetAsync("/admin/games/logged/log");
        Assert.Equal(HttpStatusCode.OK, log.StatusCode);
        var text = await log.Content.ReadAsStringAsync();
        Assert.Contains("# Лог игры logged", text);
        Assert.Contains("## Команды (", text);
        Assert.Contains("player1", text);
        Assert.Contains("Fire", text);
        Assert.Contains("от player1 -> корабль player1", text);
        Assert.Contains("параметры={\"ship_id\":\"player1\",\"direction\":[1,2]}", text);
        Assert.Contains("worker=#", text);
    }
    [Fact]
    public async Task GameLogRetainsAllCommandsAndEventsBeyondSnapshotTail()

    {
        using var factory = NewFactory(new Dictionary<string, string?>
        {
            ["Server:RateLimit:BurstCapacity"] = "500",
            ["Server:RateLimit:RefillPerSecond"] = "500"
        });
        using var client = factory.CreateClient();

        await CreateGameAsync(client, "complete-history");
        var reset = await client.PostAsJsonAsync("/games/complete-history/reset", new { auto_tick = false });

        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
        var resetAck = await reset.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        Assert.NotNull(resetAck);
        await WaitForCommandCompletionAsync(client, resetAck!.CommandId);
        for (var i = 0; i < 75; i++)
        {
            var response = await client.PostAsJsonAsync("/games/complete-history/tick", new { });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var ack = await response.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
            Assert.NotNull(ack);
            await WaitForCommandCompletionAsync(client, ack!.CommandId);
        }
        var snapshot = await client.GetFromJsonAsync<GameStateSnapshot>("/games/complete-history");
        Assert.NotNull(snapshot);
        Assert.Equal(30, snapshot!.Events.Count);
        var eventPage = await client.GetFromJsonAsync<GameEventsResponse1812>("/games/complete-history/events?after=0&limit=200");
        Assert.NotNull(eventPage);
        Assert.Equal(76, eventPage!.Events.Count);
        var log = await client.GetStringAsync("/admin/games/complete-history/log");
        Assert.Contains("## Команды (76)", log);
        Assert.Contains("## События игры (полная история: 76)", log);
        Assert.Contains("## Последние события игры (20)", log);
        Assert.Contains("тик    75", log);
    }
    private static async Task WaitForCommandCompletionAsync(HttpClient client, string commandId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = await client.GetFromJsonAsync<CommandStatusResponse>($"/commands/{commandId}");
            if (status is not null && status.Status is "succeeded" or "failed" or "cancelled")
            {
                Assert.Equal("succeeded", status.Status);
                return;
            }
            await Task.Delay(10);
        }
        throw new TimeoutException($"Command {commandId} did not finish.");
    }
    [Fact]
    public async Task GameLogIs404ForUnknownGame()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        var log = await client.GetAsync("/admin/games/no-such-game/log");
        Assert.Equal(HttpStatusCode.NotFound, log.StatusCode);
    }
    [Fact]
    public async Task ServerLogEndpointReturnsText()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        await CreateGameAsync(client, "server-log-entry");
        var log = await client.GetAsync("/admin/log");
        Assert.Equal(HttpStatusCode.OK, log.StatusCode);
        var text = await log.Content.ReadAsStringAsync();
        Assert.Contains("# Лог сервера", text);
        Assert.Contains("game created: server-log-entry", text);
    }
    [Fact]
    public async Task PlayerCommandsAreJournaledByCanonicalGameIdWhenAddressedByKey()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        var created = await CreateGameAsync(client, "keyed-log");
        var userKey = created.UserKeys!["player1"];
        var command = await client.PostAsJsonAsync("/command", new
        {
            game_id = created.GameKey,
            username = userKey,
            command = new { type = "NoOp", args = new { source = "key" } }
        });
        Assert.Equal(HttpStatusCode.Accepted, command.StatusCode);
        var accepted = await command.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        Assert.NotNull(accepted);
        await WaitForCommandCompletionAsync(client, accepted!.CommandId);
        var log = await client.GetStringAsync("/admin/games/keyed-log/log");
        Assert.Contains("параметры={\"source\":\"key\"}", log);
        Assert.DoesNotContain(created.GameKey, log);
    }
    [Fact]
    public async Task GamesStateIsSortedByCreationTime()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();
        await CreateGameAsync(client, "older-game");
        await Task.Delay(50);
        await CreateGameAsync(client, "newer-game");
        var state = await client.GetFromJsonAsync<GamesStateResponse1812>("/admin/games/state");
        Assert.NotNull(state);
        var ids = state!.Games.Select(g => g.GameId).ToList();
        var older = ids.IndexOf("older-game");
        var newer = ids.IndexOf("newer-game");
        Assert.True(newer < older, $"newer game must come first, got {string.Join(",", ids)}");
    }
}
public sealed record WorkerStopResult1812(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("partition")] int Partition,
    [property: JsonPropertyName("games_migrated")] int GamesMigrated,
    [property: JsonPropertyName("games_paused")] int GamesPaused,
    [property: JsonPropertyName("cancelled_commands")] int CancelledCommands);
public sealed record GamesStateResponse1812(
    [property: JsonPropertyName("games")] IReadOnlyList<GameRow1812> Games);
public sealed record GameRow1812(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("current_tick")] long CurrentTick,
    [property: JsonPropertyName("queue_depth")] int QueueDepth,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("auto_tick")] bool AutoTick);
public sealed record GameEventsResponse1812(
    [property: JsonPropertyName("events")] IReadOnlyList<GameEventEntry1812> Events,
    [property: JsonPropertyName("last_event_id")] long LastEventId);
public sealed record GameEventEntry1812(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("tick")] long Tick,
    [property: JsonPropertyName("type")] string Type);
