using System.Text.Json.Serialization;

namespace SpaceBattle.Server.Contracts;

public sealed record CommandAcceptedResponse(
    [property: JsonPropertyName("command_id")] string CommandId,
    [property: JsonPropertyName("ack")] long Ack,
    [property: JsonPropertyName("routing_hash")] int RoutingHash,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("status_url")] string StatusUrl);

public sealed record CommandStatusResponse(
    [property: JsonPropertyName("command_id")] string CommandId,
    [property: JsonPropertyName("ack")] long Ack,
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("command_type")] string CommandType,
    [property: JsonPropertyName("routing_hash")] int RoutingHash,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("result")] ShipStateSnapshot? Result,
    [property: JsonPropertyName("enqueued_at")] DateTimeOffset EnqueuedAt,
    [property: JsonPropertyName("completed_at")] DateTimeOffset? CompletedAt)
{
    public static CommandStatusResponse FromRecord(CommandStatusRecord record) =>
        new(
            record.CommandId,
            record.Ack,
            record.GameId,
            record.Username,
            record.CommandType,
            record.RoutingHash,
            record.Status.ToString().ToLowerInvariant(),
            record.Error,
            record.Result,
            record.EnqueuedAt,
            record.CompletedAt);
}

public sealed record ErrorResponse(
    [property: JsonPropertyName("error")] string Error);

public sealed record HealthResponse(
    [property: JsonPropertyName("status")] string Status);

public sealed record ReadinessResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("workers_running")] bool WorkersRunning,
    [property: JsonPropertyName("queue_accepting")] bool QueueAccepting,
    [property: JsonPropertyName("worker_count")] int WorkerCount);
