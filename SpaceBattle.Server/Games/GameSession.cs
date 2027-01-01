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
public sealed class GameSession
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
            _autoTickEnabled = spec.AutoTickEnabled ? 1 : 0;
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

            if (key.Kind == EntityKey.UserKind && _participants.TryGetValue(key.Hash, out var byKey))
            {

                username = byKey;

                return true;
            }
            username = "";
            return false;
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

    public GameMigrationTarget? MigrationTarget => IsMigrating ? _migrationTarget : null;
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
        if (target is not null)

        {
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
    }
    public string? DetermineLeader()
    {

        var ranked = _participantOrder
            .Select(participant => (
                Participant: participant,
                Alive: _fleetShips[participant].Count(id => _ships[id].Hp > 0),

                Health: _fleetShips[participant].Sum(id => _ships[id].MaxHp > 0 ? (double)_ships[id].Hp / _ships[id].MaxHp : 0)))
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

        RecordEvent(
            "forced_end",
            winner,
            null,
            0,
            0,
            winner is null
                ? $"Game finished by administrator: draw. {reason}"
                : $"Game finished by administrator: {winner} leads. {reason}");
        Version++;
        PublishSnapshot();
    }
    public GameDumpRecord BuildDumpRecord() =>
        new(

            GameId,
            _participantOrder.ToArray(),
            _shipOrder.Select(id =>
            {
                var ship = _ships[id];
                return new GameDumpShip(
                    ship.ShipId,
                    ship.Username,
                    [ship.Position[0], ship.Position[1]],
                    [ship.Velocity[0], ship.Velocity[1]],
                    ship.CurrentAngle.ToString(),
                    ship.IsActive,
                    ship.Hp,
                    ship.MaxHp,
                    ship.Score,
                    ship.FuelEnabled ? ship.Fuel : null,
                    ship.FuelEnabled ? ship.MaxFuel : null,
                    ship.LastFireTick);

            }).ToArray(),
            _projectiles.Select(p =>
                new GameDumpProjectile(
                    p.Id,
                    p.OwnerUsername,
                    [p.Position[0], p.Position[1]],
                    [p.Velocity[0], p.Velocity[1]],
                    p.RemainingTicks,
                    p.Damage)).ToArray(),
            Tick,
            Version,
            Status == GameStatus.InProgress ? "in_progress" : "finished",
            WinnerUsername,
            Volatile.Read(ref _autoTickEnabled) == 1,
            new GameDumpRules(
                _rules.TickIntervalMilliseconds,
                _rules.ArenaHalfWidth,
                _rules.ArenaHalfHeight,
                _rules.ShipCollisionDamage,
                new GameDumpProjectileRules(_rules.Projectile.Speed, _rules.Projectile.Damage, _rules.Projectile.TtlTicks),

                _rules.FuelEnabled,
                _shipOrder.ToDictionary(
                    id => id,
                    id => ToDumpRules(_rules.ForShip(id)),

                    StringComparer.Ordinal)));
    private static GameDumpShipRules ToDumpRules(EffectiveShipRules ship) =>

        new(
            ship.InitialHp,
            ship.FireCooldownTicks,
            ship.InitialFuel,
            ship.BurnPerMove,
            ship.SpawnX,
            ship.SpawnY,
            ship.SpawnAngle?.Numerator,
            ship.SpawnAngle?.Denominator);
    private void ApplyRestoredState(RestoredGameState state)
    {
        foreach (var shipState in state.Ships)
        {
            _ships[shipState.ShipId].Restore(shipState);
        }
        _projectiles.Clear();
        foreach (var projectile in state.Projectiles)
        {
            _projectiles.Add(new Projectile(
                projectile.Id,
                projectile.Owner,

                new Vector(projectile.X, projectile.Y),
                new Vector(projectile.VelocityX, projectile.VelocityY),
                projectile.RemainingTicks,
                projectile.Damage));
        }
        _projectileCounter = _projectiles
            .Select(p => int.TryParse(p.Id.AsSpan("p-".Length), out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        Tick = Math.Max(0, state.Tick);
        Version = Math.Max(0, state.Version);
        Status = state.Finished ? GameStatus.Finished : GameStatus.InProgress;
        WinnerUsername = state.Winner;
        Volatile.Write(ref _autoTickEnabled, !state.Finished && state.AutoTick ? 1 : 0);
        RecordEvent("restored", null, null, 0, 0, $"Game restored from a dump at tick {Tick}.");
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
        Volatile.Write(ref _autoTickEnabled, enabled ? 1 : 0);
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
    public void StepTick()
    {
        if (Status != GameStatus.InProgress)
            return;

        Tick++;
        var previousPositions = new Dictionary<string, Vector>(StringComparer.Ordinal);
        foreach (var shipId in _shipOrder)
        {
            previousPositions[shipId] = _ships[shipId].Position;
        }
        foreach (var shipId in _shipOrder)
        {
            var ship = _ships[shipId];
            var fireVelocity = ship.PendingFireVelocity;
            if (fireVelocity is null || !ship.IsAlive)

                continue;
            var cooldown = _rules.ForShip(shipId).FireCooldownTicks;
            if (cooldown > 0 && Tick - ship.LastFireTick < cooldown)
            {
                ship.PendingFireVelocity = null;
                RecordEvent(
                    "cooldown",
                    ship.Username,
                    null,
                    ship.Position[0],
                    ship.Position[1],

                    $"{ship.ShipId} could not fire: weapons are cooling down.");
                continue;
            }
            ship.PendingFireVelocity = null;
            ship.LastFireTick = Tick;

            SpawnProjectile(
                ship.Username,

                new Vector(ship.Position[0], ship.Position[1]),
                fireVelocity,
                _rules.Projectile.TtlTicks,
                _rules.Projectile.Damage);
        }
        foreach (var shipId in _shipOrder)
        {
            var ship = _ships[shipId];

            if (!ship.IsAlive || !ship.HasPendingRotation)
                continue;
            ship.CurrentAngle = ship.CurrentAngle + ship.ConsumePendingRotation();
        }
        foreach (var shipId in _shipOrder)
        {
            var ship = _ships[shipId];
            if (!ship.IsAlive || !ship.IsActive)
                continue;
            var isStationary = ship.Velocity[0] == 0 && ship.Velocity[1] == 0;
            if (!isStationary && ship.FuelEnabled && ship.BurnPerMove > 0)

            {
                if (ship.Fuel < ship.BurnPerMove)
                {
                    if (!ship.OutOfFuelNotified)
                    {
                        ship.OutOfFuelNotified = true;

                        RecordEvent(
                            "out_of_fuel",
                            ship.Username,
                            null,
                            ship.Position[0],
                            ship.Position[1],
                            $"{ship.ShipId} is out of fuel and cannot move.");

                    }
                    continue;
                }

                new MacroCommand(
                [
                    new MoveCommand(ship),
                    new DelegateCommand(() => ship.Fuel -= ship.BurnPerMove)
                ]).Execute();

            }
            else if (!isStationary)
            {
                new MoveCommand(ship).Execute();
            }
            BounceAtArenaBounds(ship);

        }
        ResolveShipToShipCollisions(previousPositions);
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
                RecordEvent(
                    "hit",

                    proj.OwnerUsername,
                    hitTarget.ShipId,
                    hitTarget.Position[0],
                    hitTarget.Position[1],
                    $"{proj.OwnerUsername} hit {hitTarget.ShipId} for {proj.Damage} dmg (HP: {hitTarget.Hp}).");
                if (!hitTarget.IsAlive)
                {
                    DestroyShip(hitTarget, proj.OwnerUsername);
                }
                if (_ships.TryGetValue(proj.OwnerUsername, out var shooter))

                {
                    shooter.Score += proj.Damage;
                }
                _projectiles.RemoveAt(i);
                continue;
            }
            if (proj.RemainingTicks <= 0 ||
                Math.Abs(proj.Position[0]) > _rules.ArenaHalfWidth + 2 ||
                Math.Abs(proj.Position[1]) > _rules.ArenaHalfHeight + 2)
            {

                _projectiles.RemoveAt(i);

            }
        }
        EvaluateVictory();
        RecordEvent("tick", null, null, 0, 0, $"Simulation tick {Tick} completed.");
        Version++;
        PublishSnapshot();

    }
    public void PublishSnapshot()
    {
        _latestSnapshot = BuildSnapshot();
    }
    private void DestroyShip(PlayerShip target, string byUsername)
    {
        target.IsActive = false;

        target.Velocity = new Vector(0, 0);
        RecordEvent(
            "destroyed",
            byUsername,
            target.ShipId,
            target.Position[0],
            target.Position[1],
            $"{target.ShipId} was destroyed!");
    }
    private void EvaluateVictory()
    {
        if (_participantOrder.Count < 2)
            return;
        var aliveParticipants = _participantOrder
            .Where(p => _fleetShips[p].Any(id => _ships[id].IsAlive))

            .ToList();
        if (aliveParticipants.Count > 1)
            return;
        Status = GameStatus.Finished;
        WinnerUsername = aliveParticipants.Count == 1 ? aliveParticipants[0] : null;
        Volatile.Write(ref _autoTickEnabled, 0);
        var message = WinnerUsername is not null
            ? $"{WinnerUsername} won the match!"
            : "Match ended in a draw.";

        RecordEvent("victory", WinnerUsername, null, 0, 0, message);
    }
    private void ResolveShipToShipCollisions(Dictionary<string, Vector> previousPositions)
    {
        for (var i = 0; i < _shipOrder.Count; i++)
        {

            for (var j = i + 1; j < _shipOrder.Count; j++)
            {

                var a = _ships[_shipOrder[i]];
                var b = _ships[_shipOrder[j]];
                if (!a.IsAlive || !b.IsAlive)
                    continue;
                var oldA = previousPositions[a.ShipId];
                var oldB = previousPositions[b.ShipId];
                var relX = oldA[0] - oldB[0];

                var relY = oldA[1] - oldB[1];
                var relVx = (a.Position[0] - oldA[0]) - (b.Position[0] - oldB[0]);
                var relVy = (a.Position[1] - oldA[1]) - (b.Position[1] - oldB[1]);
                if (!CollisionMath.CollideCircleCircle(relX, relY, relVx, relVy))
                    continue;
                ResolveShipPairCollision(a, b, oldA, oldB, relVx, relVy);
            }
        }
    }
    private void ResolveShipPairCollision(PlayerShip a, PlayerShip b, Vector oldA, Vector oldB, int relVx, int relVy)
    {
        var wasOverlapping = Distance(oldA, oldB) <= 2 * CollisionMath.CIRCLE_RADIUS;
        var isFreshImpact = !wasOverlapping && (relVx != 0 || relVy != 0);
        if (wasOverlapping)
        {
            var (nx, ny) = CollisionNormal(a.Position, b.Position);

            var midX = (a.Position[0] + b.Position[0]) / 2.0;
            var midY = (a.Position[1] + b.Position[1]) / 2.0;

            var push = 2 * CollisionMath.CIRCLE_RADIUS + 0.5;
            a.Position = new Vector((int)Math.Round(midX - nx * push), (int)Math.Round(midY - ny * push));
            b.Position = new Vector((int)Math.Round(midX + nx * push), (int)Math.Round(midY + ny * push));
        }
        else
        {
            a.Position = oldA;
            b.Position = oldB;
        }
        var (nx2, ny2) = CollisionNormal(a.Position, b.Position);
        var van = a.Velocity[0] * nx2 + a.Velocity[1] * ny2;

        var vbn = b.Velocity[0] * nx2 + b.Velocity[1] * ny2;
        if (van - vbn > 1e-9)

        {
            var da = vbn - van;

            var db = van - vbn;
            a.Velocity = new Vector(
                (int)Math.Round(a.Velocity[0] + da * nx2),
                (int)Math.Round(a.Velocity[1] + da * ny2));
            b.Velocity = new Vector(
                (int)Math.Round(b.Velocity[0] + db * nx2),
                (int)Math.Round(b.Velocity[1] + db * ny2));

        }
        if (!isFreshImpact)
            return;
        RecordEvent(
            "collision",
            a.Username,
            b.Username,
            (a.Position[0] + b.Position[0]) / 2,
            (a.Position[1] + b.Position[1]) / 2,
            $"{a.ShipId} and {b.ShipId} collided!");
        var damage = _rules.ShipCollisionDamage;

        if (damage <= 0)
            return;
        a.Hp = Math.Max(0, a.Hp - damage);
        b.Hp = Math.Max(0, b.Hp - damage);

        if (a.Hp == 0)
        {
            DestroyShip(a, b.Username);
        }

        if (b.Hp == 0)
        {
            DestroyShip(b, a.Username);

        }
    }
    private static (double X, double Y) CollisionNormal(Vector from, Vector to)
    {
        var dx = to[0] - from[0];
        var dy = to[1] - from[1];
        var length = Math.Sqrt(dx * dx + dy * dy);

        if (length < 1e-9)
            return (1.0, 0.0);

        return (dx / length, dy / length);
    }
    private static double Distance(Vector a, Vector b)
    {

        var dx = a[0] - b[0];
        var dy = a[1] - b[1];
        return Math.Sqrt(dx * dx + dy * dy);
    }
    private PlayerShip? FindCollidingEnemyShip(

        Projectile proj,
        Vector projectileOldPos,
        Dictionary<string, Vector> shipPreviousPositions)
    {
        foreach (var shipId in _shipOrder)
        {
            var target = _ships[shipId];
            if (string.Equals(target.Username, proj.OwnerUsername, StringComparison.Ordinal))
                continue;
            if (!target.IsAlive)
                continue;
            var shipOldPos = shipPreviousPositions[target.ShipId];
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
        if (x > _rules.ArenaHalfWidth)
        {

            x = _rules.ArenaHalfWidth;
            vx = -Math.Abs(vx);
            bounced = true;
        }
        else if (x < -_rules.ArenaHalfWidth)
        {
            x = -_rules.ArenaHalfWidth;
            vx = Math.Abs(vx);

            bounced = true;
        }

        if (y > _rules.ArenaHalfHeight)
        {

            y = _rules.ArenaHalfHeight;
            vy = -Math.Abs(vy);
            bounced = true;
        }

        else if (y < -_rules.ArenaHalfHeight)
        {

            y = -_rules.ArenaHalfHeight;
            vy = Math.Abs(vy);
            bounced = true;
        }

        if (bounced)
        {
            ship.Position = new Vector(x, y);
            ship.Velocity = new Vector(vx, vy);

        }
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
                Vector position;
                Angle angle;
                if (participantIndex == 0)
                {

                    position = new Vector(-spawnX, lane);
                    angle = new Angle(0, 8);
                }

                else if (participantIndex == 1)
                {
                    position = new Vector(spawnX, -lane);
                    angle = new Angle(4, 8);
                }
                else
                {

                    var y = (participantIndex % 2 == 0 ? 1 : -1) * Math.Min(8, _rules.ArenaHalfHeight - 2);
                    position = new Vector(lane, y);
                    angle = new Angle(2 * (participantIndex % 4), 8);

                }
                ship.ResetForArena(position, angle, shipRules);
            }
        }
    }
    private int FleetLane(int shipIndex)

    {
        if (shipIndex == 0)
            return 0;
        var offset = 3 * ((shipIndex + 1) / 2);
        offset = Math.Min(offset, Math.Max(0, _rules.ArenaHalfHeight - 2));

        return shipIndex % 2 == 1 ? offset : -offset;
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
            Status == GameStatus.InProgress ? "in_progress" : "finished",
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
            UserKeys = _userKeys,
            TickIntervalMs = Math.Max(10, _rules.TickIntervalMilliseconds)
        };
}
