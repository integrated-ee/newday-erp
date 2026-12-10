# ADR 0001: Solution foundation choices

Status: accepted (issues #23, #157, #52, #166). Date: 2026-11-05.

Decisions made in code that the design doc does not spell out.

1. **Handlers read synchronously and return a `Decision`.** `IReadContext.Get` (records the stream
   version) and `IReadContext.Use` (records only the value selected, for read-mostly data such as
   rates and settings) are synchronous, like the Extism host functions. A handler asks for a document
   number with `Decision.WithNumber(series, no => ...)`, a pure continuation.
2. **Numbers are previewed in phase 1 and checked in phase 2.** Contributors, sync reactors and later
   plan steps depend on the continuation's output, so the number cannot be left blank until commit.
   The runner previews the next number from the snapshot and records a `NumberRead(series, last)`;
   the outcome carries `NumberSeriesAdvance(Expected, New)` for a compare-and-set. If another commit
   drew first, phase 2 sees the number read changed and reruns the plan. Because the plan is pure
   and in memory, a kernel that finds only number reads changed can rerun it inside phase 2 under the
   series lock without another round trip. **This differs from the spike**, which drew the number
   in phase 2 and never reran for it: burst throughput on one series must be measured again when the
   PostgreSQL kernel is ported.
3. **Read sets are relative to committed state.** Every read, including reads of streams an earlier
   step of the same plan changed, reads made by sync reactors, and streams written without being
   read, is recorded against the committed version the plan was decided on. Phase 2 validates the
   whole plan with one `ReadSet.FindChanged` call. The in-memory kernel runs that check on every
   execute, so a module that breaks it fails its tests.
4. **State is folded per stream category.** A module registers `Projection<TState>(category, apply)`;
   the kernel folds events into state, so handlers never write rows (design rule 1) and replaying the
   log rebuilds state by construction.
5. **One decision path.** `PlanRunner` (in `NewDay.Kernel`) runs defaulters, validators, handler,
   number draw, contributors and sync reactors without I/O. The in-memory kernel and the PostgreSQL
   kernel both call it; simulate and execute differ only in whether the outcome is committed.
6. **A plan commits atomically** and stops at the first refused step. `PlanId` is the idempotency key
   of a plan and every committed command id is one too, so retrying a single command that committed
   inside a plan returns its stored step. Refused plans are not stored, so a retry with the same
   id runs again.
7. **Composition root.** `NewDay.Host` is a country-neutral library; `NewDay.Server` is the
   executable that lists the modules and country packs. This keeps the rule "core never references a
   localization" checkable by the architecture tests. `NewDay.AppHost` may depend on the server but
   its own source stays country-neutral.
8. **Test stack.** xUnit v3 in its `mtp-off` flavour, because the repo CI runs `dotnet test` with the
   VSTest trx logger. CsCheck (Apache-2.0) for property tests: C#-first, good shrinking, no F#
   runtime. The architecture tests use reflection and a source scan instead of a library.
9. **Aspire without the CLI bundle.** DCP and the dashboard come from NuGet (`ASPIRE010`
   suppressed), so `dotnet run --project src/NewDay.AppHost` and CI need no extra install.
