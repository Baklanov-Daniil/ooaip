using System.Text.Json.Serialization;

namespace SpaceBattle.Server.Games;

public enum RestoreStatus
{
    Restored,
    Busy,
    Rejected
}

public sealed record RestoreRejection(int Index, string Error);

public sealed record RestoreCounts(
    [property: JsonPropertyName("restored_games")] int RestoredGames,
    [property: JsonPropertyName("skipped_existing")] int SkippedExisting);

public sealed record RestoreOutcome(
    RestoreStatus Status,
    IReadOnlyList<RestoreRejection> RejectedRecords,
    RestoreCounts? Counts);
