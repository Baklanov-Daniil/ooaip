using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SpaceBattle.Server;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Middleware;
using SpaceBattle.Server.Queues;

namespace SpaceBattle.Lib.Tests;

public sealed class ServerIntegrationTests : IClassFixture<ServerFactory>
{
    private readonly HttpClient _client;

    public ServerIntegrationTests(ServerFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task HealthAndReadinessEndpointsReturnExpectedStatus()
    {
        var healthResponse = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
        var health = await healthResponse.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.Equal("ok", health?.Status);

        var readyResponse = await _client.GetAsync("/ready");
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
        var ready = await readyResponse.Content.ReadFromJsonAsync<ReadinessResponse>();
        Assert.NotNull(ready);
        Assert.Equal("ready", ready.Status);
        Assert.True(ready.WorkersRunning);
        Assert.True(ready.QueueAccepting);
        Assert.True(ready.WorkerCount > 0);
    }

    [Fact]
    public async Task ValidCommandsReturnMonotonicAcks()
    {
        var first = await _client.PostAsJsonAsync("/command", ValidCommand("player1"));
        var second = await _client.PostAsJsonAsync("/command", ValidCommand("player1"));

        var firstAck = await first.Content.ReadFromJsonAsync<AckResponse>();
        var secondAck = await second.Content.ReadFromJsonAsync<AckResponse>();

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.NotNull(firstAck);
        Assert.NotNull(secondAck);
        Assert.False(string.IsNullOrWhiteSpace(firstAck.CommandId));
        Assert.False(string.IsNullOrWhiteSpace(secondAck.CommandId));
        Assert.NotEqual(firstAck.CommandId, secondAck.CommandId);
        Assert.True(secondAck.Ack > firstAck.Ack);
        Assert.Equal(firstAck.RoutingHash, secondAck.RoutingHash);
        Assert.Equal("queued", firstAck.Status);
        Assert.Equal($"/commands/{firstAck.CommandId}", firstAck.StatusUrl);
        Assert.Equal(firstAck.StatusUrl, first.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData("{\"username\":\"player1\",\"game_id\":\"match-42\",\"command\":{\"type\":\"Start\",\"args\":{}},\"extra\":1}", 400)]
    [InlineData("{\"username\":\"player1\",\"game_id\":\"match-42\",\"command\":{\"type\":\"Start\"}}", 400)]
    [InlineData("{\"username\":\"player1\",\"game_id\":\"match-42\",\"command\":{\"type\":\"Start\",\"args\":[]}}", 400)]
    [InlineData("{\"username\":\"\",\"game_id\":\"match-42\",\"command\":{\"type\":\"Start\",\"args\":{}}}", 400)]
    [InlineData("{\"username\":123,\"game_id\":\"match-42\",\"command\":{\"type\":\"Start\",\"args\":{}}}", 400)]
    [InlineData("{not-json", 400)]
    [InlineData("", 400)]
    [InlineData("{\"username\":\"player1\",\"game_id\":\"missing\",\"command\":{\"type\":\"Start\",\"args\":{}}}", 404)]
    [InlineData("{\"username\":\"outsider\",\"game_id\":\"match-42\",\"command\":{\"type\":\"Start\",\"args\":{}}}", 403)]
    public async Task ValidationReturnsExpectedStatusAndErrorContract(string json, int status)
    {
        var response = await _client.PostAsync("/command", new StringContent(json, Encoding.UTF8, "application/json"));

        Assert.Equal(status, (int)response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace(error.Error));
    }

    [Fact]
    public async Task WrongMethodOnCommandEndpointReturns405WithAllowHeader()
    {
        var response = await _client.GetAsync("/command");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Contains("POST", response.Content.Headers.Allow);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("Method not allowed", error?.Error);
    }

    [Fact]
    public async Task UnknownCommandStatusAndUnknownRouteReturn404JsonError()
    {
        var unknownCmd = await _client.GetAsync("/commands/nonexistent-id");
        Assert.Equal(HttpStatusCode.NotFound, unknownCmd.StatusCode);
        var cmdError = await unknownCmd.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("Command was not found", cmdError?.Error);

        var unknownRoute = await _client.GetAsync("/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, unknownRoute.StatusCode);
        var routeError = await unknownRoute.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("Endpoint was not found", routeError?.Error);
    }

    [Fact]
    public async Task OversizedBodyReturns413()
    {
        var response = await _client.PostAsync("/command", new StringContent(new string('x', 70000)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("Request body is too large", error?.Error);
    }

    [Fact]
    public async Task StreamedOversizedBodyWithoutContentLengthReturns413()
    {
        using var factory = new CustomConfigServerFactory(new Dictionary<string, string?>
        {
            ["Server:Http:MaxBodyBytes"] = "64"
        });
        using var client = factory.CreateClient();

        using var content = new UnknownLengthContent(Encoding.UTF8.GetBytes(new string('a', 128)));
        var response = await client.PostAsync("/command", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("Request body is too large", error?.Error);
    }

    [Fact]
    public async Task SlowRequestBodyReturns408RequestTimeout()
    {
        var options = Options.Create(new ServerOptions
        {
            Http = new HttpServerOptions
            {
                MaxBodyBytes = 1024,
                ReadTimeoutMilliseconds = 50
            }
        });

        var nextCalled = false;
        var middleware = new RequestBodyMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            options,
            NullLogger<RequestBodyMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/command";
        context.Items[typeof(RequestState)] = new RequestState();
        context.Request.Body = new HangingReadStream();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status408RequestTimeout, context.Response.StatusCode);

        context.Response.Body.Position = 0;
        var bodyText = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("Request body read timed out", bodyText);
    }

    [Fact]
    public async Task RateLimitIsPerPlayerAndReturns429()
    {
        using var factory = new RateLimitFactory();
        using var client = factory.CreateClient();

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/command", ValidCommand("player1"))).StatusCode);

        var limited = await client.PostAsJsonAsync("/command", ValidCommand("player1"));
        var otherPlayer = await client.PostAsJsonAsync("/command", ValidCommand("player2"));

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.Accepted, otherPlayer.StatusCode);
    }

    [Fact]
    public async Task ParsingCapacityReturns503AndClosesConnection()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var factory = new ParsingCapacityFactory(firstEntered, releaseFirst);
        using var client = factory.CreateClient();

        var firstRequestTask = client.PostAsJsonAsync("/command", ValidCommand("player1"));
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondResponse = await client.PostAsJsonAsync("/command", ValidCommand("player2"));

        releaseFirst.TrySetResult();
        var firstResponse = await firstRequestTask;

        Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, secondResponse.StatusCode);
        Assert.Equal("1", secondResponse.Headers.RetryAfter?.ToString());
        Assert.Equal("close", secondResponse.Headers.Connection.ToString());
    }

    [Fact]
    public async Task UnhandledExceptionReturns500WithoutLeakingInternalDetails()
    {
        const string secretMessage = "SENSITIVE_INTERNAL_DB_PASSWORD_LEAK";
        var middleware = new UnhandledExceptionMiddleware(
            _ => throw new InvalidOperationException(secretMessage),
            NullLogger<UnhandledExceptionMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/command";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var bodyText = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("Internal server error", bodyText);
        Assert.DoesNotContain(secretMessage, bodyText);
        Assert.DoesNotContain("InvalidOperationException", bodyText);
    }

    private static object ValidCommand(string username) => new
    {
        username,
        game_id = "match-42",
        command = new { type = "Start", args = new { } }
    };

    private sealed record AckResponse(
        [property: JsonPropertyName("command_id")] string CommandId,
        [property: JsonPropertyName("ack")] long Ack,
        [property: JsonPropertyName("routing_hash")] int RoutingHash,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("status_url")] string StatusUrl);

    private sealed class UnknownLengthContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    private sealed class HangingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}

public sealed class ServerFactory : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Server:Http:Port"] = "5081",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        }));
        return base.CreateHost(builder);
    }
}

