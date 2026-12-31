# Kernel.Testing (`src/NewDay.Kernel.Testing`)

> The test kit every module's tests use: a complete in-memory kernel, the given/when/then `Scenario` DSL that
> simulates and executes every plan, property-test helpers on CsCheck that check the ledger, audit and replay
> invariants over random command sequences, read-cost probes, and a PostgreSQL 17 Testcontainers fixture. It is
> test-framework neutral (assertions throw `ScenarioFailedException`). It ships in no product: only projects under
> `tests/` reference it. Depends on [Kernel](Kernel.md) (with `InternalsVisibleTo`), CsCheck (Apache-2.0), Npgsql and
> Testcontainers.PostgreSql (MIT).

**Specs:** [paged-read-models](../../specs/paged-read-models.md) (L10, L20, L24), [balance-projection](../../specs/balance-projection.md)
(BP13–BP24), [explain-palette-et](../../specs/explain-palette-et.md) decision 7 (next steps),
[provenance-and-activity-log](../../specs/provenance-and-activity-log.md) (test reason).
**ADRs:** [0001 solution foundation](../../adr/0001-solution-foundation.md), [0016](../../adr/0016-ui-texts-as-code-attributes.md).
**Reference:** none (no contracts).

## Concepts

- **`InMemoryKernel`**: the whole kernel in memory. It runs the same `PlanRunner` as `PostgresKernel`, so a module that
  passes here differs from production only in storage and concurrency. Commands run one at a time under a lock.
- **`Scenario`**: given events or commands, when a plan runs, then events, journal lines, numbers, state or a refusal.
- **`TestContexts`**: fixed tenant `…00a1`, company `…00c1`, person `test-user` with reason `"test"`; `AgentForUser`,
  `WithoutReason`, `SignedIn(at)` for step-up commands.
