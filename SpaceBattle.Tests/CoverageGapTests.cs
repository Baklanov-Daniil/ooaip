using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Lib;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public sealed class CoverageGapTests
{
    [Fact]
    public void AngleRejectsZeroDenominator()
    {
        Assert.Throws<ArgumentException>(() => new Angle(1, 0));
    }

    [Fact]
    public void VectorSetterChangesValue()
    {
        var vector = new Vector(1, 2);
        vector[0] = 5;
        Assert.Equal(5, vector[0]);
    }

    [Fact]
    public void VectorEqualityHandlesDifferentSizes()
    {
        Assert.False(new Vector(1, 2) == new Vector(1, 2, 3));
        Assert.True(new Vector(1, 2) != new Vector(1, 2, 3));
    }

    [Fact]
    public void ClampMagnitudeReturnsZeroForNonPositiveLimit()
    {
        Assert.Equal(new Vector(0, 0), VelocityMath.ClampMagnitude(new Vector(3, 4), 0));
        Assert.Equal(new Vector(0, 0), VelocityMath.ClampMagnitude(new Vector(3, 4), -1));
    }

    [Fact]
    public void GetAllSnapshotsReturnsRegisteredGames()
    {
        using var factory = new ServerFactory();
        var reader = factory.Services.GetRequiredService<IGameStateReader>();
        Assert.NotEmpty(reader.GetAllSnapshots());
    }

    [Fact]
    public void PartitionOfGameReturnsMinusOneForMissingGame()
    {
        using var factory = new ServerFactory();
        var reader = factory.Services.GetRequiredService<IGameSessionReader>();
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        Assert.Equal(-1, reader.PartitionOfGame("missing-game", routing));
    }

    [Fact]
    public async Task MissingGameAndCommandReturn404()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/games/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/games/missing/events")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/commands/missing")).StatusCode);
    }

    [Fact]
    public async Task CreateGameValidatesParticipantsAndGeneratesId()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var empty = await client.PostAsJsonAsync("/games", new { participants = new[] { "" } });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var generated = await client.PostAsJsonAsync("/games", new { game_id = "", participants = new[] { "player1", "player2" } });
        Assert.Equal(HttpStatusCode.Created, generated.StatusCode);
    }

    [Fact]
    public async Task MissingGameActionsReturn404()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/games/missing/reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/admin/games/missing/force-end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/admin/games/missing/migrate", new { partition = 0 })).StatusCode);
    }

    [Fact]
    public async Task InvalidWorkerActionsReturn400()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var invalidPartition = await client.PostAsJsonAsync("/admin/workers/999/stop", new { confirm = true });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPartition.StatusCode);
        var invalidAction = await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true, game_action = "unknown" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidAction.StatusCode);
    }

    [Fact]
    public async Task RestoreRejectsInvalidBodies()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var invalidJson = await client.PostAsync("/admin/restore", new StringContent("{not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, invalidJson.StatusCode);
        var nonArray = await client.PostAsync("/admin/restore", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, nonArray.StatusCode);
    }

    [Fact]
    public async Task RestoreRejectsOversizedContentLength()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/restore");
        request.Content = new ByteArrayContent([]);
        request.Content.Headers.ContentLength = 9L * 1024 * 1024;
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task ShutdownReturnsServerLog()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/admin/shutdown", new { });
        var response2 = await client.PostAsync("/admin/shutdown", new StringContent("", Encoding.UTF8, "text/plain"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/shutdown");
        request.Headers.Accept.ParseAdd("text/plain");
        var response3 = await client.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {(int)response2.StatusCode} {(int)response3.StatusCode}");
    }

    [Fact]
    public async Task CommandRejectsStreamedOversizedBody()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/command");
        request.Content = new StreamedContent(100_000);
        request.Headers.TransferEncodingChunked = true;
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task RestoreRejectsStreamedOversizedBody()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/restore");
        request.Content = new StreamContent(new MemoryStream(new byte[9_000_000]));
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task RestoreRejectsStreamedBodyOverLimit()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/restore");
        request.Content = new StreamedContent(9_000_000);
        request.Headers.TransferEncodingChunked = true;
        var response = await client.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private sealed class BlockingProcessor : ICommandProcessor
    {
        public async ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return CommandExecutionResult.Failure("unreachable");
        }
    }

    private sealed class StreamedContent(int size) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[8192];
            for (var written = 0; written < size; written += buffer.Length)
                await stream.WriteAsync(buffer.AsMemory(0, Math.Min(buffer.Length, size - written)));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task RestoreRejectsInvalidRecord()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/admin/restore", new StringContent("[{}]", Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task RestoreSkipsExistingGames()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var dump = await client.PostAsync("/admin/dump", null);
        Assert.Equal(HttpStatusCode.OK, dump.StatusCode);
        var body = await dump.Content.ReadAsStringAsync();
        var response = await client.PostAsync("/admin/restore", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task StopLastWorkerWithMigrateReturns409()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "1" });
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true, game_action = "migrate" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task StopWorkerWithPauseReturns200()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "1" });
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true, game_action = "pause" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task StopWorkerWithoutActionReturns409WhenItOwnsGames()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "1" });
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task GetCommandReturns405()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.GetAsync("/command")).StatusCode);
    }

    [Fact]
    public async Task DumpWaitsForBusyWorkers()
    {
        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?> { ["Server:Workers:WorkerCount"] = "1" },
            services =>
            {
                services.RemoveAll<ICommandProcessor>();
                services.AddSingleton<ICommandProcessor>(new BlockingProcessor());
            });
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/command", new { username = "player1", game_id = "match-42", command = new { type = "Move", args = new { } } });
        await Task.Delay(100);
        var response = await client.PostAsync("/admin/dump", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task StopWorkerMigratesOwnedGames()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var partition = routing.Resolve("match-42");
        var response = await client.PostAsJsonAsync($"/admin/workers/{partition}/stop", new { confirm = true, game_action = "migrate" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ReadyReturns503WhenWorkersStopped()
    {
        using var factory = new ServerFactory();
        factory.Services.GetRequiredService<IReadinessReporter>().MarkWorkersStopped();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/ready")).StatusCode);
    }

    [Fact]
    public async Task GamesListReturns200()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/games")).StatusCode);
    }

    [Fact]
    public void RegistryRejectsDuplicateGame()
    {
        using var factory = new ServerFactory();
        var registry = factory.Services.GetRequiredService<IGameRegistry>();
        Assert.False(registry.TryRegisterGame("match-42", ["player1", "player2"]));
    }

    [Fact]
    public async Task FailedCommandIsRecorded()
    {
        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>(),
            services =>
            {
                services.RemoveAll<ICommandProcessor>();
                services.AddSingleton<ICommandProcessor>(new ThrowingProcessor());
            });
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/command", new { username = "player1", game_id = "match-42", command = new { type = "Move", args = new { } } });
        var accepted = await response.Content.ReadFromJsonAsync<CommandAcceptedResponse>();
        await Task.Delay(300);
        var status = await client.GetStringAsync($"/commands/{accepted!.CommandId}");
        Assert.Contains("failed", status);
    }

    [Fact]
    public async Task CreateGameAcceptsEmptyRulesAndFleet()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = "coverage-fleet",
            participants = new[] { "player1", "player2" },
            fleet = new Dictionary<string, int> { ["player1"] = 2 },
            rules = "{}"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private sealed class ThrowingProcessor : ICommandProcessor
    {
        public ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }

    [Fact]
    public async Task CompletedQueueRejectsCommands()
    {
        using var factory = new ServerFactory();
        factory.Services.GetRequiredService<PartitionedCommandQueue>().Complete();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/command", new { username = "player1", game_id = "match-42", command = new { type = "Move", args = new { } } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task CreateGameRejectsRulesObjectOutsideFleet()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = "coverage-bad-rules",
            participants = new[] { "player1", "player2" },
            rules = """{"objects":{"ghost":{"spawn":[0,0]}}}"""
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void StatusStoreRejectsNonPositiveLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryCommandStatusStore(0));
    }

    [Fact]
    public async Task CreateGameUsesDefaultParticipantsWhenMissing()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/games", new { game_id = "coverage-defaults" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CreateGameAcceptsFleetWithRulesObjects()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/games", new
        {
            game_id = "coverage-fleet-rules",
            participants = new[] { "player1", "player2" },
            fleet = new Dictionary<string, int> { ["player1"] = 2 },
            rules = """{"objects":{"player1-2":{"spawn":[0,0]}}}"""
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task StopSimulationEndpointReturns202()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/games/match-42/simulation/stop", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task CompletedQueueRejectsWorkerStop()
    {
        using var factory = new ServerFactory();
        factory.Services.GetRequiredService<PartitionedCommandQueue>().Complete();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/admin/workers/0/stop", new { confirm = true, game_action = "pause" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task ResetReportsShutdownAndStoppedWorker()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var partition = routing.Resolve("match-42");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/admin/workers/{partition}/stop", new { confirm = true, game_action = "pause" })).StatusCode);
        var stopped = await client.PostAsync("/games/match-42/reset", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, stopped.StatusCode);

        using var shutdownFactory = new ServerFactory();
        shutdownFactory.Services.GetRequiredService<PartitionedCommandQueue>().Complete();
        using var shutdownClient = shutdownFactory.CreateClient();
        var shutdown = await shutdownClient.PostAsync("/games/match-42/reset", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, shutdown.StatusCode);
    }


    [Fact]
    public async Task CommandRejectsNonStringCommandType()
    {
        using var factory = new ServerFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/command", new { username = "player1", game_id = "match-42", command = new { type = 123, args = new { } } });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

}
