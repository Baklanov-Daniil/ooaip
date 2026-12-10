using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public enum GameStatus
{
    InProgress,
    Finished
}

/// <summary>
/// In-memory state of a single game session.
/// Thread-safety invariant: all command and tick mutations for a given GameId happen sequentially
/// on the single worker assigned to that GameId's partition. HTTP readers consume an immutable
/// GameStateSnapshot published atomically via volatile reference.
/// </summary>
public sealed class GameSession
{
    private const int MaxRecentEvents = 30;

    private readonly List<string> _participantOrder;
    private readonly HashSet<string> _participants;
    private readonly Dictionary<string, PlayerShip> _ships;
    private readonly List<Projectile> _projectiles = [];
    private readonly Queue<GameEventSnapshot> _events = new();
    private readonly int _arenaHalfWidth;
    private readonly int _arenaHalfHeight;
    private int _autoTickEnabled;
    private int _projectileCounter;
    private volatile GameStateSnapshot _latestSnapshot;

    public GameSession(
        string gameId,
        IEnumerable<string> participants,
        SimulationOptions? simulation = null,
        bool autoTickEnabled = false,
        bool arenaSpawn = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(participants);

        var sim = simulation ?? new SimulationOptions();
        _arenaHalfWidth = sim.ArenaHalfWidth;
        _arenaHalfHeight = sim.ArenaHalfHeight;

        GameId = gameId;
        _participantOrder = participants.Distinct(StringComparer.Ordinal).ToList();
        if (_participantOrder.Count == 0)
            throw new ArgumentException("Game must have at least one participant.", nameof(participants));

        _participants = new HashSet<string>(_participantOrder, StringComparer.Ordinal);
        _ships = new Dictionary<string, PlayerShip>(StringComparer.Ordinal);

        foreach (var player in _participantOrder)
        {
            _ships[player] = new PlayerShip(player, sim.InitialShipHp);
        }

        _autoTickEnabled = autoTickEnabled ? 1 : 0;

        if (arenaSpawn)
        {
            ApplyArenaSpawn(sim.InitialShipHp);
        }

        _latestSnapshot = BuildSnapshot();
    }

    public string GameId { get; }
    public long Version { get; private set; }
    public long Tick { get; private set; }
    public long LastProcessedSequence { get; private set; }
    public GameStatus Status { get; private set; } = GameStatus.InProgress;
    public string? WinnerUsername { get; private set; }
    public bool AutoTickEnabled => Volatile.Read(ref _autoTickEnabled) == 1 && Status == GameStatus.InProgress;

    public GameStateSnapshot LatestSnapshot => _latestSnapshot;

    public bool HasParticipant(string username) => _participants.Contains(username);

    public PlayerShip GetShip(string username, string? shipId = null)
    {
        if (!_ships.TryGetValue(username, out var ship))
            throw new InvalidOperationException($"Player '{username}' does not belong to game '{GameId}'.");

        if (shipId is null || string.Equals(ship.ShipId, shipId, StringComparison.Ordinal))
            return ship;

        throw new InvalidOperationException($"Ship '{shipId}' does not belong to player '{username}' in game '{GameId}'.");
    }

    public void AdvanceVersion(long sequence)
    {
        Version++;
        LastProcessedSequence = sequence;
        PublishSnapshot();
    }

    public void SetAutoTick(bool enabled)
    {
        Volatile.Write(ref _autoTickEnabled, enabled ? 1 : 0);
        Version++;
        PublishSnapshot();
    }