public sealed class RateLimitFactory : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Server:RateLimit:RefillPerSecond"] = "0.1",
            ["Server:RateLimit:BurstCapacity"] = "2",
            ["Server:RateLimit:MaxEntries"] = "100",
            ["Server:RateLimit:EntryTtlSeconds"] = "60"
        }));
        return base.CreateHost(builder);
    }
}

public sealed class ParsingCapacityFactory(
    TaskCompletionSource firstEntered,
    TaskCompletionSource releaseFirst) : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Server:Http:MaxConcurrentParsing"] = "1",
            ["Server:RateLimit:BurstCapacity"] = "100",
            ["Server:RateLimit:RefillPerSecond"] = "100"
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICommandEnqueuer>();
            services.AddSingleton<ICommandEnqueuer>(sp =>
                new GatedCommandEnqueuer(
                    sp.GetRequiredService<PartitionedCommandQueue>(),
                    firstEntered,
                    releaseFirst));
        });
        base.ConfigureWebHost(builder);
    }

    private sealed class GatedCommandEnqueuer(
        ICommandEnqueuer inner,
        TaskCompletionSource entered,
        TaskCompletionSource release) : ICommandEnqueuer
    {
        public bool IsAccepting => inner.IsAccepting;

        public async ValueTask<QueueEnqueueOutcome> EnqueueAsync(QueuedCommand command, CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return await inner.EnqueueAsync(command, cancellationToken);
        }
    }
}

public sealed class CustomConfigServerFactory(
    IDictionary<string, string?> overrides,
    Action<IServiceCollection>? configureTestServices = null) : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(overrides));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (configureTestServices is not null)
        {
            builder.ConfigureTestServices(configureTestServices);
        }

        base.ConfigureWebHost(builder);
    }
}
