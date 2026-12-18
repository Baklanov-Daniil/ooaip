using System.Text.Json;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.CommandProcessing.Handlers;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Queues;

namespace SpaceBattle.Lib.Tests;
public sealed class ServerRulesAndParsingTests
{
    [Fact]
    public void FullRulesFileParsesEverySection()

    {
        var json = """
        {
            "tick": { "interval_ms": 250 },
            "arena": { "half_width": 30, "half_height": 20 },
            "ship": { "initial_hp": 150, "fire_cooldown_ticks": 2 },
            "projectile": { "speed": 4, "damage": 25, "ttl_ticks": 12 },
            "fuel": { "enabled": true, "initial": 50, "burn_per_move": 2 },
            "ship_collision_damage": 15,
            "objects": {
                "player1": { "initial_hp": 200, "fuel": 80 },
                "player1-2": { "fuel": 10 }

            }
        }
        """;
        var ok = GameRulesParser.TryParse(json, out var rules, out var error);
        Assert.True(ok, error);
        Assert.Null(error);
        Assert.NotNull(rules);
        Assert.Equal(250, rules!.Tick!.IntervalMilliseconds);
        Assert.Equal(30, rules.Arena!.HalfWidth);
        Assert.Equal(20, rules.Arena.HalfHeight);
        Assert.Equal(150, rules.Ship!.InitialHp);
        Assert.Equal(2, rules.Ship.FireCooldownTicks);
        Assert.Equal(4, rules.Projectile!.Speed);
        Assert.Equal(25, rules.Projectile.Damage);
        Assert.Equal(12, rules.Projectile.TtlTicks);
        Assert.True(rules.Fuel!.Enabled);
        Assert.Equal(50, rules.Fuel.Initial);

        Assert.Equal(2, rules.Fuel.BurnPerMove);

        Assert.Equal(15, rules.ShipCollisionDamage);
        Assert.Equal(200, rules.Objects!["player1"].InitialHp);
        Assert.Equal(80, rules.Objects["player1"].Fuel);
        Assert.Null(rules.Objects["player1-2"].InitialHp);
        Assert.Equal(10, rules.Objects["player1-2"].Fuel);
    }
    [Fact]
    public void RulesFileWithOnlyTickSectionParsesAndLeavesOtherSectionsNull()
    {
        var ok = GameRulesParser.TryParse("""{ "tick": { "interval_ms": 500 } }""", out var rules, out var error);
        Assert.True(ok, error);
        Assert.NotNull(rules);
        Assert.Equal(500, rules!.Tick!.IntervalMilliseconds);
        Assert.Null(rules.Arena);
        Assert.Null(rules.Ship);
        Assert.Null(rules.Projectile);
        Assert.Null(rules.Fuel);
        Assert.Null(rules.ShipCollisionDamage);
        Assert.Null(rules.Objects);
    }

    [Fact]
    public void EmptyRulesFileIsRejected()
    {
        Assert.False(GameRulesParser.TryParse("", out _, out var error));

        Assert.Equal("Rules file is empty.", error);
        Assert.False(GameRulesParser.TryParse("   \t ", out _, out var whitespaceError));
        Assert.Equal("Rules file is empty.", whitespaceError);
    }
    [Fact]
    public void NonJsonRulesFileIsRejected()
    {
        Assert.False(GameRulesParser.TryParse("{ not json", out _, out var error));
        Assert.Equal("Rules file is not valid JSON.", error);
    }

    [Fact]
    public void NonObjectRulesRootIsRejected()
    {
        Assert.False(GameRulesParser.TryParse("[1, 2]", out _, out var error));
        Assert.Equal("Rules must be a JSON object.", error);

    }
    [Fact]
    public void UnknownTopLevelRulesPropertyIsRejected()

    {
        Assert.False(GameRulesParser.TryParse("""{ "tic": { "interval_ms": 100 } }""", out _, out var error));
        Assert.Equal("Unknown rules property 'tic'.", error);
    }
    [Theory]
    [InlineData("""{ "tick": {} }""")]

