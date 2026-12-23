# DemoData (`tools/NewDay.DemoData`)

> A command-line tool (`newday-demo`) that generates a demo company by sending ordinary kernel commands, day by day,
> as the company's owner, accountant and agent would. It never writes rows: every change goes through the kernel's
> command path, so the data obeys every rule the kernel enforces. It is a development and test tool and is not
> shipped in the product. It references `NewDay.Server` (and through it Host, the modules and the EE and EU
> localizations) and `NewDay.Kernel.Testing` (the in-memory kernel used by the `memory` target).

**Specs:** [demo data generator](../../specs/demo-data.md). **ADRs:** [0035 demo data generator](../../adr/0035-demo-data-generator.md).
**Reference:** none of its own; it sends the public commands listed in [the reference](../reference/README.md).

## Concepts

- **Scenario**: the story of one company, a code and version built of modules (`IDemoScenario`). Release 1 has
  `projects-company@1` and `@2` (an Estonian consulting company) and `trading-company@1` (a wholesaler with a shop, D2,
  below) and `manufacturing-company@1` (a furniture maker, D3, below). `projects-company@1` is built of nine built-in modules (`company`, `parties`, `people`, `crm`,
  `projects`, `contracts`, `bank`, `payroll`, `month-end`, all `@1`), planned together by the class `ProjectsCompany`.
  It builds its world (people, customers, vendors, projects, opportunities, USD rates) from the seed, then yields plans
  for the setup and for each day and stage, and is told each plan's result (`Apply`). Scales: `small` (CI) and
  `standard` (the default, 24 months).
- **Plan**: an ordered list of commands sent by one actor (owner, accountant or agent) in one lane, committed as one
  kernel plan. A plan holds at most 250 steps; the engine refuses a bigger one with `demo.plan-too-large` (rule
  `max-250-steps`). A refused plan stops the run with `demo.command-refused`; nothing of that plan is saved.
- **Lane**: plans of one lane run in order. Lanes never touch the same stream, record or number series in one stage;
  a breach stops the run with `demo.lane-overlap`.
- **Stage**: each day runs the stages People, Approvals, Business, Stock, Bank and Close. People, Approvals, Business
  and Bank run parallel lanes; Stock (D2, decision 36) and Close are serial. Setup runs once, serially, the day before
  Start. After setup and after each Stock stage that moved stock comes the costing pass (stage 2c, below).
- **Wave**: in a parallel stage the engine starts the next plan of up to `--parallel` lanes, in lane order, and waits
  for all of them before the next wave. Results are applied to the scenario after the stage, in engine order.
- **DemoClock**: the flow clock. Each plan runs at its own instant of its business day. The kernel reads time through
  `KernelClock`, which returns the flow instant, otherwise the last instant set, otherwise throws; never the wall clock.
- **Random streams**: SplitMix64 streams per seed and name, named `{module}/{name}` (for example `projects/people`,
  `crm/fake`, `banking/bank/2026-10-05`).
- **Manifest**: the options (scenario, seed, today, scale, months) recorded as a `demo` provenance source on
  `company.create`. A later run against the same company with other options stops with `demo.options-changed`; every
  target reads it back the same way (`memory` from its audit, `local` through the activity history, `api` through
  `GET /companies` and `GET /queries/activity.list?command=company.create`).
- **Fingerprints**: the plan hash (every plan's id, actor, provenance and commands), the ledger hash (every journal line
  of the company: posting date, account, amount, currency, dimensions, in a fixed order) and the state hash over the
  streams and records whose key starts with the company id. `memory` and `local` give all three; `api` gives the plan
  and ledger hashes (the ledger read through `GET /reports/gl-detail`) and no state hash.

## Streams and state

The tool owns no streams. `DemoSnapshot` reads what the company's commands wrote, in process: the audit records in
commit order, their events and journal entries, and the record versions they saved. On `memory` it reads the in-memory
kernel's lists; on `local` it pages through the kernel's history (`FindActivityAsync`, `FindEventsAsync`,
`FindEntriesAsync`, `ReadRecordVersionsAsync`). The fingerprints and `verify` work on the snapshot only, so both
targets are judged by the same code.

## Commands

It sends only existing public commands. Simulation is used only with `--check-simulate`: each plan is then simulated
twice and executed, and the three outcomes must agree (`demo.simulation-differs`). Without it a plan is executed
directly.

