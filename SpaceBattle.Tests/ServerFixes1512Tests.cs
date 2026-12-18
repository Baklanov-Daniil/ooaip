using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;

/// <summary>
/// Integration tests for the 15.12.2026 fixes: the exact heading fraction a/b in ship snapshots,
/// the default template game endpoint, the per-game state table and stopping a worker that owns
/// games (migrate to the least loaded worker / pause and keep in the registry).
/// </summary>
public sealed class ServerFixes1512Tests
{
    internal static CustomConfigServerFactory NewFactory(Dictionary<string, string?>? extra = null) => new(Config(extra));

    internal static Dictionary<string, string?> Config(Dictionary<string, string?>? extra = null)
    {
        var config = new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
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

    private static async Task<GameStateSnapshot> CreateGameAsync(HttpClient client, string gameId, string? rules = null)
    {
        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = gameId,
            participants = new[] { "player1", "player2" },
            auto_tick = false,
            rules
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var snapshot = await response.Content.ReadFromJsonAsync<GameStateSnapshot>();
        Assert.NotNull(snapshot);
        return snapshot;
    }

    [Fact]
    public async Task SnapshotCarriesExactHeadingFraction()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        // "6/8" reduces to "3/4" through the GCD; the snapshot carries the exact a/b fields.
        var snapshot = await CreateGameAsync(client, "fraction", """{"objects":{"player1":{"angle":"6/8","spawn":[-5,3]}}}""");
        var ship = snapshot.Ships.Single(s => s.ShipId == "player1");

        Assert.Equal(3, ship.AngleNumerator);
        Assert.Equal(4, ship.AngleDenominator);
        Assert.Equal("3/4", ship.Angle.Replace(" ", string.Empty));
    }

    [Fact]
    public async Task DefaultGameIsCreatedWithTwoParticipants()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/admin/games/create-default", new { });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreateDefaultGameResponse>();
        Assert.NotNull(created);
        Assert.StartsWith("match-", created.GameId);

        // The game is live and playable: two default participants, standard arena.
        var snapshot = await client.GetFromJsonAsync<GameStateSnapshot>($"/games/{created.GameId}");
        Assert.NotNull(snapshot);
        Assert.Equal(["player1", "player2"], snapshot.UserKeys!.Keys.OrderBy(k => k).ToArray());
        Assert.Equal("in_progress", snapshot.Status);
        Assert.False(snapshot.AutoTick);
    }

    [Fact]
    public async Task GameStateTableExposesTickDepthAndStatus()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        await CreateGameAsync(client, "state-1");
        var state = await client.GetFromJsonAsync<AdminGameStateResponse>("/admin/games/state");
        Assert.NotNull(state);
        var row = state.Games.Single(g => g.GameId == "state-1");
        Assert.Equal(0, row.CurrentTick);
        Assert.Equal(0, row.QueueDepth);
        Assert.Equal("in_progress", row.Status);
        Assert.False(row.AutoTick);
    }

    [Fact]
    public async Task WorkerWithGamesCanBeStoppedWithMigration()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        await CreateGameAsync(client, "migrate-me");
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        Assert.True(registry.TryResolveGame("migrate-me", out var session));
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var from = routing.PartitionOf(session.GameKey);
        var to = (from + 1) % 2;

        // Plain stop still refuses a worker that owns games.
        var refused = await client.PostAsJsonAsync($"/admin/workers/{from}/stop", new { confirm = true });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        // game_action=migrate: every game of the worker (here: "migrate-me" plus the seeded
        // "match-42", whose key hashes to the same partition) moves on, then the stop succeeds.
        var stopped = await client.PostAsJsonAsync($"/admin/workers/{from}/stop", new { confirm = true, game_action = "migrate" });
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        var result = await stopped.Content.ReadFromJsonAsync<WorkerStopResult>();
        Assert.NotNull(result);
        Assert.Equal("stopped", result.Status);
        Assert.True(result.GamesMigrated >= 1);
        Assert.Equal(0, result.GamesPaused);

        // The barrier runs on the old worker's queue, which the stop just drained: wait for the
        // routing row to flip to the new partition.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (routing.PartitionOf(session.GameKey) == to)
                break;

            await Task.Delay(15);
        }

        Assert.Equal(to, routing.PartitionOf(session.GameKey));
    }

    [Fact]
    public async Task WorkerWithGamesCanBeStoppedWithPause()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        await CreateGameAsync(client, "pause-me");
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        Assert.True(registry.TryResolveGame("pause-me", out var session));

        var from = factory.Services.GetRequiredService<IRoutingTable>().PartitionOf(session.GameKey);
        var stopped = await client.PostAsJsonAsync($"/admin/workers/{from}/stop", new { confirm = true, game_action = "pause" });
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        var result = await stopped.Content.ReadFromJsonAsync<WorkerStopResult>();
        Assert.NotNull(result);
        Assert.Equal(1, result.GamesPaused);
        Assert.Equal(0, result.GamesMigrated);

        // The game stays in the registry with its ticks off.
        Assert.True(registry.Exists("pause-me"));
        Assert.False(session.AutoTickEnabled);
    }

    [Fact]
    public async Task UnknownGameActionIsRejected()
    {
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true, game_action = "explode" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AutoGameActionMigratesWhenAnotherWorkerRuns()
    {
        // Ревью 17.12 №3: одна кнопка «Стоп» — game_action=auto. С другим работающим воркером
        // игры мигрируют; в один-воркерном сценарии auto вырождается в pause, но остановка
        // последнего воркера запрещена — сюда она не попадает.
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        await CreateGameAsync(client, "auto-me");
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        Assert.True(registry.TryResolveGame("auto-me", out var session));
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var from = routing.PartitionOf(session.GameKey);

        var stopped = await client.PostAsJsonAsync($"/admin/workers/{from}/stop", new { confirm = true, game_action = "auto" });
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        var result = await stopped.Content.ReadFromJsonAsync<WorkerStopResult>();
        Assert.NotNull(result);
        Assert.True(result.GamesMigrated >= 1, "auto must migrate the worker's games when another worker runs");
        Assert.Equal(0, result.GamesPaused);
    }
}

/// <summary>Wire shape of the 200 answer of POST /admin/workers/{partition}/stop.</summary>
public sealed record WorkerStopResult(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("partition")] int Partition,
    [property: JsonPropertyName("games_migrated")] int GamesMigrated,
    [property: JsonPropertyName("games_paused")] int GamesPaused,
    [property: JsonPropertyName("cancelled_commands")] int CancelledCommands);
