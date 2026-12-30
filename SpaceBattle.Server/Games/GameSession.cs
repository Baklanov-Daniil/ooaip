using System.Diagnostics.CodeAnalysis;
using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Routing;

namespace SpaceBattle.Server.Games;

public enum GameStatus
{
    InProgress,
    Finished
}

public sealed partial class GameSession
{
    private const int MaxRecentEvents = 30;
    private readonly IReadOnlyList<string> _participantOrder;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _fleetShips;
    private readonly List<string> _shipOrder;
    private readonly Dictionary<string, PlayerShip> _ships;
    private readonly Dictionary<ulong, string> _participants;
    private readonly Dictionary<string, string> _userKeys;
    private readonly List<Projectile> _projectiles = [];

    private readonly Queue<GameEventSnapshot> _events = new();
    private readonly List<(long Id, DateTimeOffset At, GameEventSnapshot Event)> _eventHistory = [];
    private long _nextEventId;
    private readonly EffectiveGameRules _rules;
    private int _autoTickEnabled;
    private int _projectileCounter;
    private volatile GameStateSnapshot _latestSnapshot;
    private readonly object _migrationGate = new();
    private int _migrationState;
    private volatile GameMigrationTarget? _migrationTarget;
    public GameSession(GameSessionSpec spec, RestoredGameState? restored = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.GameId);
        _participantOrder = spec.Participants.Distinct(StringComparer.Ordinal).ToList();
        if (_participantOrder.Count == 0)
            throw new ArgumentException("Game must have at least one participant.", nameof(spec));
        _participants = new Dictionary<ulong, string>(_participantOrder.Count);
        _userKeys = new Dictionary<string, string>(_participantOrder.Count, StringComparer.Ordinal);
        foreach (var participant in _participantOrder)
        {
            var key = EntityKey.ForUser(participant);
            if (!_participants.TryAdd(key.Hash, participant))
            {
                throw new ArgumentException(
                    $"Participants '{_participants[key.Hash]}' and '{participant}' collide on the same key hash.",
                    nameof(spec));
            }

            _userKeys[participant] = key.Text;
        }
        _rules = spec.EffectiveRules;
        _fleetShips = spec.FleetShips;

        GameId = spec.GameId;
        GameKey = EntityKey.ForGame(spec.GameId);
        _ships = new Dictionary<string, PlayerShip>(StringComparer.Ordinal);
        _shipOrder = [];
        foreach (var participant in _participantOrder)

        {
            if (!_fleetShips.TryGetValue(participant, out var shipIds) || shipIds.Count == 0)
                throw new ArgumentException($"Participant '{participant}' has no ships.", nameof(spec));
            foreach (var shipId in shipIds)
            {
                if (!_ships.TryAdd(shipId, new PlayerShip(participant, shipId, _rules.ForShip(shipId))))
                    throw new ArgumentException($"Duplicate ship id '{shipId}'.", nameof(spec));
                _shipOrder.Add(shipId);
            }
        }
        if (restored is not null)
        {

            ApplyRestoredState(restored);
        }