The `projects-company` scenario covers: company, the first VAT return period (`vat.set-first-period` KMD and VD at
Start's month, never before 2024-01-01, in the plan right after `company.create`), access, packs (with the `ecb-rates`
schedule paused) and periods setup; bank account, payment and project posting setup; the opening journal and recurring
depreciation; resources, hires and (standard) leavers blocked after their last day, laptops bought for every hire and
added to `DEPR` (`journal.update-recurring`), and prices raised 4 % every January (`resource.set-price`); customers and
vendors with VAT-treatment acceptance and four-eyes vendor bank account confirmation, also for the vendors added during
the run; projects and retainer contracts, retainer prices indexed 3 % every January (`contract.index-prices`); the CRM
pipeline (won, lost before and after a quote, expired, open in every stage); time (with vacations and sick leave),
expense entry and approval; T&M, milestone and contract billing; purchase invoices (recurring, software in EUR and USD,
travel, office, subcontractors, laptops); bank statement import and matching (receipts by payer profile, purchase and
tax payments, card lines, unidentified receipts) and write-offs of small remainders a month later
(`settlement.write-off`); payroll as a journal; month-end depreciation, rate revaluation, WIP, KMD and VD and the period
close; the disputed invoice of the second month and (standard) one small credit-memo cycle every second month (credit
memo, applied by the kernel on posting; reversed time; re-invoice); and one reopened month (late invoice, reversed and
corrected payroll, WIP again, KMD amendment, close again).

**Standard world** (`ProjectsCompany.Standard.cs`, `ProjectsCompany.StandardDay.cs`; spec 3.2–3.6). 32 people at
Start (partner 1, project manager 3, senior 8, consultant 12, junior 5, office and finance 3), headcount
`32 + floor(8i/(n−1))`, two consultants leave after months n/3 and 2n/3 and are replaced, so 42 resources. 20 vacation
days a year (ten in a row in July, Christmas week, five spread). Billable entries follow role share × 65 % × the month's
season; a person books on their oldest open project (2 % on the next), so projects are delivered one after another; a
project won is done when its sold hours are booked, a fixed-price one invoices a milestone each time its hours pass a
milestone's share. 60 customers at Start plus one new in even months and two in odd ones (each with a company contact);
45 vendors at Start (15 recurring, 2 office, a laptop shop, 6 travel, 21 subcontractors) plus one every third month. The
pipeline opens round(10 × 1.15^(i/12) × s(next month)) opportunities a month; one in three of the last four months
stays open, stopping in each stage in turn; of the rest 42 % are won (by quota) and become T&M, fixed-price or retainer
work by a 20-step rotation, and 55 % of the lost got a quote first, every fifth of which expired. Subcontractors invoice
round(open projects / 5) times on the month's last working day, together 50 % rising to 70 % over the run of the
month's billable value above 60 % of the team's capacity (price × 168 h × role share × 65 %), at least EUR 300 each.
Expenses are a quota of round(headcount / 2) a month. Poor payers pay 50 % of invoices 40–100 days late, 30 % in two
halves (30 and 90 days late) and leave the rest of the last 180 days unpaid; EU customers' banks keep a fee of
EUR 1–4.99 on 30 % of their payments, written off a month later.

## Events

None of its own.

## Read side

`DemoVerifier` runs after every complete `generate` and on `verify` (spec section 7), on `memory` and `local`, from the
snapshot. Checks:

- **V1** every journal entry balances, the trial balance is zero for every month, every entry has an audit record.
- **V2** open receivables equal the receivables control accounts (key figures: `Open`, `Ledger`, `Difference`).
- **V3** open payables equal the payables control accounts, taken without the entries of `revaluation.*` commands.
- **V4** one KMD per due month from Start, none for other months, channel `manual`, filed on the filing day; VD for
  exactly the due months with EU sales; the KMD amendment of the reopened month; and the equality half: per KMD month,
  the output and input tax the settlement entries moved equal the movements of the tax categories' payable and
  deductible accounts with tax dates in that month (settlement entries excluded).
