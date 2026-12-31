using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Queues;

namespace SpaceBattle.Server.Hosting;

public sealed class ServerLifecycleService(
    GamePersistence persistence,
    IReadinessReader readiness,
    ICommandQueueState queueState,
    IOptions<ServerOptions> options,
    IGameJournalReader journalReader,
    IHostApplicationLifetime lifetime,
    ILogger<ServerLifecycleService> logger)
{
    public byte[] ArenaPage(string contentRoot, string? webRoot) =>
        File.ReadAllBytes(Path.Combine(webRoot ?? Path.Combine(contentRoot, "wwwroot"), "index.html"));

    public byte[] AdminPage(string contentRoot, string? webRoot) =>
        File.ReadAllBytes(Path.Combine(webRoot ?? Path.Combine(contentRoot, "wwwroot"), "admin.html"));

    public HealthResponse Health() => new("ok");

    public ReadinessResponse Readiness(out bool ready)
    {
        ready = readiness.WorkersRunning && queueState.IsAccepting;
        return new ReadinessResponse(ReadinessText(ready), readiness.WorkersRunning,
            queueState.IsAccepting, options.Value.Workers.WorkerCount);
    }

    public async Task<ApiOperationResult<byte[]>> DumpAsync(CancellationToken ct)
    {
        var records = await persistence.DumpAsync(ct);
        if (records is null)
            return ApiOperationResult<byte[]>.Failure(409, "A dump or restore is already in progress", retryAfterSeconds: 2);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(records, JsonSerializerOptions.Web);
        logger.LogInformation("Dump of {Games} game(s) taken: {Bytes} bytes", records.Count, bytes.Length);
        return ApiOperationResult<byte[]>.Success(bytes, headers: new Dictionary<string, string>
        {
            [AdminProtocol.XDumpSizeBytesHeader] = bytes.Length.ToString(CultureInfo.InvariantCulture),
            ["Content-Type"] = "application/json",
            ["Content-Disposition"] = "attachment; filename=\"spacebattle-dump.json\""
        });
    }

    public async Task<ApiOperationResult<RestoreCounts>> RestoreAsync(Stream body, long? length, CancellationToken ct)
    {
        if (length > AdminProtocol.RestoreMaxBodyBytes)
            return ApiOperationResult<RestoreCounts>.Failure(413, $"Restore body exceeds {AdminProtocol.RestoreMaxBodyBytes} bytes");
        GameDumpRecord[] records;
        try
        {
            using var doc = await JsonDocument.ParseAsync(new SizeLimitedStream(body, AdminProtocol.RestoreMaxBodyBytes), cancellationToken: ct);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("games", out var wrapped))
                root = wrapped;
            if (root.ValueKind != JsonValueKind.Array)
                return ApiOperationResult<RestoreCounts>.Failure(400, "Request body must be a JSON array of game dump records");
            records = root.Deserialize<GameDumpRecord[]>(JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return ApiOperationResult<RestoreCounts>.Failure(400, $"Invalid dump: {ex.Message}");
        }
        var result = persistence.Restore(records);
        if (result.Status == RestoreStatus.Busy)
            return ApiOperationResult<RestoreCounts>.Failure(409, "A dump or restore is already in progress", retryAfterSeconds: 2);
        if (result.Status == RestoreStatus.Rejected)
        {
            var error = $"Dump rejected: {result.RejectedRecords.Count} invalid record(s)";
            return ApiOperationResult<RestoreCounts>.Failure(400, error, new { error, errors = result.RejectedRecords });
        }
        return ApiOperationResult<RestoreCounts>.Success(result.Counts!);
    }

    public async Task<ApiOperationResult<byte[]>> ShutdownAsync(CancellationToken ct)
    {
        var records = await persistence.DumpAsync(ct);
        if (records is null)
            return ApiOperationResult<byte[]>.Failure(409, "A dump or restore is already in progress; retry shutdown in a moment", retryAfterSeconds: 2);
        _ = Task.Run(async () =>
        {
            await Task.Delay(500, CancellationToken.None);
            lifetime.StopApplication();
        });
        return ApiOperationResult<byte[]>.Success(
            Encoding.UTF8.GetBytes(journalReader.BuildServerLog()),
            headers: new Dictionary<string, string>
            {
                [AdminProtocol.XDumpSizeBytesHeader] = records.Count.ToString(CultureInfo.InvariantCulture),
                ["Content-Type"] = "text/plain; charset=utf-8",
                ["Content-Disposition"] = "attachment; filename=\"server-shutdown-log.txt\""
            });
    }

    public ApiOperationResult<byte[]> ServerLog() =>
        ApiOperationResult<byte[]>.Success(
            Encoding.UTF8.GetBytes(journalReader.BuildServerLog()),
            headers: new Dictionary<string, string>
            {
                ["Content-Type"] = "text/plain; charset=utf-8",
                ["Content-Disposition"] = "attachment; filename=\"server-log.txt\""
            });

    private static string ReadinessText(bool ready)
    {
        if (ready)
            return "ready";
        return "not_ready";
    }
}
