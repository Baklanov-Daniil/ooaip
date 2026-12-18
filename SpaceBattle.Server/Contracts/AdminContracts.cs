using System.Text.Json.Serialization;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Contracts;

/// <summary>Per-partition state of a worker's command queue and its processing statistics.</summary>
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
    /// <summary>True while the worker loop of this partition is stopped by an administrator.</summary>
    public bool IsStopped => WorkerState == StoppedState;

    public const string RunningState = "running";
    public const string StoppedState = "stopped";

    /// <summary>Wire name of the worker loop state ("running"/"stopped") from the stop flag.</summary>
    public static string StateOf(bool stopped) => stopped ? StoppedState : RunningState;
}

/// <summary>
/// Command queue of one partition for the "Очередь игр" section: current and peak depth,
/// how busy the worker is and whether its loop is running.
/// </summary>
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

/// <summary>One game as seen from the admin panel: which worker partition owns it and its live state.</summary>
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
    /// <summary>Время создания игры: сортировка «Игры по воркерам» по времени добавления (правки 18.12 №8).</summary>
    [property: JsonPropertyName("created_at")] public DateTimeOffset? CreatedAt { get; init; }
}

/// <summary>Full admin-panel state: workers, their queues and load, and every game with its partition.</summary>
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

    /// <summary>Command queues of the partitions for the "Очередь игр" section.</summary>
    [property: JsonPropertyName("queues")] public IReadOnlyList<AdminQueueState> Queues { get; init; } = [];

    /// <summary>
    /// Reason shown while a dump or restore is in progress ("dump" / "restore"), or null.
    /// While it is set, new player and system commands are answered with 503.
    /// </summary>
    [property: JsonPropertyName("maintenance")] public string? Maintenance { get; init; }
}