        else
        {
            _autoTickEnabled = Flag(spec.AutoTickEnabled);
            if (spec.ArenaSpawn || HasCustomSpawn())

            {
                ApplyArenaSpawn(activate: spec.ArenaSpawn);
            }
        }
        _latestSnapshot = BuildSnapshot();
    }
    public string GameId { get; }

    public EntityKey GameKey { get; }
    public IReadOnlyDictionary<string, string> UserKeys => _userKeys;
    public object ExecutionGate { get; } = new();
    public IReadOnlyList<string> Participants => _participantOrder;

    public long Version { get; private set; }
    public long Tick { get; private set; }
    public GameStatus Status { get; private set; } = GameStatus.InProgress;

    public string? WinnerUsername { get; private set; }
    public EffectiveGameRules Rules => _rules;
    public int TickIntervalMilliseconds => _rules.TickIntervalMilliseconds;
    public bool AutoTickEnabled => Volatile.Read(ref _autoTickEnabled) == 1 && Status == GameStatus.InProgress;
    public GameStateSnapshot LatestSnapshot => _latestSnapshot;
    public IReadOnlyList<(DateTimeOffset At, GameEventSnapshot Event)> GetEventHistory()
    {
        lock (ExecutionGate)
            return _eventHistory.Select(item => (item.At, item.Event)).ToArray();
    }
    public IReadOnlyList<(long Id, DateTimeOffset At, GameEventSnapshot Event)> GetEventsAfter(long afterId, int limit)
    {
        lock (ExecutionGate)
            return _eventHistory.Where(item => item.Id > afterId).Take(Math.Clamp(limit, 1, 500)).ToArray();
    }

    public bool HasParticipant(string usernameOrKey) => TryResolveParticipant(usernameOrKey, out _);
    public bool TryResolveParticipant(string usernameOrKey, [NotNullWhen(true)] out string username)
    {
        if (EntityKey.TryParse(usernameOrKey, out var key))
        {
            username = "";
            if (key.Kind == EntityKey.UserKind && _participants.TryGetValue(key.Hash, out var byKey))
                username = byKey;
            return username.Length > 0;
        }
        if (_participants.TryGetValue(EntityKey.HashOf(usernameOrKey), out var byName) &&
            string.Equals(byName, usernameOrKey, StringComparison.Ordinal))
        {
            username = byName;
            return true;
        }
        username = "";
        return false;
    }

    public bool IsMigrating => Volatile.Read(ref _migrationState) == 1;

    public GameMigrationTarget? MigrationTarget
    {
        get
        {
            if (IsMigrating)
                return _migrationTarget;
            return null;
        }
    }
    public bool TryBeginMigration(int fromPartition, int toPartition, DateTimeOffset requestedAt)
    {
        if (fromPartition == toPartition)
            return false;
        lock (_migrationGate)
        {
            if (_migrationState != 0)
                return false;
            _migrationTarget = new GameMigrationTarget(fromPartition, toPartition, requestedAt);
            Volatile.Write(ref _migrationState, 1);
            return true;
        }
    }
    public void AbortMigration()

    {
        lock (_migrationGate)
        {
            _migrationTarget = null;
            Volatile.Write(ref _migrationState, 0);
        }
    }

    public void CompleteMigration()
    {
        var target = _migrationTarget;
        lock (_migrationGate)
        {
            _migrationTarget = null;
            Volatile.Write(ref _migrationState, 0);
        }
        if (target is null)
            return;
        RecordEvent(
            "migrated",
            null,
            null,
            0,
            0,
            $"Game moved from worker #{target.FromPartition} to worker #{target.ToPartition}.");
        Version++;
        PublishSnapshot();
    }
    public string? DetermineLeader()
    {

        var ranked = _participantOrder
            .Select(participant => (
                Participant: participant,
                Alive: _fleetShips[participant].Count(id => _ships[id].Hp > 0),

                Health: _fleetShips[participant].Sum(HealthRatio)))
            .OrderByDescending(x => x.Alive)
            .ThenByDescending(x => x.Health)
            .ToArray();
        if (ranked.Length < 2 ||

            (ranked[0].Alive == ranked[1].Alive && Math.Abs(ranked[0].Health - ranked[1].Health) < 1e-9))
            return null;
        return ranked[0].Participant;
    }
    public void ForceEnd(string? winner, string reason)
    {
        Status = GameStatus.Finished;
        WinnerUsername = winner;
        Volatile.Write(ref _autoTickEnabled, 0);

        var message = $"Game finished by administrator: draw. {reason}";
        if (winner is not null)
            message = $"Game finished by administrator: {winner} leads. {reason}";
        RecordEvent("forced_end", winner, null, 0, 0, message);
        Version++;
        PublishSnapshot();
    }
    public PlayerShip GetShip(string username)
    {
        if (!_ships.TryGetValue(username, out var ship) || !string.Equals(ship.Username, username, StringComparison.Ordinal))
            throw new InvalidOperationException($"Player '{username}' does not belong to game '{GameId}'.");
        return ship;
    }
    public bool TryResolveShip(string username, string? shipId, out PlayerShip? ship, out string? error)
    {
        ship = null;
        error = null;
        if (!HasParticipant(username))
        {
            error = $"Player '{username}' is not a participant of game '{GameId}'.";
            return false;
        }
        if (shipId is null || string.Equals(shipId, username, StringComparison.Ordinal))
        {
            ship = _ships[username];
            return true;
        }
        if (_ships.TryGetValue(shipId, out var candidate) &&
            string.Equals(candidate.Username, username, StringComparison.Ordinal))
        {
            ship = candidate;
            return true;
        }
        error = $"Ship '{shipId}' was not found for player '{username}' in game '{GameId}'.";
        return false;
    }
    public void AdvanceVersion(long sequence)
    {
        Version++;
        PublishSnapshot();
    }
    public void SetAutoTick(bool enabled)
    {
        Volatile.Write(ref _autoTickEnabled, Flag(enabled));
        Version++;
        PublishSnapshot();

    }
    public void ResetArena(bool enableAutoTick)
    {
        _projectiles.Clear();
        _events.Clear();
        Tick = 0;
        Status = GameStatus.InProgress;
        WinnerUsername = null;
        ApplyArenaSpawn(activate: true);
        Volatile.Write(ref _autoTickEnabled, Flag(enableAutoTick));
        RecordEvent("reset", null, null, 0, 0, "Arena reset for a new battle.");
        Version++;
        PublishSnapshot();
    }
    public Projectile SpawnProjectile(string ownerUsername, Vector position, Vector velocity, int ttlTicks, int damage)
    {

        var id = $"p-{++_projectileCounter}";
        var projectile = new Projectile(id, ownerUsername, position, velocity, ttlTicks, damage);
        _projectiles.Add(projectile);
        RecordEvent("fire", ownerUsername, null, position[0], position[1], $"{ownerUsername} fired projectile {id}.");
        return projectile;
    }
    public void PublishSnapshot()
    {
        _latestSnapshot = BuildSnapshot();
    }
    private bool HasCustomSpawn() =>
        _shipOrder.Any(shipId =>
            _rules.ForShip(shipId) is { SpawnX: not null, SpawnY: not null });
    private void ApplyArenaSpawn(bool activate)
    {
        var spawnX = Math.Max(4, _rules.ArenaHalfWidth - 8);
        for (var participantIndex = 0; participantIndex < _participantOrder.Count; participantIndex++)
        {
            var participant = _participantOrder[participantIndex];
            var shipIds = _fleetShips[participant];
            for (var shipIndex = 0; shipIndex < shipIds.Count; shipIndex++)
            {
                var ship = _ships[shipIds[shipIndex]];
                var shipRules = _rules.ForShip(ship.ShipId);
                if (shipRules.SpawnX is int customX && shipRules.SpawnY is int customY)

                {
                    ship.ResetForArena(
                        new Vector(customX, customY),
                        shipRules.SpawnAngleValue,
                        shipRules,
                        activate);
                    continue;
                }
                if (!activate)
                    continue;
                var lane = FleetLane(shipIndex);
                var (position, angle) = SpawnPoint(participantIndex, lane, spawnX);
                ship.ResetForArena(position, angle, shipRules);
            }
        }
    }
    private (Vector Position, Angle Angle) SpawnPoint(int participantIndex, int lane, int spawnX)
    {
        if (participantIndex == 0)
            return (new Vector(-spawnX, lane), new Angle(0, 8));
        if (participantIndex == 1)
            return (new Vector(spawnX, -lane), new Angle(4, 8));
        var sign = 1;
        if (participantIndex % 2 != 0)
            sign = -1;
        var y = sign * Math.Min(8, _rules.ArenaHalfHeight - 2);
        return (new Vector(lane, y), new Angle(2 * (participantIndex % 4), 8));
    }
    private int FleetLane(int shipIndex)

    {
        if (shipIndex == 0)
            return 0;
        var offset = 3 * ((shipIndex + 1) / 2);
        offset = Math.Min(offset, Math.Max(0, _rules.ArenaHalfHeight - 2));

        if (shipIndex % 2 == 1)
            return offset;
        return -offset;
    }
    private static int Flag(bool value)
    {
        if (value)
            return 1;
        return 0;
    }

    private double HealthRatio(string shipId)
    {
        var ship = _ships[shipId];
        if (ship.MaxHp > 0)
            return (double)ship.Hp / ship.MaxHp;
        return 0;
    }

    private string StatusText
    {
        get
        {
            if (Status == GameStatus.InProgress)
                return "in_progress";
            return "finished";
        }
    }

    private void RecordEvent(string type, string? actor, string? target, int x, int y, string message)
    {
        var gameEvent = new GameEventSnapshot(Tick, type, actor, target, x, y, message);
        _events.Enqueue(gameEvent);
        _eventHistory.Add((++_nextEventId, DateTimeOffset.UtcNow, gameEvent));

        while (_events.Count > MaxRecentEvents)
        {

            _events.Dequeue();
        }
    }
    private GameStateSnapshot BuildSnapshot() =>
        new(
            GameId,
            StatusText,
            WinnerUsername,
            Tick,
            Version,
            AutoTickEnabled,
            _rules.FuelEnabled,

            new ArenaBoundsSnapshot(_rules.ArenaHalfWidth, _rules.ArenaHalfHeight),
            _shipOrder.Select(id => _ships[id].ToArenaSnapshot()).ToArray(),
            _projectiles.Select(p => p.ToSnapshot()).ToArray(),
            _events.ToArray())
        {
            GameKey = GameKey.Text,
            UserKeys = _userKeys
        };
}
