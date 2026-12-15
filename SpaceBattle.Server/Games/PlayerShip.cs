using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

/// <summary>
/// A single ship in a game session. A participant may own several ships (a fleet);
/// the first ship of a participant always keeps ShipId == owner username so that
/// commands without an explicit ship_id keep addressing the default ship.
/// </summary>
public sealed class PlayerShip : IMoving, IRotating
{
    public PlayerShip(string username, string shipId, EffectiveShipRules rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(shipId);
        ArgumentNullException.ThrowIfNull(rules);

        Username = username;
        ShipId = shipId;
        ApplyRules(rules);
        IsActive = false;
    }

    public string Username { get; }
    public string ShipId { get; }
    public Vector Position { get; set; } = new(0, 0);
    public Vector Velocity { get; set; } = new(0, 0);
    public Angle CurrentAngle { get; set; } = new(0, 8);
    public Angle AngleSpeed { get; set; } = new(0, 8);
    public bool IsActive { get; set; }
    public int MaxHp { get; private set; }
    public int Hp { get; set; }
    public long LastFireTick { get; set; } = -1000;
    public int Score { get; set; }

    // --- Fuel rule state ---
    public bool FuelEnabled { get; private set; }
    public int Fuel { get; set; }
    public int MaxFuel { get; private set; }
    public int BurnPerMove { get; private set; }
    public bool OutOfFuelNotified { get; set; }

    // --- Tick-applied intents (set by player commands, consumed by GameSession.StepTick) ---
    public Vector? PendingFireVelocity { get; set; }
    public Angle PendingRotation { get; private set; } = new(0, 8);
    public bool HasPendingRotation { get; private set; }

    public bool IsAlive => Hp > 0;

    public void ApplyRules(EffectiveShipRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        MaxHp = rules.InitialHp;
        Hp = rules.InitialHp;
        FuelEnabled = rules.InitialFuel is not null;
        MaxFuel = rules.InitialFuel ?? 0;
        Fuel = rules.InitialFuel ?? 0;
        BurnPerMove = Math.Max(0, rules.BurnPerMove);
        OutOfFuelNotified = false;
    }

    /// <summary>Accumulates a one-shot rotation intent; applied (and cleared) on the next tick.</summary>
    public void AddPendingRotation(Angle delta)
    {
        PendingRotation = PendingRotation + delta;
        HasPendingRotation = true;
    }

    public Angle ConsumePendingRotation()
    {
        var pending = PendingRotation;
        PendingRotation = new Angle(0, 8);
        HasPendingRotation = false;
        return pending;
    }

    public void ClearIntents()
    {
        PendingFireVelocity = null;
        PendingRotation = new Angle(0, 8);
        HasPendingRotation = false;
    }

    /// <summary>
    /// Returns the ship to a spawn point at full HP/fuel. <paramref name="active"/> keeps the ship
    /// inactive when a game is created without arena spawn (it starts moving only after a Start).
    /// </summary>
    public void ResetForArena(Vector startPosition, Angle startAngle, EffectiveShipRules rules, bool active = true)
    {
        Position = startPosition;
        Velocity = new Vector(0, 0);
        CurrentAngle = startAngle;
        AngleSpeed = new Angle(0, 8);
        IsActive = active;
        LastFireTick = -1000;
        Score = 0;
        ApplyRules(rules);
        ClearIntents();
    }

    /// <summary>
    /// Applies a validated dump record: position, velocity, heading, combat state and fuel.
    /// The ship's max values come from the dump too (they were derived from its rules at creation).
    /// Fuel is ignored when fuel rules are not enabled for the ship.
    /// </summary>
    public void Restore(RestoredShipState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        Position = new Vector(state.X, state.Y);
        Velocity = new Vector(state.VelocityX, state.VelocityY);
        CurrentAngle = state.Angle;
        AngleSpeed = new Angle(0, 8);
        IsActive = state.IsActive;
        Hp = state.Hp;
        MaxHp = state.MaxHp;
        Score = state.Score;
        LastFireTick = state.LastFireTick;
        if (FuelEnabled)
        {
            Fuel = state.Fuel ?? 0;
            MaxFuel = state.MaxFuel ?? 0;
        }

        OutOfFuelNotified = false;
        ClearIntents();
    }

    public ShipStateSnapshot ToSnapshot(long gameVersion) =>
        new(
            [Position[0], Position[1]],
            [Velocity[0], Velocity[1]],
            CurrentAngle.ToString(),
            IsActive,
            gameVersion,
            ShipId,
            FuelEnabled ? Fuel : null,
            FuelEnabled ? MaxFuel : null);

    public ArenaShipSnapshot ToArenaSnapshot() =>
        new(
            Username,
            ShipId,
            [Position[0], Position[1]],
            [Velocity[0], Velocity[1]],
            CurrentAngle.ToString(),
            IsActive,
            Hp,
            MaxHp,
            IsAlive,
            Score,
            FuelEnabled ? Fuel : null,
            FuelEnabled ? MaxFuel : null)
        {
            // Exact heading fraction a/b (already reduced); the legacy "angle" string stays
            // for old clients, new consumers read the two integer fields.
            AngleNumerator = CurrentAngle.Numerator,
            AngleDenominator = CurrentAngle.Denominator
        };
}
