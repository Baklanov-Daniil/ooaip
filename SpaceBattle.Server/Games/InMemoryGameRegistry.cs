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

    public IReadOnlyList<AutoTickGame> GetAutoTickGames() =>
        _games.Values
            .Where(session => session.AutoTickEnabled)
            .Select(session => new AutoTickGame(session.GameId, session.TickIntervalMilliseconds))
            .ToArray();

    public bool TryRegisterGame(
        string gameId,
        IReadOnlyList<string> participants,
        bool autoTickEnabled = false,
        bool arenaSpawn = false,
        GameRules? rules = null,
        IReadOnlyDictionary<string, int>? fleet = null,
        int? fleetSize = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(participants);

        if (rules is null && fleet is null && fleetSize is null)
        {
            // Fast path for default games: no need to merge custom rules.
            return _games.TryAdd(
                gameId,
                new GameSession(GameRulesAdapter.BuildSpec(
                    gameId, participants, GameRules.Empty, _simulation, autoTickEnabled, arenaSpawn, fleet: null)));
        }

        var effectiveFleet = fleet;
        if (effectiveFleet is null && fleetSize is > 1)
        {
            effectiveFleet = participants.ToDictionary(
                participant => participant,
                _ => fleetSize.Value,
                StringComparer.Ordinal);
        }

        var spec = GameRulesAdapter.BuildSpec(
            gameId,
            participants,
            rules ?? GameRules.Empty,
            _simulation,
            autoTickEnabled,
            arenaSpawn,
            effectiveFleet);

        return _games.TryAdd(gameId, new GameSession(spec));
    }
}