    [InlineData("""{ "tick": { "interval_ms": 0 } }""")]
    [InlineData("""{ "tick": { "interval_ms": -5 } }""")]
    [InlineData("""{ "tick": { "interval_ms": "fast" } }""")]
    [InlineData("""{ "tick": { "interval_ms": 100, "extra": 1 } }""")]
    public void InvalidTickSectionIsRejected(string json)
    {

        Assert.False(GameRulesParser.TryParse(json, out _, out var error));
        Assert.Contains("tick.interval_ms", error);
    }
    [Theory]
    [InlineData("""{ "arena": {} }""")]
    [InlineData("""{ "arena": { "half_width": 0, "half_height": 10 } }""")]

    [InlineData("""{ "arena": { "half_width": 10, "half_height": -1 } }""")]
    public void InvalidArenaSectionIsRejected(string json)
    {
        Assert.False(GameRulesParser.TryParse(json, out _, out var error));
        Assert.Contains("arena.half_width", error);
    }
    [Theory]
    [InlineData("""{ "ship": { "fire_cooldown_ticks": 0 } }""", "ship.initial_hp")]
    [InlineData("""{ "ship": { "initial_hp": 0, "fire_cooldown_ticks": 0 } }""", "ship.initial_hp")]
    [InlineData("""{ "ship": { "initial_hp": 100, "fire_cooldown_ticks": -1 } }""", "fire_cooldown_ticks")]
    public void InvalidShipSectionIsRejected(string json, string expectedPart)

    {
        Assert.False(GameRulesParser.TryParse(json, out _, out var error));
        Assert.Contains(expectedPart, error);
    }
    [Theory]
    [InlineData("""{ "projectile": { "damage": 5, "ttl_ticks": 5 } }""")]
    [InlineData("""{ "projectile": { "speed": 5, "ttl_ticks": 0 } }""")]
    public void InvalidProjectileSectionIsRejected(string json)
    {

        Assert.False(GameRulesParser.TryParse(json, out _, out var error));
        Assert.Contains("projectile.", error);
    }
    [Theory]
    [InlineData("""{ "fuel": { "enabled": true, "initial": 10 } }""", "fuel.enabled")]
    [InlineData("""{ "fuel": { "enabled": "yes", "initial": 10, "burn_per_move": 1 } }""", "fuel.enabled")]
    [InlineData("""{ "fuel": { "enabled": true, "initial": -1, "burn_per_move": 1 } }""", "fuel.initial")]
    [InlineData("""{ "fuel": { "enabled": true, "initial": 10, "burn_per_move": -2 } }""", "burn_per_move")]
    public void InvalidFuelSectionIsRejected(string json, string expectedPart)

    {
        Assert.False(GameRulesParser.TryParse(json, out _, out var error));
        Assert.Contains(expectedPart, error);
    }
    [Fact]
    public void NegativeShipCollisionDamageIsRejected()
    {
        Assert.False(GameRulesParser.TryParse("""{ "ship_collision_damage": -1 }""", out _, out var error));

        Assert.Equal("ship_collision_damage must be a non-negative 32-bit integer.", error);
    }
    [Fact]
    public void NonObjectObjectsSectionIsRejected()
    {
        Assert.False(GameRulesParser.TryParse("""{ "objects": [1, 2] }""", out _, out var error));
        Assert.Equal("objects must be a JSON object keyed by ship id.", error);
    }
    [Theory]
    [InlineData("""{ "objects": { "": { "initial_hp": 10 } } }""", "non-empty")]

