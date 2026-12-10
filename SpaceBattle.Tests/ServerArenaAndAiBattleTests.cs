using System.Net;
using System.Net.Http.Json;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Lib.Tests;

public sealed class ServerArenaAndAiBattleTests
{
    [Fact]
    public async Task ParallelCommandsFromTwoPlayersExecuteAtomicallyOnTick()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "4",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100",
            ["Server:Simulation:FireCooldownTicks"] = "0"
        });
        using var client = factory.CreateClient();

        // Reset match-42 into battle positions: player1 at (-14, 0), player2 at (14, 0)
        var resetResp = await client.PostAsJsonAsync("/games/match-42/reset", new { auto_tick = false });
        Assert.Equal(HttpStatusCode.Accepted, resetResp.StatusCode);
        var resetAck = await resetResp.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await WaitForTerminalAsync(client, resetAck!.CommandId);

        // Two AI players issue conflicting-time actions simultaneously in parallel:
        // player1 thrusts up-right while player2 thrusts down-left and fires toward player1.
        var p1ThrustTask = PostCommandAsync(client, "player1", "match-42", "Thrust", new { velocity = new[] { 2, 1 } });
        var p2ThrustTask = PostCommandAsync(client, "player2", "match-42", "Thrust", new { velocity = new[] { -2, -1 } });
        var p2FireTask = PostCommandAsync(client, "player2", "match-42", "Fire", new { direction = new[] { -3, 0 } });

        var accepted = await Task.WhenAll(p1ThrustTask, p2ThrustTask, p2FireTask);
        foreach (var item in accepted)
        {
            var status = await WaitForTerminalAsync(client, item.CommandId);
            Assert.Equal("succeeded", status.Status);
        }

        // Advance simulation by one atomic tick -> both ships move simultaneously and projectile advances.
        var tickResp = await client.PostAsync("/games/match-42/tick", null);
        Assert.Equal(HttpStatusCode.Accepted, tickResp.StatusCode);
        var tickAck = await tickResp.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await WaitForTerminalAsync(client, tickAck!.CommandId);

        var state = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.NotNull(state);
        Assert.Equal(1, state.Tick);

        var ship1 = Assert.Single(state.Ships, s => s.Username == "player1");
        var ship2 = Assert.Single(state.Ships, s => s.Username == "player2");
        Assert.Equal(new[] { -12, 1 }, ship1.Position);
        Assert.Equal(new[] { 12, -1 }, ship2.Position);

        var proj = Assert.Single(state.Projectiles);
        Assert.Equal("player2", proj.Owner);
        Assert.Equal(new[] { 11, 0 }, proj.Position);
    }

    [Fact]
    public async Task FireAndTicksDetectCollisionAndDeclareWinner()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100",
            ["Server:Simulation:ArenaHalfWidth"] = "12",
            ["Server:Simulation:InitialShipHp"] = "40",
            ["Server:Simulation:ProjectileDamage"] = "20",
            ["Server:Simulation:ProjectileSpeed"] = "4",
            ["Server:Simulation:FireCooldownTicks"] = "0"
        });
        using var client = factory.CreateClient();

        var resetResp = await client.PostAsJsonAsync("/games/match-42/reset", new { auto_tick = false });
        var resetAck = await resetResp.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await WaitForTerminalAsync(client, resetAck!.CommandId);

        // player1 fires two shots straight right at stationary player2 (at +4 vs -4 -> 8 units apart).
        var shot1 = await PostCommandAsync(client, "player1", "match-42", "Fire", new { direction = new[] { 1, 0 } });
        await WaitForTerminalAsync(client, shot1.CommandId);

        for (var i = 0; i < 3; i++)
        {
            var t = await client.PostAsync("/games/match-42/tick", null);
            var tAck = await t.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
            await WaitForTerminalAsync(client, tAck!.CommandId);
        }

        var midState = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.NotNull(midState);
        var p2Mid = Assert.Single(midState.Ships, s => s.Username == "player2");
        Assert.Equal(20, p2Mid.Hp);
        Assert.Equal("in_progress", midState.Status);

        var shot2 = await PostCommandAsync(client, "player1", "match-42", "Fire", new { direction = new[] { 1, 0 } });
        await WaitForTerminalAsync(client, shot2.CommandId);

        for (var i = 0; i < 3; i++)
        {
            var t = await client.PostAsync("/games/match-42/tick", null);
            var tAck = await t.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
            await WaitForTerminalAsync(client, tAck!.CommandId);
        }

        var finalState = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.NotNull(finalState);
        Assert.Equal("finished", finalState.Status);
        Assert.Equal("player1", finalState.Winner);
        var p2Final = Assert.Single(finalState.Ships, s => s.Username == "player2");
        Assert.Equal(0, p2Final.Hp);
        Assert.False(p2Final.IsAlive);
    }

    [Fact]
    public async Task CreateGameWithAutoTickAdvancesSimulationAutomatically()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100",
            ["Server:Simulation:TickIntervalMilliseconds"] = "30"
        });
        using var client = factory.CreateClient();

        var createResp = await client.PostAsJsonAsync("/games", new
        {
            game_id = "ai-duel-1",
            participants = new[] { "bot-a", "bot-b" },
            auto_tick = true,
            arena_spawn = true
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var created = await createResp.Content.ReadFromJsonAsync<GameStateSnapshot>();
        Assert.NotNull(created);
        Assert.Equal("ai-duel-1", created.GameId);
        Assert.True(created.AutoTick);

        var thrust = await PostCommandAsync(client, "bot-a", "ai-duel-1", "Thrust", new { velocity = new[] { 1, 0 } });
        await WaitForTerminalAsync(client, thrust.CommandId);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        GameStateSnapshot? latest = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            latest = await client.GetFromJsonAsync<GameStateSnapshot>("/games/ai-duel-1");
            if (latest is not null && latest.Tick >= 3)
                break;

            await Task.Delay(25);
        }

        Assert.NotNull(latest);
        Assert.True(latest.Tick >= 3, $"Expected auto-tick to advance at least 3 ticks, got {latest.Tick}.");
        var botA = Assert.Single(latest.Ships, s => s.Username == "bot-a");
        Assert.True(botA.Position[0] > -14);
    }

    [Fact]
    public async Task UnknownGameStateAndDuplicateCreateReturnExpectedStatuses()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2"
        });
        using var client = factory.CreateClient();

        var missing = await client.GetAsync("/games/unknown-match");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var duplicate = await client.PostAsJsonAsync("/games", new
        {
            game_id = "match-42",
            participants = new[] { "player1", "player2" }
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    private static async Task<CommandAcceptedResponse> PostCommandAsync(
        HttpClient client,
        string username,
        string gameId,
        string type,
        object args)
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

    private static async Task<CommandStatusResponse> WaitForTerminalAsync(HttpClient client, string commandId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = await client.GetFromJsonAsync<CommandStatusResponse>($"/commands/{commandId}");
            if (status is not null && status.Status is not ("queued" or "running"))
                return status;

            await Task.Delay(15);
        }

        throw new TimeoutException($"Command '{commandId}' did not finish within timeout.");
    }
}
