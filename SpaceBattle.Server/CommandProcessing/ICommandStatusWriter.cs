using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.CommandProcessing;

public interface ICommandStatusWriter
{
    void RegisterQueued(QueuedCommand command);
    void Remove(string commandId);
    void MarkRunning(string commandId);
    void MarkSucceeded(string commandId, ShipStateSnapshot? snapshot, DateTimeOffset completedAt);
    void MarkFailed(string commandId, string errorMessage, DateTimeOffset completedAt);
    void MarkCancelled(string commandId, string reason, DateTimeOffset completedAt);
}
