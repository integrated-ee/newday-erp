# Demo data generator, D1 part 1: which scenarios these tests prove

Written by the test author from `docs/specs/demo-data.md` (approved) and ADR 0035, before any implementation (#406,
D1 part 1: the engine with the `memory` target, the small run, the speed measurement of section 6). The public surface
the tests build against is in `SIGNATURES.md`.

"The small run" is the spec's (section 9) on `memory`. Most tests read one shared small run (`SmallRunFixture`,
collection `small run`), generated once and followed by `verify`; the tests that need their own run (determinism,
resume, failure) start fresh `MemoryTarget`s. The system date is injected (`DemoRunSettings.SystemClock`, fixed at
10 Dec 2026) so the runs do not depend on the machine's date.

## Covered in part 1

| DD | Test (file) | What it proves |
| --- | --- | --- |
| DD8 | `ActorTests` | Every command the engine sends has the actor of 1.4; every audit record carries its plan's actor, the agent on behalf of the accountant; ≥ 75 % agent records; `journal.*`, `vat.*`, `period.*`, `bank-account.create`, VAT treatment acceptances by persons |
| DD10 | `DeterminismTests` | Two fresh kernels: equal plan, ledger and state fingerprints, equal plan ids, equal report JSON apart from `timings` |
| DD11 (memory) | `DeterminismTests` | `--parallel 1` in the engine's order against `--parallel 8` with every wave shuffled (seeded) and with every wave reversed (`DemoRunSettings.PermuteWave`): equal plan, ledger and state fingerprints and drawn numbers, no `demo.lane-overlap`; at least one wave of two or more plans was really reordered |
| DD12 | `DeterminismTests` | Seed 407 and another name: all three fingerprints differ, customer names differ, every small-scale quota still holds |
| DD13 | `TodayMidMonthTests` | Today Tue 17 Nov: Start 1 Aug; last time entry 17 Nov; nothing dated after Today; no time on weekends or 20 Aug (a holiday); last statement 16 Nov; week of 16 Nov not approved, week of 9 Nov approved |
| DD16 | `DemoIdsTests`, `DemoRandomTests` | UUID v5 of the pinned name (checked against an independent RFC 9562 implementation), RFC variant, never v8, changes with every input; the five `DemoRandom` sequences equal vectors computed by an independent script, plus rejection sampling (a plain modulo gives other values), `NextInt(1)` still draws, stream independence, argument checks |
| DD17 | `CheckSimulateTests` | First month with `--check-simulate`: every executed plan was simulated first, with equal events, entries, numbers and errors per step, and the simulation wrote nothing; a simulation that differs stops the run before that plan executes |
| DD18 (memory) | `TodayTests` | Today one day after the system date: `demo.today-in-future` (field `--today`), nothing sent; Today equal to the system date passes; no `--today` uses the system date |
| DD19 | `CommandLineTests` | Line feed (and other control characters), 101 characters: `demo.invalid-option` (field `--company-name`, rule `plain-text`); also when the options are built in code, and nothing is sent |
| DD20 | `ResumeTests` | A committed run run again: same plan ids, every one `Duplicate`, no event, entry, audit record or record version appended, report complete with the same fingerprints |
| DD21 (part) | `ResumeTests` | Same name with `--today 2026-11-30`, with seed 407, and a company of that name made by hand: `demo.options-changed` naming `today` / `seed` (old and new value) / `manifest` (old "none"); nothing sent |
| DD22 | `ResumeTests` | Cancelled after 40 plans: exactly 40 committed, report names each lane's last committed plan; the same command resumes (first 40 duplicates, none after) and ends with DD10's fingerprints |
| DD23 | `ResumeTests` | A plan of a people lane refused (fault injected through the interceptor): `demo.command-refused` (args `lane`, `planKey`, the kernel's error), the plan wrote nothing, nothing of a later stage or day was sent; the next run completes with DD10's fingerprints |
| DD26 | `DemoClockTests` | `DemoClock` with no value throws `InvalidOperationException`; scopes nest and end; the instant belongs to its async flow |
| DD30 | `InvariantTests` | V1 passes; every entry balances, trial balance zero per month, every entry audited |
| DD31, DD32 | `InvariantTests` | V2 and V3 pass (verify's own check; see "Not independently checked" below) |
| DD33 | `InvariantTests`, `VerifyTests` | V4 passes; `KMD` and `VD` filed for Sep and Oct only, channel `manual`, filed on 20 Oct and 20 Nov; one `KMD` amendment for Sep covering the late invoice; `VD` filed for exactly the months with EU sales (FI, LV, SE VAT numbers) whose returns are due; V4 fails when an input-VAT purchase invoice is posted into October after its `KMD` was filed and never amended |
| DD34 (memory) | `InvariantTests` | V5 passes; replaying the log rebuilds identical state (`ReplayAssert`) |
| DD35 | `InvariantTests` | V6 passes; statements chain opening = previous closing; open bank lines = the report's `Recent` ∪ `Unidentified`; `Recent` are of the last two statement days; bank G/L = last closing balance less open lines |
| DD36 | `InvariantTests` | V7 passes; Jan–Oct 2026 closed, Nov–Dec open; Sep reopened once on 26 Oct and closed again that day with the stated reason; every Sep entry committed after the first close committed between reopen and close; late invoice dated 30 Sep, payroll reversal and corrected payroll in Sep; four or more outgoing lines on 10 Nov |
| DD37 | `InvariantTests` | V8 passes; each close posted WIP as of the month end for every project with time in the month, earlier the same day; no `period.close` refused; simulating `project.post-wip` as of 31 Oct gives no entry |
| DD38 | `InvariantTests`, `ActorTests` | V9 passes; every audit record has a reason and one `demo` source; every audit record of the company comes from an engine plan |
| DD40 (small) | `StoryAndVolumeTests`, `Kit/SmallScale.cs` | The small table: 6 / 15 / 10, time entries 500–900 (1–3 a person a working day, 8–10 h), opportunities, quotes, sales invoices (T&M, milestone, retainer per full month), 1 credit memo, purchase invoices (USD and EUR per month), statements, payroll, `DEPR`, VAT returns, closed months |
| DD41 (small) | `StoryAndVolumeTests` | Result −10 % to +20 % of revenue, at most one loss month, personnel 55–80 % of costs, an overdue receivable |
| DD42 (small) | `StoryAndVolumeTests` | The credit memo story in full (D of 31 Oct sent 2 Nov; credit memo of 16 Nov equal to D, applied; disputed entries reversed; re-invoice of the rest at D's net less their value); overdue, partly paid, pipeline; USD rates every Monday and month end, revaluations, realized differences |
| DD43, DD44 (small) | `StoryAndVolumeTests` | `verify`'s `key-figures` and `smoke` checks pass; the run sent every kind of command the smoke lists show |
| DD50, DD51 (small) | `FakeDataTests` | On the small run's plan log: names from the lists, `@example.com`, `+999 0000 NNNN`, no personal code; registry codes `199…` with check + 1, `EE199…` VAT with check + 1, FI/SE with wrong check digits, LV format, IBANs `EE..99…` with valid mod-97; unique per party |
| DD61 | `SpeedTests` (`SmallRunBudgetTests`) | The small run on memory under 60 s: `[Trait("Category", "Performance")]`, skipped unless `NEWDAY_PERFORMANCE=1`; prints the timings. The correctness run prints the shared run's timings and checks the report's timing section (per lane and stage, throughput, slowest 10 plans), failing only at 10× the budget |

Also covered after the review of D1 part 1 (#406 rulings): `verify` passes, V3 included, with Today on a month's last
day (31 Oct and 30 Sep 2026, `VerifyTests`); `--scale standard`, a non-empty `--modules` and `verify --target memory` are
refused (`CommandLineTests`); the tool's `newday-demo.deps.json` names no `Testcontainers*`, `Docker.DotNet*`, `SSH.NET` or
`SharpZipLib` package (`ArchitectureTests`). The rule that random stream names have the form `{module}/{name}` is not
tested: `DemoRandom.For` is static and no run exposes the streams it opens, so it is not observable without a new seam.

Also covered (spec rules without a DD number): the demo clock's instants per stage and day (2.3, `DemoClockRunTests`);
`committed_at` never decreases along commit order; the first plan is `company.create` alone with the manifest (2.6);
the access step and the four-eyes vendor bank accounts (1.4); provenance (1.6); `verify` fails on an unfinished run and
on a record without a `demo` source (so a `verify` that always passes is caught); no posting into a closed month; numbers
gapless and unique per series; the lane rule checked independently from the plans' results; at most 250 steps a plan;
every id a version 5 demo id; nothing in `src/` references the tool (1.1).

### Not independently checked

V2, V3 and the smoke list read the HTTP routes (aged reports, open items, the tax returns
module); the tests assert `verify`'s check for them and prove separately that `verify` can fail (V4, including its
equality half, V7, V9). The tests
check what the kernel's log shows directly.

## Covered in part 2

Written by the test author for D1 part 2 (#406): `local` and `api`, the guard, the product changes, the module plug-in
API and the standard run. The proposed public surface is at the end of `SIGNATURES.md`. Tests on PostgreSQL use
Testcontainers (PostgreSQL 17, `DemoPostgres`, one database per test or fixture) and skip with
`NEWDAY_SKIP_POSTGRES_TESTS=1`. "A dev database" is one the shipped server (`ServerApp`, Testing, fixed rates) seeded and
then stopped (`Kit/LocalDatabase.cs`). The api tests run the shipped modules on a TestServer (`Kit/ApiHost.cs`) and
sign in over the real token service with the host tests' OAuth helpers (linked from `NewDay.Host.Tests`).

| DD | Test (file) | What it proves |
| --- | --- | --- |
| DD1 | `LocalGuardTests` | Four non-loopback strings (one host, a multi-host string with one remote host, an IP, `Server=`): `demo.target-not-local` (field `--connection-string`), no send, refused within 10 s (no connection tried); `localhost`, `127.0.0.1,localhost`, `::1` and a Unix socket pass the host check; the command line exits non-zero |
| DD2 | `LocalGuardTests` | Tenants `dev` and `acme`: `demo.production-refused` rule `dev-tenant-only`, arg `tenants` = `acme, dev`; `DOTNET_ENVIRONMENT=Production`, `ASPNETCORE_ENVIRONMENT=production`, `PRODUCTION`: rule `environment`; no send, no event row added |
| DD3 | `ApiTargetTests` | The host's shared allowance false: `demo.production-refused` rule `server-refuses`, the only requests `GET /system/modules`; an answer without the field (a proxy removes it): the same, no POST; the plain Testing host passes |
| DD4 | `ApiTargetTests` | `erp`, `latest`, `contest`, `devops-prod`, `staging-prod` (and `prod-test`, `testing`): `demo.target-not-test` (field `--url`) with zero requests; `staging-erp`, `erp-dev`, `qa`, `demo-sandbox-preview`, loopback pass the URL rule; `staging-erp.example.com` against a Staging host with `Seed:DemoData=true` passes the guard and commits its first plan |
| DD5 | `NewDay.Host.Tests/Identity/DemoDataHostTests` | Allowance false: `POST /commands/customer.create`, `…/simulate`, `/plans`, `/simulate` with a `demo` source answer 403 `demo.not-allowed` although the token lacks the scope and a second source does not exist (so access and provenance come after); the MCP tool `customer_create` answers with the code; no audit record; without the demo source the request is not refused for it |
| DD6 | `LocalGuardTests`, `ApiTargetTests` | A company with registration number `10000000`: `demo.real-company-present` naming it (id or name, not Demo OÜ), nothing sent; a company in the fake range (`19900010`) passes |
| DD7 | `ApiTargetTests`, `LocalGuardTests` | Agent token without `payment.post`: `demo.not-permitted` (actor the agent, commands incl. `bank-statement.import`, not `customer.create`) before the first plan; accountant's grant on Demo OÜ only and an owner token without `identity.admin`: `company.create` commits, then `demo.not-permitted` naming the accountant, `GET /me/commands` was read, no business command sent. Local: the demo agent's ceiling without `bank-statement.import` gives the same error before the first plan |
| DD9 | `ApiTargetTests` | `NEWDAY_TOKEN` only: complete; every audit record's actor is admin@dev, agent and accountant commands included; `PendingVendorBankAccounts` = the vendors whose change was requested; no confirmation sent; substitutions for accountant and agent in the report |
| DD11 (local half) | `LocalTargetTests` | `--parallel 1` on a second fresh database: the fingerprints of the shared `--parallel 8` local run and of memory; no `demo.lane-overlap` |
| DD14 | `LocalTargetTests` | Local (parallel 8) and memory (parallel 4): equal plan, ledger and state fingerprints, the same number of plans and the same plan ids (sorted: on PostgreSQL lanes complete in another order), plans committed and steps |
| DD15 + DD24 | `ApiFaithfulnessTests` | One api run through a proxy that drops the connection after the 30th committed plan and answers a later plan 503 without forwarding: the first is retried and comes back `Duplicate` (its commands audited once), the second is forwarded once and commits; then plan and ledger fingerprints equal local's (and the ledger memory's), no state fingerprint, the same plan ids, and per plan the same outcome (committed, numbers drawn per command) |
| DD18 (local, api) | `LocalGuardTests`, `ApiTargetTests` | `demo.today-in-future` (field `--today`); no send, no event row, no POST |
| DD20 (local) | `LocalTargetTests` | Running again on PostgreSQL: the same plan ids, all duplicates, no event or audit row added, same fingerprints |
| DD21 (`projects-company@2`) | `ModuleTests` | A test scenario version in the catalog: `demo.options-changed` with `scenario…` args holding `projects-company@1` and `@2`, no `seed`/`today` args, nothing sent |
| DD25 | `ApiTargetTests` | The owner sets a policy (agent `purchase.post-invoice` → approval) once the company exists: the run completes; `approval.approve` plans are the owner's, audited as admin@dev; each agent purchase invoice committed once, some with a policy decision |
| DD27 | `ServerClockTests` | `ServerApp.Build(args)` registers `TimeProvider.System`; four plausible configuration keys do not change it; `Program.cs` only calls `ServerApp.RunAsync(args)` and names no `TimeProvider`; a clock passed in code is the app's `TimeProvider` and the `committed_at` of a command |
| DD30–DD33, DD35–DD38, DD79 (standard) | `StandardRunTests` | Every verify check passes; independently: every entry and every month's trial balance sum to zero over 25 months; `KMD` for exactly Dec 2024–Oct 2026, 23 `VD` among them, channel `manual`, one `KMD` amendment for Aug 2026; closed months exactly Jan–Nov 2024 plus Dec 2024–Oct 2026 (34), Aug 2026 reopened once on 26 Oct; every audit record has a reason and one `demo` source; `schedule.pause` of `ecb-rates` in the packs' plan and no schedule run |
| DD30–DD38, DD79 (local small run) | `LocalTargetTests` | Verify on local runs all twelve checks and they pass; every audit row has a reason and one `demo` source of `projects-company@1/` |
| DD34 (local half) | `LocalTargetTests` | V5 passes on local; the state fingerprint is present |
| DD40, DD41 (standard) | `StandardRunTests` | Exact quotas: 42 resources, 2 blocked, 96 customers (60 at Start), 53 vendors (45 at Start), 22 projects and 10 contracts at Start, 25 payroll journals + 1 reversal, 24 `DEPR`, one statement per working day; every range of 3.4. Shape: revenue of the first 12 months 2.4–3.0 M, last ÷ first 1.12–1.30, 2025 and the whole run 3–15 % profit, loss months only July or December, personnel 60–72 % of costs, overdue 15–35 % of open receivables, July 2025 billable hours per person below 0.7 × September 2025 |
| DD42 (standard) | `StandardRunTests` | ≥ 8 overdue (≥ 3 over 60 days, ≥ 1 over 90), none written off; a partly paid invoice; 12–13 credit memos, each cycle reversing entries; one reopen; quotes accepted, declined and expired; a win and a loss in the last month; Recent and Unidentified bank lines; a USD invoice and a revaluation every month |
| DD43, DD44 (standard) | `StandardRunTests` | `key-figures` and `smoke` pass |
| DD50, DD51 (standard) | `StandardRunTests` via `FakeDataChecks` | The part 1 checks, now shared, on the standard run's plan log |
| DD52 | `LocalTargetTests` | No resource or person-contact name (nor a surname of five letters or more, quoted) in any row of the `event` table, except the line `description` of `project.billing-requested`, `sales.invoice-posted` and `sales.credit-memo-posted` events (spec DD52 since 3518e69, credit memos by the orchestrator's ruling: issued invoices and credit memos are kept accounting records; privacy question #508); sealed `pd1:` values exist |
| DD60 | `StandardRunTests` | Under 10 minutes (printed for the PR), no plan above 250 steps, 3,000–4,000 plans, 45,000–58,000 commands |
| DD70 | `ModuleTests`, `Kit/TestModules.cs` | `toy-coffee@1`: one `TOYCOFFEE` value per customer created in setup (exactly the customers the module saw), `M202609`…`M202612`; 5 plans in lane `toy-coffee` with a `demo` source naming it; every other module's plans (key, plan id, actor, reason, sources, canonical commands) identical to the run without it, and the same ledger |
| DD71 | `ModuleTests` | Unknown dependency (`demo.unknown-dependency`, field the module, arg `dependency` `nope@1`), a cycle (`demo.dependency-cycle`), two modules of one code (`projects@2` next to the scenario's `projects@1`; `toy-coffee@1,@2`): `demo.duplicate-module`; nothing sent, kernel untouched |
| DD72 | `ModuleTests` | `journal.post` as the agent (also when the module's own actor table claims it): `demo.actor-not-allowed` (field `journal.post`), the command never sent, no journal by an agent, nothing of a later day sent |
| DD73 | `DemoDataHostTests` | Client and principal (`DemoDataAgentId`, owner accountant@dev, the dev tenant, active, ceiling holds the agent's commands, not `journal.post`) in Testing and Development; none in Staging with `Seed:DemoData=true` or Production; a restart adds no audit record and no second row; with its token (subject `DemoDataAgentId`) `journal.post` is refused `auth.not-permitted` (its scope granted) and `vat.file-return` `auth.missing-scope` (spec 3.8 E16: the token never holds `vat.file`, which accountant@dev cannot hold), while `customer.create` is not |
| DD74 | `LocalTargetTests`, `DemoDataHostTests` (`DemoAgentNameTests`) | Every agent audit row of the local run is `DemoDataAgentId` on behalf of accountant@dev, ≥ 75 %, none the MCP agent; `GET /principals/{id}` names it `newday-demo-data`, kind `agent`, on behalf of accountant@dev |
| DD75 | `LocalTargetTests` | On a database the server seeded, the run completes and Demo OÜ's events, entries and audit rows hash the same before and after |
| DD76 | `DemoDataHostTests` | A tenant-level `company.create` plan with the manifest source: 403 `demo.not-allowed`, no audit, where not allowed; commits where allowed, its audit record in the new company with the source `demo` / `projects-company@1/setup?manifest&seed=1` |
| DD77 | `ModuleTests` (`SignInRequiredTests`) | A test scenario version with a callback-phone plan in October; the engine's clock 20 minutes on: `demo.sign-in-required` (planKey the callback, actor the accountant), that command never sent; with a fresh accountant token the same command completes, earlier plans duplicates, the callback committed once |
| DD78 | `LocalGuardTests` | A running server: `demo.server-running`, arg `leases` naming `e-invoicing.send` (`documents.render` holds a lease only with a Gotenberg URL); no event row; stopped, the same database passes |

Also covered in part 2 (no DD number): section 8's part 2 defaults (`--scale` defaults to standard, `--scale standard`
and `--modules a@1,b@2` parse, the engine starts a standard run and its manifest says `scale=standard&months=24`;
`CommandLineTests`); the first VAT period of 3.1 (KMD and VD at Start's month, owner, the plan right after
`company.create`; `ModuleTests`); `vat.set-first-period` added to the owner's row of the test actor table (spec 1.4);
`DemoData.Allowed` per environment and setting, `demoDataAllowed` in `GET /system/modules`, a Staging host's allowance,
a `demo` source id over 200 characters refused (`DemoDataHostTests`); `GenerateAsync` returns a report rather than
throwing when the local database cannot be reached.

### Review of PR #510

| Finding | Test (file) | What it proves |
| --- | --- | --- |
| M1 | `NewDay.Host.Tests/Identity/DemoDataReviewHostTests` | A duplicated `sources` or `provenance` member (demo first and demo last) on `/commands/customer.create`, its simulate route, `/plans`, `/simulate` and the MCP tool `customer_create` (raw JSON-RPC) is refused 403 `demo.not-allowed` or 400, with a token that may create customers and nothing audited; a command body with a duplicate member is refused 400 and audits nothing; a host that does not allow demo data offers no `demo` kind in its OpenAPI document or its tenant contracts (a host that allows it does) |
| Minor 1 | `DemoDataReviewHostTests` | Every scope of the `newday-demo-data` token is one accountant@dev can hold (the scopes of its `GET /me/commands`); on Staging with `Seed:DemoData=true` the client's authorization request is refused (4xx, no code) while the web client signs in |
| Minor 5 | `ApiReadFailureTests` | `GET /companies` answering 500 or 403, `activity.list` answering 403 on a rerun, and the G/L detail route answering 500: each ends the run `Failed` with a typed `demo.*` error (not an exception, not `demo.options-changed` with manifest none, not a complete run with a ledger fingerprint) |
| Minor 7 | `VerifyReplayTests` | A company stream of a category no module owns (appended to the event table): V5 fails or names it, and `verify` does not throw |
| Minor 8 | `ApiTargetTests` | `http://staging-erp.example.com/` and `http://qa.example.com:8080/`: `demo.target-not-test` (field `--url`) with no request |

### Choices (for the orchestrator's ruling)

1. **Plug-in API** (DD21, DD70–DD72, DD77): `IDemoModule` (code, version, `DependsOn` as `code@version`, lanes, an
   actor map, `Setup`, `PlanDay` per calendar day), `IDemoScenario` (code, version, `code@version` list only; scale
   presets, lane counts and stories stay inside the modules), a `DemoModuleContext` the engine builds (ids, random
   streams, the world's customers, vendors and calendar, and `Plan(...)` to queue a plan), and an immutable
   `DemoCatalog` passed in `DemoRunSettings.Catalog`. `DemoPlan.Module` names the planning module so a per-module
   fingerprint can be computed by the test itself (no report member).
2. **Test scenarios are registered, not shipped.** `projects-company@2` (DD21) and `@3` (DD77) exist only in the test's
   catalog; `--scenario projects-company` resolves against the catalog in use.
3. **Add-on actors.** The table of 1.4 does not list `dimension.*`, so an add-on declares the actor of commands the table
   does not list; it cannot change a listed command's actor (the second DD72 test).
4. **Validation.** Module errors (DD71) are found before the first plan, against the run's catalog; field = the module
   (`code@version`, or the code for a duplicate).
5. **Seams.** `DemoRunSettings.EnvironmentVariables` (the caller's environment: guard and tokens; tests never set
   process variables), `LocalTarget(connectionString, hostArguments)` (the server's configuration, e.g. the erasure
   log directory), `ApiTarget(url, handler)` (TestServer and fault proxy), and the host's `DemoDataAllowance` singleton
   (one shared answer the seed, system read and gateway read; a test replaces it to get a host that refuses). A Staging
   or Production host with signed-in users is impractical in tests, so DD3, DD5 and DD76's "Production test host" is
   the Testing host with the allowance replaced; `DemoData.Allowed` itself is unit-tested per environment.
6. **DD25's threshold.** The policy has no condition (every agent purchase invoice needs approval): the CEL conditions
   in the kernel's tests use scalar payload fields only, and `purchase.post-invoice` has no total field to compare with
   EUR 10,000. The flow tested (stored for approval, approved by the owner, run continues) is the same.
7. **DD15 and DD24 share one api run**: the faults must change nothing, so the faulty run is compared with local.
8. **The demo client signs in like `newday-mcp`** (code + PKCE, loopback redirect, consent by accountant@dev), with no
   resource indicator; DD73's ceiling test and the api tests' agent tokens use that flow.
9. **The engine judges token freshness with `SystemClock`** (DD77); the server's own clock is not moved.
10. **Cost.** Every PostgreSQL test builds its own dev database through the shipped server (about 10–20 s each); the
    shared local small run, the api runs (DD9, DD15/24, DD25, DD77) and DD11's second local run are full small runs.
    They run by default where PostgreSQL tests run; only the standard run (and DD60) is behind `NEWDAY_PERFORMANCE=1`.
    If main CI's budget needs it, the api full runs can move behind the same flag.

### Open spec questions

1. DD7, second case: "the company and the access step commit" but "on api the same step runs only when the owner may
   grant it". With an owner who may not grant, does the access step (`identity.assign-role`) run and fail, get
   skipped, or not exist? The test asserts only that `company.create` committed and no business command was sent.
2. DD73: the spec says `auth.not-permitted` for `journal.post` with the demo client's token. If the client may not
   even be granted the `ledger.post` scope, the refusal is earlier (sign-in or missing scope). The test asks for the
   scopes and expects `auth.not-permitted`.
3. DD3 and DD5 name "a Production test host"; see choice 5.
4. An add-on module that is not in the catalog (`--modules nope@1`): which code? Not tested.
5. DD40 counts `USD` rates as `currency.set-exchange-rate` commands for USD (120–130), and WIP postings as
   `project.post-wip` commands (500–800, *R*'s second posting included).

## Not covered

| DD | Reason |
| --- | --- |
| DD6 on api with Demo OÜ exempt | The api host here has no Demo OÜ (the Server seed is not in the TestServer host); DD75 proves the exemption on local |
| DD18, the server's date over api | The server's clock cannot be moved in the TestServer host without a seam the spec does not give; only the system date is tested |
| DD73 "the second seed run issues no identity command" over every environment | Proven in Testing (no audit record added on restart) only |
| DD60 on a developer laptop as the spec states | `StandardRunTests` runs it on Testcontainers; the PR records the time |
| V2, V3, V6, V8 and the smoke list on the standard run, independently | Asserted through `verify`'s checks, as in part 1 ("Not independently checked") |

# D2: trading-company@1 (#583)

Written by the test author from `docs/specs/demo-data.md` (D2 parts), before any D2 implementation. "The small trading run"
is spec 9's (seed 583, Start 1 Sep 2026); most tests read one shared run (`TradingRunFixture`, collection
`small trading run`), the local ones `LocalTradingRunFixture` (parallel 8). The golden data is in `Kit/Trading.cs`.

| DD | Test (file) | What it proves |
| --- | --- | --- |
| DD80 | `TradingInvariantTests`, `TradingLocalTests`, `TradingStandardRunTests` | V11 passes; 1500 has no unreferenced balance; no item/location value below 0, and 0 where the stock ledger holds nothing; costing reached every item and location's newest movement |
| DD81 | same | V12; 2110 a credit with uninvoiced receipts; every USD receipt line at the latest USD rate on or before its date, value = round(source × rate) |
| DD82 | same | V13; the shipments not invoiced are exactly those of 4 Dec 2026; 1510 positive |
| DD83 | `TradingInvariantTests`, `TradingDeterminismTests` | V14; a rerun of the complete run (the second costing pass) appends nothing and keeps every fingerprint |
| DD84 | `TradingInvariantTests`, `TradingVerifyTests` | V15; replaying `stock.movement-posted` never goes below 0 and no serial is on hand twice; a hand-made issue makes V15 fail |
| DD85 | `TradingDeterminismTests`, `TradingLocalTests` | `--parallel 1` = `--parallel 8` with shuffled waves = the fixture (memory), and on two PostgreSQL databases; no stock plan overlaps any send; costing ids and CA numbers equal |
| DD86 | `TradingActorTests`, `TradingLocalTests` | `cost.adjust` only by `inventory.costing`, never in an engine plan; at every `period.close` everything was costed; V9 |
| DD87 | `TradingApiTests`, `ProjectsCompanyBaselineTests` | api: no costing command sent; a quiescence read and a simulated close after setup and every stock stage; plan and ledger fingerprints = local's. projects-company@2 fingerprints = pinned 23ea3a50 baseline |
| DD88 | `TradingStoryTests`, `TradingSetupTests`, `TradingStandardRunTests` | small and standard columns of 4.9, the order quota per month (20/20/28/5; standard 25 months = 6,229), financial shape (standard) |
| DD89 | `TradingStoryTests` | every story with its dates |
| DD90 | `TradingStoryTests` | smoke check; every movement kind in the stock ledger; A, B and SHOP rows on hand |
| DD91 | `Decision23AgentOrderCommandsTests`, `Decision23LocalAccessTests`, `NewDay.Host.Tests/Identity/Decision23DemoAgentSeedTests` | **Decision 23 (approved 7 Dec 2026).** Seeded ceiling = D1 list + 7 order commands; an earlier seed widened in place; an admin's list kept; stock/item/production refused `auth.missing-scope`; the agent sends the order commands |
| DD92 | `TradingModuleTests` | an add-on in lane `stock` (DTE12) issuing 6 on the 3rd working day (DTE13) where the model holds 5: `demo.insufficient-stock` with its args; the plan never sent |
| DD93 | `TradingApiTests` | no `CostingService`: `demo.costing-timeout` after ≥ 120 s at the first wait after setup; nothing after setup sent |
| DD94 | `TradingSetupTests` | opening receipts dated Start, offset 2900, not `opening`; every small item stocked (DTE5); shared home bins (DTE6); CON lots at Start − 180/−90 days, expiries exactly 90 days apart (DTE4); 1500 and 2900 move by their value; costed by the pass after setup |
| DD95 | `TradingDeterminismTests` | cancelled after the stock stage of Mon 28 Sep: no 14:00 costing that day; the rerun's plans duplicates, the pass commits, fingerprints = baseline |
| DD96 | `TradingInvariantTests`, `TradingLocalTests` | V5 asserted on memory; on local with Today Mon 30 Nov V5 never fails the verification, V11–V15 pass |
| DD97 | `TradingModuleTests`, `TradingScenariosVerbTests` | catalog, default name, manifest naming the scenario and no module (DTE3), `scenarios` output |
| DD98 | `TradingInvariantTests` | no CA line of an average item; FIFO items with a price difference adjusted that month; shipment cost = the layers it took |
| DD99 | `TradingStandardRunTests` | performance run: < 10 min, 4,000–6,500 plans, ≤ 250 steps, ≤ 360 stock plans a day |
| DTE41 (FIFO replay) | `TradingFifoReplayTests` | An independent replay of costing.md's FIFO rules over the kernel's `stock.movement-posted` equals, to the cent, the provisional value of every outbound FIFO line (every shipment) and the actual cost of every `cost.applied` line; every FIFO invoice price difference has a shipment that month, on or before the invoice day, costed off its provisional ((a) at least EUR 0.05, or (b) on that day) |
| DTE26, DTE40 (Today not a working day) | `TradingWeekendTodayTests` | `--today` Sat 5 Dec 2026: `verify` passes with the smoke back order; nothing stocked after Fri 4 Dec; a receipt is open (2110 a credit); a sales line shipped in part on Fri 4 Dec still has a quantity to ship. Ruling of 7 Dec: "Today" in DTE26 and DTE40 is the last working day on or before Today |

The D2 errata DTE1–DTE16 (spec 4.12) are applied: quota + forced order (DTE1), 4th/8th split orders (DTE2), tracked
items and quarter counts by position (DTE7), SHOP returns at SHOP (DTE8), SHOP price rounding (DTE9), no small
financial shape (DTE10), T9 a single line (DTE16); the standard run checks the items without opening stock (DTE5).
DTE39–DTE41 are applied too: the halved line bands in `Trading.Groups` (DTE39); the partial line at Today is checked
through the smoke back order and `TradingWeekendTodayTests` (DTE40); FIFO items bought in EUR only, `CON` from the
Swedish vendor in the small run, the USD story with `DSP`, and a `CA` line in the invoice month of every invoiced FIFO
price difference (DTE41; `TradingStoryTests`, `TradingInvariantTests`).

Also: `TradingSetupTests` (items, bins, prices, people, parties, the stock-stage and costing clock), `TradingActorTests`
(D2 actor rows, stage 2b holds all stock work), the 360-plan guard in `TradingModuleTests`.
