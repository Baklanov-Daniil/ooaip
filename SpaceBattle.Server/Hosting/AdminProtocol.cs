using System.Text.Json;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Hosting;

internal static class AdminProtocol
{
    public const long RestoreMaxBodyBytes = 8L * 1024 * 1024;
    public const string XDumpSizeBytesHeader = "X-Dump-Size-Bytes";

    public static async Task<(string? Error, StopWorkerRequest? Request)> ReadStopRequestAsync(
        HttpRequest request,
        CancellationToken ct)
    {
        if (request.ContentLength is null or 0 && !request.Headers.ContainsKey("Content-Type"))
            return (null, null);
        try
        {
            return (null, await JsonSerializer.DeserializeAsync<StopWorkerRequest>(request.Body, JsonSerializerOptions.Web, ct));
        }
        catch (JsonException ex)
        {
            return ($"Invalid request body: {ex.Message}", null);
        }
    }
}

internal sealed class SizeLimitedStream(Stream inner, long maxBytes) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => ReadInner(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer) => ReadInner(buffer);
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        Count(read);
        return read;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int ReadInner(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        Count(read);
        return read;
    }

    private void Count(int read)
    {
        _read += read;
        if (_read > maxBytes)
            throw new InvalidDataException($"Restore body exceeds {maxBytes} bytes");
    }
}
