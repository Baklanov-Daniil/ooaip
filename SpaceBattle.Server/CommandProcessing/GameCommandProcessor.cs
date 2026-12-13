using Microsoft.Extensions.DependencyInjection;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.CommandProcessing;

/// <summary>
/// Dispatches incoming player commands to IGameCommandHandler implementations and
/// server-originated commands (Tick, ResetArena, SetAutoTick) to ISystemCommandHandler
/// implementations, preserving strict single-writer execution per game partition.
/// </summary>
public sealed class GameCommandProcessor : ICommandProcessor
{
    private readonly IGameSessionReader _games;
    private readonly ICommandArgumentParser _argumentParser;
    private readonly IReadOnlyDictionary<string, IGameCommandHandler> _playerHandlers;
    private readonly IReadOnlyDictionary<string, ISystemCommandHandler> _systemHandlers;

    [ActivatorUtilitiesConstructor]
    public GameCommandProcessor(
        IGameSessionReader games,
        IEnumerable<IGameCommandHandler> playerHandlers,
        ICommandArgumentParser argumentParser,
        IEnumerable<ISystemCommandHandler>? systemHandlers = null)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(playerHandlers);
        ArgumentNullException.ThrowIfNull(argumentParser);

        _games = games;
        _argumentParser = argumentParser;
        _playerHandlers = BuildHandlerMap(playerHandlers, static h => h.CommandType);
        _systemHandlers = BuildHandlerMap(systemHandlers ?? [], static h => h.CommandType);
    }

    public ValueTask<CommandExecutionResult> ProcessAsync(QueuedCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var envelope = command.Envelope;
        if (!_games.TryGetGame(envelope.GameId, out var session))
        {
            return ValueTask.FromResult(CommandExecutionResult.Failure($"Game '{envelope.GameId}' was not found."));
        }

        // Single writer per game. The gate is normally uncontended because one worker owns a
        // game; during a migration it keeps a straggler (a command admitted just before the
        // freeze and queued after the migration barrier) from mutating the game concurrently
        // with its new worker.
        lock (session.ExecutionGate)
        {
            return ValueTask.FromResult(ProcessResolved(session, command));
        }
    }

    private CommandExecutionResult ProcessResolved(GameSession session, QueuedCommand command)
    {
        var envelope = command.Envelope;
        if (command.IsSystemCommand)
        {
            return ProcessSystemCommand(session, envelope.Command);
        }

        if (!session.HasParticipant(envelope.Username))
        {
            return CommandExecutionResult.Failure($"Player '{envelope.Username}' is not a participant.");
        }

        if (!_playerHandlers.TryGetValue(envelope.Command.Type, out var handler))
        {
            return CommandExecutionResult.Failure($"Unsupported command type '{envelope.Command.Type}'.");
        }

        // Fleet routing: an explicit ship_id addresses that specific ship, otherwise the default ship.
        if (!_argumentParser.TryParseOptionalShipId(envelope.Command.Args, out var shipId, out var parseError))
        {
            return CommandExecutionResult.Failure(parseError ?? "Invalid ship_id argument.");
        }

        if (!session.TryResolveShip(envelope.Username, shipId, out var ship, out var resolveError))
        {
            return CommandExecutionResult.Failure(resolveError ?? "Ship was not found.");
        }

        if (!handler.TryCreateCommand(session, ship!, envelope.Command, out var domainCommand, out var validationError))
        {
            return CommandExecutionResult.Failure(validationError ?? "Invalid command arguments.");
        }

        domainCommand!.Execute();
        session.AdvanceVersion(command.Sequence);

        return CommandExecutionResult.Success(ship!.ToSnapshot(session.Version));
    }

    private CommandExecutionResult ProcessSystemCommand(GameSession session, CommandPayload payload)
    {
        if (!_systemHandlers.TryGetValue(payload.Type, out var handler))
        {
            return CommandExecutionResult.Failure($"Unsupported system command type '{payload.Type}'.");
        }

        if (!handler.TryExecute(session, payload, out var error))
        {
            return CommandExecutionResult.Failure(error ?? "System command failed.");
        }

        return new CommandExecutionResult(true, null, null);
    }

    private static Dictionary<string, THandler> BuildHandlerMap<THandler>(
        IEnumerable<THandler> handlers,
        Func<THandler, string> keySelector)
        where THandler : notnull
    {
        var map = new Dictionary<string, THandler>(StringComparer.OrdinalIgnoreCase);
        foreach (var handler in handlers)
        {
            var key = keySelector(handler);
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException($"Command handler '{handler.GetType().Name}' has an empty CommandType.");

            if (!map.TryAdd(key, handler))
                throw new InvalidOperationException($"Duplicate command handler registered for command type '{key}'.");
        }

        return map;
    }
}
