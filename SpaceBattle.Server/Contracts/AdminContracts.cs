using System.Text.Json.Serialization;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Contracts;
public sealed record AdminPartitionState(

    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("queue_depth")] int QueueDepth,
    [property: JsonPropertyName("queue_capacity")] int QueueCapacity,
    [property: JsonPropertyName("queue_fill")] double QueueFill,
    [property: JsonPropertyName("enqueued_total")] long EnqueuedTotal,
    [property: JsonPropertyName("rejected_total")] long RejectedTotal,
    [property: JsonPropertyName("processed_total")] long ProcessedTotal,
    [property: JsonPropertyName("failed_total")] long FailedTotal,
    [property: JsonPropertyName("busy_ms")] long BusyMilliseconds,
    [property: JsonPropertyName("utilization")] double Utilization,
    [property: JsonPropertyName("throughput")] double ThroughputPerSecond,
    [property: JsonPropertyName("last_processed_at")] DateTimeOffset? LastProcessedAt,
    [property: JsonPropertyName("worker_state")] string WorkerState)
{
    public bool IsStopped => WorkerState == StoppedState;
    public const string RunningState = "running";
    public const string StoppedState = "stopped";
    public static string StateOf(bool stopped)
    {
        if (stopped)
            return StoppedState;
        return RunningState;
    }
}
public sealed record AdminQueueState(

    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("queue_depth")] int QueueDepth,
    [property: JsonPropertyName("peak_queue_depth")] long PeakQueueDepth,
    [property: JsonPropertyName("queue_capacity")] int QueueCapacity,
    [property: JsonPropertyName("queue_fill")] double QueueFill,
    [property: JsonPropertyName("utilization")] double Utilization,

    [property: JsonPropertyName("worker_state")] string WorkerState)
{
    [property: JsonPropertyName("games")] public int Games { get; init; }

}
public sealed record AdminGameInPartitionState(
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("partition")] int Partition,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("tick")] long Tick,
    [property: JsonPropertyName("auto_tick")] bool AutoTick,
    [property: JsonPropertyName("fuel_enabled")] bool FuelEnabled,
    [property: JsonPropertyName("participants")] IReadOnlyList<string> Participants,
    [property: JsonPropertyName("ship_count")] int ShipCount)
{
    [property: JsonPropertyName("migration_state")] public string MigrationState { get; init; } = "active";
    [property: JsonPropertyName("migration_target_partition")] public int? MigrationTargetPartition { get; init; }
    [property: JsonPropertyName("created_at")] public DateTimeOffset? CreatedAt { get; init; }
}
public sealed record AdminStateResponse(

    [property: JsonPropertyName("server_time")] DateTimeOffset ServerTime,
    [property: JsonPropertyName("ready")] bool Ready,
    [property: JsonPropertyName("worker_count")] int WorkerCount,
    [property: JsonPropertyName("capacity_per_worker")] int CapacityPerWorker,
    [property: JsonPropertyName("workers_running")] bool WorkersRunning,
    [property: JsonPropertyName("uptime_ms")] double? UptimeMilliseconds,
    [property: JsonPropertyName("partitions")] IReadOnlyList<AdminPartitionState> Partitions,
    [property: JsonPropertyName("games")] IReadOnlyList<AdminGameInPartitionState> Games)
{
    [property: JsonPropertyName("migrations")] public IReadOnlyList<GameMigrationRecord> Migrations { get; init; } = [];
    [property: JsonPropertyName("queues")] public IReadOnlyList<AdminQueueState> Queues { get; init; } = [];
    [property: JsonPropertyName("maintenance")] public string? Maintenance { get; init; }
}
