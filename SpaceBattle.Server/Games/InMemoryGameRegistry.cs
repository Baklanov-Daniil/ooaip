using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Games;

/// <summary>
/// In-memory catalogue of games. Sessions are stored by the 64-bit game key hash (computed once
/// at registration), so every lookup — by name or by key — is one hash-table probe; a name is
/// additionally verified against the stored name to make a key-hash collision harmless.
/// Registering a game also writes its row into the routing table.
/// </summary>
public sealed class InMemoryGameRegistry : IGameRegistry
{
    private readonly ConcurrentDictionary<ulong, GameSession> _games = new();
    // Время регистрации игры (правки 18.12 №8): сортировка «игры по воркерам» по времени
    // добавления, а не по алфавиту id.
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _createdAt = new();
    private readonly SimulationOptions _simulation;
    private readonly IRoutingTable? _routingTable;

    [ActivatorUtilitiesConstructor]
    public InMemoryGameRegistry(IOptions<ServerOptions> options, IRoutingTable routingTable)
        : this(options.Value.Simulation, routingTable)
    {
    }

    public InMemoryGameRegistry(SimulationOptions simulation, IRoutingTable? routingTable = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        _simulation = simulation;
        _routingTable = routingTable;

        TryRegisterGame("match-42", ["player1", "player2"], autoTickEnabled: false, arenaSpawn: false);
    }

    public bool Exists(string gameId) => TryResolveGame(gameId, out _);

    public bool IsParticipant(string gameId, string username) =>
        TryResolveGame(gameId, out var session) && session.HasParticipant(username);

    public bool IsMigrating(string gameId) =>
        TryResolveGame(gameId, out var session) && session.IsMigrating;

    public bool TryResolveGame(string? gameIdOrKey, [NotNullWhen(true)] out GameSession? session)
    {
        if (string.IsNullOrEmpty(gameIdOrKey))
        {
            session = null;
            return false;
        }

        if (EntityKey.TryParse(gameIdOrKey, out var key))
        {
            // A key is a direct row lookup by hash; a player key or an unknown hash simply misses.
            session = null;
            return key.Kind == EntityKey.GameKind && _games.TryGetValue(key.Hash, out session);
        }

        if (_games.TryGetValue(EntityKey.HashOf(gameIdOrKey), out session) &&
            string.Equals(session.GameId, gameIdOrKey, StringComparison.Ordinal))
        {
            return true;
        }

        session = null;
        return false;
    }

    public bool TryGetGame(string gameId, [NotNullWhen(true)] out GameSession? session) =>
        TryResolveGame(gameId, out session);

    public bool TryGetSnapshot(string gameIdOrKey, [NotNullWhen(true)] out GameStateSnapshot? snapshot)
    {
        if (TryResolveGame(gameIdOrKey, out var session))
        {
            snapshot = session.LatestSnapshot;
            return true;
        }

        snapshot = null;
        return false;
    }

    public IReadOnlyList<string> GetGameIds() =>
        _games.Values.Select(session => session.GameId).OrderBy(id => id, StringComparer.Ordinal).ToArray();

    /// <summary>Время создания игры (null для неизвестной).</summary>
    public DateTimeOffset? CreatedAt(string gameId) =>
        EntityKey.ForGame(gameId) is { } key && _createdAt.TryGetValue(key.Hash, out var at) ? at : null;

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

        // Names that look like keys would make request routing ambiguous: name or key?
        if (EntityKey.IsKeyText(gameId))
        {
            throw new ArgumentException(
                $"Game id '{gameId}' must not use the reserved key form (\"g.<16 hex>\").",
                nameof(gameId));
        }

        var reservedUser = participants.FirstOrDefault(EntityKey.IsKeyText);
        if (reservedUser is not null)
        {
            throw new ArgumentException(
                $"Participant '{reservedUser}' must not use the reserved key form (\"u.<16 hex>\").",
                nameof(participants));
        }

        var gameKey = EntityKey.ForGame(gameId);
        // Same name (duplicate create) or a different game that collides on the key hash.
        if (_games.ContainsKey(gameKey.Hash))
            return false;

        GameSession session;
        if (rules is null && fleet is null && fleetSize is null)
        {
            // Fast path for default games: no need to merge custom rules.
            session = new GameSession(GameRulesAdapter.BuildSpec(
                gameId, participants, GameRules.Empty, _simulation, autoTickEnabled, arenaSpawn, fleet: null));
        }
        else
        {
            var effectiveFleet = fleet;
            if (effectiveFleet is null && fleetSize is > 1)
            {
                effectiveFleet = participants.ToDictionary(
                    participant => participant,
                    _ => fleetSize.Value,
                    StringComparer.Ordinal);
            }

            session = new GameSession(GameRulesAdapter.BuildSpec(
                gameId,
                participants,
                rules ?? GameRules.Empty,
                _simulation,
                autoTickEnabled,
                arenaSpawn,
                effectiveFleet));
        }

        // The routing row is written before the session becomes visible, so a command that
        // arrives right after creation already finds the game in the table. A collision with
        // another game is impossible here: it was rejected by the key check above.
        _routingTable?.TryRegister(gameId, out _, out _);

        _createdAt.TryAdd(gameKey.Hash, DateTimeOffset.UtcNow);
        return _games.TryAdd(gameKey.Hash, session);
    }

    /// <inheritdoc />
    public bool TryRegisterRestoredGame(string gameId, GameSessionSpec spec, RestoredGameState state)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(state);

        if (!string.Equals(gameId, spec.GameId, StringComparison.Ordinal))
            throw new ArgumentException("Spec and game id must name the same game.", nameof(spec));

        // Same guards as for a created game: reserved key-shaped names and duplicate keys.
        if (EntityKey.IsKeyText(gameId) || spec.Participants.Any(EntityKey.IsKeyText))
            throw new ArgumentException("Game id and participant names must not look like keys.", nameof(gameId));

        var gameKey = EntityKey.ForGame(gameId);
        if (_games.ContainsKey(gameKey.Hash))
            return false;

        GameSession session;
        try
        {
            session = new GameSession(spec, state);
        }
        catch (ArgumentException ex)
        {
            // A dump that names a spawn point outside the arena, for example.
            throw new ArgumentException(ex.Message, nameof(spec), ex);
        }

        _routingTable?.TryRegister(gameId, out _, out _);

        _createdAt.TryAdd(gameKey.Hash, DateTimeOffset.UtcNow);
        return _games.TryAdd(gameKey.Hash, session);
    }

    /// <summary>Every live session, ordered by game id: what an administrator dump serializes.</summary>
    public IReadOnlyList<GameSession> Sessions =>
        _games.Values.OrderBy(session => session.GameId, StringComparer.Ordinal).ToArray();
}