    [InlineData("""{ "objects": { "player1": [10] } }""", "objects.player1")]
    [InlineData("""{ "objects": { "player1": { "hp": 10 } } }""", "objects.player1")]
    [InlineData("""{ "objects": { "player1": { "initial_hp": 0 } } }""", "objects.player1")]
    [InlineData("""{ "objects": { "player1": { "fuel": -5 } } }""", "objects.player1")]
    public void InvalidObjectOverridesAreRejected(string json, string expectedPart)
    {

        Assert.False(GameRulesParser.TryParse(json, out _, out var error));
        Assert.Contains(expectedPart, error);
    }
    [Fact]
    public void VelocityIsParsedFromExplicitArray()
    {

        var ok = new JsonCommandArgumentParser().TryParseOptionalVelocity(Args("""{ "velocity": [3, -2] }"""), out var velocity, out var error);
        Assert.True(ok, error);
        Assert.Equal(new Vector(3, -2), velocity);
    }
    [Fact]
    public void LegacyVelocityComponentsAreNotMisreadAsThrustSpeedAngle()
    {
        var parser = new JsonCommandArgumentParser();
        Assert.True(parser.TryParseOptionalVelocity(Args("""{ "dx": 4, "dy": 5 }"""), out var velocity, out var error), error);
        Assert.Equal(new Vector(4, 5), velocity);
        var handler = new ThrustCommandHandler(parser);
        var registry = new SpaceBattle.Server.Games.InMemoryGameRegistry(new SimulationOptions());
        Assert.True(registry.TryGetGame("match-42", out var session));
        var payload = new CommandPayload("Thrust", Args("""{ "dx": 4, "dy": 5 }"""));
        Assert.True(handler.TryCreateCommand(session!, session!.GetShip("player1"), payload, out _, out var handlerError), handlerError);
        Assert.True(parser.TryParseOptionalVelocity(Args("""{ "dx": 4, "dy": 5, "ship_id": "player1-2" }"""), out var fleetVelocity, out var fleetError), fleetError);

        Assert.Equal(new Vector(4, 5), fleetVelocity);
    }
    [Theory]
    [InlineData("""{ "speed": 5, "angle": 0 }""", 5, 0)]

