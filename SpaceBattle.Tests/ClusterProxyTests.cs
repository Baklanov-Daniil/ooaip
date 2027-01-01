using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using SpaceBattle.Server;
using SpaceBattle.Server.Cluster;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Games;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public sealed class ClusterProxyTests
{
    private static ClusterProxy NewProxy(FakeHandler handler, bool enabled = true)
    {
        var registry = new InMemoryGameRegistry(new SimulationOptions(), null);
        var options = Options.Create(new ServerOptions
        {
            Cluster = new ClusterOptions
            {
                Enabled = enabled,
                NodeId = "A",
                PeerBaseUrl = "http://peer",
                SharedSecret = "secret"
            }
        });
        return new ClusterProxy(registry, new FakeFactory(handler), options);
    }

    [Fact]
    public async Task ForwardCommandSendsBodyAndSecret()
    {
        var handler = new FakeHandler(HttpStatusCode.Accepted, "{\"ok\":true}", "application/json");
        var proxy = NewProxy(handler);
        var result = await proxy.ForwardCommandAsync(Encoding.UTF8.GetBytes("{\"x\":1}"), CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(202, result!.StatusCode);
        Assert.Equal("http://peer/command", handler.Last!.RequestUri!.ToString());
        Assert.Equal("secret", handler.Last.Headers.GetValues("X-Cluster-Key").Single());
        Assert.Contains("\"ok\"", Encoding.UTF8.GetString(result.Body));
    }

    [Fact]
    public async Task MigrateExportsAndRemovesLocalGame()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, """{"counts":{"restored_games":1,"skipped_existing":0}}""", "application/json");
        var proxy = NewProxy(handler);
        var registry = new InMemoryGameRegistry(new SimulationOptions(), null);
        var options = Options.Create(new ServerOptions
        {
            Cluster = new ClusterOptions { Enabled = true, PeerBaseUrl = "http://peer", SharedSecret = "secret" }
        });
        var proxyWithGame = new ClusterProxy(registry, new FakeFactory(handler), options);
        Assert.True(registry.TryRegisterGame("mig", ["player1", "player2"], autoTickEnabled: false, arenaSpawn: true));
        var result = await proxyWithGame.MigrateAsync("mig", CancellationToken.None);
        Assert.True(result.Success);
        Assert.False(registry.Exists("mig"));
        Assert.Equal("http://peer/internal/games", handler.Last!.RequestUri!.ToString());
    }

    private sealed class FakeFactory(FakeHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeHandler(HttpStatusCode status, string body, string contentType) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, contentType)
            });
        }
    }
}