- **`KernelProperties`**: random sequences of plans with the kernel invariants checked after each one. With
  `warnings:` (a `WarningRule` table, #324) every simulated and executed result's warnings must be listed with an arg
  of each listed kind (`ShippedWarnings.Violation`) and have their texts in every language
  (`WarningAssert.EveryWarningIsListedWithItsTexts`). With `context:` (a function of the kernel, asked before each plan)
  the plans run as that caller. Without it they run as `TestContexts.Default`, whose sign-in time is not known, and a
  command declared `[RequiresSignedInPerson]` or `[RequiresRecentSignIn]` fails the property: it would always be refused
  and never checked. Such a property passes `kernel => TestContexts.SignedIn(kernel.UtcNow)` (#859).
- **`ShippedWarnings`** (#324): the table of every warning code the shipped modules emit with each arg's
  `WarningArgKind` (spec command-warnings section 8): warnings name parties by kind, id and number only, never by name.
  Planning P3 adds `planning.proposal-skipped` (`id` a code, `reason` `no-vendor` or `depends-on-skipped`). Contracts §9
  (#304) adds `contract.period-not-billed` (`contract` a code, `periodStart` a date, `error` a code); the sales
  assistant (#582, SA50) adds `follow-up.muted-ignored` (`count`, an amount: how many signals feedback muted). E-invoice
  channels (#84) add `e-invoice.buyer-country-missing` (no args: the document says who the customer is). Costing (#943) adds
  `cost.late-cost-first` (`item` and `location` codes, `version` a number). The second person (#1107) adds `policy.second-person-off` and
  `vendor.callback-phone-same-person` (no args).
- **`WarningFixtureModule`** (`warnfx`, #324): a self-contained module for warning tests: accounts
  `warn-account/{no}`, `warnfx.open-account` and `warnfx.deposit` (warns above 1 000 and 10 000, may draw a receipt of
  series `WR` and ask a sync-reactor follow-up with a derived id), shared by the kernel, PostgreSQL and host tests.
- **`PostgresFixture`**: a throwaway `postgres:17` server shared by every fixture of a test process (one container
  per test assembly), or one of its own (`OwnServer`); one database per test.

## Streams and state

`InMemoryKernel` keeps everything a PostgreSQL database would: streams with state and version, the event log, the
journal, number series per company (or a test-setup series shared by every company when `company` is null), the
record versions, synchronous projection rows, list index entries, asynchronous read model rows (folded right after
each commit, so a test reads them at once), the balance projection and per-account cost-object balances (#538, kept in `AddToBalances` and copied by `Replay()`), committed plans and commands with their
fingerprints, where each committed plan sits in the event log (the first and last position of each step's events and, for a plan without
events, the last position before it, recorded as it commits and copied by `Replay()`; `FindPlanLogPositionsAsync`,
#270; exact, since plans commit one at a time, so `StreamsBefore` stays null), audit records, and personal-data references. Personal-data keys and the erasure log are in memory too
(`InMemoryPersonalDataKeyStore`, `InMemoryPersonalDataErasureLog`; share one log between kernels to model a restore).
The kernel keeps texts as written and hides them on read; its personal-data export lists a provenance text of several
people (an approval's reason and labels) by the PostgreSQL kernel's rule (spec
[provenance-shared-key](../../specs/provenance-shared-key.md) decisions 10 and 11, #811): for each exported person of
its list when nobody in it is erased, a restricted person's only with restricted data and when that person is exported
too, marked restricted when any of its people is.

Test-only setters: `Seed(stream, events)` appends events without a command, `SeedRecord(record, state)` seeds a versioned record state (for migration tests, #552), `DefineNumberSeries(definition,
lastSequence, company)` defines a series directly. Inspectors: `State<T>(stream)`, `Streams()` (in stream order, `KernelRebuild.InStreamOrder`), `NumberSeries()`,
`Log`, `Journal`, `Audit`, `RecordVersions`, `ReadLatestRecordVersionAsync`, `Replay()` (a new kernel folded from this one's log, with records,
journal, audit and committed plans copied), `RebuildReadModel(name)`, `Explainer()` (an `ExplainService` over it). `CountingKernelHistory` delegates `ReadLatestRecordVersionAsync` and `FindPlanLogPositionsAsync` alongside the other history reads.

The kernel records the tenant whose command first wrote each stream (`Replay()` keeps the record), and
`ListStatesAsync` lists only the streams of the tenant asked for, as the PostgreSQL kernel's tenant-scoped read does. A
seeded stream (`Seed`) has no tenant and is listed for every tenant (#505, the pack update runner's tenant test). Other reads are not
partitioned by tenant.

So one kernel holds one tenant's data, as one PostgreSQL database does: streams and records are kept by category and
key alone, and a command of a second tenant that names a key the first tenant wrote loads and saves that same stream
(a handler's `Load`, `GetStateAsync` and `LoadVersion` do not look at the tenant). A test must not take two tenants in
one kernel as proof that they are kept apart; what keeps tenants apart is one tenant in a database, which the host's
tenancy guard holds (#449), and a test that needs it gives each tenant its own kernel or goes through the host. A filter
on handler reads alone was tried for the company archive (#699) and taken back: it hid the stream from the second
tenant's read while the save still met the first tenant's version.

Differences from production, on purpose: no concurrency, so phase-2 conflicts cannot happen, but every committed read
set is validated against the unchanged state it was decided on, and a read set the PostgreSQL kernel could not
validate fails the test (`InMemoryKernel.Run`). `IAsyncReactor`s are not run; test them directly. A step an approval
runs whose id an earlier plan committed is refused `kernel.command-id-reused`, as on PostgreSQL (#562 decision 5);
any other follow-up that reuses a committed id still throws.

## Commands

None of its own. It runs any catalog's commands, the kernel built-ins included.

## Events

None.

## Read side

A person's data export lists the reasons and source labels of commands as the PostgreSQL kernel does, for the people that kernel
would seal them for (#815).

`InMemoryKernel` implements every read interface the kernel does: `IKernelHistory`, `IStateStore`, `IReadModelStore`,
`ICommittedReads`, `IPersonalDataExport`, `IPersonalDataMaintenance` (and `IPlanLimits`, at
`CommandPlan.DefaultMaxSteps` and `MaxPlanFootprint`, `CommandPlan.DefaultMaxPlanFootprint` unless set with the
`MaxPlanFootprint` init property, #318), so read endpoints, explain and history can be
tested without a database. `FindSubjectsAsync` asks the modules through the kernel's own `PersonalDataSubjectFactsReader`,
so it is refused as on PostgreSQL when one cannot answer (#969). Two wrappers count what reads take:

- `CountingStateStore` and `PagedReadProbe.AllAsync`: page through a list query or lookup and fail when a page reads
  more than about one state per row (O(page)), e.g. `tests/NewDay.Modules.Purchasing.Tests/PagedPurchaseListTests.cs`.
  Its read scope sets `ReadScope.Committed` to the kernel, as the read endpoints do, so a query that asks a provider
  slot reads committed state behind the counting store.
- `CountingKernelHistory`: counts entries, audit records, events, record versions and balance rows a balance read
  takes, for the bounds of the balance projection spec.

A third wrapper is for background workers. `WorkerSteps` (#906) writes down, in order, what a worker does: that it reads, each
question whether it still has its lease, each command, and what a test notes for a call to somebody outside. It can lose the
lease at a given question, and then its token is cancelled as a server's is. Used by the step tests of the workers
(`CostingStepTests`, `ProductionCostingStepTests`, `RenderStepTests`, `EmailStepTests`, `HandOnStepTests`, `FilingStepTests`).

## Extension points

None.

## Workers and integrations

`PostgresFixture` gives each test its own database (`CreateDatabaseAsync`, idle connections pruned after 2 s) on a
Testcontainers PostgreSQL 17 server (#462):

- **Shared server (default).** The first fixture of a test process starts one server (`max_connections` 1000,
  `SharedMaxConnections`); every other fixture of the process uses it, and disposing a fixture leaves it running. It is
  removed at process exit (a best-effort handler, and Testcontainers' Ryuk once the process is gone). So a test
  assembly starts one container, not one per class; tests still never share a database. A failed start is given to
  the fixtures of the next 30 s, then the next fixture tries again.
- **Databases dropped on dispose (#782).** A fixture records the databases `CreateDatabaseAsync` made (only those it
  created: a name that is taken, such as another fixture's database or `postgres`, fails to create and is not
  recorded), and disposing it on the shared server (the end of its class or collection) drops them with
  `DROP DATABASE … WITH (FORCE)`, which ends the connections still open to them (a finished test's pool); other
  fixtures' databases stay. With each it drops the personal-data key database that a kernel or host on it creates on
  the same server on first use, `{database}_keys`, named by the kernel's own rule
  (`PostgresPersonalDataKeyStore.DefaultConnectionString`). `DropDatabasesAsync` does it on demand. It tries every
  database: one that cannot be dropped does not stop the others, and when its failure broke the connection the next
  database gets a new one (a drop may take up to 120 s, as it waits for a checkpoint); only when no connection to the
  server can be opened are the databases left named instead of tried. It throws the failures together. Dispose does not
  throw them: a database left behind is a hiccup of the test machinery, not a failure of the class that used it, so it
  reports them through `ReportDropFailure` (standard error by default; a derived fixture can send them elsewhere) and
  the run goes on. Each drop costs a checkpoint, about 5 ms on an idle test server (`fsync`, `full_page_writes` and
  `synchronous_commit` are off), some 10–15 s over a full test run. So the server holds the databases of the fixtures
  in use, not one per finished test; databases a test makes itself (the `TEMPLATE` copies of
  `PersonalDataReviewPostgresTests`) are not the fixture's and stay until the process ends.
  `NewDay.Kernel.Postgres.Tests` declares `PostgresServer` as a class fixture on its `PostgreSQL` collection
  (`IClassFixture` on the collection definition), so each of its classes, still run one at a time, drops its databases
  when it ends (`PostgresCollectionTests`). A fixture that hands its database to something else (a host, a demo target)
  disposes that first, as the demo-data and identity fixtures do. An own server takes its databases with it.
- **Own server.** A fixture that overrides `OwnServer` (true) starts and removes a server of its own, e.g.
  `OwnPostgresServer` in `NewDay.Kernel.Postgres.Tests` for the personal-data tests that read the server log.
  `ConfigureOwnServer` changes that server before it starts, e.g. `-c autovacuum=off` for `PostgresSharedMemoryTests`.
  `ServerLogAsync` returns that log (PD8, PD32: no personal data reached it) and refuses on the shared server, whose
  log holds every other test's statements.
- **Port on 127.0.0.1 only.** `StartServerAsync(configure)` publishes the container's port on `127.0.0.1`
  (`HostAddress`), not on every address as Testcontainers does by default. Published on every address, Docker Desktop
  on macOS gave containers host ports that a process on the Mac already listened on at 127.0.0.1 (another test's HTTP
  listener, another tool), and Npgsql connecting to 127.0.0.1 reached that process ("Received unknown response H for
  SSLRequest", or a connect timeout). On 127.0.0.1 itself the operating system refuses the collision both ways:
  Docker picks another port, and no later listener can bind the container's. `StartServerAsync` also probes the port
  (`ProbeAsync`: `SELECT 1`, 5 s timeout, three tries) and replaces a container that fails it, up to three times; when
  `CreateDatabaseAsync` cannot connect, it probes again and names #462 if something else answers. Fixtures with their
  own server settings (the `pg_stat_statements` servers of the read-cost tests) start through `StartServerAsync` and
  honour `NEWDAY_SKIP_POSTGRES_TESTS` (`SkipRequested`, `Unavailable()`) too. The Docker daemon must be local, as
  everywhere in this project.
- **A start has a limit (#980).** A container that is not ready within 5 minutes (`StartLimit`, a first pull of the
  image included) is removed, for which there are 30 seconds more, and the start fails with a `TimeoutException` that
  says so; no other container is tried.
  Every fixture of the process waits for the shared server before its first test begins, so a start without an end
  would keep the whole run silent, with no running test to name.
- **1 GB of shared memory.** Every container `StartServerAsync` starts has a 1 GB `/dev/shm` (`SharedMemoryBytes`;
  Docker's default is 64 MB), #780. Since PostgreSQL 15 the cumulative statistics live in dynamic shared memory: an
  entry per table and index of every database, in an area that grows by segments of doubling size and never shrinks,
  some 50 kB per test database. When test databases were never dropped, at about 1,200 databases
  (`NewDay.Kernel.Postgres.Tests` at ~1,780 tests) the area held 62 MB and its next 32 MB segment did not fit; new
  connections failed with 53100 "could not resize shared memory segment ... No space left on device". A dropped
  database's entries are reused by the next ones, so since #782, with the key databases dropped too, the area is
  bounded by the databases of the fixtures in use at once; 1 GB stays as headroom (for databases a test makes itself,
  and drops that fail), and tmpfs uses only the pages PostgreSQL writes. `PostgresSharedMemoryTests` checks the size on
  the shared server and on an own one, and, on an own server with autovacuum off, that rounds of databases dropped
  before the next round leave the area no larger while kept ones grow it.

With `NEWDAY_SKIP_POSTGRES_TESTS=1` no container is started and every use throws xUnit's dynamic-skip token, so fast
local CI (`tools/local-ci.sh --fast`) skips the database tests when a change touches no PostgreSQL code.

## How tests are written with it

**Scenario tests** (the spec's given/when/then). `When` builds a fresh `InMemoryKernel`, applies the givens, then
simulates the plan, checks the simulation changed nothing, executes it and fails if the two results differ, so every
scenario also proves the command can be simulated (design rule 3):

```csharp
Scenario.For(new ToyModule())
    .Given(Account("A1"), new AccountOpened("A1", "Alice"))
    .When(new Deposit(Id(), "A1", 100m))
    .ThenEventsIn(Account("A1"), new Deposited("A1", 100m))
    .ThenLines(("1000", 100m), ("2000", -100m))
    .ThenLedgerBalances();
```

Givens: `Given(stream, events)`, `GivenNumberSeries(code, prefix, width, last)`, `GivenExecuted(commands)` (each must
succeed), `GivenExecutedAs(context, commands)`; `As(context)` changes who runs the plan. Assertions: `ThenEvents`,
`ThenEventsIn`, `ThenNoEvents`, `ThenJournal`, `ThenLines` (account, amount; debit positive), `ThenNumbers`,
`ThenRefused(code, field)`, `ThenState`, `ThenLedgerBalances`; `Kernel`, `Simulated` and `Executed` are open for
custom checks. A test's toy module draws numbers from a series it names with `Decision.WithNumber(string, …)` and
`WithNumbers(IReadOnlyList<string>, …)` (`TestDecisions`, C# static extension members; #549): product code draws only
with a `ChosenSeries` from `Numbering.SeriesFor`, and no product project references this kit. Module tests usually wrap a shared start (`Scenario.For(AllModules()).GivenExecuted(NewCompany(),
ApplyPack())`), as in `tests/NewDay.Modules.Purchasing.Tests/PurchaseTestData.cs`. About 130 `Scenario.For` uses
exist in `tests/`.

**Property tests** (the invariants). `KernelProperties.Check(newKernel, commandGen, invariant)` or
`CheckSequences(newKernel, sequencesGen, invariant)` runs random sequences of plans (default 200 iterations, up to 25
plans of up to 3 commands). For each plan: simulate equals execute (every step's command, events, journal entries,
numbers, saved records, errors, warnings and read set), a refused plan changes nothing, one audit record per committed
step (none for simulations, refusals and duplicates), and every refusal that suggests a command has a next step in
every language (`NextStepAssert`). At the end: every journal entry is audited (`AuditAssert`), every entry
balances and the trial balance is zero (`LedgerAssert`), replaying the log rebuilds identical state (`ReplayAssert`),
then the module's own `invariant` (e.g. receivables account = sum of open items). CsCheck shrinks a failure and prints
a seed. Examples: `tests/NewDay.Kernel.Tests/PropertyTests.cs`, `tests/NewDay.Modules.Payments.Tests/RefundPropertyTests.cs`.

**PostgreSQL tests** (parity and concurrency). Derive a fixture, `public sealed class Postgres : PostgresFixture,
IAsyncLifetime;`, use `IClassFixture<Postgres>`, create a database per test and a `PostgresKernel` on it. The common
pattern runs the same fixed-id script on an `InMemoryKernel` and a `PostgresKernel` with one fixed clock and compares
the results, e.g. `tests/NewDay.Modules.Payments.Tests/PaymentsPostgresTests.cs`; the kernel's own
`ParityPropertyTests` does this for random sequences.

## Invariants

The helpers are the invariants' proof for every module: `LedgerAssert.Balanced`, `ReplayAssert.RebuildsIdenticalState`,
`AuditAssert.EveryEntryAudited`, `NextStepAssert.EveryRefusalWithASuggestionHasANextStep`, and simulate-equals-execute
in `Scenario.SimulateThenExecute`. The kit itself is tested in `tests/NewDay.Kernel.Tests` (`ScenarioTests`,
`PropertyTests.The_property_helper_…`: a projection that does not replay, a commit that reads, saves or warns something
else than its simulation, the caller of each plan; `NextStepRuntimeCheckTests`,
`PostgresFixtureTests`, `PostgresFixturePruningTests`).

## Versioned projection rows (#151)

`InMemoryKernel` keeps each folded version of a row of a synchronous projection registered with `keepVersions` in its
version index, as PostgreSQL keeps it in `projection_row_version` (ADR 0036), so `LoadVersion` returns it; a fold of
an existing row to null is kept too, with a null state. A fold from nothing to null creates no row and no version
(`ModuleCatalog.FoldRow`, #627, [kernel-ids-audit](../../specs/kernel-ids-audit.md) section 3a), so `Streams()` holds no
version-0 entry and equals a rebuild.

## Closing entries (#71)

The in-memory kernel keys its balance projection by the closing mark as PostgreSQL does, and its state view
implements `ILedgerBalanceView`: `LedgerBalances` sums the company's (and tenant's) journal, so
`IReadContext.LedgerBalances` and its commit-time re-check behave as on PostgreSQL. `Replay()` takes the mark from
each entry ([year-end close](../../specs/year-end-close.md), ADR 0040).

## The kind of an entry (#277)

The in-memory kernel keeps each committed `JournalEntry` as posted, so `Journal`, command results, simulate and
explain return its `Kind` exactly as the PostgreSQL kernel does ([payments §6](../../specs/slice-2/payments.md),
ADR 0044).

## Known limits and follow-ups

- No concurrency in memory: races are tested only on PostgreSQL.
- Async reactors are not run by `InMemoryKernel`.
- `LedgerAssert.TrialBalance` covers the primary ledger only.

## Company collation (#327)

`InMemoryKernel` writes collated list index entries ([list-usability-2 section 7](../../specs/list-usability-2.md)) with the collation of the stream's company as its own
committed state answers the slot `company.collation` (`ModuleCatalog.Collations(this)`), as the PostgreSQL kernel
does; a replay seeds the log in order, so the company exists before its customers and the pages are the same.

`InMemoryKernel` uses a `CompanyCollationCache`, as the PostgreSQL kernel does. `PagedReadProbe.Scope` sets
`ReadScope.Collation` to the default test company's collation, so in-memory lists read through the probe sort as the
host's reads do.
