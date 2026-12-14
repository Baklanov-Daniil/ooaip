# ADR-11: Worker stop/start, administrative force-end and dump/restore

Date: 2026-12-14
Status: Accepted

## Context

`tz-admin-fixes.md` (kept next to this ADR as `docs/tz-admin-fixes.md`) lists six gaps of the
admin plane, and `docs/architecture-questions.md` answers three questions about the process
model. In short:

* a worker could not be stopped on purpose. Section 6.7 of the changelog left this undone
  because a stopped partition had nothing left to read its queue;
* the only way to finish a game was to play it to the end: a game abandoned by its players
  kept its ticks running forever;
* the admin table showed the *peak* queue depth instead of live controls, so the panel was
  read-only where it mattered;
* everything lives in memory (`architecture-questions.md`: no proxy, no cross-process state),
  so a restart of the process lost every game. A dump taken by an administrator and restored
  after the restart was the recommended minimum.

## Decision

### 1. A partition has an explicit stopped state

* `PartitionedCommandQueue.TryStopPartition(partition, force, out abandoned)` is the single
  place where a partition loop is told to exit. The queue answers `QueueNotEmpty` when there
  are waiting commands and `force` is false: nothing is dropped silently.
* `IRoutingTable` remembers stopped partitions (`IsPartitionStopped`,
  `SetPartitionStopped`, `RunningPartitionCount`). `HashRoutingTable.Resolve` skips stopped
  partitions for **new** games; the rows of existing games are not rewritten.
* `QueueEnqueueOutcome.PartitionStopped`: a command for a game whose partition is stopped is
  not queued, and the client gets `503` + `Retry-After: 1` ("Worker #n is stopped") instead
  of a command that waits until the enqueue timeout.

A worker is stopped only when it owns no game. That is what makes the stop safe: every game is
still served by a running worker. The precondition is checked by the endpoint (`409` "still
owns N game(s)") and repeated in the queue (idle depth, `enqueued_total == processed_total`).
The administrator moves the games first with `POST /admin/games/{id}/migrate`.

### 2. Administrative force-end is a state transition under the session gate

`GameSession.ForceEnd(winner, reason)` runs under `session.ExecutionGate`: the game becomes
`Finished`, the winner is `DetermineLeader()` (more ships alive, then more health, null for a
draw) and auto ticks stop. The tick loop of a finished session does nothing, so the game stops
consuming CPU. Commands that were already waiting in the queue are still executed by their
handlers, and the motion handlers (`Move`, `Rotate`, `Thrust`, `Fire`) return without touching a
finished game, so a late command cannot change the result (Risk 2 of the TZ).

Migration and force-end exclude each other: a migrating game is frozen, and `force-end`
answers `409 "Game is being migrated to another worker"`, so the two operations can never
fight over the routing row.

### 3. Dump and restore are a maintenance window, not a queue shutdown

`ServerMaintenanceState` is a process-wide gate with a reason (`dump` / `restore`). While it is
set, `/command` answers `503` + `Retry-After: 1`, while admin reads keep working. The dump
waits until every partition is idle, so a record is never taken in the middle of a command.

`GamePersistence.DumpAsync` returns one `GameDumpRecord` per game: participants, ships,
projectiles, tick, version, status, winner, auto tick and the effective rules. `RestoreAsync`
validates every record with `GameDumpReader` before creating anything (a single invalid record
rejects the whole dump with the list of errors), skips games that already exist and rebuilds
each game from its record. The body is read through an 8 MiB `SizeLimitedStream`, so a huge
body is `400`, not an out-of-memory.

The dump is a bare JSON array (what the body of `restore` takes), with the size in the
`X-Dump-Size-Bytes` header; the admin panel saves the parsed array as a file and posts a file
back as is.

### 4. The queue state is projected, not duplicated

`GET /admin/state` has a new `queues` array: one entry per partition with `queue_depth`,
`peak_queue_depth`, `queue_fill`, `utilization`, `worker_state` and the number of games
owned. `peak_queue_depth` was removed from `partitions`: the peak belongs to the queue, the
partition entry keeps what the worker itself does. The same `queueStats` source feeds both.

## Consequences

* `POST /admin/workers/{partition}/stop` needs an explicit body `{"confirm": true}` and the
  endpoint reads the body by hand: with a bound parameter a body-less POST never reached the
  handler (404 from the fallback route), which is not the 400 the contract promises.
* `POST /admin/workers/{partition}/start` exists as the counterpart; without it a stopped
  worker could only be revived by a restart.
* The admin panel is still unprotected (no RBAC): these endpoints are as open as `/command`.
  This is the pre-existing limitation, listed in the README.
* Migration latency is measured in `MigrateGameSystemCommandHandler` (from the request to the
  unfreezing) and logged as a warning above `SlowMigrationThreshold` (1 s), because the game
  is frozen for that time and its clients receive `503`.

## Not done

* Cross-process migration, a durable write-ahead log and an automatic restart recovery
  (`check list.md`, "Полностью отсутствует"). Restore is manual: an administrator posts a
  saved dump.
* "Перенести + завершить" as one action for a game with pending commands. The panel warns
  about the pending commands instead; the two buttons sit next to each other in the row.