    public void ResetArena(int initialHp, bool enableAutoTick)
    {
        _projectiles.Clear();
        _events.Clear();
        Tick = 0;
        Status = GameStatus.InProgress;
        WinnerUsername = null;
        ApplyArenaSpawn(initialHp);
        Volatile.Write(ref _autoTickEnabled, enableAutoTick ? 1 : 0);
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

    public void StepTick(SimulationOptions sim)
    {
        if (Status != GameStatus.InProgress)
            return;

        Tick++;

        // 1. Move all alive active ships simultaneously using SpaceBattle.Lib.MoveCommand.
        var previousPositions = new Dictionary<string, Vector>(StringComparer.Ordinal);
        foreach (var player in _participantOrder)
        {
            var ship = _ships[player];
            previousPositions[player] = ship.Position;

            if (!ship.IsAlive || !ship.IsActive)
                continue;

            new MoveCommand(ship).Execute();
            BounceAtArenaBounds(ship);
        }

        ResolveShipCollisions(previousPositions);

        // 2. Move all projectiles and check collisions using SpaceBattle.Lib.CollisionMath.
        for (var i = _projectiles.Count - 1; i >= 0; i--)
        {
            var proj = _projectiles[i];
            var oldPos = proj.Position;
            new MoveCommand(proj).Execute();
            proj.RemainingTicks--;

            var hitTarget = FindCollidingEnemyShip(proj, oldPos, previousPositions);
            if (hitTarget is not null)
            {
                hitTarget.Hp = Math.Max(0, hitTarget.Hp - proj.Damage);
                if (_ships.TryGetValue(proj.OwnerUsername, out var shooter))
                {
                    shooter.Score += proj.Damage;
                }

                RecordEvent(
                    "hit",
                    proj.OwnerUsername,
                    hitTarget.PlayerId,
                    hitTarget.Position[0],
                    hitTarget.Position[1],
                    $"{proj.OwnerUsername} hit {hitTarget.PlayerId} for {proj.Damage} dmg (HP: {hitTarget.Hp}).");

                if (!hitTarget.IsAlive)
                {
                    hitTarget.IsActive = false;
                    hitTarget.Velocity = new Vector(0, 0);
                    RecordEvent(
                        "destroyed",
                        proj.OwnerUsername,
                        hitTarget.PlayerId,
                        hitTarget.Position[0],
                        hitTarget.Position[1],
                        $"{hitTarget.PlayerId} was destroyed!");
                }

                _projectiles.RemoveAt(i);
                continue;
            }

            if (proj.RemainingTicks <= 0 ||
                Math.Abs(proj.Position[0]) > _arenaHalfWidth + 2 ||
                Math.Abs(proj.Position[1]) > _arenaHalfHeight + 2)
            {
                _projectiles.RemoveAt(i);
            }
        }

        // 3. Evaluate victory condition for multi-player matches.
        if (_participantOrder.Count >= 2)
        {
            var alive = _participantOrder.Where(p => _ships[p].IsAlive).ToList();
            if (alive.Count <= 1)
            {
                Status = GameStatus.Finished;
                WinnerUsername = alive.Count == 1 ? alive[0] : null;
                Volatile.Write(ref _autoTickEnabled, 0);
                var message = WinnerUsername is not null
                    ? $"{WinnerUsername} won the match!"
                    : "Match ended in a draw.";
                RecordEvent("victory", WinnerUsername, null, 0, 0, message);
            }
        }

        Version++;
        PublishSnapshot();
    }

    public void PublishSnapshot()
    {
        _latestSnapshot = BuildSnapshot();
    }

    private PlayerShip? FindCollidingEnemyShip(
        Projectile proj,
        Vector projectileOldPos,
        Dictionary<string, Vector> shipPreviousPositions)
    {
        foreach (var player in _participantOrder)
        {
            if (string.Equals(player, proj.OwnerUsername, StringComparison.Ordinal))
                continue;

            var target = _ships[player];
            if (!target.IsAlive)
                continue;

            var shipOldPos = shipPreviousPositions[player];
            var shipStepX = target.Position[0] - shipOldPos[0];
            var shipStepY = target.Position[1] - shipOldPos[1];

            var relX = projectileOldPos[0] - shipOldPos[0];
            var relY = projectileOldPos[1] - shipOldPos[1];
            var relVx = proj.Velocity[0] - shipStepX;
            var relVy = proj.Velocity[1] - shipStepY;

            if (CollisionMath.CollideCircleCircle(relX, relY, relVx, relVy))
                return target;
        }

        return null;
    }

    private void BounceAtArenaBounds(PlayerShip ship)
    {
        var x = ship.Position[0];
        var y = ship.Position[1];
        var vx = ship.Velocity[0];
        var vy = ship.Velocity[1];
        var bounced = false;

        if (x > _arenaHalfWidth)
        {
            x = _arenaHalfWidth;
            vx = -Math.Abs(vx);
            bounced = true;
        }
        else if (x < -_arenaHalfWidth)
        {
            x = -_arenaHalfWidth;
            vx = Math.Abs(vx);
            bounced = true;
        }

        if (y > _arenaHalfHeight)
        {
            y = _arenaHalfHeight;
            vy = -Math.Abs(vy);
            bounced = true;
        }
        else if (y < -_arenaHalfHeight)
        {
            y = -_arenaHalfHeight;
            vy = Math.Abs(vy);
            bounced = true;
        }

        if (bounced)
        {
            ship.Position = new Vector(x, y);
            ship.Velocity = new Vector(vx, vy);
        }
    }

    private void ResolveShipCollisions(IReadOnlyDictionary<string, Vector> previousPositions)
    {
        const int collisionRadius = 2;

        for (var leftIndex = 0; leftIndex < _participantOrder.Count; leftIndex++)
        {
            var left = _ships[_participantOrder[leftIndex]];
            if (!left.IsAlive)
                continue;

            for (var rightIndex = leftIndex + 1; rightIndex < _participantOrder.Count; rightIndex++)
            {
                var right = _ships[_participantOrder[rightIndex]];
                if (!right.IsAlive)
                    continue;

                var dx = right.Position[0] - left.Position[0];
                var dy = right.Position[1] - left.Position[1];
                if (dx * dx + dy * dy > collisionRadius * collisionRadius)
                    continue;

                // Restore both ships to their last valid positions. This keeps collision handling
                // deterministic and prevents overlapping hulls without introducing a second writer.
                left.Position = previousPositions[left.PlayerId];
                right.Position = previousPositions[right.PlayerId];
                left.Velocity = new Vector(0, 0);
                right.Velocity = new Vector(0, 0);
                left.IsActive = false;
                right.IsActive = false;

                RecordEvent(
                    "collision",
                    left.PlayerId,
                    right.PlayerId,
                    left.Position[0],
                    left.Position[1],
                    $"{left.PlayerId} and {right.PlayerId} collided; both ships were stopped.");
            }
        }
    }

    private void ApplyArenaSpawn(int initialHp)
    {
        var spawnX = Math.Max(4, _arenaHalfWidth - 8);
        for (var i = 0; i < _participantOrder.Count; i++)
        {
            var ship = _ships[_participantOrder[i]];
            if (i == 0)
            {
                ship.ResetForArena(new Vector(-spawnX, 0), new Angle(0, 8), initialHp);
            }
            else if (i == 1)
            {
                ship.ResetForArena(new Vector(spawnX, 0), new Angle(4, 8), initialHp);
            }
            else
            {
                var y = (i % 2 == 0 ? 1 : -1) * Math.Min(8, _arenaHalfHeight - 2);
                ship.ResetForArena(new Vector(0, y), new Angle(2 * (i % 4), 8), initialHp);
            }
        }
    }

    private void RecordEvent(string type, string? actor, string? target, int x, int y, string message)
    {
        _events.Enqueue(new GameEventSnapshot(Tick, type, actor, target, x, y, message));
        while (_events.Count > MaxRecentEvents)
        {
            _events.Dequeue();
        }
    }

    private GameStateSnapshot BuildSnapshot() =>
        new(
            GameId,
            Status == GameStatus.InProgress ? "in_progress" : "finished",
            WinnerUsername,
            Tick,
            Version,
            AutoTickEnabled,
            new ArenaBoundsSnapshot(_arenaHalfWidth, _arenaHalfHeight),
            _participantOrder.Select(p => _ships[p].ToArenaSnapshot()).ToArray(),
            _projectiles.Select(p => p.ToSnapshot()).ToArray(),
            _events.ToArray());
}
