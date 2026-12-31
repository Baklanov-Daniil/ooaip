using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public sealed class FinalCoverageTests
{
    [Fact]
    public void EntityKeyRejectsInvalidHexCharacter()
    {
        Assert.False(EntityKey.TryParse("g.000000000000000z", out _));
    }

    [Fact]
    public void DumpShipRulesSupportsLegacySpawnAngle()
    {
        var rules = new GameDumpShipRules(1, 1, null, 1, null, null, null, null, 1);
        Assert.Equal((1, 8), rules.SpawnAngle);
    }

    [Fact]
    public async Task StopWorkerRejectsInvalidJsonBody()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/admin/workers/0/stop", new StringContent("{bad", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RestoreRejectsNullRecord()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/admin/restore", new StringContent("[null]", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RestoreIsIdempotentForExistingGames()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var dump = await client.PostAsync("/admin/dump", null);
        var body = await dump.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/admin/restore", new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/admin/restore", new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode);
    }

    [Fact]
    public async Task StoppedWorkerRejectsCommand()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "1" });
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true, game_action = "pause" })).StatusCode);
        var response = await client.PostAsJsonAsync("/command", new { username = "player1", game_id = "match-42", command = new { type = "Move", args = new { } } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public void WorkerDiagnosticsIgnoresInvalidPartition()
    {
        var state = new WorkerDiagnosticsState(TimeProvider.System);
        state.Initialize(1);
        state.ReportProcessed(5, TimeSpan.Zero, false);
        Assert.DoesNotContain(state.GetPartitionStats(), stats => stats.Index == 5);
    }

    [Fact]
    public async Task CreateGameReturns201AndResetReturns202()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/games", new { game_id = "coverage-201", participants = new[] { "player1", "player2" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reset = await client.PostAsync("/games/coverage-201/reset", null);
        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
    }

    [Fact]
    public async Task MissingCommandStatusReturns404()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/commands/missing")).StatusCode);
    }

    [Fact]
    public void RegistryRejectsDuplicateRestoredGame()
    {
        using var factory = new ServerFactory();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        var spec = GameRulesAdapter.BuildSpec("match-42", ["player1", "player2"], GameRules.Empty, new SimulationOptions(), false, false, null);
        Assert.False(registry.TryRegisterRestoredGame("match-42", spec, new RestoredGameState(0, 0, false, null, false, [], [])));
    }
}