- **V5** replay rebuilds identical state: on `memory` `ReplayAssert.RebuildsIdenticalState`; on `local` the company's
  streams are rebuilt in a fresh in-memory kernel, fed the company's events one by one in log position (commit) order
  across streams as `memory` replays (#581; stream by stream, a list fed by several streams such as `projects.unbilled`
  came out in recording order instead of approval order), and compared with what the database serves; a
  company stream of a category no module projects, or whose events the company's history does not hold in full
  (versions 1 to n), fails V5 with the count and the first such stream; V5 never throws on it. The comparison takes
  the rebuilt streams in stream order (ordinal order of `{category}/{key}`) a page of 1,000 at a time (#916; it read 8
  at a time, #786): one committed read per page (`PostgresKernel.ReadCommittedAsync`) prefetches the page's rows at once
  (`IReadContext.Prefetch`, at most `IReadContext.MaxPrefetch`, ADR 0047) and opens each as `GetStateAsync` does, with
  the tenant's keys for personal data; unlike `GetStateAsync`, which fetches a stream's keys together, the read looks
  the keys up one at a time and keeps each for the rest of the page. Eight pages are read side by side, then looked at
  in order. It gives the first
  problem in stream order; a stream that cannot be read counts at its place, so it never hides an earlier difference:
  a page whose read throws is compared again one stream at a time. In the #902 trial, reading 1,000 at a time made 76 %
  fewer database calls after the stages. `DemoRunSettings.OnReplayRead` is told the streams of every read V5 makes,
  before it is made (a test seam, #916).
- **V6** statements chain, the bank G/L balance is the last closing balance less the open lines, and open lines are
  only recent or unidentified.
- **V7** the closed months are those of 2.4; the reopened month was reopened once and closed again.
- **V8** every close was preceded by WIP for each project with time in the month; simulating `project.post-wip` again
  as of the last closed month's end gives no entry.
- **V9** every audit record has one of the demo actors (the agent on behalf of the accountant), a reason and one `demo`
  source; the per-command actor table is checked by `ActorTests`. The costing workers' records (`inventory.costing`,
  `manufacturing.costing`) are exempt.
- **V10** `ecb-rates` was paused and no schedule ran; no system actor but the costing workers wrote to the company.
- **key-figures** and **smoke**: every key-figure section is non-zero; every list of the smoke list has a row (by event
  or, for versioned records, by command name). A stock scenario drops the projects company's lists (projects, time,
  expenses, contracts, opportunities, interactions, quotes) and adds D2's: items, locations, stock ledger, transfers,
  issues, counts, bin moves, purchase orders (created and issued), receipts, purchase returns, sales orders (created
  and released), shipments, sales returns and `cost.applied`; `purchase.received-not-invoiced` and
  `sales.shipped-not-invoiced` have rows and `cost.pending` has none. It also reads `stock.on-hand` (stock in an `A-`
  and a `B-` bin), the movement kinds of `stock.ledger` (receipt, shipment, price difference, transfer, bin move,
  issue, count, return in and out), `sales.open-order-lines` (a back order: a line shipped in part, DTE37, kept open at Today by DTE40),
  `lot.trace` of a shipped `CON` lot (a receipt backward, a shipment forward), and runs `BS` at Today and `IS` for the
  year to Today (`ReportService`), which must show inventory (1500), GRNI (2110), SNI (1510) and the cost of goods
  sold (4000) not zero.

For a scenario that moves stock (`trading-company`, later `manufacturing-company`) `verify` adds:

- **V11** inventory (1500) equals the sum of `stock.position`'s value, per item and location equals the account's
  lines with that stock reference, with no unreferenced balance; no position is cost-pending, `cost.pending` is empty,
  and the open `cost.layers` of every FIFO item and location hold its position's value.
