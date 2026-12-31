using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Hosting;
using SpaceBattle.Server.Middleware;
using Xunit;

namespace SpaceBattle.Lib.Tests;

public sealed class UnitCoverageTests
{
    [Fact]
    public async Task UnhandledExceptionMiddlewareMapsPayloadTooLarge()
    {
        var middleware = new UnhandledExceptionMiddleware(
            _ => throw new BadHttpRequestException("too large", StatusCodes.Status413PayloadTooLarge),
            NullLogger<UnhandledExceptionMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await middleware.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
    }

    [Fact]
    public async Task UnhandledExceptionMiddlewareMapsBadRequest()
    {
        var middleware = new UnhandledExceptionMiddleware(
            _ => throw new BadHttpRequestException("bad request"),
            NullLogger<UnhandledExceptionMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await middleware.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task UnhandledExceptionMiddlewareIgnoresClientCancellation()
    {
        var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var middleware = new UnhandledExceptionMiddleware(
            _ => throw new OperationCanceledException(),
            NullLogger<UnhandledExceptionMiddleware>.Instance);
        var context = new DefaultHttpContext { RequestAborted = cancellation.Token };
        await middleware.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task UnhandledExceptionMiddlewareMapsUnknownException()
    {
        var middleware = new UnhandledExceptionMiddleware(
            _ => throw new InvalidOperationException("boom"),
            NullLogger<UnhandledExceptionMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await middleware.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
    }

    [Fact]
    public void JsonParserRejectsNonObjectAndBadValues()
    {
        var parser = new JsonCommandArgumentParser();
        Assert.False(parser.TryParseOptionalVelocity(default, out _, out var error));
        Assert.Equal("Command args must be a JSON object.", error);

        using var document = JsonDocument.Parse("""{"angle":"bad"}""");
        Assert.False(parser.TryParseOptionalDirection(document.RootElement, out _, out error));
        Assert.Equal("Argument 'angle' must be a finite number of degrees.", error);

        using var fraction = JsonDocument.Parse("""{"numerator":1}""");
        Assert.False(parser.TryParseOptionalAngleSpeed(fraction.RootElement, out _, out error));
        Assert.Equal("Arguments 'numerator' and positive 'denominator' must both be provided as 32-bit integers.", error);

        using var dx = JsonDocument.Parse("""{"dx":1}""");
        Assert.False(parser.TryParseOptionalVelocity(dx.RootElement, out _, out error));
        Assert.Equal("Arguments 'dx' and 'dy' must both be provided as 32-bit integers.", error);
    }

    [Fact]
    public void JournalBuildsEmptyAndDetailedLogs()
    {
        var journal = new InMemoryGameJournal(TimeProvider.System);
        Assert.Contains("Команд в журнале нет", journal.BuildGameLog("g", [], []));
        var provider = new GameJournalLoggerProvider(journal);
        var logger = provider.CreateLogger("test");
        Assert.False(logger.IsEnabled(LogLevel.Debug));
        Assert.Null(logger.BeginScope("scope"));
        logger.LogDebug("debug {Value}", 1);
        logger.LogInformation("hello {Value}", 1);
        for (var i = 0; i < 2001; i++)
            journal.ServerLine(i.ToString());
        journal.Record("g", new GameLogEntry(DateTimeOffset.UtcNow, "u", "Move", "id", "queued", null, "t", "", 1, 0));
        Assert.Contains("параметры=", journal.BuildGameLog("g", [], []));
        provider.Dispose();
    }

    [Fact]
    public void VectorEqualsHandlesOtherTypesAndEqualVectors()
    {
        var vector = new Vector(1, 2);
        Assert.True(vector.Equals(new Vector(1, 2)));
        Assert.False(vector.Equals("not a vector"));
    }

    [Fact]
    public void ParallelRayDoesNotIntersectEdge()
    {
        var ray = new Ray(new Point(0, 0), new Point(1, 0));
        Assert.False(CollisionDataChecker.RayIntersectsEdge(ray, new Point(0, 1), new Point(1, 1), out _));
    }

    [Fact]
    public void JsonParserHandlesDegreesPolarAndInvalidArrays()
    {
        var parser = new JsonCommandArgumentParser();
        using var degrees = JsonDocument.Parse("""{"angle":45}""");
        Assert.True(parser.TryParseOptionalDirection(degrees.RootElement, out var direction, out _));
        Assert.NotNull(direction);

        using var polar = JsonDocument.Parse("""{"angle":45,"speed":2}""");
        Assert.True(parser.TryParseOptionalDirection(polar.RootElement, out var polarDirection, out _));
        Assert.NotNull(polarDirection);

        using var huge = JsonDocument.Parse("""{"speed":1e300,"angle":0}""");
        Assert.False(parser.TryParseOptionalVelocity(huge.RootElement, out _, out var error));
        Assert.Equal("Polar velocity is outside the supported range.", error);

        using var badArray = JsonDocument.Parse("""{"velocity":[1,"x"]}""");
        Assert.False(parser.TryParseOptionalVelocity(badArray.RootElement, out _, out error));
        Assert.Equal("Argument 'velocity' elements must be 32-bit integers.", error);
    }

    [Fact]
    public void SizeLimitedStreamExposesReadOnlyBehaviorAndThrowsOnOverflow()
    {
        var stream = new SizeLimitedStream(new MemoryStream(new byte[100]), 10);
        Assert.Equal(5, stream.Read(new byte[5], 0, 5));
        Assert.True(stream.CanRead);
        Assert.False(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.Length);
        Assert.Throws<NotSupportedException>(() => stream.Position);
        Assert.Throws<NotSupportedException>(() => stream.Position = 0);
        Assert.Throws<NotSupportedException>(() => stream.Flush());
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
        Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
        Assert.Throws<InvalidDataException>(() => stream.Read(new byte[20], 0, 20));
        Assert.Throws<InvalidDataException>(() => stream.Read(new Span<byte>(new byte[20])));
        Assert.Throws<InvalidDataException>(() => stream.ReadAsync(new byte[20], 0, 20).GetAwaiter().GetResult());
        stream.Dispose();
    }
}
