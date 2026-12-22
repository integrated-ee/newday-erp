# ADR 0023: Kernel warnings, and the index that finds duplicate party numbers

Status: accepted for #248 (spec `docs/specs/slice-4/parties.md`, decision 4 and open question 7). Date: 2026-12-01.
Decided by the implementer under the delegation of 5 Nov; Villem reviews afterwards.

**Context.** A customer or vendor whose registration or VAT number another party already has must be saved, and the
person or agent saving it must be told who that other party is (#248). The kernel only knew two outcomes of a
command: accepted (events, records, entries) or refused (typed errors). Advice the command is accepted *with* had no
place, so it would have become either a refusal (wrong: a branch or a re-created customer legitimately shares a
number) or a second read the UI asks separately (wrong: agents would not see it in the result they act on).

**Decision.**

1. **A decision may carry warnings.** `Decision.AndWarn(TypedError)` adds one; `Decision.Warnings` lists them in order.
   Warnings are `TypedError`s (code, message, field, rule, args), so the error catalogue gives them texts in both
   languages (`[Text]`, `[NextStep]`) and the web app and agents read them like errors. A suggestion is allowed but
   not expected. `AndWarn` refuses a null warning, a refused decision and a decision still waiting for numbers (add
   the warning inside the `WithNumber` continuation, where it can name the number drawn); events, records and
   entries added before or after a warning keep it.
   **Amended by `docs/specs/command-warnings.md` (#324):** because warnings are stored, a warning names parties and
   people by kind, id and number only (a person by principal id, a document by its number), never by name or other free
   text; every shipped warning code is listed with its args' kinds in `ShippedWarnings` (NewDay.Kernel.Testing), and
   the property runs and a contract test enforce it.
2. **Warnings never refuse and never change what is saved** (amended by `command-warnings.md`: except that the kernel
   refuses a step whose warning repeats, as whole words, a personal text with a letter that the step seals,
   `personal-data.in-warning`, in simulate as in execute). The plan runner copies the warnings of an accepted
   decision onto its `StepResult.Warnings`; a refused step (by the handler, a validator, a contributor, the period or
   index checks) has none. `ExecutionResult.Warnings` is every step's, in order. Contributors cannot add warnings
   yet (nothing needs it).
3. **Simulate equals execute.** Both run the same decision, so they return the same warnings (design rule 3).
4. **On the wire.** `CommandResult.Warnings` and `StepOutcome.Warnings` (the generated contracts carry them as arrays
   of the error shape), next to `Errors`.
5. **Not stored.** Warnings are advice at decision time. The command log keeps the command, its events, records and
   numbers, not its warnings, so a retry (`Duplicate`) returns the stored result without them, as it does with read
   sets. No schema change, no migration.
   **Superseded by `docs/specs/command-warnings.md` (#324):** the warnings of each committed step are stored on its
   audit record (`audit_record.warnings`, kernel schema migration 13; `[]` when none, NULL for commits before it), and a
   retry returns them; the activity log, record history and explain show them. They are still not events: replay and
   rebuilds never see them.
6. **Duplicate numbers are found through a record projection** (spec decision 4). Master data are records and publish
   no events (ADR 0006 item 4; the customer and vendor scenarios assert a save emits none and saves exactly one record),
   and a list index (ADR 0015) is neither readable by handlers nor part of a read set. So the kernel gains
   `IModuleBuilder.RecordProjection<TRecord, TRow>(category, recordCategory, keys, apply)`: a synchronous projection
   folded from the saved versions of a record category instead of from events. Both kernels fold it wherever a record
   version is stored: the plan overlay (`OverlayStateView.Save`, so a later step of the plan sees it), the in-memory
   commit (`StoreVersion`, also used by `Replay`), the PostgreSQL commit (`Project`, from the committed state before),
   `KernelRebuild.Streams` and, for a category registered after data exists, the PostgreSQL first-start fold
   (`KernelRebuild.SyncProjectionRows`, now also given the record change log). The rows are written only by the
   kernel, are locked and validated like any synchronous projection row, and a row's version counts the saves folded
   into it. Sales and purchasing register `sales.customer-number-index` and `purchasing.vendor-number-index`, rows
   `{company}:{registration|vat}:{sha256}` (the lowercase hex SHA-256 of the comparison key, so no number appears in a
   stream key, lock or audit read; numbers are capped at 50 characters before they get there), listing the parties
   that have the key now, ordered by their own numbers. A
   create, or an update that changes a number, reads the rows of its keys (a recorded read) and then the listed
   parties' current states, and warns for each other party that still has the key, by its number and id only (never its name: the caller may
   not read it), the first ten in number order
   (`PartyNumberIndex.MaxHolders`: a number thousands of parties share, as in the 6000-customer list test, must not
   make every save read and name them all). Two saves of one number at the same time change a common row, so the
   later one is decided again and warns about the first (P35). On an existing database the first start folds the
   category from the change log, so parties stored before count at once (better than spec open question 1 required).
   A rebuild and the first-start fold apply the record versions in commit order (`record_version.id`; the in-memory
   change log), as the commits did, so a projection whose rows depend on order rebuilds identically (P57, P58).
7. **Rolling deploys.** A record projection is folded by the kernel version that saves the record. While an old server
   (without the projection) and a new one run side by side, saves through the old one do not fold into the rows, and the
   new one does not refold them, since the category is already recorded as built. The same holds for event-keyed
   synchronous projections and list indexes (ADR 0015 item 4). So the two must not run side by side. Since #826 the
   live release sees to it: after the migration `infra/live/release.sh` asks the new image with
   `NewDay.Server check-new-projections`, which answers with what its first start would build
   (`PostgresKernel.PendingProjectionBuildsAsync`). Nothing: the old server answers until the new one is ready.
   Something: the old server stops before the new one starts. No clear answer: the release ends with nothing stopped or
   rolled. Once the new server answers, the release asks again and nothing may be left to build, because an old server
   that starts after it forgets what it does not know (ADR 0015 item 4). Then no old server may run any more, also after
   a release that built nothing. Where an old server did save beside a new one,
   run `NewDay.Server rebuild-projections`
   (`RebuildProjectionsAsync`) after the last old server has stopped; it refuses to forget what its own version does not
   know, so an older image started by mistake does no harm. The question does not see a projection that a
   version removes, going back to an older version, or the dev release (#877).

**Consequences.** Any module can now return advice with an accepted command, typed and translated like its errors.
The first users are the duplicate party numbers; others (a credit limit nearly reached, an unusual amount) can follow
without kernel changes. A party save whose numbers changed now also writes one or two index rows in the same commit. The web app does not yet show warnings in the form after save (follow-up); agents receive them in the
result today.

**Tests.** `tests/NewDay.Kernel.Tests/DecisionWarningTests.cs` (the mechanism, on the toy module), the parties
scenarios P26–P35 and their property tests in the sales and purchasing test projects, `PartyDetailsPostgresTests`
(P35 on PostgreSQL), `PartyDetailsContractTests` (P48: `warnings` on the result and each step).
