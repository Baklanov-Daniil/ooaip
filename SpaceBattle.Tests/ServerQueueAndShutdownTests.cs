using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Middleware;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;

namespace SpaceBattle.Lib.Tests;

public sealed class ServerQueueAndShutdownTests
{
    [Fact]
    public async Task RejectPolicyReturns503WhenBoundedQueueIsFull()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var blockingProcessor = new DelegateCommandProcessor(async (cmd, ct) =>
        {
            firstStarted.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
            return CommandExecutionResult.Success(new ShipStateSnapshot([0, 0], [0, 0], "0 / 8", true, cmd.Sequence));
        });

        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                ["Server:Workers:WorkerCount"] = "1",
                ["Server:Queue:CapacityPerWorker"] = "1",
                ["Server:Queue:FullPolicy"] = "Reject",
                ["Server:RateLimit:BurstCapacity"] = "100",
                ["Server:RateLimit:RefillPerSecond"] = "100"
            },
            services =>
            {
                services.RemoveAll<ICommandProcessor>();
                services.AddSingleton<ICommandProcessor>(blockingProcessor);
            });
        using var client = factory.CreateClient();

        // Command 1 is picked up by the worker and blocks in processor.
        var first = await client.PostAsJsonAsync("/command", ValidCommand());
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Command 2 fills the single bounded queue slot (capacity = 1).
        var second = await client.PostAsJsonAsync("/command", ValidCommand());
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);

        // Command 3 hits a full queue and must be rejected with 503 + Retry-After: 1.
        var third = await client.PostAsJsonAsync("/command", ValidCommand());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, third.StatusCode);
        Assert.Equal("1", third.Headers.RetryAfter?.ToString());
        var error = await third.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("Command queue is full", error?.Error);

        releaseFirst.TrySetResult();
    }

    [Fact]
    public async Task WaitPolicyWaitsForFreeSlotAndTimesOutWith503IfStillFull()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var blockingProcessor = new DelegateCommandProcessor(async (cmd, ct) =>
        {
            firstStarted.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
            return CommandExecutionResult.Success(new ShipStateSnapshot([0, 0], [0, 0], "0 / 8", true, cmd.Sequence));
        });

        using var factory = new CustomConfigServerFactory(
            new Dictionary<string, string?>
            {
                ["Server:Workers:WorkerCount"] = "1",
                ["Server:Queue:CapacityPerWorker"] = "1",
                ["Server:Queue:FullPolicy"] = "Wait",
                ["Server:Queue:EnqueueTimeoutMilliseconds"] = "200",
                ["Server:RateLimit:BurstCapacity"] = "100",
                ["Server:RateLimit:RefillPerSecond"] = "100"
            },
            services =>
            {
                services.RemoveAll<ICommandProcessor>();
                services.AddSingleton<ICommandProcessor>(blockingProcessor);
            });
        using var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/command", ValidCommand());
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = await client.PostAsJsonAsync("/command", ValidCommand());
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);

        // While worker is still blocked, Wait policy times out after 200ms -> 503.
        var timedOut = await client.PostAsJsonAsync("/command", ValidCommand());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);

        // Start a request that must wait on the full queue, then release the worker mid-wait -> 202 Accepted.
        var waitingTask = client.PostAsJsonAsync("/command", ValidCommand());
        await Task.Delay(30);
        releaseFirst.TrySetResult();
        var acceptedAfterWait = await waitingTask;
        Assert.Equal(HttpStatusCode.Accepted, acceptedAfterWait.StatusCode);
    }

    [Fact]
    public async Task ClientCancellationBeforeEnqueueDoesNotQueueOrStoreCommand()
    {
        var options = Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1 },
            Queue = new CommandQueueOptions
            {
                CapacityPerWorker = 1,
                FullPolicy = QueueFullPolicy.Wait,
                EnqueueTimeoutMilliseconds = 5000
            }
        });

        var queue = new PartitionedCommandQueue(options);
        var statusStore = new InMemoryCommandStatusStore(options);
        var sequence = new MonotonicSequenceGenerator();
        var routing = new HashRoutingTable(1);

        // Pre-fill the single slot in partition 0 so the next enqueue must wait.
        var filler = CreateQueuedCommand("filler", 1, 0);
        Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(filler, CancellationToken.None));

        var middleware = new CommandEndpointMiddleware(
            _ => Task.CompletedTask,
            queue,
            sequence,
            routing,
            statusStore,
            TimeProvider.System,
            NullLogger<CommandEndpointMiddleware>.Instance);

        using var clientAbortCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var context = new DefaultHttpContext
        {
            RequestAborted = clientAbortCts.Token
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/command";
        context.Items[typeof(RequestState)] = new RequestState { Envelope = filler.Envelope };
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        // Only the filler command remains in the queue; the cancelled request was never enqueued.
        queue.Complete();
        var remaining = queue.DrainRemaining();
        Assert.Single(remaining);
        Assert.Equal("filler", remaining[0].CommandId);
    }

    [Fact]
    public async Task ClientCancellationAfterEnqueueStillAllowsWorkerToCompleteCommand()
    {
        var options = Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1, ShutdownDrainTimeoutMilliseconds = 2000 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 4, FullPolicy = QueueFullPolicy.Reject }
        });

        var queue = new PartitionedCommandQueue(options);
        var statusStore = new InMemoryCommandStatusStore(options);
        var readiness = new ServerReadinessState();
        var processed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var processor = new DelegateCommandProcessor((cmd, _) =>
        {
            processed.TrySetResult(cmd.CommandId);
            return ValueTask.FromResult(CommandExecutionResult.Success(new ShipStateSnapshot([1, 0], [1, 0], "0 / 8", true, 1)));
        });

        var journal = new InMemoryGameJournal(TimeProvider.System);
        var worker = new CommandWorkerService(
            queue,
            processor,
            statusStore,
            journal,
            readiness,
            new WorkerDiagnosticsState(TimeProvider.System),
            options,
            TimeProvider.System,
            NullLogger<CommandWorkerService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        try
        {
            var middleware = new CommandEndpointMiddleware(
                _ => Task.CompletedTask,
                queue,
                new MonotonicSequenceGenerator(),
                new HashRoutingTable(1),
                statusStore,
                TimeProvider.System,
                NullLogger<CommandEndpointMiddleware>.Instance);

            // Simulate a response stream that cancels RequestAborted when writing the 202 response
            // (after enqueue has already succeeded).
            using var abortCts = new CancellationTokenSource();
            var context = new DefaultHttpContext { RequestAborted = abortCts.Token };
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = "/command";
            context.Items[typeof(RequestState)] = new RequestState
            {
                Envelope = CreateQueuedCommand("ignored", 1, 0).Envelope
            };
            context.Response.Body = new AbortOnWriteStream(abortCts);

            await middleware.InvokeAsync(context);

            var processedCommandId = await processed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitForStoreStatusAsync(statusStore, processedCommandId, CommandExecutionStatus.Succeeded);

            Assert.True(statusStore.TryGet(processedCommandId, out var record));
            Assert.Equal(CommandExecutionStatus.Succeeded, record.Status);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GracefulShutdownDrainsBufferedCommandsWithinTimeoutAndMarksNotReady()
    {
        var options = Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1, ShutdownDrainTimeoutMilliseconds = 2000 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 8, FullPolicy = QueueFullPolicy.Reject }
        });

        var queue = new PartitionedCommandQueue(options);
        var statusStore = new InMemoryCommandStatusStore(options);
        var readiness = new ServerReadinessState();
        var processedCount = 0;

        var processor = new DelegateCommandProcessor(async (cmd, ct) =>
        {
            await Task.Delay(25, ct);
            Interlocked.Increment(ref processedCount);
            return CommandExecutionResult.Success(new ShipStateSnapshot([0, 0], [0, 0], "0 / 8", true, cmd.Sequence));
        });

        var journal = new InMemoryGameJournal(TimeProvider.System);
        var worker = new CommandWorkerService(
            queue,
            processor,
            statusStore,
            journal,
            readiness,
            new WorkerDiagnosticsState(TimeProvider.System),
            options,
            TimeProvider.System,
            NullLogger<CommandWorkerService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        // .NET 10 BackgroundService.StartAsync dispatches ExecuteAsync via Task.Run, so the
        // readiness flag is set asynchronously after StartAsync returns — wait for the signal
        // instead of assuming a synchronous start (which .NET 8/9 guaranteed).
        await WaitUntilTrueAsync(() => readiness.WorkersRunning, "workers to report running");
        Assert.True(queue.IsAccepting);

        var commands = Enumerable.Range(1, 3)
            .Select(i => CreateQueuedCommand($"cmd-{i}", i, 0))
            .ToArray();

        foreach (var cmd in commands)
        {
            statusStore.RegisterQueued(cmd);
            Assert.Equal(QueueEnqueueOutcome.Enqueued, await queue.EnqueueAsync(cmd, CancellationToken.None));
        }

        await worker.StopAsync(CancellationToken.None);

        Assert.False(readiness.WorkersRunning);
        Assert.False(queue.IsAccepting);
        Assert.Equal(3, processedCount);

        foreach (var cmd in commands)
        {
            Assert.True(statusStore.TryGet(cmd.CommandId, out var record));
            Assert.Equal(CommandExecutionStatus.Succeeded, record.Status);
        }

        // Enqueueing after shutdown is rejected with ShuttingDown.
        var lateOutcome = await queue.EnqueueAsync(CreateQueuedCommand("late", 4, 0), CancellationToken.None);
        Assert.Equal(QueueEnqueueOutcome.ShuttingDown, lateOutcome);
    }

    [Fact]
    public async Task ShutdownCancelsInFlightAndRemainingCommandsWhenDrainTimeoutExpires()
    {
        var options = Options.Create(new ServerOptions
        {
            Workers = new WorkerOptions { WorkerCount = 1, ShutdownDrainTimeoutMilliseconds = 80 },
            Queue = new CommandQueueOptions { CapacityPerWorker = 8, FullPolicy = QueueFullPolicy.Reject }
        });

        var queue = new PartitionedCommandQueue(options);
        var statusStore = new InMemoryCommandStatusStore(options);
        var readiness = new ServerReadinessState();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var processor = new DelegateCommandProcessor(async (cmd, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return CommandExecutionResult.Success(new ShipStateSnapshot([0, 0], [0, 0], "0 / 8", true, cmd.Sequence));
        });

        var journal = new InMemoryGameJournal(TimeProvider.System);
        var worker = new CommandWorkerService(
            queue,
            processor,
            statusStore,
            journal,
            readiness,
            new WorkerDiagnosticsState(TimeProvider.System),
            options,
            TimeProvider.System,
            NullLogger<CommandWorkerService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        var first = CreateQueuedCommand("in-flight", 1, 0);
        var second = CreateQueuedCommand("still-queued", 2, 0);
        statusStore.RegisterQueued(first);
        statusStore.RegisterQueued(second);
        await queue.EnqueueAsync(first, CancellationToken.None);
        await queue.EnqueueAsync(second, CancellationToken.None);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);

        Assert.True(statusStore.TryGet("in-flight", out var firstRecord));
        Assert.Equal(CommandExecutionStatus.Cancelled, firstRecord.Status);

        Assert.True(statusStore.TryGet("still-queued", out var secondRecord));
        Assert.Equal(CommandExecutionStatus.Cancelled, secondRecord.Status);
    }

    private static object ValidCommand() => new
    {
        username = "player1",
        game_id = "match-42",
        command = new { type = "NoOp", args = new { } }
    };

    private static QueuedCommand CreateQueuedCommand(string id, long seq, int partition)
    {
        using var doc = JsonDocument.Parse("{}");
        var envelope = new CommandEnvelope("player1", "match-42", new CommandPayload("NoOp", doc.RootElement.Clone()));
        return new QueuedCommand(id, seq, partition, envelope, DateTimeOffset.UtcNow);
    }

    private static async Task WaitForStoreStatusAsync(
        ICommandStatusReader store,
        string commandId,
        CommandExecutionStatus expected)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (store.TryGet(commandId, out var record) && record.Status == expected)
                return;

            await Task.Delay(15);
        }

        throw new TimeoutException($"Command '{commandId}' did not transition to {expected}.");
    }

    /// <summary>
    /// Waits until the condition becomes true. Needed because .NET 10 BackgroundService
    /// runs ExecuteAsync on the thread pool (Task.Run), so startup side effects (e.g. readiness
    /// flags) are observable only asynchronously after StartAsync returns.
    /// </summary>
    private static async Task WaitUntilTrueAsync(Func<bool> condition, string description)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition())
                return;

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for {description}.");
    }

    private sealed class DelegateCommandProcessor(
        Func<QueuedCommand, CancellationToken, ValueTask<CommandExecutionResult>> handler) : ICommandProcessor
    {
        public ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken) =>
            handler(command, cancellationToken);
    }

    private sealed class AbortOnWriteStream(CancellationTokenSource abortCts) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => abortCts.Cancel();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            abortCts.Cancel();
            return ValueTask.FromCanceled(abortCts.Token);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            abortCts.Cancel();
            return Task.FromCanceled(abortCts.Token);
        }
    }
}
