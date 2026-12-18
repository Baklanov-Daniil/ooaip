namespace SpaceBattle.Server.Games;
public sealed record GameMigrationTarget(

    int FromPartition,
    int ToPartition,
    DateTimeOffset RequestedAt);
