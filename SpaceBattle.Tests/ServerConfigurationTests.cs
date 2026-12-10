using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Lib.Tests;

public sealed class ServerConfigurationTests
{
    [Fact]
    public async Task CustomConfigurationIsAppliedAcrossComponents()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Http:Port"] = "5199",
            ["Server:Http:MaxBodyBytes"] = "128",
            ["Server:Http:ReadTimeoutMilliseconds"] = "1500",
            ["Server:Http:MaxConcurrentParsing"] = "12",
            ["Server:Workers:WorkerCount"] = "3",
            ["Server:Workers:ShutdownDrainTimeoutMilliseconds"] = "2500",
            ["Server:Queue:CapacityPerWorker"] = "16",
            ["Server:Queue:FullPolicy"] = "Wait",
            ["Server:Queue:EnqueueTimeoutMilliseconds"] = "250",
            ["Server:RateLimit:RefillPerSecond"] = "5",
            ["Server:RateLimit:BurstCapacity"] = "10",
            ["Server:RateLimit:MaxEntries"] = "500",
            ["Server:RateLimit:EntryTtlSeconds"] = "120",
            ["Server:Routing:Algorithm"] = "Hash",
            ["Server:StatusStore:MaxEntries"] = "200"
        });

        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
        Assert.Equal(5199, options.Http.Port);
        Assert.Equal(128, options.Http.MaxBodyBytes);
        Assert.Equal(3, options.Workers.WorkerCount);
        Assert.Equal(QueueFullPolicy.Wait, options.Queue.FullPolicy);

        var routing = factory.Services.GetRequiredService<IRoutingTable>();
        var queue = factory.Services.GetRequiredService<ICommandQueueConsumer>();
        Assert.Equal(3, routing.PartitionCount);
        Assert.Equal(3, queue.PartitionCount);

        var ready = await client.GetFromJsonAsync<ReadinessResponse>("/ready");
        Assert.NotNull(ready);
        Assert.Equal(3, ready.WorkerCount);

        // Verify custom MaxBodyBytes (128) is enforced, not the default 65536.
        var tooBig = await client.PostAsync("/command", new StringContent(new string('a', 150), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);

        // Verify Kestrel setup applies the configured MaxRequestBodySize from Options.
        var kestrelOptions = new KestrelServerOptions();
        new KestrelServerOptionsSetup(Options.Create(options)).Configure(kestrelOptions);
        Assert.Equal(128, kestrelOptions.Limits.MaxRequestBodySize);
    }

    [Theory]
    [InlineData("Server:Http:Port", "0")]
    [InlineData("Server:Http:Port", "65536")]
    [InlineData("Server:Http:MaxBodyBytes", "0")]
    [InlineData("Server:Http:MaxBodyBytes", "-10")]
    [InlineData("Server:Http:ReadTimeoutMilliseconds", "0")]
    [InlineData("Server:Http:MaxConcurrentParsing", "0")]
    [InlineData("Server:Workers:WorkerCount", "0")]
    [InlineData("Server:Workers:WorkerCount", "-2")]
    [InlineData("Server:Workers:ShutdownDrainTimeoutMilliseconds", "0")]
    [InlineData("Server:Queue:CapacityPerWorker", "0")]
    [InlineData("Server:Queue:EnqueueTimeoutMilliseconds", "0")]
    [InlineData("Server:RateLimit:RefillPerSecond", "0")]
    [InlineData("Server:RateLimit:RefillPerSecond", "-1")]
    [InlineData("Server:RateLimit:BurstCapacity", "0.5")]
    [InlineData("Server:RateLimit:MaxEntries", "0")]
    [InlineData("Server:RateLimit:EntryTtlSeconds", "0")]
    [InlineData("Server:Routing:Algorithm", "UnknownAlgo")]
    [InlineData("Server:StatusStore:MaxEntries", "0")]
    [InlineData("Server:Simulation:TickIntervalMilliseconds", "0")]
    [InlineData("Server:Simulation:ArenaHalfWidth", "0")]
    [InlineData("Server:Simulation:ArenaHalfHeight", "0")]
    [InlineData("Server:Simulation:InitialShipHp", "0")]
    [InlineData("Server:Simulation:ProjectileDamage", "0")]
    [InlineData("Server:Simulation:ProjectileSpeed", "0")]
    [InlineData("Server:Simulation:ProjectileTtlTicks", "0")]
    [InlineData("Server:Simulation:FireCooldownTicks", "-1")]
    public void InvalidConfigurationPreventsServerStartup(string key, string invalidValue)
    {
        var loggerProvider = new CapturingLoggerProvider();
        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                [key] = invalidValue
            },
            services => services.AddSingleton<ILoggerProvider>(loggerProvider));

        var ex = Record.Exception(() => factory.CreateClient());

        // Startup must be refused. Known framework race in Mvc.Testing's deferred host: when the
        // entry point's startup fails, HostingAbstractionsHostExtensions.RunAsync disposes the host
        // in its finally-block while the test thread reads host.Services inside DeferredHost.StartAsync,
        // so the surfaced exception is either the real validation error or ObjectDisposedException
        // (not fixed as of Microsoft.AspNetCore.Mvc.Testing 10.0.15). ObjectDisposedException can
        // only mean "startup failed" here, because a host that starts successfully is never disposed
        // while CreateClient is still running.
        Assert.NotNull(ex);
        Assert.True(
            ex is OptionsValidationException or ObjectDisposedException,
            $"Expected startup to fail validation, got: {ex}");

        // The host logs the real startup failure before any disposal, so the actual cause is
        // deterministically observable through the captured log in both race outcomes.
        Assert.Contains(loggerProvider.Entries, e => e.Exception is OptionsValidationException);
    }

    [Fact]
    public void InvalidQueueFullPolicyStringPreventsServerStartup()
    {
        var loggerProvider = new CapturingLoggerProvider();
        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                ["Server:Queue:FullPolicy"] = "DropSilently"
            },
            services => services.AddSingleton<ILoggerProvider>(loggerProvider));

        var ex = Record.Exception(() => factory.CreateClient());

        // Same deferred-host race as above: the surfaced exception is either the binding error
        // itself or ObjectDisposedException (both mean "startup was refused").
        Assert.NotNull(ex);
        Assert.True(
            ex is InvalidOperationException or ObjectDisposedException,
            $"Expected startup to fail with invalid Queue:FullPolicy, got: {ex}");

        Assert.Contains(loggerProvider.Entries, e => e.Exception is InvalidOperationException);
    }
}