- **V12** goods received not invoiced (2110) is minus the value of `purchase.received-not-invoiced`, in total and per
  vendor (the lines' party). **V13** shipped not invoiced (1510) is the value of `sales.shipped-not-invoiced`, in total
  and per customer.
- **V14** simulating `cost.adjust` (no `toVersion`) as `inventory.costing` for every item and location with movements
  is refused `cost.up-to-date`. This simulation is the second costing pass of the spec on every target, a standalone
  `verify` included; `verify` never runs the workers, which would write (DTE38).
- **V15** command by command in log order (each command's lines and events netted first, so a bin move or transfer of
  a serial is never counted twice), no running quantity per item, location, bin and lot drops below 0 and no serial
  is on hand twice; the engine's quantity model equals `stock.on-hand` row for row, serials included. After
  `generate` the model is the engine's live one (`DemoVerifier.VerifyAsync(..., model)`); a standalone `verify`
  rebuilds it from the movements of the commands with a `demo` source. A movement sent outside the engine's plans
  therefore fails V15, naming the item.
- **V5** is an ordinary check on `local` for every scenario (#581, decision 35; DTE11 withdrawn): a finding fails it
  and the run. `DemoCheckResult.Status` is `passed` or `failed` (what the command line prints), and the command line's
  exit code on `local` is 1 when any check fails.

The run report (`--report`) is JSON: status, error, counts, lanes, stage and lane timings, plans and steps per second,
the ten slowest plans, the fingerprints, recent and unidentified bank lines, the token substitutions and vendors left
pending on `api`, and the verification. The stage timings are `Prepare`, the stages of the run, `Costing` when it ran,
then `Snapshot` (reading back what the commands wrote, with the fingerprints) and `Verify` (the checks), so that the
time after the stages has a place to look too (#916, after #902). The standard run tests DD60, DD99 and DD114 print
every stage's time and the machine's load during the run (the 1-minute load average at the start, its mean, highest
and value at the end, with the cores; `tests/NewDay.DemoData.Tests/Kit/MachineLoad.cs`), so that a slow run can be
told from a loaded machine; `tools/main-ci.sh` waits for a quiet machine before them (docs/process.md).

## Extension points

**Add-on modules** (`--modules code@version,...`; spec 4.2). A module implements `IDemoModule`: code, version,
dependencies (`code@version`), the lanes it plans into, the actors of commands the actor table of 1.4 does not list,
`Setup` and `PlanDay`. It plans through its `DemoModuleContext` (ids and random streams under its own code, the
`DemoWorld` of parties created so far and the calendar, and `Plan(...)`, which queues a plan for a stage); the engine
gives the plans their ids, provenance and instants and checks their actors like any other. Modules and scenarios are
registered in a `DemoCatalog` (`DemoCatalog.Default.With(module)`), passed in `DemoRunSettings.Catalog`. Resolution
orders modules by dependency (`demo.dependency-cycle`, `demo.module-unknown`); a module that is not one of the nine
built-in ones runs as an add-on after them.

## Workers and integrations

Targets: every target implements `PrepareAsync` (the production guard and preflight, before the first plan),
`FindManifestSourcesAsync` and `SendAsync` (one plan at its demo-clock instant); `api` also adjusts and skips plans for
substituted tokens (spec 1.4).

`local` (`LocalTarget`) builds the embedded host, `ServerApp.Build(["--environment=Development",
"--ConnectionStrings:newday=…", ...], new KernelClock(clock))`, and never starts it: plans go to the host's
`PostgresKernel` with its record sinks (the identity tables), from `--connection-string` or `NEWDAY_CONNECTION_STRING`.
The embedded host's connections prepare statements automatically (Npgsql `Max Auto Prepare` 200 after 2 uses, #786); this
is the demo tool's own setting, since production is to run behind PgBouncer. A connection string that names
`Max Auto Prepare` itself keeps its value, 0 (off) included.
Before the first plan it refuses, in this order: a host that is not `localhost`, `127.0.0.1`, `::1` or a Unix socket
(`demo.target-not-local`); `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT` equal to `Production`
(`demo.production-refused`); a running server, detected by the server's subscriber leases (advisory locks of another
session in the same database, `demo.server-running`); an identity store holding a tenant other than the dev tenant
(`dev-tenant-only`); a company outside the fake registry-code range other than Demo OÜ (`demo.real-company-present`);
and actors whose seeded permissions lack a command of the actor table (`demo.not-permitted`). An unreachable database
is `demo.target-unavailable`. A rerun with the same options returns every plan as a duplicate.

`api` (`ApiTarget`) sends `POST /plans` to `--url` with a bearer token per actor from `NEWDAY_TOKEN` (owner, required),
`NEWDAY_ACCOUNTANT_TOKEN` and `NEWDAY_AGENT_TOKEN`. It refuses plain http to anything but loopback
(`demo.target-not-test` rule `https-only`) and a URL that is not a loopback or test host (rule `test-environment-only`),
then reads `GET /system/modules` (refused unless `demoDataAllowed` is true, `demo.production-refused` rule
`server-refuses`; Today may not be later than the server's date, taken from its `Date` header with 14 hours' room for
the time zones east of UTC, `demo.today-in-future`) and `GET /api/identity/me` per token. Without the accountant's token the owner acts for the accountant; without the agent's, the accountant (or
owner) does; then the agent's VAT-treatment acceptances are omitted, a vendor's callback is left pending when the same
person would request and call back, and the owner's confirmation is skipped when the owner is that person (the report
lists both). Each token's scopes must cover its commands (`ScopeCatalog.Default`), and after `identity.assign-role` the
actors' `GET /me/commands` must too (`demo.not-permitted`, naming the actor). A plan whose sign-in is older than 15
minutes (its age when the run was prepared, by the wall clock, plus how far `DemoRunSettings.SystemClock` has moved
since) stops with `demo.sign-in-required`. A plan the policy stores for approval is approved by the owner
(`approval.approve`) and sent again. 502, 503, 504 and dropped connections are retried five times with the same plan id
(backoff from 1 s, doubling); a retry of a committed plan comes back as a duplicate. Reads retry the same failures.
Each token may come with its refresh token (`NEWDAY_REFRESH_TOKEN`, `NEWDAY_ACCOUNTANT_REFRESH_TOKEN`,
`NEWDAY_AGENT_REFRESH_TOKEN`; spec 1.4, erratum E17), because an access token lives 10 minutes and a run takes longer.
Every request goes through one sender: a 401 makes it redeem that token's refresh token at `POST /connect/token`
(`grant_type=refresh_token`, `client_id` from `GET /api/identity/me`), keep the new access token and the rotated refresh
token, and send the same request once more. A token standing in for another actor is one `Credential`, refreshed once
for both (callers that raced on the old token use the new one). Without a refresh token, or when it is refused, the 401
stands as before. A refresh keeps the sign-in time, so the recent-sign-in check is unchanged.
A read answered with an error status (the manifest's `GET /companies` and `activity.list`, `GET /me/commands`,
`GET /reports/gl-detail`) stops the run with `demo.target-unavailable` naming the route and status; a run whose plans
all committed but whose ledger cannot be read back is reported failed for that reason.

Testcontainers, which Kernel.Testing references, is kept out of the tool's output by the MSBuild target
`KeepTestcontainersOutOfTheTool` in the project file; a test checks `newday-demo.deps.json`.

## Invariants

- Same options give the same plan, ledger and state fingerprints and the same numbers: DD10, DD20, DD22, and DD11,
  which runs `--parallel 8` with every wave shuffled and reversed (`DemoRunSettings.PermuteWave`) against
  `--parallel 1`. `memory` and `local` give equal fingerprints (DD14); `api` gives the plan and ledger fingerprints of
  `local`, also through dropped connections and 503s (DD15, DD24).
- The tool reads the system date only for the default Today and the future-date check, never for business time (DD26), and replay rebuilds the same state (DD34, V5).
- A plan has at most 250 steps; no plan is half saved.
- The standard run holds the quotas and the financial shape of spec 3.4 (DD40, DD41) and every story of 3.6 (DD42).
- On a stock scenario: inventory equals stock value, GRNI and SNI equal their lists, costing twice changes nothing,
  stock never goes negative and the model equals `stock.on-hand` (V11–V15; DD80–DD84, DD98).
- Tests: `tests/NewDay.DemoData.Tests`; the standard run (`StandardRunTests`) and the speed tests run with
  `NEWDAY_PERFORMANCE=1` and `--filter Category=Performance`. `tools/main-ci.sh` runs the standard run after every full
  CI run on main (about 3 minutes); fast CI does not.

## projects-company@2 (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md) ("Changes to other specs"). The shipped scenario is `projects-company@2` with `people@2` and
`projects@2`; `--scenario projects-company` resolves to it. `projects-company@1` stays registered with `people@1` and
`projects@1` and plans neither change. A built-in block's dependency on another block is met by the version the run
uses (`DemoCatalog.Resolve`).

- `people@2`: the owner creates the six resource roles (PARTNER "Partner", PM "Projektijuht", SENIOR
  "Vanemkonsultant", CONSULTANT "Konsultant", JUNIOR "Nooremkonsultant", OFFICE "Kontor ja finants") before the
  resources; every `resource.create` passes its `roleCode`.
- `projects@2`: on the first billing day with time to invoice, the owner sets `project.set-invoice-line-person` `name`
  on the first of those projects by code (reason "Client asks for names"), in its own plan before the billing run.
- The owner's commands gain `resource-role.create` and `project.set-invoice-line-person`.

## trading-company@1 (#583, D2)

Spec [demo data](../../specs/demo-data.md) section 4 (decisions 23–36). The scenario `trading-company@1` is the module
`trading@1`, planned by the partial class `TradingCompany` (`TradingCompany.cs`: setup, parties, expenses and the plan
dispatch; `.World.cs`: items, vendors, customers, prices, demand; `.Stock.cs`: the stock stage T1–T12; `.Money.cs`:
receipts and payments, the bank stage, the close stage's hires and leavers, and what its month end differs in). Item
descriptions come from `Data/trade-items.txt`. Its default company is `Tähesaju Kontorikaup OÜ`
(`DemoOptions.CompanyName` without `--company-name` follows the scenario).

**Shared building blocks** (`CompanyPlanner`, `CompanyPlanner.Money.cs`). `ProjectsCompany` and `TradingCompany` (and
through `TradingCompany` D3's `ManufacturingCompany`) derive from the abstract `CompanyPlanner`, which holds what both build the same way: the Estonian
calendar and working-day helpers, the USD rates, `Apply` (record versions, then the scenario's `Take`, then the plan's
own follow-up), the company, access, packs, periods and bank setup plans (`CompanyPlans` with a `CompanySetup` of the
differences), the vendor setup, checks and confirmation (`VendorSetupPlans`), `CustomerCommands`, `CreateVendorOf`,
the new-vendor plans, the demo bank statement, the payroll and the month end (`MonthEndPlans`: payroll, depreciation,
rate, revaluation, filing and close, the reopened month). Where the scenarios differ the base asks them (card
purchases, payment terms, e-mail prefix, EU sales, the late invoice of the reopened month, WIP before filing and after
the payroll fix, when to revalue and on which day). The projects company's plans and fingerprints are unchanged by
the extraction (`ProjectsCompanyBaselineTests`).

- **Stock stage** (`DemoStage.Stock`, 2b): one serial lane; each plan is decided after the one before it was applied.
  Plans run at 13:00 + 10 s × index, at most 360 a day. T1 receive, T2 match purchase invoices, T3 returns to vendor
  and their credit memos, T4 sales orders (every tenth order of the quota to `SHOP`, a forced back order on one day),
  T5 release and ship (FEFO picking), T6 invoice yesterday's shipments, T7 customer returns and their credit memos, T8
  weekly transfers to `SHOP`, T9 damaged goods, T10 bin moves (RET emptied), T11 quarterly counts, T12 reorder per
  vendor and issue. The owner sends items, locations and stock documents, the accountant returns and their credits,
  the agent the seven order commands (decision 23; the dev seed change is in [Host](Host.md)).
- **Quantity model** (`StockModel`, 4.6, decision 27): on hand per item, location, bin and lot, with serials, updated
  only from the committed `stock.movement-posted` events of the engine's own plans. Rows are kept per item and
  location, and a row that reaches 0 is dropped, so reading one item never scans the others. Outbound lines are picked
  from it (`InPickOrder`: lots by expiry, then code; serials ordinal; bins ordinal with `RET` last; T9's damaged goods
  too, DTE36), and before a stock plan is sent its outbound lines are checked against it: a line it cannot cover stops
  the run with `demo.insufficient-stock`. The scenario indexes what is open the same way: open sales and purchase
  order lines by item, open orders, uninvoiced receipts and shipments by day. For FIFO items `FifoCostModel` replays the kernel's FIFO costing from the same
  events (a layer per inbound line, takes oldest first rounded to the cent, a purchase return first from its own receipt's
  layer, returns and transfer-ins at the actual cost of the line they follow, price differences on their receipt's
  layer) and the stream's value and quantity, from which it predicts a shipment line's provisional; it leaves out what
  the trading scenario never posts (late-cost rule 2, landed costs, specific and standard items, method changes). The
  price-difference rule asks it whether a `CA` line is certain (DTE41). A stock plan's step results are matched to its commands by the command id the
  engine gives them (`DemoEngine.CommandId`), not by position, as a sync reactor may add steps.
- **Costing pass** (`DemoCostingPass`, 2c, decision 24): on `memory` and `local` the product's own `CostingWorker` and
  `ProductionCostingWorker` are handed the committed events of the stage's commands (read back from the log), then
  whatever their own commands commit, until a round commits nothing; the pass runs at 14:00 of the day (after setup,
  one minute after its last plan). Each round is one `ProductionCostingWorker.BeginPass()` scope, and whatever the
  production worker commits is given to the costing worker's `ForgetCaughtUp(result)`, which forgets the stock streams it
  sent notices to, so the commands and their order are those of workers that read each time (#786). A worker command that
  is refused, or an item that fails, stops the run with `demo.costing-refused`; of several items that fail on one event
  the first is named (#927). On a resumed run
  the stage's results are duplicates: their movements are handed on again (already costed, so nothing commits), their
  period events are not, so a later day's movements are not costed early. Over `api` the generator runs no worker: it
  polls `cost.pending`, `production.wip` and a simulated `period.close` until the server's workers are quiescent, every
  500 ms for at most 120 s, else `demo.costing-timeout`. The simulation must answer 200 or 422 with its steps;
  any other answer is `demo.target-unavailable`, never quiescence. After setup it simulates closing Start's month
  (the month before it is closed by setup). An HttpClient timeout while waiting is `demo.target-unavailable` too. The
  projects company has no pass.
- **Fingerprint**: the lines of `CA-…` entries are summed per posting date, account and party (decision 25), so the
  pass and a server's workers give the same ledger fingerprint however they batch.

Where the scenario departs from the letter of section 4 (forced by the tests' bands or the product): the reorder point
adds one band-maximum line and the order-up-to level is at least twice that, and a vendor's items are topped up
together when one reaches its reorder point; opening `MAIN` stock adds one band-maximum line (US items: reorder point
plus ten days); the `SHOP` transfer target is rounded up to whole packs; exactly every tenth quota order is a `SHOP`
order and the first goes to an EU customer (so a VD is filed); the forced back order falls back to the item with the
least available stock; the USD revaluation dated a month end runs only while a USD invoice or a vendor's USD credit
memo is open whose total at the month-end rate differs from its booked EUR amount (the kernel's own rule;
`revaluation.nothing-to-revalue` otherwise; DTE23), and is sent on the next working day, after that day's bank import
has brought in the payments dated up to the month end (DTE31); US goods invoices state the tax category `OUTSIDE-SCOPE`, as the EE pack maps no foreign-goods treatment;
a FIFO line gets a price difference only when a `CA` line for the item that month is certain: a shipment this month
was, or the item's first shipment today will be (not on T3's day or the last stock day), costed at least EUR 0.05 off its
provisional, on `FifoCostModel`'s replay of the kernel's FIFO costing (DTE41, DD98); `CON` is bought in EUR from the
Latvian vendor (small: the Swedish one), so no FIFO item has an exchange-rate difference; the reopened month's late invoice is planned in the `purchases`
lane; when every receipt's invoice would fall due by the last stock day, the latest one waits, so a receipt is open at Today (4.10, DTE26).
Line quantities use the narrower bands of DTE39 (`CBL`/`OFF` 10–20, `PER`/`STO` 2–8, `CON` 5–15, `DSP` 1–3), which
calibrate the standard run's revenue to 4.9; on the last stock day (Today, or the working day before it), if no sales line would be left
shipped in part, the last pick (of at least 2 units) of one line that would ship in full ships one unit less, so a back order is open at Today for the smoke list (DTE40).
Over `api` the generator waits for quiescence after setup and every stock stage, also one that moved nothing (DD87).
The 360-plans-a-day limit counts the add-ons' stock plans before the stage is sent and the scenario's own as each is
decided (DTE32). Every departure and its reason is in the spec's errata DTE17–DTE41 (4.12).

## manufacturing-company@1 (#583, D3)

Spec [demo data](../../specs/demo-data.md) section 4b (decisions 31–34). The scenario `manufacturing-company@1` adds the
module `manufacturing@1` (which depends on `trading@1`) and is planned by the partial class `ManufacturingCompany`, a
subclass of `TradingCompany` (`ManufacturingCompany.cs`: the world of 4b.3–4b.4 and the setup plans;
`.Plant.cs`: the stock stage). `TradingCompany` is opened for it through virtual hooks (the stock stage, quotas, demand,
vendors, items, people, assets, count scopes, which receipts are returned or price-matched, the product group on sales
invoice lines); `trading-company@1`'s plans are unchanged (DD119's baseline). Its default company is
`Tähesaju Mööblitehas OÜ`.

- **World and setup.** The plant `PLANT` (no bins); 10 products and 3 frames (`standard`, group `PRODUCTS`), 36
  components (28 average, 8 FIFO; 4 paint and glue items lot-tracked with expiry; small 4, 2 and 12) and 20 accessories at
  `MAIN` (small 6). Units are upper case (`M`, `KG`, `PCS`, `BOX`), as `item.create` requires. Four work centers with
  rate versions and a variable overhead rule each; BOM and routing `V1` per made item, certified, frames first; standard
  cost `STD-{yyyy}` set, rolled up and activated; planning parameters and sourcing at `PLANT` (in the standard scale a
  component's sourcing minimum is 15 working days of its demand in whole packs, DME30); opening stock (the scarce
  component of the shortage story gets a single pack). The owner sends every plant, planning, standard-cost and
  production command (`DemoAccess`'s owner manufacturing rows, decision 32).
- **Stock stage** (4b.5): M0 new year (rates +4 %, sourcing +3 %, new standard version rolled up and activated, the
  BOM change's `V1` closed), the BOM change story, M1 close finished orders, T1 receive, T2 invoice receipts, T3
  returns to vendor, M2 the weekly MRP run, M3 release, M4 produce, T4 sales orders, T5 release and ship, T6 invoice,
  T7 customer returns, T9 damaged goods, T10 bin moves, T11 counts, T12 reorder (accessories). Each step is asked for
  its plans only after the previous step's plans committed (a list of lambdas), and every plan key is
  `{day}/stock/{step}`, unique beside trading's.
- **MRP** (M2, 4b.6): the engine reads `planning.proposals` through the target (`PlanningReads`: in process through the
  module's query, over `api` through `GET /queries/planning.proposals`), saves the set `MRP-{yyyy-MM-dd}` with the
  read's basis and accepts it in the same plan; the acceptance's follow-ups create the draft production and purchase
  orders, and the agent issues the purchase orders. A resumed run rebuilds the save from the stored set
  (`GET /records/planning-proposal-set/{setId}` over `api`) instead of reading again (DD120). What is "already planned" comes from the engine's resume
  point (`DemoResumePoint`, DME29): at start a resumed run reads once the newest command it issued itself (the newest
  non-system activity entry: `IKernelHistory` in process, `GET /queries/activity.list` over `api`), and until a
  plan's result holds that command or a plan commits anew the run is replaying (`IPlanningReads.Replaying`); an MRP day
  without a stored set is then skipped unread, because a read would see today's state. `DemoRunSettings.OnPlanningRead` is
  called with `asOf` right before every read on every target (a test seam, DD120); a stored set found instead is not a read. A follow-up purchase order is
  expected on its due date's next working day, or the next working day after the acceptance when that is later.
- **Production** (M3, M4, 4b.7): release reserves what is free (`StockModel` keeps the reservations from the committed
  events, and `Free` = on hand − reserved); consumption of every line once all are covered (usage −2 % to +4 %, whole
  units for `PCS` and `BOX` with *u* lowered while the rounding would be more than 5 % over expected (DME10), a lot line from one lot); time per operation, one operation after another from the
  consumption day, at most 14 h a day; output on the last day; close on the next working day. In the last five working
  days of a month an order's last time line is moved to the month's last working day and its output to the next
  working day, so every month end carries WIP (the WIP story); the orders of the last MRP set before Today finish after
  Today. Stories: two levels, shortage, WIP over a month end, reversal (a doubled line keyed, reversed and posted again),
  abnormal usage, the new year and the BOM change.
- **Calibration** (DME34): products' list prices are standard cost × 1.60–1.75 and routing run hours 0.10–0.25 h per
  unit, narrower than 4b.4's ranges, so the result and the order volume land in 4b.9's bands.
- **Operating overhead** (standard scale, DME31): the plant's rent, utilities and insurance are `trading@1`'s expense
  invoices with the plant's amounts (`ExpenseTerms`, a `TradingCompany` hook), and sales and office staff earn more;
  all of it is period cost on 4100 and payroll, never in standard cost or WIP. The small scale keeps trading's terms.
- **Selling**: accessory orders at `MAIN`, product orders at `PLANT` to Estonian customers only (the EE pack maps no
  EU or non-EU treatment for `PRODUCTS`); the last stock day's orders come a working day early when the day before has
  none, so a shipment is open at Today.
- **Costing pass**: as D2, with `ProductionCostingWorker` too. On a resumed run the duplicates' production-order events
  are skipped when a later command committed a newer version of that order's stream
  (`DemoCostingPass.StaleProductionEventsAsync`): the worker costs an order to its newest version, so handing it the
  old event would cost later postings at an earlier instant and change the state fingerprint.
- **Period-end pass** (#602, spec 2.5; `manufacturing.md` A1, #597): once a round of the costing pass commits nothing,
  `DemoCostingPass.RunAsync` calls `ProductionCostingWorker.SettleEndedPeriodsAsync` with the **stage day** (the day
  before Start after setup), hands what it commits to both workers like any other round, and calls it again after the
  next quiet round until a call commits nothing. A standard order still released at a month end gets that month's
  variances settled by the first costing pass on a later day; an order closed in the stage is settled by the close path
  first (its events come before the pass), so in `@1` the pass finds nothing and the run's fingerprints are those of
  before #602. Its commands carry the worker's derived ids (`VarianceCommandId`), so a resumed run's pass is a duplicate
  or sends nothing (DD122). An attempt `Refused` or `PeriodNotOpen` stops the run with `demo.costing-refused`
  (`worker` `manufacturing.costing`, `subject` the order). The engine hands the stage day and the last working day on
  or before it to every target's `SettleCostingAsync`.
- **`api` quiescence** (DME35, which replaced DME25 in #602): a `production.variance-unsettled` blocker is ignored only
  for an order still released (`production.order-list?status=released`) whose blocker `period` is the month of the
  last working day on or before the stage day: that order is listed until M1 closes it on the next working day, and its
  month has not ended for the run's work. An earlier month counts like any other blocker, since the server's
  period-end pass settles it. The test hosts keep the server's pass off (`ProductionCosting:PeriodEndPassInterval` 0),
  as on the real clock it would also settle Today's month.

**Verification** (`DemoVerifier.Manufacturing.cs`), for a scenario that makes (`DemoAccess.Makes`), besides V11–V15
(V11 checks 1500 against the non-`PRODUCTS` positions and 1530 against the `PRODUCTS` ones):

- **V16** WIP (1520) equals `production.wip`, in total and per order, with no unreferenced balance;
  `production.wip-reconciliation` shows no difference; every closed order has 0 on 1520; every month end before Today
  has WIP.
- **V17** simulating `production.settle-variances` as `manufacturing.costing` for every closed order is refused
  `production.cost-up-to-date`, and (#602) for every order still released at Today with an output, for every month from
  its first output's month that ended before the last working day on or before Today; per order 4050 equals the sum of its `production.variances-settled` and 4070 the sum of
  its `production.cost-applied` abnormal loss (journal lines of every date, as a settlement is dated at its month's end).
- **V18** every saved set is accepted, and its record's created orders are the production and purchase orders the
  log's events created (item, quantity, due date, `sourceRef` naming the set).
- **V19** an order's postings are dated between its release and close and never go backwards; no time or output
  is dated before its last consumption; every reversed posting is a consumption.
- **Smoke** (D3): the manufacturing lists and reads (work centers, BOMs, routings, standard costs, item parameters,
  sourcing, absorption, reservations of an open order, where-used of a frame, an accepted set, released and closed
  orders, consumption, time, output and a reversed posting, an order with WIP, the WIP reconciliation, unit costs with
  a variance) and `BS` with 1520 and 1530 and `IS` with 4050. D3 has no transfer and no `B-` bin, and the lot traced is
  a component lot received and consumed.

Every departure from section 4b and its reason is in the spec's errata DME1–DME35 (4b.11).

## Known limits and follow-ups

D1 of #406. Where the standard world deviates from the letter of spec 3.4, the spec's own ranges forced it: a new
customer gets one contact (the company), as two would put the contacts above DD40's 150–170; 42 % of the closed
opportunities are won and 55 % of the lost were quoted, as 35 %/45 % cannot give 80–100 projects and at most 190 quotes
together; subcontracting is a share of the work above the team's capacity rather than a fixed share of revenue, so that
only July and December lose money. The partner count at Start is 1 (spec share 5 % of 32). `verify` reads in process,
not through the HTTP routes; on `api` there is no state fingerprint and no verify. The small-scale calibration (60 %
billable share, subcontracting at 40 % of the month's billable value) is in spec 3.4.
