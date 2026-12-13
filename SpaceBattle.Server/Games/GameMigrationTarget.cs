namespace SpaceBattle.Server.Games;

/// <summary>A game migration that was requested and is waiting for its barrier command to run.</summary>
public sealed record GameMigrationTarget(
    int FromPartition,
    int ToPartition,
    DateTimeOffset RequestedAt);
