using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Lib.Tests;
public sealed class ServerFixesTests
{
    [Fact]
    public async Task ManualMoveWaitsForTickAndCannotLeaveArena()
    {

        using var factory = NewFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        });
        using var client = factory.CreateClient();
        await ResetAsync(client, "match-42", autoTick: false);
        var move = await PostCommandAsync(client, "player1", "match-42", "Move", new { speed = 1000, angle = 0 });
        var moveStatus = await WaitCommandAsync(client, move.CommandId);
        Assert.Equal("succeeded", moveStatus.Status);
        var before = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.Equal(0, before!.Tick);
        Assert.Equal(new[] { -14, 0 }, before.Ships.Single(s => s.Username == "player1").Position);
        for (var i = 0; i < 5; i++)
        {
            await TickAsync(client, "match-42");
        }

        var after = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");

        var ship = after!.Ships.Single(s => s.Username == "player1");
        Assert.Equal(5, after.Tick);
        Assert.True(ship.Position[0] <= after.Arena.HalfWidth && ship.Position[0] >= -after.Arena.HalfWidth,
            $"Ship escaped the arena: {ship.Position[0]}");
        Assert.True(ship.Position[1] <= after.Arena.HalfHeight && ship.Position[1] >= -after.Arena.HalfHeight,

            $"Ship escaped the arena: {ship.Position[1]}");
    }
    [Fact]

    public async Task CommandsAreBufferedWhileSimulationIsStopped()
    {
        using var factory = NewFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",

            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100",
            ["Server:Simulation:FireCooldownTicks"] = "0"
        });
        using var client = factory.CreateClient();
        await ResetAsync(client, "match-42", autoTick: false);
        var thrust = await PostCommandAsync(client, "player1", "match-42", "Thrust", new { velocity = new[] { 2, 0 } });
        var fire = await PostCommandAsync(client, "player2", "match-42", "Fire", new { direction = new[] { -1, 0 } });

        foreach (var accepted in new[] { thrust, fire })
        {
            var status = await WaitCommandAsync(client, accepted.CommandId);
            Assert.Equal("succeeded", status.Status);
        }
        var frozen = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.NotNull(frozen);
        Assert.Equal(new[] { -14, 0 }, frozen.Ships.Single(s => s.Username == "player1").Position);
        Assert.Empty(frozen.Projectiles);
        await TickAsync(client, "match-42");
        var running = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.NotNull(running);

        Assert.Equal(new[] { -12, 0 }, running.Ships.Single(s => s.Username == "player1").Position);

        var projectile = Assert.Single(running.Projectiles);
        Assert.Equal("player2", projectile.Owner);
    }

    [Fact]
    public async Task ShipToShipCollisionBouncesAndDamagesBothShips()
    {
        using var factory = NewFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",

            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100",
            ["Server:Simulation:ArenaHalfWidth"] = "6",
            ["Server:Simulation:InitialShipHp"] = "100",

            ["Server:Simulation:ShipCollisionDamage"] = "10",
            ["Server:Simulation:FireCooldownTicks"] = "0"

        });
        using var client = factory.CreateClient();
        await ResetAsync(client, "match-42", autoTick: false);
        var p1 = await PostCommandAsync(client, "player1", "match-42", "Thrust", new { velocity = new[] { 2, 0 } });
        var p2 = await PostCommandAsync(client, "player2", "match-42", "Thrust", new { velocity = new[] { -2, 0 } });
        await WaitCommandAsync(client, p1.CommandId);

        await WaitCommandAsync(client, p2.CommandId);
        await TickAsync(client, "match-42");
        await TickAsync(client, "match-42");
        var state = await client.GetFromJsonAsync<GameStateSnapshot>("/games/match-42");
        Assert.NotNull(state);
        var ship1 = state.Ships.Single(s => s.Username == "player1");
        var ship2 = state.Ships.Single(s => s.Username == "player2");
        Assert.NotEqual(ship1.Position, ship2.Position);
        Assert.Equal(90, ship1.Hp);
        Assert.Equal(90, ship2.Hp);
        Assert.Equal(new[] { -2, 0 }, ship1.Velocity);
        Assert.Equal(new[] { 2, 0 }, ship2.Velocity);
        Assert.Contains(state.Events, e => e.Type == "collision");
    }
    [Fact]
    public async Task FleetCommandsRouteToTheAddressedShip()
    {
        using var factory = NewFactory(new Dictionary<string, string?>

        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",

            ["Server:RateLimit:RefillPerSecond"] = "100"
        });
        using var client = factory.CreateClient();
        var create = await client.PostAsJsonAsync("/games", new
        {
            game_id = "fleet-1",
            participants = new[] { "player1", "player2" },

            fleet = new Dictionary<string, int> { ["player1"] = 2 },
            arena_spawn = true

        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var created = await create.Content.ReadFromJsonAsync<GameStateSnapshot>();
        Assert.NotNull(created);

        Assert.Equal(3, created.Ships.Count);
        var shipIds = created.Ships.Select(s => s.ShipId).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["player1", "player1-2", "player2"], shipIds);
        Assert.Equal(["player1", "player1-2"], created.Ships.Where(s => s.Username == "player1").Select(s => s.ShipId).Order().ToArray());
        var thrust = await PostCommandAsync(client, "player1", "fleet-1", "Thrust", new { velocity = new[] { 2, 0 }, ship_id = "player1-2" });
        var thrustStatus = await WaitCommandAsync(client, thrust.CommandId);
        Assert.Equal("succeeded", thrustStatus.Status);

        Assert.Equal("player1-2", thrustStatus.Result?.ShipId);
        await TickAsync(client, "fleet-1");
        var state = await client.GetFromJsonAsync<GameStateSnapshot>("/games/fleet-1");

        Assert.NotNull(state);
        var defaultShip = state.Ships.Single(s => s.ShipId == "player1");
        var secondShip = state.Ships.Single(s => s.ShipId == "player1-2");

        Assert.NotEqual(defaultShip.Position, secondShip.Position);
        Assert.Equal(created.Ships.Single(s => s.ShipId == "player1").Position, defaultShip.Position);
        Assert.NotEqual(created.Ships.Single(s => s.ShipId == "player1-2").Position, secondShip.Position);
        var unknown = await PostCommandAsync(client, "player1", "fleet-1", "Thrust", new { velocity = new[] { 1, 0 }, ship_id = "player1-9" });
        var unknownStatus = await WaitCommandAsync(client, unknown.CommandId);
        Assert.Equal("failed", unknownStatus.Status);
        Assert.Contains("was not found", unknownStatus.Error ?? string.Empty);
        var foreign = await PostCommandAsync(client, "player1", "fleet-1", "Thrust", new { velocity = new[] { 1, 0 }, ship_id = "player2" });
        var foreignStatus = await WaitCommandAsync(client, foreign.CommandId);
        Assert.Equal("failed", foreignStatus.Status);
        Assert.Contains("was not found for player 'player1'", foreignStatus.Error ?? string.Empty);

    }
    [Fact]
    public async Task RulesFileConfiguresFuelPerObjectHpAndTickInterval()
    {
        using var factory = NewFactory(new Dictionary<string, string?>
        {
            ["Server:Workers:WorkerCount"] = "2",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100",
            ["Server:Simulation:FireCooldownTicks"] = "0"
        });
        using var client = factory.CreateClient();
        const string rules = """

        {
            "tick": { "interval_ms": 30 },
            "ship": { "initial_hp": 50, "fire_cooldown_ticks": 0 },
            "fuel": { "enabled": true, "initial": 5, "burn_per_move": 2 },

            "objects": { "player2": { "initial_hp": 80 } }
        }
        """;
        var create = await client.PostAsJsonAsync("/games", new
        {

            game_id = "rules-1",

            participants = new[] { "player1", "player2" },
            rules
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var created = await create.Content.ReadFromJsonAsync<GameStateSnapshot>();
        Assert.NotNull(created);
        Assert.True(created.FuelEnabled);

        Assert.Equal(50, created.Ships.Single(s => s.ShipId == "player1").Hp);
        Assert.Equal(80, created.Ships.Single(s => s.ShipId == "player2").Hp);
        Assert.Equal(5, created.Ships.Single(s => s.ShipId == "player1").Fuel);
        Assert.Equal(5, created.Ships.Single(s => s.ShipId == "player2").Fuel);
        var thrust = await PostCommandAsync(client, "player1", "rules-1", "Thrust", new { velocity = new[] { 2, 0 } });
        await WaitCommandAsync(client, thrust.CommandId);

        await TickAsync(client, "rules-1");
        var moved = await client.GetFromJsonAsync<GameStateSnapshot>("/games/rules-1");
        var mover = moved!.Ships.Single(s => s.ShipId == "player1");
        Assert.Equal(3, mover.Fuel);
        Assert.Equal(new[] { -12, 0 }, mover.Position);
        for (var i = 0; i < 3; i++)

        {
            await TickAsync(client, "rules-1");
        }
        var dry = await client.GetFromJsonAsync<GameStateSnapshot>("/games/rules-1");
        var dryShip = dry!.Ships.Single(s => s.ShipId == "player1");
        Assert.Equal(1, dryShip.Fuel);
        Assert.Contains(dry.Events, e => e.Type == "out_of_fuel");
        var lastTick = dry.Tick;
        await TickAsync(client, "rules-1");
        var stillDry = await client.GetFromJsonAsync<GameStateSnapshot>("/games/rules-1");
        Assert.Equal(stillDry!.Ships.Single(s => s.ShipId == "player1").Position,
            dryShip.Position);

        var auto = await client.PostAsJsonAsync("/games/rules-1/simulation/start", new { });
        Assert.Equal(HttpStatusCode.Accepted, auto.StatusCode);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var latest = await client.GetFromJsonAsync<GameStateSnapshot>("/games/rules-1");
            if (latest is not null && latest.Tick >= lastTick + 5)
                break;
            await Task.Delay(25);
        }
        var final = await client.GetFromJsonAsync<GameStateSnapshot>("/games/rules-1");

        Assert.True(final!.Tick >= lastTick + 5, $"Rules tick interval was not applied: {final.Tick} vs {lastTick}");
    }
    [Fact]
    public async Task InvalidRulesFileIsRejectedWithBadRequest()
    {
        using var factory = NewFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "2" });
        using var client = factory.CreateClient();
        var invalid = await client.PostAsJsonAsync("/games", new
        {
            game_id = "bad-rules",

            participants = new[] { "player1", "player2" },
            rules = "{ not valid json"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var unknownSection = await client.PostAsJsonAsync("/games", new
        {

            game_id = "bad-rules-2",
            participants = new[] { "player1", "player2" },
            rules = """{ "ship": { "initial_hp": -5, "fire_cooldown_ticks": 0 } }"""
        });

        Assert.Equal(HttpStatusCode.BadRequest, unknownSection.StatusCode);
        var unknownObject = await client.PostAsJsonAsync("/games", new
        {
            game_id = "bad-rules-3",

            participants = new[] { "player1", "player2" },
            rules = """{ "objects": { "ghost": { "initial_hp": 10 } } }"""
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknownObject.StatusCode);
    }

    [Fact]
    public async Task AdminStateExposesWorkersQueuesAndGames()
    {
        using var factory = NewFactory(new Dictionary<string, string?>

        {
            ["Server:Workers:WorkerCount"] = "3",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        });

        using var client = factory.CreateClient();
        var noop = await PostCommandAsync(client, "player1", "match-42", "NoOp", new { });
        await WaitCommandAsync(client, noop.CommandId);

        var admin = await client.GetFromJsonAsync<AdminStateResponse>("/admin/state");
        Assert.NotNull(admin);
        Assert.Equal(3, admin.WorkerCount);
        Assert.Equal(3, admin.Partitions.Count);
        Assert.All(admin.Partitions, p =>
        {
            Assert.InRange(p.Index, 0, 2);

            Assert.True(p.QueueDepth >= 0);
            Assert.True(p.QueueCapacity > 0);

            Assert.InRange(p.Utilization, 0, 1);
        });
        Assert.Contains(admin.Partitions, p => p.ProcessedTotal >= 1);

        var game = admin.Games.SingleOrDefault(g => g.GameId == "match-42");
        Assert.NotNull(game);
        Assert.InRange(game.Partition, 0, 2);
        Assert.Equal("in_progress", game.Status);
        Assert.Equal(2, game.Participants.Count);

        Assert.Equal(2, game.ShipCount);
        var gamePartition = admin.Partitions.Single(p => p.Index == game.Partition);
        Assert.True(gamePartition.ProcessedTotal >= 1);
    }
    private static CustomConfigServerFactory NewFactory(Dictionary<string, string?> config) => new(config);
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
    private static async Task ResetAsync(HttpClient client, string gameId, bool autoTick)
    {

        var reset = await client.PostAsJsonAsync($"/games/{gameId}/reset", new { auto_tick = autoTick });
        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
        var ack = await reset.Content.ReadFromJsonAsync<CommandAcceptedResponse>();

        await WaitCommandAsync(client, ack!.CommandId);
    }
    private static async Task TickAsync(HttpClient client, string gameId)
    {
        var tick = await client.PostAsync($"/games/{gameId}/tick", null);
        Assert.Equal(HttpStatusCode.Accepted, tick.StatusCode);
        var ack = await tick.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await WaitCommandAsync(client, ack!.CommandId);
    }
}
