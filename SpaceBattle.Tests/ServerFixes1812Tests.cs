using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;

/// <summary>Правки 18.12: равномерная миграция, остановка последнего воркера, логи, shutdown.</summary>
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
        // Правки 18.12 №5: игры останавливаемого воркера распределяются по разным воркерам,
        // а не скопом на одного «самого свободного». Набираем 3+ игр на одном воркере
        // (хеширование раскидывает их само) и останавливаем его.
        using var factory = NewFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "4" });
        using var client = factory.CreateClient();

        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();

        var byPartition = new Dictionary<int, List<string>>();
        // Ищем воркер с >= 2 играми: хеширование распределяет почти равномерно, поэтому
        // создаём достаточно игр и берём любой загруженный воркер.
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

        // После остановки: наши игры на РАЗНЫХ воркерах (не все на одном).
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
        // Правки 18.12 №4: остановка последнего воркера разрешена — игры замораживаются.
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        await CreateGameAsync(client, "freeze-me");
        Assert.True(registry.TryResolveGame("freeze-me", out var session));
        var partition = routing.PartitionOf(session.GameKey);
        var partitionCount = 8; // дефолт фабрики; читаем из состояния на всякий случай
        var adminBefore = await GetAdminAsync(client);
        partitionCount = Math.Max(partition + 1, adminBefore.Partitions.Count);

        // Все воркеры, кроме нужного, помечаем остановленными напрямую.
        foreach (var index in Enumerable.Range(0, partitionCount).Where(p => p != partition))
            routing.SetPartitionStopped(index, true);
        try
        {
            var response = await client.PostAsJsonAsync($"/admin/workers/{partition}/stop", new { confirm = true, game_action = "auto" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<WorkerStopResult1812>();
            Assert.NotNull(result);
            Assert.Equal(0, result!.GamesMigrated);
            // match-42 (создаётся фабрикой) может жить на том же воркере: тогда паузится и она.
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
        // Правки 18.12 №7: GET /admin/games/{id}/log — текстовый лог с историей команд.
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        await CreateGameAsync(client, "logged");
        var command = await client.PostAsJsonAsync("/command", new
        {
            game_id = "logged",
            username = "player1",
            command = new { type = "Fire", args = new { } }
        });
        Assert.True(command.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK, $"fire status {command.StatusCode}");
        await Task.Delay(100); // обработка асинхронная

        var log = await client.GetAsync("/admin/games/logged/log");
        Assert.Equal(HttpStatusCode.OK, log.StatusCode);
        var text = await log.Content.ReadAsStringAsync();
        Assert.Contains("# Лог игры logged", text);
        Assert.Contains("## Команды (", text);
        Assert.Contains("player1", text);
        Assert.Contains("Fire", text);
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
        // Правки 18.12 №7: GET /admin/log — хвост серверного журнала.
        using var factory = NewFactory();
        using var client = factory.CreateClient();

        var log = await client.GetAsync("/admin/log");
        Assert.Equal(HttpStatusCode.OK, log.StatusCode);
        var text = await log.Content.ReadAsStringAsync();
        Assert.Contains("# Лог сервера", text);
    }

    [Fact]
    public async Task GamesStateIsSortedByCreationTime()
    {
        // Правки 18.12 №8: /admin/games/state сортируется по времени создания (новые сверху).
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

/// <summary>Wire shape of the stop answer (локальная копия для тестов 18.12).</summary>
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
