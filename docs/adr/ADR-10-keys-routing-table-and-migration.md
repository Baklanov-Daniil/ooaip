# ADR-10: Hash keys, a routing table and in-process game migration

Date: 2026-12-13
Status: Accepted

## Context

Games and players were identified by plain names everywhere on the wire, and the worker
(partition) of a game was derived on every request: `partition = hash(game_id) % workerCount`.
Two consequences were reported by the team:

* the "server tables" stored names where the plan was to store hashes, and a request was
  checked against a name rather than a hash;
* the hash was recomputed dynamically for every request, and there was no place that answered
  "which worker runs this game right now" — which blocked any resharding, because a partition
  could never be changed for an existing game.

`правки 13.12.md` added three neighbouring gaps: every ship without `arena_spawn` started at
`(0, 0)` and per-ship spawn coordinates could not be expressed in a rules file; the admin
panel always showed `0/1024` queue fill; and games could not be moved between workers.

## Decision

### 1. Keys: a 64-bit hash computed once, at registration

* `Routing/EntityKey.cs` is the identity of a registered game or player: a 64-bit FNV-1a hash
  of the name with the text form `g.<16 hex>` / `u.<16 hex>`. It is computed once and never
  changes.
* `InMemoryGameRegistry` keeps sessions in a `ConcurrentDictionary<ulong, GameSession>` keyed
  by the game hash; `GameSession` keeps its participants keyed by the user hash.
* A request may carry either the name or the key in `game_id` / `username`. A key is resolved
  by hash alone (one table probe, no string comparison, no hashing); a name is hashed once and
  then compared with the stored name, which keeps a 64-bit hash collision harmless.
* Names that already look like a key are rejected at registration (`400`), so a string is
  always either a name or a key.
* `GameStateSnapshot` publishes `game_key` and `user_keys`; the web client sends keys.

A key is an identifier, not a credential: the hash of a public name can be computed by anyone.
Authentication remains the separate concern listed in `check list.md` (section 2.2).

### 2. The routing table is a table

`IRoutingTable` (`HashRoutingTable`) is a `ConcurrentDictionary<ulong, GameRoute>`: game hash
to the partition that currently runs the game. The row is written when the game is registered
(before the session becomes visible). `hash % workerCount` only picks the default partition for
a row; `Resolve` reads the table. `TryReassign` re-points a row.

### 3. Migration of a game between workers: freeze, barrier, re-point

Moving a game must not let two workers execute its commands at the same time. The protocol:

1. `POST /admin/games/{gameId}/migrate` freezes the game (`GameSession.TryBeginMigration`) and
   queues the system command `MigrateGame` into the game's **current** partition.
2. While frozen, player commands get `503` + `Retry-After: 1` (`GameValidationMiddleware`);
   system commands other than the barrier are not queued (`SystemCommandDispatcher` returns
   `Blocked`).
3. The worker drains everything queued before the barrier and then runs it:
   `MigrateGameSystemCommandHandler` re-points the routing row (`TryReassign`), unfreezes the
   game and records the migration in `IGameMigrationJournal`.
4. If the barrier cannot be queued (full queue under `Reject`, shutdown), the migration is
   aborted: the game is unfrozen and its route is unchanged; the endpoint answers `503`.

`GameCommandProcessor` executes a game's commands under the session's `ExecutionGate`, so a
tick applied outside the queue cannot interleave with a command.

### 4. Per-ship spawn in rules; peak queue depth in admin state

* `objects.<ship_id>` in a rules file accepts `"spawn": [x, y]` and `"angle": "n/8"`. The
  adapter validates the point against the arena (`400` otherwise). Explicit coordinates win over
  the default side layout and are honoured even without `arena_spawn`.
* `PartitionedCommandQueue` tracks the peak depth of every partition; it is exposed as
  `peak_queue_depth` in `GET /admin/state`.

## Consequences

* A request by key costs one hash-table probe instead of hashing the name on every request;
  the worker of a game is now a stored fact that can be queried and changed.
* A game is unavailable for new commands for the short time between the freeze and the
  barrier; the client retries after `Retry-After`. Ticks scheduled for that interval are not
  queued.
* Migration is **in-process**: the session lives in shared memory and only its route moves.
  Migration between servers, a durable journal and rollback are not implemented. A change of
  `WorkerCount` still requires a restart and re-distributes the games by hash.
* Stopping a single worker is deliberately not offered: its partition would have no reader.
  Games must be migrated away first, which is a separate change to `CommandWorkerService`.
* Behaviour is covered by `SpaceBattle.Tests/ServerKeysUnitTests.cs`,
  `ServerKeysIntegrationTests.cs` and `ServerCommandProcessorTests.cs`.
