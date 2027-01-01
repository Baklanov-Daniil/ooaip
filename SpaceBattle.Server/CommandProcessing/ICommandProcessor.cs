using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.CommandProcessing;

public interface ICommandProcessor
{
    ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken);
}
