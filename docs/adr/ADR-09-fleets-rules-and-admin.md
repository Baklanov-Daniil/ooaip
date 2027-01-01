# ADR-09: Rules files, fleets, tick-only physics and the admin panel

Date: 2026-12-04
Status: Accepted

## Context

Four gaps were reported against the server (`правки.md`):

1. A new game could not be configured from a rules file: there was no way to request a `.txt`
   rules file at game creation, parse it (JSON) into per-object rules, and build the game
   objects (adapters / macro commands) from them. The "fuel vs no fuel" game mode was not
   expressible at all.
2. There was no admin panel: queue depth, worker load and the games owned by each worker
   were invisible, and there was no way to jump from a worker to the current state of a
   specific battle.
3. Web-manual commands bypassed the game loop: `Move` executed `Position += Velocity`
   directly at dequeue time, so no arena bounds check and no collision check applied and a
   manually controlled ship could fly out of the arena. When server ticks were stopped,
   incoming commands still took effect immediately instead of waiting for the unfreeze.
   Ship-to-ship collisions were never checked — only projectile hits.
4. A game was strictly a 1v1 duel: one ship per participant, with no mechanism to give a
   player several ships and route each command to the addressed ship.

## Decision

### 1. Rules files (.txt → JSON → per-object rules)

* `POST /games` accepts an optional `rules` string (the content of the uploaded `.txt` file;
  the browser reads the file client-side and posts its text).
* `GameRulesParser` (strict, `Configuration/GameRulesParser.cs`) validates the JSON:
  sections `tick`, `arena`, `ship`, `projectile`, `fuel`, `ship_collision_damage` and
  per-object overrides in `objects` (keyed by ship id). Unknown properties and invalid
  values are rejected with HTTP 400.
* `GameRulesAdapter` (`Games/GameRulesAdapter.cs`) adapts the parsed rules over the global
  `SimulationOptions` defaults into a fully resolved `GameSessionSpec`:
  effective game-wide rules plus effective rules for every ship id
  (per-object override > `ship` section > global default). Fleet ship ids are generated
  here deterministically (`username`, `username-2`, ...).
* Fuel gameplay: when `fuel.enabled` is true, each ship carries fuel; the per-tick move is
  a `SpaceBattle.Lib.MacroCommand` of `[MoveCommand, fuel burn]`, so a ship cannot move
  without paying fuel. An empty tank freezes movement and records an `out_of_fuel` event.
  This is the "fuel / no fuel" game mode requested in the fix list.
* The per-game tick interval (`tick.interval_ms`) drives `GameTickService`, which now
  dispatches each auto-tick game on its own schedule instead of one global interval.

### 2. Admin panel

* `PartitionedCommandQueue` additionally implements `ICommandQueueDiagnostics`:
  per-partition depth, capacity, enqueued and rejected totals.
* `WorkerDiagnosticsState` (reported by `CommandWorkerService` around every command)
  collects per-partition processed/failed totals, busy time and utilization
  (busy time / uptime).
* `GET /admin/state` merges queue diagnostics, worker diagnostics, the game registry and
  the routing table into one payload: workers, their queues, and every game with its
  owning partition and live state.
* `wwwroot/admin.html` renders it (auto-refresh 1 s) with a per-worker "Открыть бой" link
  to `/index.html?game=<id>`.

### 3. Tick-only physics (manual control + freeze semantics + ship collisions)

* Player commands never mutate physics directly anymore. `Move`, `Rotate` and `Fire`
  record intents on the ship (`PlayerShip`); `Thrust` (velocity intent) already worked
  this way. `GameSession.StepTick` is the only place where positions, angles, projectiles,
  HP and events change: fire intents spawn projectiles first (salvo semantics), then
  rotation intents, then movement (with fuel macro commands), then ship-to-ship
  collisions, then projectile movement and hit detection, then victory.
* A frozen game (auto-tick off, no manual ticks) therefore buffers incoming commands as
  intents — exactly the requested "wait in the queue for the unfreeze" behaviour — and one
  manual tick applies all buffered intents atomically.
* Manual control can no longer escape the arena: movement happens only inside `StepTick`,
  which clamps to arena bounds (`BounceAtArenaBounds`) regardless of velocity magnitude;
  command velocities are additionally clamped to `CollisionMath.MAX_VEL`.
* Ship-to-ship collisions are checked for every pair of alive ships with
  `CollisionMath.CollideCircleCircle` on swept paths. Resolution: separation (revert on
  fresh impacts, push apart along the collision normal when spawned stacked), an
  equal-mass elastic bounce (velocity components along the normal are exchanged), and
  configurable collision damage (`Simulation:ShipCollisionDamage`, `ship_collision_damage`
  in rules). Stacked-but-stationary ships separate without damage to avoid damage loops.

### 4. Fleets

* A participant may own several ships. The first ship of a participant always keeps
  `ShipId == username` (the default ship), additional ships are `username-2`,
  `username-3`, ... — so all existing clients that send no `ship_id` keep working.
* `POST /games` accepts `fleet` (`{"username": count}`) or `fleet_size` (count for all
  participants, capped at 8).
* Commands accept an optional `ship_id` argument: the command addresses that specific
  ship; a player cannot address another participant's ship (clear failure message).
* Snapshots expose `ship_id` per ship; the arena UI has a ship selector, colours ships
  per participant and labels ships by `ship_id`.
* Victory is per participant: a participant stays in the match while at least one ship
  is alive. Projectiles never hit ships of the owning participant (no friendly fire).

## Consequences

* The four reported defects are closed; behaviour is covered by integration tests
  (`SpaceBattle.Tests/ServerFixesTests.cs`) plus updated semantics tests in
  `ServerCommandProcessingTests`.
* `Move` semantics changed intentionally: it now records a movement intent applied on the
  next tick (identical to `Thrust` plus explicit activation) instead of teleporting
  immediately. Manual UI and bots that relied on instant movement must tick (or enable
  auto-tick) to see the effect — which is exactly the requested game-loop behaviour.
* `IAutoTickGameProvider`, `IGameRegistry.TryRegisterGame`, `TickSystemCommandHandler`
  and `ResetArenaSystemCommandHandler` changed shape (rules now live inside the session);
  in-repo callers were updated accordingly.
