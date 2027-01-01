namespace SpaceBattle.Server.Contracts;

public enum CommandExecutionStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

public sealed record ShipStateSnapshot(
    int[] Position,
    int[] Velocity,
    string Angle,
    bool IsActive,
    long GameVersion,
    string? ShipId = null,
    int? Fuel = null,
    int? MaxFuel = null);

public sealed record CommandExecutionResult(
    bool Succeeded,
    ShipStateSnapshot? Snapshot,
    string? ErrorMessage)
{
    public static CommandExecutionResult Success(ShipStateSnapshot snapshot) =>
        new(true, snapshot, null);

    public static CommandExecutionResult Failure(string errorMessage) =>
        new(false, null, errorMessage);
}

public sealed record CommandStatusRecord(
    string CommandId,
    long Ack,
    string GameId,
    string Username,
    string CommandType,
    int RoutingHash,
    CommandExecutionStatus Status,
    string? Error,
    ShipStateSnapshot? Result,
    DateTimeOffset EnqueuedAt,
    DateTimeOffset? CompletedAt);
