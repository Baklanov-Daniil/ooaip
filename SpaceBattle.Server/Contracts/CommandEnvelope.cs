using System.Text.Json;

namespace SpaceBattle.Server.Contracts;

public sealed record CommandEnvelope(string Username, string GameId, CommandPayload Command, string? ShipId = null);

public sealed record CommandPayload(string Type, JsonElement Args);

public sealed record QueuedCommand(
    string CommandId,
    long Sequence,
    int Partition,
    CommandEnvelope Envelope,
    DateTimeOffset EnqueuedAt,
    bool IsSystemCommand = false);