    [InlineData("""{ "speed": 5, "angle": 90 }""", 0, 5)]
    [InlineData("""{ "speed": 5, "angle": 180 }""", -5, 0)]
    public void PolarVelocityIsParsedFromMagnitudeAndAngle(string json, int expectedX, int expectedY)

    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalVelocity(Args(json), out var velocity, out var error);
        Assert.True(ok, error);
        Assert.Equal(new Vector(expectedX, expectedY), velocity);

    }
    [Theory]
    [InlineData("""{ "speed": -1, "angle": 0 }""")]

    [InlineData("""{ "speed": "fast", "angle": 0 }""")]
    [InlineData("""{ "speed": 2 }""")]
    [InlineData("""{ "speed": 2, "angle": "north" }""")]
    public void InvalidPolarVelocityIsRejected(string json)
    {
        Assert.False(new JsonCommandArgumentParser().TryParseOptionalVelocity(Args(json), out _, out var error));

        Assert.NotNull(error);
    }
    [Fact]
    public void VelocityIsParsedFromDxAndDy()
    {

        var ok = new JsonCommandArgumentParser().TryParseOptionalVelocity(Args("""{ "dx": 4, "dy": 5 }"""), out var velocity, out var error);
        Assert.True(ok, error);

        Assert.Equal(new Vector(4, 5), velocity);
    }

    [Fact]
    public void VelocityIsOptionalWhenNoKeysArePresent()

    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalVelocity(Args("""{ }"""), out var velocity, out var error);
        Assert.True(ok, error);

        Assert.Null(velocity);
    }
    [Theory]
    [InlineData("""{ "velocity": [1] }""")]

    [InlineData("""{ "velocity": [1, 2, 3] }""")]
    [InlineData("""{ "velocity": "fast" }""")]
    [InlineData("""{ "dx": 1 }""")]

    [InlineData("""{ "dy": 2 }""")]
    [InlineData("""{ "dx": 1, "dy": "two" }""")]
    public void MalformedVelocityIsRejected(string json)
    {

        Assert.False(new JsonCommandArgumentParser().TryParseOptionalVelocity(Args(json), out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void DirectionIsParsedFromExplicitArray()
    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalDirection(Args("""{ "direction": [1, 1] }"""), out var direction, out var error);

        Assert.True(ok, error);
        Assert.Equal(new Vector(1, 1), direction);
    }

    [Fact]
    public void DirectionIsParsedFromDxAndDy()
    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalDirection(Args("""{ "dx": -1, "dy": 0 }"""), out var direction, out var error);
        Assert.True(ok, error);
        Assert.Equal(new Vector(-1, 0), direction);
    }
    [Fact]
    public void MalformedDirectionIsRejected()
    {
        Assert.False(new JsonCommandArgumentParser().TryParseOptionalDirection(Args("""{ "direction": [1, 2, 3] }"""), out _, out var error));

        Assert.Equal("Argument 'direction' must be a 2-element integer array [x, y].", error);
    }
    [Fact]
    public void NonObjectArgsAreRejectedByEveryParser()

    {
        var parser = new JsonCommandArgumentParser();
        var notAnObject = JsonDocument.Parse("[1, 2]").RootElement;

        Assert.False(parser.TryParseOptionalVelocity(notAnObject, out _, out var velocityError));
        Assert.Equal("Command args must be a JSON object.", velocityError);
        Assert.False(parser.TryParseOptionalDirection(notAnObject, out _, out var directionError));
        Assert.Equal("Command args must be a JSON object.", directionError);

        Assert.False(parser.TryParseOptionalAngleSpeed(notAnObject, out _, out var angleError));
        Assert.Equal("Command args must be a JSON object.", angleError);
        Assert.False(parser.TryParseOptionalShipId(notAnObject, out _, out var shipIdError));
        Assert.Equal("Command args must be a JSON object.", shipIdError);
    }
    [Fact]
    public void AngleSpeedIsParsedFromDelta()
    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalAngleSpeed(Args("""{ "delta": 2 }"""), out var angleSpeed, out var error);

        Assert.True(ok, error);
        Assert.Equal("1 / 4", angleSpeed!.ToString());
    }

    [Fact]
    public void AngleSpeedIsParsedFromNumeratorAndDenominator()
    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalAngleSpeed(Args("""{ "numerator": 1, "denominator": 4 }"""), out var angleSpeed, out var error);

        Assert.True(ok, error);
        Assert.Equal("1 / 4", angleSpeed!.ToString());

    }
    [Fact]
    public void AngleSpeedIsOptionalWhenNoKeysArePresent()
    {
        var ok = new JsonCommandArgumentParser().TryParseOptionalAngleSpeed(Args("""{ }"""), out var angleSpeed, out var error);
        Assert.True(ok, error);
        Assert.Null(angleSpeed);
    }
    [Theory]
    [InlineData("""{ "delta": "x" }""")]
    [InlineData("""{ "numerator": 1 }""")]
    [InlineData("""{ "denominator": 4 }""")]
    [InlineData("""{ "numerator": 1, "denominator": 0 }""")]

    [InlineData("""{ "numerator": 1, "denominator": -4 }""")]

    public void MalformedAngleSpeedIsRejected(string json)
    {
        Assert.False(new JsonCommandArgumentParser().TryParseOptionalAngleSpeed(Args(json), out _, out var error));
        Assert.NotNull(error);
    }
    [Fact]
    public void ShipIdIsParsedTrimmedAndIsOptional()
    {
        var parser = new JsonCommandArgumentParser();
        var ok = parser.TryParseOptionalShipId(Args("""{ "ship_id": "  player1-2  " }"""), out var shipId, out var error);
        Assert.True(ok, error);
        Assert.Equal("player1-2", shipId);
        var missingOk = parser.TryParseOptionalShipId(Args("""{ }"""), out var missing, out var missingError);

        Assert.True(missingOk, missingError);
        Assert.Null(missing);
    }
    [Theory]
    [InlineData("""{ "ship_id": "   " }""")]
    [InlineData("""{ "ship_id": "" }""")]
    [InlineData("""{ "ship_id": 42 }""")]
    public void MalformedShipIdIsRejected(string json)

    {

        Assert.False(new JsonCommandArgumentParser().TryParseOptionalShipId(Args(json), out _, out var error));
        Assert.Equal("Argument 'ship_id' must be a non-empty string.", error);
    }
    [Fact]
    public void DefaultServerOptionsPassValidation()
    {

        var result = new ServerOptionsValidator().Validate(null, new ServerOptions());
        Assert.True(result.Succeeded);
    }
    [Fact]
    public void MissingServerOptionSectionsAreAllReported()
    {
        var options = new ServerOptions

        {

            Http = null!,
            Workers = null!,
            Queue = null!,
            RateLimit = null!,
            Routing = null!,

            StatusStore = null!,
            Simulation = null!
        };
        var result = new ServerOptionsValidator().Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures, f => f.Contains("Server:Http section is required."));
        Assert.Contains(result.Failures, f => f.Contains("Server:Workers section is required."));
        Assert.Contains(result.Failures, f => f.Contains("Server:Queue section is required."));

        Assert.Contains(result.Failures, f => f.Contains("Server:RateLimit section is required."));

        Assert.Contains(result.Failures, f => f.Contains("Server:Routing section is required."));
        Assert.Contains(result.Failures, f => f.Contains("Server:StatusStore section is required."));
        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation section is required."));
        Assert.Equal(7, result.Failures!.Count());
    }
    [Fact]

    public void InvalidHttpOptionsAreReported()
    {
        var options = new ServerOptions();
        options.Http.Port = 0;
        options.Http.MaxBodyBytes = 0;
        options.Http.ReadTimeoutMilliseconds = -1;
        options.Http.MaxConcurrentParsing = 0;
        var result = new ServerOptionsValidator().Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures, f => f.Contains("Server:Http:Port"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Http:MaxBodyBytes"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Http:ReadTimeoutMilliseconds"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Http:MaxConcurrentParsing"));

    }

    [Fact]
    public void InvalidQueueOptionsAreReported()
    {
        var options = new ServerOptions();
        options.Queue.CapacityPerWorker = 0;
        options.Queue.FullPolicy = (QueueFullPolicy)999;
        options.Queue.EnqueueTimeoutMilliseconds = 0;
        var result = new ServerOptionsValidator().Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures, f => f.Contains("Server:Queue:CapacityPerWorker"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Queue:FullPolicy"));

        Assert.Contains(result.Failures, f => f.Contains("Server:Queue:EnqueueTimeoutMilliseconds"));
    }
    [Fact]
    public void InvalidRateLimitOptionsAreReported()
    {
        var options = new ServerOptions();

        options.RateLimit.RefillPerSecond = double.NaN;

        options.RateLimit.BurstCapacity = 0.5;
        options.RateLimit.MaxEntries = 0;
        options.RateLimit.EntryTtlSeconds = -1;
        var result = new ServerOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures, f => f.Contains("Server:RateLimit:RefillPerSecond"));
        Assert.Contains(result.Failures, f => f.Contains("Server:RateLimit:BurstCapacity"));

        Assert.Contains(result.Failures, f => f.Contains("Server:RateLimit:MaxEntries"));
        Assert.Contains(result.Failures, f => f.Contains("Server:RateLimit:EntryTtlSeconds"));
    }
    [Fact]
    public void InvalidRoutingStatusStoreAndSimulationOptionsAreReported()
    {

        var options = new ServerOptions();

        options.Routing.Algorithm = "RoundRobin";
        options.StatusStore.MaxEntries = 0;
        options.Simulation.TickIntervalMilliseconds = 0;
        options.Simulation.ArenaHalfWidth = -1;

        options.Simulation.InitialShipHp = 0;
        options.Simulation.ProjectileDamage = 0;
        options.Simulation.ProjectileSpeed = -1;
        options.Simulation.ProjectileTtlTicks = 0;
        options.Simulation.FireCooldownTicks = -1;
        var result = new ServerOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures, f => f.Contains("Server:Routing:Algorithm"));
        Assert.Contains(result.Failures, f => f.Contains("Server:StatusStore:MaxEntries"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:TickIntervalMilliseconds"));

        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:ArenaHalfWidth"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:InitialShipHp"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:ProjectileDamage"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:ProjectileSpeed"));

        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:ProjectileTtlTicks"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Simulation:FireCooldownTicks"));
    }
    [Fact]
    public void InvalidWorkerOptionsAreReported()
    {
        var options = new ServerOptions();

        options.Workers.WorkerCount = 0;

        options.Workers.ShutdownDrainTimeoutMilliseconds = 0;
        var result = new ServerOptionsValidator().Validate(null, options);
        Assert.True(result.Failed);

        Assert.Contains(result.Failures, f => f.Contains("Server:Workers:WorkerCount"));
        Assert.Contains(result.Failures, f => f.Contains("Server:Workers:ShutdownDrainTimeoutMilliseconds"));
    }
    [Fact]
    public void FireWithCustomDirectionCreatesNormalizedProjectileIntent()
    {
        var session = CreateSession(projectileSpeed: 5);

        var ship = session.GetShip("player1");

        var handler = new FireCommandHandler(new JsonCommandArgumentParser());

        var ok = handler.TryCreateCommand(session, ship, Payload("""{ "direction": [3, 4] }"""), out var command, out var error);
        Assert.True(ok, error);
        command!.Execute();

        Assert.Equal(new Vector(3, 4), ship.PendingFireVelocity);
    }
    [Fact]
    public void FireWithoutDirectionUsesShipAngle()
    {
        var session = CreateSession(projectileSpeed: 5);

        var ship = session.GetShip("player1");

        var handler = new FireCommandHandler(new JsonCommandArgumentParser());

        var ok = handler.TryCreateCommand(session, ship, Payload("""{ }"""), out var command, out var error);
        Assert.True(ok, error);
        command!.Execute();

        Assert.Equal(new Vector(5, 0), ship.PendingFireVelocity);
    }
    [Theory]
    [InlineData("""{ "direction": [0, 0] }""", "Fire direction vector cannot be [0, 0].")]
    [InlineData("""{ "direction": [1, 2, 3] }""", "2-element integer array")]
    public void FireRejectsInvalidDirections(string json, string expectedErrorPart)

    {

        var session = CreateSession();
        var handler = new FireCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, session.GetShip("player1"), Payload(json), out _, out var error);
        Assert.False(ok);
        Assert.Contains(expectedErrorPart, error);

    }
    [Fact]
    public void FireWhileCoolingDownIsRejected()
    {
        var session = CreateSession(cooldownTicks: 3);
        var ship = session.GetShip("player1");

        session.StepTick();

        ship.LastFireTick = session.Tick;
        var handler = new FireCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, ship, Payload("""{ }"""), out _, out var error);
        Assert.False(ok);

        Assert.Equal("Weapons are cooling down.", error);
    }
    [Fact]
    public void FireFromDestroyedShipIsRejected()
    {
        var session = CreateSession();
        var ship = session.GetShip("player1");

        ship.Hp = 0;

        var handler = new FireCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, ship, Payload("""{ }"""), out _, out var error);
        Assert.False(ok);

        Assert.Equal("Ship is destroyed or match has already finished.", error);
    }
    [Fact]
    public void ThrustClampsVelocityToPhysicsMaximum()
    {
        var session = CreateSession();

        var ship = session.GetShip("player1");

        var handler = new ThrustCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, ship, Payload("""{ "velocity": [100, -100] }"""), out var command, out var error);
        Assert.True(ok, error);
        command!.Execute();

        Assert.True(ship.IsActive);
        Assert.Equal(new Vector(3, -4), ship.Velocity);
    }
    [Fact]
    public void ThrustAppliesExactVelocityWithinLimits()

    {
        var session = CreateSession();

        var ship = session.GetShip("player1");
        var handler = new ThrustCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, ship, Payload("""{ "dx": 2, "dy": 3 }"""), out var command, out var error);
        Assert.True(ok, error);
        command!.Execute();

        Assert.Equal(new Vector(2, 3), ship.Velocity);
    }
    [Theory]
    [InlineData("""{ }""", "Thrust requires speed/angle")]
    [InlineData("""{ "dx": 1 }""", "must both be provided")]
    public void ThrustRejectsMissingOrMalformedVelocity(string json, string expectedErrorPart)

    {

        var session = CreateSession();
        var handler = new ThrustCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, session.GetShip("player1"), Payload(json), out _, out var error);
        Assert.False(ok);
        Assert.Contains(expectedErrorPart, error);

    }
    [Fact]
    public void ThrustFromDestroyedShipIsRejected()
    {
        var session = CreateSession();
        var ship = session.GetShip("player1");

        ship.Hp = 0;

        var handler = new ThrustCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, ship, Payload("""{ "velocity": [1, 1] }"""), out _, out var error);
        Assert.False(ok);
        Assert.Equal("Ship is destroyed or match has already finished.", error);

    }
    [Fact]
    public void MoveRejectsMalformedVelocityAndDestroyedShips()
    {
        var session = CreateSession();
        var handler = new MoveCommandHandler(new JsonCommandArgumentParser());
        Assert.False(handler.TryCreateCommand(session, session.GetShip("player1"), Payload("""{ "dx": 1 }"""), out _, out var parseError));

        Assert.Contains("must both be provided", parseError);
        var deadShip = session.GetShip("player1");

        deadShip.Hp = 0;
        Assert.False(handler.TryCreateCommand(session, deadShip, Payload("""{ }"""), out _, out var deadError));
        Assert.Equal("Ship is destroyed or match has already finished.", deadError);
    }
    [Fact]
    public void MoveWithoutVelocityOnlyActivatesTheShip()

    {

        var session = CreateSession();
        var ship = session.GetShip("player1");
        var handler = new MoveCommandHandler(new JsonCommandArgumentParser());

        var ok = handler.TryCreateCommand(session, ship, Payload("""{ }"""), out var command, out var error);
        Assert.True(ok, error);
        command!.Execute();
        Assert.True(ship.IsActive);
        Assert.Equal(new Vector(0, 0), ship.Velocity);
    }
    [Fact]
    public void RotateCreatesPendingRotationIntent()
    {
        var session = CreateSession();
        var ship = session.GetShip("player1");
        var handler = new RotateCommandHandler(new JsonCommandArgumentParser());
        var ok = handler.TryCreateCommand(session, ship, Payload("""{ "delta": 2 }"""), out var command, out var error);
        Assert.True(ok, error);
        command!.Execute();
        Assert.True(ship.HasPendingRotation);
    }
    [Theory]
    [InlineData("""{ "delta": "x" }""")]
    [InlineData("""{ "numerator": 1, "denominator": 0 }""")]
    public void RotateRejectsMalformedAngleSpeed(string json)
    {
        var session = CreateSession();
        var handler = new RotateCommandHandler(new JsonCommandArgumentParser());
        Assert.False(handler.TryCreateCommand(session, session.GetShip("player1"), Payload(json), out _, out _));
    }
    [Fact]
    public void RotateFromDestroyedShipIsRejected()
    {
        var session = CreateSession();

        var ship = session.GetShip("player1");
        ship.Hp = 0;

        var handler = new RotateCommandHandler(new JsonCommandArgumentParser());
        Assert.False(handler.TryCreateCommand(session, ship, Payload("""{ "delta": 1 }"""), out _, out var error));
        Assert.Equal("Ship is destroyed or match has already finished.", error);
    }
    private static GameSession CreateSession(int cooldownTicks = 3, int projectileSpeed = 3)
    {
        var ships = new Dictionary<string, EffectiveShipRules>
        {
            ["player1"] = new(100, cooldownTicks, null, 1),
            ["player2"] = new(100, cooldownTicks, null, 1)
        };
        var effectiveRules = new EffectiveGameRules(
            TickIntervalMilliseconds: 120,
            ArenaHalfWidth: 22,
            ArenaHalfHeight: 14,
            ShipCollisionDamage: 10,
            Projectile: new ProjectileRules(projectileSpeed, 20, 20),
            FuelEnabled: false,
            Ships: ships);
        var spec = new GameSessionSpec(
            GameId: "unit-rules-game",
            Participants: ["player1", "player2"],
            FleetShips: new Dictionary<string, IReadOnlyList<string>>
            {
                ["player1"] = ["player1"],
                ["player2"] = ["player2"]
            },
            EffectiveRules: effectiveRules,
            AutoTickEnabled: false,
            ArenaSpawn: false);
        return new GameSession(spec);
    }
    private static CommandPayload Payload(string json) =>
        new("Unit", JsonDocument.Parse(json).RootElement);
    private static JsonElement Args(string json) =>
        JsonDocument.Parse(json).RootElement;
}
