# ADR 0017 — Multi-event synchronous projections and retries that return follow-up steps

**Status:** accepted (services stream, 1 Dec 2026). **Issues:** #74, #75, #76. **Spec:** `docs/specs/slice-3/services.md`
(J31, J51, open question 4).

## Context

1. A project's position (`projects.position`) is folded from its entries' events. The approval event names only the
   entry (`project-entry.approved {entryId, projectCode}`); the hours, cost and value are in the entry's state. A
   synchronous projection so far saw only one event type and the event itself (ADR 0015), so it could not add an
   approved entry's figures without copying them onto every status event.
2. Project billing runs `sales.post-invoice` as a follow-up step of the same plan (a sync reactor). A command retried in
   a **new** plan (same command id, new plan id) returned only its own stored step, not the follow-up steps, so a
   retried project billing came back without the invoice number and entry (J51: "the stored result: SI-1 again").

## Decision

1. `IModuleBuilder.SyncProjection<TState>(category, eventTypes, key, apply)`: one registration per category, folded
   from several event types; the fold gets a `SyncFoldInput` with the event, its stream, and that stream's state
   **before and after** the event. The row key still depends on the stream and the event only (the plan runner checks
   keys before folding). Both kernels, the overlay of a plan and the replay pass the states they already have; replay
   rebuilds identical rows because every stream's state is rebuilt in log order. The states are passed as the kernels
   store them (in memory and in a rebuild, written and read back as JSON); a fold must use only what JSON keeps.
   A category registered on a database with history (#271's fold from the log) gets the same before and after
   states, rebuilt from the log.
2. A retried submitted command returns its own step **plus the follow-up steps its sync reactors added** (the steps of
   its plan after it, up to the next submitted command), in memory and on PostgreSQL. PostgreSQL records which steps
   were follow-ups in `command_log.follow_up` (kernel migration 5, after #271's list indexes, default `false`, so older plans keep returning their
   own step only). A follow-up retried on its own still returns its own step.

## Consequences

- Projections over an aggregate's lifecycle (position, entry index) need no denormalized copies on status events.
- The kernel schema moves to version 5 (migration 4 is #271's list indexes); this branch merges after #271.
- Tests: `NewDay.Kernel.Tests/FollowUpRetryAndFoldInputTests.cs`, `NewDay.Kernel.Postgres.Tests/Postgres/FollowUpRetryPostgresTests.cs`,
  and the services scenarios J31 and J51 and the projects property tests.
