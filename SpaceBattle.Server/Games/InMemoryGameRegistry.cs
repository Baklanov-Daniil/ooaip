using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public sealed class InMemoryGameRegistry : IGameRegistry
{
    private readonly ConcurrentDictionary<string, GameSession> _games = new(StringComparer.Ordinal);
    private readonly SimulationOptions _simulation;

    [ActivatorUtilitiesConstructor]
    public InMemoryGameRegistry(IOptions<ServerOptions> options)
        : this(options.Value.Simulation)
    {
    }

    public InMemoryGameRegistry(SimulationOptions simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        _simulation = simulation;

        TryRegisterGame("match-42", ["player1", "player2"], autoTickEnabled: false, arenaSpawn: false);
    }

    public bool Exists(string gameId) => _games.ContainsKey(gameId);

    public bool IsParticipant(string gameId, string username) =>
        _games.TryGetValue(gameId, out var session) && session.HasParticipant(username);

    public bool TryGetGame(string gameId, [NotNullWhen(true)] out GameSession? session) =>
        _games.TryGetValue(gameId, out session);

    public bool TryGetSnapshot(string gameId, [NotNullWhen(true)] out GameStateSnapshot? snapshot)
    {
        if (_games.TryGetValue(gameId, out var session))
        {
            snapshot = session.LatestSnapshot;
            return true;
        }

        snapshot = null;
        return false;
    }

    public IReadOnlyList<string> GetGameIds() => _games.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<string> GetAutoTickGameIds() =>
        _games.Values
            .Where(session => session.AutoTickEnabled)
            .Select(session => session.GameId)
            .ToArray();

    public bool TryRegisterGame(
        string gameId,
        IEnumerable<string> participants,
        bool autoTickEnabled = false,
        bool arenaSpawn = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(participants);

        return _games.TryAdd(
            gameId,
            new GameSession(gameId, participants, _simulation, autoTickEnabled, arenaSpawn));
    }
}
