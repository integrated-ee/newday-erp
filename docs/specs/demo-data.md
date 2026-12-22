# Demo data generator (DD)

**Goal.** One command builds a complete, realistic demo company in a New Day environment: a laptop running
`aspire run`, or a test environment. The first scenario is a project-services company of 40 people with two years of
history up to a given "today". Lists, reports, the home key figures, the activity log and the agents then have
real-looking work to show. The data is produced **only by commands** (design rule 1), the same commands people and
agents send. It is deterministic from a seed and safe to run again. Later features add their own scenario modules
with versioned scenarios. The second scenario, a trading company with stock (increment D2, section 4), and the third,
a manufacturing company (increment D3, section 4b), are specified here.

**Status.** Candidate for approval, 4 Dec 2026, under #406. Revised the same day after the `code-reviewer` review of
PR #491 (findings B1–B4, M1–M11, m1–m11) and with Villem's two security decisions (marked **[V]**). It replaces the
test author's draft on `feat/406-demo-data` (commit ede9f1b). That draft's analysis is kept: contract names checked
against the code, person-only commands, vendor bank account control and the policy engine. Its tests are rewritten
from this spec by `test-author`. Decisions the design doc does not cover are in
`docs/adr/0035-demo-data-generator.md`.

**Extended 7 Dec 2026 under #583** with D2 (`trading-company@1`: the decisions of the 4.1 checklist, section 4,
DD80–DD99) and D3 (`manufacturing-company@1`: section 4b, DD100–DD120), and the verify checks V11–V19. Sections 1–3
and the D1 scenarios are unchanged, except where a paragraph says *D2* or *D3*.

**Issue.** #406 (Villem, 3 Dec 2026: *"A module solution or similar for generating demo data … a project-based
company, done properly, with a couple of years of history … 30–50 people … a reusable tool, so we can build demo
environments with it."*). Decision log #194 item 116 (3 Dec) is revised by decisions 4, 6 and 12 below.

**Design doc.** Rules 1 (commands, not table writes), 2 (deterministic core), 3 (everything can be simulated),
7 (untrusted input), 8 (country-neutral core); *Local first*; *Integrations → Testing strategy*.

**Related specs and ADRs.** `provenance-and-activity-log.md` (reasons and sources, PV1–PV27), `kernel-ids-audit.md`
(version 8 ids are reserved), `vat-treatment-person-only.md`, `slice-4/period-close.md` (close blockers),
`slice-4/month-end.md`, `slice-3/services.md` (projects, WIP), `slice-3/tax-returns.md`, `slice-3/bank.md`,
`slice-4/contracts.md`, `tenancy.md` (one tenant per kernel database), `home-key-figures.md`, `system-modules.md`,
`inventory.md`, `costing.md`, `orders.md`; ADR 0024 (personal data sealing), ADR 0028 (provenance), ADR 0032 (plans
of up to 250 steps).

Notation as in `docs/specs/slice-1.md`: **Given** state · **When** a run, a command or a read · **Then** the outcome
or a typed error (`code`, field, rule). Contract names (`customer.create`) are the commands as the generated
reference (`docs/system/reference/`) lists them. Examples use **Today = Friday 4 Dec 2026**, so **Start = 1 Dec 2024**
(section 2.4).

## 1. Form

### 1.1 Where it lives

`tools/NewDay.DemoData`: a .NET 10 console application that is also the library the tests reference, following the
precedent of `tools/NewDay.E2EHost`. It is a tool, not part of the shipped product:

- nothing in `src/` references it, and an architecture test keeps it that way;
- it may name the Estonian localization, as the composition root does;
- it references `NewDay.Server` so that an in-process run has exactly the modules, slots and channels the server
  has (`Distribution.Modules()`, `ServerApp.Build`).

There is **no host command** that generates demo data (decision 1). The server's existing development seed
(`DemoCompanySeed`, `EstonianDemoCompany`, company `DevTenant.DemoCompanyId` "Demo OÜ") stays as it is.

### 1.2 One engine, three targets

The engine decides **plans** (`CommandPlan`: plan id, steps with command ids, provenance, actor). A target executes
them and returns each plan's `ExecutionResult`. The engine never reads the target's tables or lists to decide what to
do next. It decides from the options, its random streams, its own model of the company (the "world") and the results
of its own earlier plans, for example the invoice numbers the kernel drew. So every target receives the same plans.
The only reads are the guard and preflight checks (1.3, 1.4, 2.6) and `verify` (7), none of which changes a plan.

**Two named exceptions (D2, D3).**
- **The costing pass** (2.5, decision 24). On `local` and `memory` the engine runs the product's own costing workers
  (`CostingWorker`, `ProductionCostingWorker`) after the stages that move stock. The workers read committed state, as
  they do in a server, and decide only their own commands (`cost.adjust`, `production.adjust-cost`,
  `production.settle-variances`), never one of the engine's plans.
- **The planning read** (4b.6, decision 31). `manufacturing@1` reads `planning.proposals` on the target and saves
  exactly what it returns. The read is a pure function of committed state (its `basis`), the state it reads is
  written only by the engine's plans, and no worker writes any of it. So it returns the same proposals on every
  target, and DD113 proves it. **On resume** the read is not repeated for a day already planned: before the read the
  engine looks up the set `MRP-{yyyy-MM-dd}` (`GET /records/planning-proposal-set/{id}` over `api`, the kernel's
  record store in process). If it exists, its plan committed, so the engine rebuilds the save-and-accept plan from
  the stored set (scope, basis, proposals) instead of reading, sends it, gets it back as a duplicate with its stored
  result, and takes the created order numbers from that result. A later day's state is never read for an earlier
  day (DD120).

No other read decides a plan.

| Target | How a plan runs | Used for |
| --- | --- | --- |
| `local` | **Embedded host.** `ServerApp.Build` against the local database, with the environment set to `Development` explicitly (an unset environment would be Production, and the build would fail on the exchange-rate sources), without starting the web server or any hosted service (no workers, no seed). The plan goes to the host's own `IKernel`, so the record sinks (identity), slots and channels are the server's. The embedded host reads the server's configuration, so the subject key store (`PersonalData:KeysConnectionString`, by default `{database}_keys`) and the erasure log (`PersonalData:ErasureLogDirectory`) are the ones the server uses; otherwise the server could not open what the run sealed. The kernel's `TimeProvider` is the demo clock (2.3). Every command is serialized to JSON and read back with the strict `ContractJson.Options` before it is sent | Laptops: the default; the 10-minute budget applies here |
| `api` | `POST {api}/plans` with a bearer token per actor (1.4). Goes through the real `CommandGateway`: token, scopes, access policy, provenance, policy engine | Test environments; the faithfulness check (DD15) |
| `memory` | The in-memory kernel of `NewDay.Kernel.Testing` with `Distribution.Modules()` and the demo clock. Before the first plan it is given the dev tenant's identity as the dev seed writes it (persons, roles, permission sets, the agent principals of 1.5), so `identity.assign-role` and the access checks of 1.4 work. Writes nothing anywhere | CI and the dry run |

MCP is not a target. It runs the same gateway one command at a time, while the generator needs plans (decision 2).

**Access checks in process.** `local` and `memory` skip the HTTP edge (token and scope checks, `CommandAccess`). So
that they fail exactly where `api` would, the engine checks every step before sending it: the step's actor must be
allowed the command by the seeded permission sets (`principal.Allows` with the actor's role grants for the company,
and for the agent its ceiling and its owner's roles), else `demo.not-permitted` (args actor, command). DD15 proves
that `local` and `api` give the same plans and ledger on the small run.

**Reads in process.** `verify` (7) and the preflight reads use the HTTP routes. For `local` and `memory` they go
through an in-process `TestServer` over the embedded host (no network, no port), signed in as the owner, so every
target reads through the same routes.

**The server must be stopped.** `local` writes to the database a server would also use. Before the first plan the
generator looks for the server's subscriber leases (the advisory locks the `documents.render`, `tax-returns.filing`
and other subscribers hold while a server runs) held by another session, and refuses with `demo.server-running` (arg
the lease names). The workflow on a laptop:
1. `aspire run`; in the dashboard, stop the `server` resource (PostgreSQL keeps running).
2. Run the generator with the database's connection string: `--connection-string` or `NEWDAY_CONNECTION_STRING`.
   The dashboard shows the database resource's connection string; alternatively take the PostgreSQL password from the
   AppHost's user secrets (`dotnet user-secrets list --project src/NewDay.AppHost`) and the port from the dashboard.
3. Start the `server` resource again. Its workers catch up (for example, rendering the invoices' PDFs).

### 1.3 Production guard **[V]**

The generator refuses to write to anything that could be production. Every check runs **before the first plan**;
a refusal sends nothing and exits non-zero. The client checks stop the tool from being pointed at the wrong place;
the server checks stop a misconfigured client. Neither stops a malicious caller, who can send any command its token
allows without the tool.

| Where | Check | Refusal |
| --- | --- | --- |
| all | Today is not later than the system date (and, over `api`, the server's date) | `demo.today-in-future` (field `--today`) |
| `local` | Every host of the connection string is loopback (`localhost`, `127.0.0.1`, `::1`) or a Unix socket. Npgsql multi-host strings (`Host=localhost,db2`) need every host to be loopback | `demo.target-not-local` (field `--connection-string`) |
| `local` | `DOTNET_ENVIRONMENT` / `ASPNETCORE_ENVIRONMENT` of the caller is not `Production` (case-insensitive); the embedded host itself always runs as `Development` (1.2) | `demo.production-refused` (rule `environment`) |
| `local` | The database's identity store holds exactly one tenant, the dev tenant (`DevTenant`) | `demo.production-refused` (rule `dev-tenant-only`, arg `tenants`) |
| `local` | No server is running on the database (1.2) | `demo.server-running` (arg `leases`) |
| `api` | The URL's host is loopback, or the first DNS label, split on `-`, has a whole token among `dev`, `test`, `staging`, `qa`, `demo`, `sandbox`, `preview` and none equal to `prod` or `production`. So `staging-erp` passes; `latest`, `contest`, `devops-prod` and `staging-prod` do not | `demo.target-not-test` (field `--url`) |
| `api` | `GET {api}/system/modules` answers `demoDataAllowed: true` (new, section 10). A server that does not answer the field is refused | `demo.production-refused` (rule `server-refuses`) |
| both | No company of the tenant has a registration number outside the fake range of 5.2, **except** the dev seed's own company `DevTenant.DemoCompanyId` (exempt by id; its registration code `12345678` is not changed). Read through `GET /companies` and each company's details. A real company means real books | `demo.real-company-present` (arg `company`) |
| server | **`demoDataAllowed`** is computed by one rule in Host, `DemoData.Allowed(environment, configuration)`: Development and Testing yes (while the dev tenant is seeded); Staging only with `Seed:DemoData=true`; never elsewhere. It is the rule `DemoCompanySeed.Enabled` has today, moved from Server to Host so that the seed, the system read and the gateway share it | — |
| server | **The `demo` source kind.** Every demo plan carries a provenance source of kind `demo` (1.6). The Host declares the kind: id `{scenario}@{version}/{activity}` with an optional `?manifest&…` query (2.6), at most 200 characters; it is exempt from the source existence check and allowed on tenant-level plans (such as `company.create`). When `demoDataAllowed` is false, the gateway refuses any request carrying a `demo` source, claimed or vouched, with HTTP 403 **before any other provenance or access check**, for `POST /commands/{name}`, `POST /plans`, the simulate routes and MCP tools alike | `demo.not-allowed` (HTTP 403; on MCP an error result with the same code), nothing committed, no audit record |

There is no override flag. To build a demo on a new test environment, its operator sets `Seed:DemoData=true`.

### 1.4 Actors

The activity log must look like an agent-first company: an agent does the routine work, and people decide what only
a person may decide. The generator **creates no identities**; it acts as principals that the dev identity seed
creates (1.5) or that the caller's tokens name. Which actor sends which command follows **two** constraints from the
code: what the seeded permission sets allow (Admin = `Everything`; Accountant = `Bookkeeping`; the agent = Bookkeeping
without `payment-file.*`), and which commands refuse agents.

| Actor | `local` and `memory` | `api` | Commands |
| --- | --- | --- | --- |
| **Owner** (person, role Admin) | `admin@dev` | `NEWDAY_TOKEN` (required: a person with the Admin role) | Everything the Accountant and the agent lack: `company.create`, `countrypack.apply`, `company.open-fiscal-year`, `company.set-details`, `bank-account.create`, `schedule.pause`, `identity.assign-role`, `calendar.create`, `currency.create`, `currency.set-exchange-rate`, `payment-setup.set`, `project.set-posting-setup`, `vat.set-first-period`, `vat.file-return`, `vat.amend-return`, `period.close`, `period.reopen`. Also, as managing partner: `resource.create`, `resource.update`, `resource.set-price`, `project-entry.approve`, `vendor.confirm-bank-account-change` (four-eyes) and `approval.approve` |
| **Accountant** (person, role Accountant) | `accountant@dev` | `NEWDAY_ACCOUNTANT_TOKEN` (optional) | The person-only commands Bookkeeping covers: `journal.post`, `journal.create-recurring`, `journal.update-recurring`, `journal.post-recurring`, `journal.reverse`, `customer.accept-vat-treatment`, `vendor.accept-vat-treatment`, `vendor.set-callback-phone`, `vendor.record-bank-account-callback`. Also the judgement calls: `sales.post-credit-memo`, `project-entry.reverse` and the re-invoice of 3.6, `contract.index-prices` |
| **Bookkeeping agent** (agent, on behalf of the accountant) | `DevTenant.DemoDataAgentId`, the principal of the dev client `newday-demo-data` (1.5), always | `NEWDAY_AGENT_TOKEN` (optional) | Its ceiling is exactly this list: `customer.create`, `vendor.create` (without bank accounts), `vendor.request-bank-account-change`, `contact.create`, `contact.link-party`, `crm.*` (pipeline, opportunities, interactions, tasks), `sales.create-quote`, `sales.issue-quote`, `sales.accept-quote`, `sales.decline-quote`, `sales.expire-quote`, `project.create`, `project.update`, `project.complete-milestone`, `project.invoice-time-and-expenses`, `project.invoice-billing-plan`, `project.post-wip`, `project-entry.record-time`, `project-entry.record-expense`, `contract.create`, `contract.run-billing`, `purchase.post-invoice`, `bank-statement.import`, `payment.record-received`, `payment.record-made`, `bank-entry.post-to-account`, `settlement.write-off`, `revaluation.post` |

Rules:
- **The actor never depends on database state.** Each command has exactly one actor per target, fixed by this table.
  So the plans, and the plan fingerprint, are the same on `local` and `memory` (m1).
- **Missing tokens on `api`.** Without `NEWDAY_ACCOUNTANT_TOKEN` the owner acts for the accountant; without
  `NEWDAY_AGENT_TOKEN` the accountant's token (or else the owner's) acts for the agent. The report says which
  substitutions it made. With the owner's token alone, every row is the owner's, and the vendor bank accounts stay
  pending, because the owner cannot both record the callback and confirm (four-eyes); the report lists them.
- **Expired tokens on `api`** (erratum E17). An access token lives 10 minutes, and a run over `api` takes longer. Each
  actor's token may come with its refresh token, from the environment only: `NEWDAY_REFRESH_TOKEN`,
  `NEWDAY_ACCOUNTANT_REFRESH_TOKEN`, `NEWDAY_AGENT_REFRESH_TOKEN` (each optional, read only with its access token).
  When the server answers a request 401, the generator redeems that token's refresh token at `POST /connect/token`
  (`grant_type=refresh_token`, `client_id` the token's client from `GET /api/identity/me`), keeps the new access token
  and the new refresh token the answer carries, and sends the same request once more (a plan with the same plan id).
  A token standing in for another actor is refreshed once for both. Without a refresh token, or when the token service
  refuses it, the 401 stands and the run stops as without this rule. A refresh does not renew the sign-in time
  (`auth_time`), so the recent-sign-in rule below is unchanged.
- **Person-only stays person-only.** The engine sends no command as an actor the table does not give it
  (`demo.actor-not-allowed` before sending).
- **Access to the new company.** Right after `company.create`, the owner gives the accountant the Accountant role for
  **every** company (`identity.assign-role` with `companies: null`), unless their current grant already covers every
  company. A grant listing companies would replace the accountant's grant and remove their access to Demo OÜ;
  `companies: null` keeps it. On `api` the same step runs only when the owner may grant it; otherwise the accountant
  token must already cover every company (checked by the preflight of 2.6).
- **Vendor bank accounts with four eyes.** The agent requests the account (`vendor.request-bank-account-change`, a
  proposal, exempt from approval). The accountant sets the callback phone and records the callback. The owner
  confirms.
- **Recent sign-in.** `bank-account.create`, `company.set-details` (bank accounts), `vendor.set-callback-phone` and
  `vendor.confirm-bank-account-change` need a sign-in within 15 minutes. **`local` and `memory` fabricate it**: the
  engine sets the person's `SignedInAt` to the plan's demo-clock time. Over `api` the token's `auth_time` counts, so
  all of these run in setup, while the sign-ins are fresh, including every vendor's bank account. A vendor added later
  in the run whose bank account would need a fresh sign-in stops the run before that plan with
  `demo.sign-in-required` (args the actor and the plan); the person signs in again, and the same command resumes (2.6,
  DD77).
- **Approvals.** When the policy engine stores a plan for approval (`approval.request`), the owner approves it
  (`approval.approve`). The approver is neither the agent nor the accountant it acts for. The run continues with the
  approved result.

**Stock and production commands (D2, D3).** The table above gains these rows. They follow the same two constraints:
the seeded permission sets and the person-only rules. The Bookkeeping set covers `purchase.*`, `sales.*` and
`cost.adjust`, but no `item.*`, `location.*`, `stock.*`, `bom.*`, `routing.*`, `work-center.*`, `standard-cost.*`,
`planning.*` or `production.*`.

| Actor | Commands added |
| --- | --- |
| **Owner** | Setup and warehouse (D2): `item.create`, `location.create`, `stock.post-receipt`, `stock.post-transfer`, `stock.move-bins`, `stock.post-count`, `stock.post-issue`. Manufacturing (D3): `work-center.create`, `work-center.update`, `overhead-rule.set`, `bom.save-version`, `bom.certify`, `bom.close-version`, `routing.save-version`, `routing.certify`, `standard-cost.create-version`, `standard-cost.set`, `standard-cost.roll-up`, `standard-cost.activate`, `planning.set-item-parameters`, `planning.set-sourcing`, `planning.save-proposals`, `planning.accept-proposals`, `production.release-order`, `production.post-consumption`, `production.post-time`, `production.post-output`, `production.close-order`, `production.reverse-posting` |
| **Accountant** | Returns and their credits (D2): `purchase.post-return-shipment`, `purchase.post-standalone-credit-memo`, `sales.post-return-receipt` (`sales.post-credit-memo` is already the accountant's) |
| **Bookkeeping agent** | The routine order flow (D2): `purchase.create-order`, `purchase.issue-order`, `purchase.post-receipt`, `sales.create-order`, `sales.release-order`, `sales.post-shipment`, `sales.post-invoice` |
| **System** (not sent by the engine) | `cost.adjust` as `inventory.costing`; `production.adjust-cost` and `production.settle-variances` as `manufacturing.costing`. The product's workers send them in the costing pass (2.5) |

Rules for these rows:
- **The demo agent's ceiling grows by the seven order commands** (decision 23, 🔒 **[V]**, approved by Villem on 7
  Dec 2026). They are all within its owner's Bookkeeping set. The dev identity seed's `SeededDemoDataAgentCommands`
  gains them, and D1's list (the ceiling as it is on main today) is added to `EarlierDemoDataAgentSeeds`, which today
  holds only `[*]`. So the seed's update of an earlier demo agent (`IsEarlierDemoDataSeed`) widens a principal seeded
  with D1's list to the new list, as it did when the client was added. Development and Testing only, as in 1.5. The MCP agent `newday-mcp` is unchanged.
- **No production or warehouse role exists in the dev seed**, so the owner sends the warehouse and production
  commands. That is a gap of the seed, not of the commands (decision 32). The activity log then shows the owner as
  the person running the plant, which a 25-person company does.
- **Counts.** `stock.post-count` is posted by the owner with `countedBy` = [the accountant's person id]. The approver
  (the owner) is never the counter, so no `count.approver-is-counter` warning is raised.
- **Planning acceptance.** `planning.accept-proposals` needs a person (`planning.accept-needs-person`). Its follow-ups
  (`production.create-order`, `purchase.create-order`) run in the same plan as the same actor, the owner. They are
  the only owner rows of `production.create-order` and `purchase.create-order`: V9 accepts the owner for these two
  commands exactly when the order is a follow-up of an acceptance: the order's `sourceRef` names the proposal set, and
  the set's record (`GET /records/planning-proposal-set/{id}`, field `orders`) lists the order. The activity log has
  no plan root, so V9 checks it this way. The engine never sends `production.create-order` itself.
- **System rows.** The costing workers' audit records have the system actors `inventory.costing` and
  `manufacturing.costing`, no reason and no `demo` source, exactly as on a server. V9 exempts these two actors and
  nothing else.

### 1.5 The demo agent client **[V]**

The dev identity seed (`IdentityStartup`, `DevTenant`) registers a third agent client, `newday-demo-data`, next to
`newday-mcp`:
- **Development only.** It is registered only where the seed already treats the host as development: `Development`
  and `Testing` (the environment the host tests run as). It is never registered in Staging, even when
  `Seed:DemoData=true`, and never in Production.
- **Its principal exists from the seed**, written as the seed writes `DevTenant.McpAgentId` (no browser consent),
  with the fixed id `DevTenant.DemoDataAgentId`, owned by `accountant@dev`. `local` and `memory` always act as this
  principal.
- **Its ceiling** is exactly the agent's commands in the table of 1.4, so the client cannot run a person-only or
  setup command even if a token for it is issued.
- **It is named.** The activity log and `identity.people` show the agent rows as *newday-demo-data* (tagged *AI
  agent*), on behalf of the accountant.
- **Over `api`** against a development host, `NEWDAY_AGENT_TOKEN` is a token of this client, obtained by the normal
  agent sign-in. On a Staging host the client does not exist, so the operator supplies another agent token.
- The seed keeps its rules: it reads first and issues identity commands only for what is missing, so a restart adds
  nothing.

### 1.6 Provenance

Every plan carries:
- **A reason that reads like real work**, such as "Timesheets of 14 Mar 2025 from the team calendar", "Bank statement
  of 14 Mar 2025", "Monthly payroll, March 2025" or "Late subcontractor invoice found; reopening August to book it".
  The reason is generated from templates per activity and is at most 300 characters.
- **One source of kind `demo`** with id `{scenario}@{version}/{activity}`, for example
  `projects-company@1/bank`. In `local` and `memory` it is vouched (`Vouched = true`), as the trusted workers' sources
  are, so the policy engine does not treat it as a document. Over `api` it is claimed, and the policy engine may only
  tighten on it. The setup plan's source also carries the manifest (2.6).

So the activity log reads like a working company, and every row can still be traced to the generator by its source
(decision 5).

## 2. Determinism

### 2.1 Ids

Every plan id, command id and record id (customer, vendor, resource, project, entry, opportunity, quote, statement,
bank line, contract, …) is `DemoIds.For(run, key)`. It is a UUID **version 5** (RFC 9562, SHA-1) in the namespace
`DemoIds.Namespace`, of the UTF-8 name:

```text
{seed}\n{companyName}\n{scenario}@{scenarioVersion}\n{today:yyyy-MM-dd}\n{module}@{moduleVersion}\n{key}
```

It is never the kernel's reserved version 8, so the same ids pass the REST gateway. The **company id** is version 5
of `company\n{companyName}` only: one name is one company, whatever the seed or version, so changed options on an
existing company are always caught (2.6). `--company-name` refuses control characters (the name is joined with
`\n`) and more than 100 characters (`demo.invalid-option`, rule `plain-text`).

### 2.2 Random numbers

`DemoRandom` is SplitMix64 per named stream. It is not `System.Random`, whose algorithm may change between .NET
versions:

```text
DemoRandom.For(seed, stream): state = the first 8 bytes, little-endian, of SHA-256(UTF-8 "{seed}\n{stream}")
NextUInt64():  state += 0x9E3779B97F4A7C15
               z = state; z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9
               z = (z ^ (z >> 27)) * 0x94D049BB133111EB
               return z ^ (z >> 31)                       (unchecked 64-bit arithmetic)
NextInt(n), 1 ≤ n ≤ 2^63:  limit = 2^64 − (2^64 mod n); draw x = NextUInt64() until x < limit; return x mod n
                           (rejection sampling: no modulo bias)
NextInt(min, max):         min + NextInt(max − min), a value in [min, max)
Choose(weights w₀…wₖ):     integer weights, total T = Σw; r = NextInt(T); the first i with w₀+…+wᵢ > r
Shuffle(list):             Fisher–Yates from the end: for i = n−1 down to 1, swap i with NextInt(i + 1)
```

Each module uses its own streams (`{module}/{name}`, e.g. `projects/time`, `bank/payers`). Adding a draw to one stream
never shifts another stream. Amounts are drawn as integers of cents or minutes, never as `double` sums. All five
operations are pinned by test vectors (DD16).

### 2.3 The demo clock

`local` and `memory` give the kernel `DemoClock`, a `TimeProvider` whose time is set per plan in an `AsyncLocal`.
**When no value is set it throws**, so no kernel read can silently fall back to the wall clock.

- **One instant per stage of a day.** Every plan of a parallel stage (2.5) runs at the same instant, the stage's
  local time on its business day (Europe/Tallinn): people 09:00, approvals 09:30, CRM, sales and purchases 11:00,
  bank 15:00. Stages of one day get strictly increasing instants, and so do days.
- **Serial stages advance.** Setup and the close stage run one lane only; their plans advance by one minute each from
  17:00 (setup from 08:00 on the day before Start).
- **D2, D3: the stock stage and the costing pass.** The stock stage (2b, 2.5) is serial. Its plans advance by
  10 seconds each from 13:00, so a day holds at most 360 of them before 14:00; the scenarios' quotas stay far below
  (`demo.plan-too-large` with rule `max-stock-plans-a-day` stops a day that would not: the add-ons' plans are
  counted before the stage is sent, the scenario's own as each is decided, before the 361st is sent; DTE32). Every command of the costing
  pass after the stock stage commits at 14:00. The pass after setup commits one minute after setup's last plan, and
  the pass after a close stage one minute after that stage's last plan.
- **Why.** The kernel orders commits by position, and known-as-of reads (`PostgresKernel.Balances`,
  `JournalPositionAsync`) assume that `committed_at` does not decrease along that order. Parallel lanes commit in an
  order the engine does not control. With one instant per parallel stage, every commit of the stage has the same
  `committed_at`, so no two commits are ever out of time order; across stages time only grows. A frozen instant keeps
  the kernel's 10-second hot-stream marks alive for the stage, which can only make plans lock first: slower, never
  different.

So audit records, `committed_at` and the activity log show the history on its business days, not the run's wall
time.

**The hook.** `ServerApp.Build` gains an optional `TimeProvider` parameter, used only by code (the embedded host and
tests). There is no configuration key for it, and a test proves that `Program` builds with `TimeProvider.System`.

Over `api` the server's clock is used: commit times are the run's real time. Business dates are always explicit in the
commands; no business command of the scenario has a `[ClockDate]` member (only the personal-data commands do, and the
generator sends none).

### 2.4 Today, Start and periods

- **Today** is a parameter (default: the system date; never later than it, 1.3). **Start** is the first day of the
  month 24 months before Today's month (Today 4 Dec 2026 → Start 1 Dec 2024). `--months` changes the 24 (3–120).
- The last business day generated is Today. Today's own bank movements are not imported yet (the statement arrives
  the next morning), and Today's week of time is not approved.
- **Open first, close in order.** Setup creates the company with the fiscal year that contains Start
  (`company.create`, fiscal year start 1 Jan). It then opens every later fiscal year up to Today's
  (`company.open-fiscal-year`) and closes the months of the first fiscal year before Start (`period.close`, in date
  order), so nothing can be posted into them. During the run, month *M* is closed only after its VAT returns are
  filed and its month-end steps are posted (3.3). Months are closed strictly in date order.
- **Nothing is back-dated into a closed month.** Every posting date is in an open month when it is sent. A purchase
  invoice's posting date is its arrival date (its document date may be earlier). The only postings into an earlier
  month are those of the reopen story, while that month is reopened (3.6).
- There is no year-end closing entry: no command for it exists yet. The reports roll income and expense accounts per
  fiscal year.

### 2.5 Lanes and parallelism

A business day is processed in a fixed order of **stages**. The lanes of one stage may run in parallel
(`--parallel N`, default 4, the number of lanes executing at once). Each lane executes its plans strictly in order.
All lanes meet at a barrier after each stage.

| Stage | Lanes | Draws from number series |
| --- | --- | --- |
| 1 | `people/1` … `people/4`: time and expenses, split **by resource** (resource number mod 4) | none |
| 1b (Mondays) | `approve`: the previous week's approvals, per project | none |
| 2 | `crm`: contacts, opportunities, interactions, quotes · `sales`: project and contract invoicing, credit memos · `purchases`: purchase invoices | quotes · sales invoices and credit memos · purchase invoices |
| 2b (D2, D3; **serial**) | `stock`: every command that moves stock or writes an order, receipt, shipment, return, production order or proposal set, and every invoice and credit memo that matches a receipt, shipment or return line. Steps in the order of 4.5 and 4b.5 | purchase and sales orders, receipts, shipments, returns, stock documents, purchase and sales invoices and credit memos, production orders and postings, proposal sets |
| 2c (D2, D3) | **The costing pass** (below): not a lane; the product's costing workers, run to quiescence | `CA` |
| 3 | `bank`: exchange rates, statement import, payments, settlements, write-offs | payments, bank |
| 4 | `close` (on month-end days and filing days, also when they fall on a weekend): WIP, revaluation, payroll, depreciation, VAT filing, period close | journals, revaluation, VAT |

The number of people lanes (*k* = 4) is a **constant of the scenario version**, not `--parallel`: changing it would
change which lane writes what. `--parallel` only says how many lanes execute at once.

**The lane rule.** No two lanes of one stage write the same **event stream or record**, or draw from the same
**number series**. Then the numbers each lane draws, and the events of every stream in version order, do not depend on
the interleaving. **Synchronous projection rows** may be shared between lanes only when they are commutative: the
same set of events gives the same row whatever the commit order (sums, sets ordered by key). Time is split by
resource, not by project, because `projects.resource-day/{company}:{resource}:{date}` holds the day's entry ids and
is read by `project-entry.record-time`'s 24-hour check, so it must have one writer; the project-keyed projections
(position, unbilled, task use) are written by several people lanes and must be commutative. D1 checks this. If one
is not, the people stage becomes one lane in that scenario version.

The engine checks the rule from each plan's result (the streams and records appended to and the series drawn). A
breach stops the run with `demo.lane-overlap` (args the two lanes and the stream, record or series). This check is
always on in tests. Commutativity of shared projection rows is proved by DD11 (`--parallel 1` and `8` give equal state)
and by V5 (a rebuild gives equal rows).

Further:
- A plan references only numbers drawn by **earlier stages or days**, never a number drawn earlier in the same plan.
  For example, a payment applies to an invoice posted on an earlier day.
- **Plan size.** One plan holds one lane's work of one business day, split into plans of at most 250 steps
  (`CommandPlan.DefaultMaxSteps`, ADR 0032). A people lane's day is about 20 steps (about 10 people, two entries
  each). A plan never spans two business days.
- `--parallel 1` gives the same fingerprints as `--parallel 8` (DD11).

**The stock stage (D2, D3; decision 36).** Stock-moving commands cannot share a parallel stage with each other.
Receipts and shipments of one item write the same `stock/{company}:{item}:{location}` stream and its cost stream.
A matched purchase invoice writes the receipt stream and, through its price difference, the stock stream. A
production release writes the component streams (reservations). And the order, receipt, shipment, return, stock
document and invoice series are company-wide, so any split by item still shares a series. So all of this work runs in
**one serial stage, 2b**, after stage 2 and before the bank stage. Like setup and close, a serial stage sends its
plans one at a time and applies each result before it decides the next plan, so a plan **may** use a number that an
earlier plan of the same stage drew (a release uses the order number its create drew). It still never uses a number
drawn earlier in the same plan. The non-stock purchase invoices of `parties@1` (rent, utilities, software) stay in
the stage-2 lane `purchases`; they draw from the same `PI` series as the stock stage's matched invoices, which is
allowed because the two are different stages.

**The costing pass (2c; decision 24).** Inventory and manufacturing cost asynchronously: in a server, the hosted
services `CostingService` and `ProductionCostingService` hand every committed event to `CostingWorker` and
`ProductionCostingWorker`, which send `cost.adjust`, `production.adjust-cost` and `production.settle-variances` as the
system actors `inventory.costing` and `manufacturing.costing`. The embedded host of `local` starts no hosted service,
and `memory` has none, so the engine runs the same two worker classes itself:
- **When.** After every stage (setup included) whose plans appended an event to a stock, cost-inbox or production
  stream, before the next stage starts. The pass is not a lane, so the lane rule does not apply to it.
- **What it is given.** The events of that stage's results (`ExecutionResult.Events`; for a duplicate plan on resume,
  its stored result's), in engine order: plan, then step, then event. A result's events are `EmittedEvent(Stream,
  Event)`, while the workers take a `RecordedEvent`: the engine reads each event back from the target's log (the
  stream at the version the result reports, as the hosted services see it), so its `Version`, `Position`,
  `CommandId`, `ContractName` and `CommittedAt` are the committed ones. Each event goes to `CostingWorker.HandleAsync`
  and then to `ProductionCostingWorker.HandleAsync`. The production worker's `Explain` is set as
  `ManufacturingServer` sets it: the host's `IExplainService` on `local`, a new `ExplainService` over the kernel on
  `memory`. The workers' kernel is the target's kernel behind a recording
  decorator: every result the workers' own commands commit is queued, and its events are handed to both workers in
  the order they committed, round after round, until a round commits nothing (**quiescence**).
- **Determinism.** A worker's batch for an item and location covers everything from its position to the newest
  movement row, read from committed state after the barrier. So the batches, their command ids (derived by the worker
  from what they cover) and the `CA` numbers depend only on the stage's results in engine order, never on how the
  lanes interleaved. `--parallel 1` and `8` give equal state (DD85).
- **The clock.** The pass's commits carry the instant of 2.3.
- **Refusals.** A worker's refusal other than the ones it handles itself (stale, up to date, source pending) stops the
  run with `demo.costing-refused` (args `worker`, `subject`: the item and location or the order, and the kernel's
  errors). A `CostingFailedException` thrown by `CostingWorker` stops the run the same way, with `subject` its item
  and location and the kernel's errors taken from its inner exception (else its message); when several items of one event
  failed, thrown together (*#927*), the first is named. The engine never lets a period close while something is pending,
  so `period.not-open` cannot occur.
- **The period-end pass** (*Amended by #602*; `manufacturing.md` A1, #597). Once a round commits nothing, the engine
  calls `ProductionCostingWorker.SettleEndedPeriodsAsync(day)` with the **stage day** (the day before Start after
  setup), so a standard order still released at a month end has that month's variances settled by the first costing
  pass on a later day, as the hosted `ProductionCostingService` does on a server. What the call commits goes to both
  workers like any other round, and the call is made again after the next quiet round, until a call commits nothing.
  Its commands carry the worker's derived ids (`VarianceCommandId`), the ids the close path uses, so a settlement the
  close already sent is a duplicate or is not sent, and a resumed run's pass finds the month settled and sends
  nothing, or is a duplicate (DD95). An attempt with outcome `Refused` or `PeriodNotOpen` stops the run with
  `demo.costing-refused` (`worker` `manufacturing.costing`, `subject` the order); `Duplicate` and `UpToDate` do not.
  The pass comes after the events of the stage, so an order closed in the stage is settled by the close path first,
  as before. It runs in every costing pass (in process only after a stage that moved stock, see **When**); it reads every row of `production-variance-pending`, so the
  implementation reports the standard `local` run's time before and after.
- **Cancellation** is checked before a pass, never inside it: a pass that starts runs to quiescence.
- **Resume.** A rerun hands the duplicates' stored events to the workers again, except their period events (DTE29). Their commands carry the same derived
  ids, so a batch that committed comes back as a duplicate or is skipped, and one that did not commits now (DD95).
- **`api`.** The generator runs no worker and sends no costing command. The server's own services cost. The generator
  waits for **quiescence on the server** at the same points where the pass runs in process: after every stage that
  would get a costing pass (setup and every stock stage, also one that moved nothing; DTE28), before the next stage starts, and before the fingerprints
  are read. So an order closed by M1 (4b.5) was output, and its consumption costed, before an earlier wait, exactly as
  in process. Quiescence is all of: `cost.pending` returns no row of the company; `production.wip` has no row with
  `costPending`; and simulating `period.close` of the stage day's month (as the owner) reports none of the cost
  blockers `cost.pending`, `production.cost-pending`, `production.variance-unsettled` and `cost.cycle-unsettled`
  (other blockers of an open month are ignored; `production.variance-unsettled` of an order that is still released is
  ignored only when its `period` is the month of the **last working day on or before the stage day** (the company
  calendar): that month has not ended for the run's work, since M1 closes an order on the next working day and, in
  process, no pass runs on a day without stock movement; DME35, which replaces DME25). It is polled every 500 ms for at most 120 s. Else the run stops with
  `demo.costing-timeout` (args `pending`: the first ten items and locations or orders still pending, with their
  blocker). The server's batch boundaries follow its timing, so its `CA` entries
  can be split and numbered differently; the ledger fingerprint aggregates them (2.6).

### 2.6 Fingerprints, idempotency, resume and failure

**Fingerprints** (in the run report, and checked by DD10–DD15):

| Fingerprint | Over | Targets |
| --- | --- | --- |
| **Plan** | SHA-256 over every plan in engine order: plan id, actor, provenance, and each step's command id, contract name and canonical JSON (before sealing) | every target; equal across targets |
| **Ledger** | SHA-256 over every journal entry of the company, sorted by (posting date, document number with null first, command id, entry no): lines with account, amount, currency amount, dimensions and party. Ledger texts hold no personal data (ADR 0024 item 5) | every target (read through the G/L detail route) |
| **State** | SHA-256 over every stream of the company, sorted by (category, key): each event's version, contract name and canonical JSON, with sealed values (`pd1:…`, `pd2:…`; erratum, #811) replaced by their opened plaintext. Subject keys are random per run, so the ciphertext differs | `local`, `memory` |

**Costing entries in the ledger fingerprint (D2, D3; decision 25).** The lines of entries numbered from the costing
series `CA` (posted by `cost.adjust`, `production.adjust-cost` and `production.settle-variances`) are not hashed one by
one. They are summed per (posting date, account, party), zero sums are left out, and each sum is hashed as one line
with the document number `CA`. Per line, the actual cost of a costed movement does not depend on how movements are
batched (`costing.md`, *What is valued*), every batch is dated by its movements (and a variance settlement by its
period's last day), and the generator never closes a period before costing is quiescent. So these sums are the same
whether the engine's pass or a server's worker made the batches, while the number and split of `CA` entries may
differ. A company without `CA` entries, such as every `projects-company` run, has the same ledger fingerprint as
before.

**Idempotent rerun: resumed, never duplicated.** Running again with the same options sends the same plans.
Committed plans come back with `Duplicate = true` and append nothing. The engine rebuilds its world from their stored
results and continues with the first plan that is not committed. A completed run run again is all duplicates and
reports `complete`.

**The manifest.** `company.create` runs alone in the first plan (it creates the company in its own context). That
plan's `demo` source carries the manifest: `{scenario}@{version}/setup?manifest&seed=…&today=…&scale=…&months=…`. The
`demo` kind is allowed on this tenant-level plan (1.3), so the manifest is committed atomically with the company.

**Preflight, in this order, before the first plan:**
1. the guard of 1.3;
2. **the manifest.** The company id (2.1) is looked up (`GET /companies`). If the company exists, its `company.create`
   audit row is read (`activity.list` filtered by the company and the command). No manifest, or a manifest with other
   options, stops the run with `demo.options-changed` (args each option that differs, old and new value; "none" for a
   company without a manifest). The fix is a new company name; the engine never patches a demo company with other
   options or another scenario version (decision 9);
3. **token scopes** (`api`): every command each actor will send must be covered by a scope its token carries (each
   command's scope from `GET /contracts`, the token's from the token response). Else `demo.not-permitted` (args actor,
   missing commands). In process, the same check is made against the seeded permission sets (1.2).

**After the access step** (the setup plans up to `identity.assign-role`), each actor's `GET /me/commands` for the new
company must include every per-company command it will send; else `demo.not-permitted`, and the run stops before any
business data is written.

**Failure and resume.**
- A plan **refused** by the kernel stops the run with `demo.command-refused` (args `lane`, `planKey`, the kernel's
  errors). The other lanes finish the plan they are executing and stop at the barrier. Every committed plan stays
  committed, because a plan is atomic.
- **Transient failures** are retried with the same ids, up to 5 times with backoff from 1 s, doubling: a lost
  connection, HTTP 502/503/504, `KernelConflictException`. A retry of a plan that did commit is a duplicate.
- **A sign-in that is no longer fresh** (`api`) stops the run before the plan with `demo.sign-in-required` (1.4).
- **Cancellation** (Ctrl+C) is checked before every plan. Each sent plan is committed or not, never half.
- The report names the last committed plan of every lane. Running the same command again resumes the run (DD22,
  DD23, DD77).

## 3. Scenario `projects-company@1`

A consultancy, "Põhjatäht Konsultatsioonid OÜ" by default (`--company-name`). It sells implementation and advisory
projects by time and materials, by fixed price and on monthly retainers to Estonian, Finnish, Latvian and Swedish
businesses, all in EUR. It buys software partly in USD.

### 3.1 Setup (before Start)

| What | Commands (actor) |
| --- | --- |
| The company | `company.create` alone in the first plan, with the manifest (2.6) (fake registry code 5.2, EUR, country `EE`, fiscal year 1 Jan, time zone Europe/Tallinn) (owner) |
| First VAT return period | `vat.set-first-period` `KMD` and `VD` at Start's month (2024-12-01 for Start 1 Dec 2024; never before 2024-01-01), right after `company.create`, so the months of the first fiscal year before Start owe no return and close without VAT warnings (`vat-returns-history.md` decision 15, decided by the orchestrator 4 Dec 2026; built with D1 part 2) (owner) |
| Access | `identity.assign-role` Accountant with `companies: null` to the accountant, unless already covered (1.4) (owner) |
| Packs and periods | `countrypack.apply` EE and EU; **`schedule.pause` `ecb-rates`** in the same plan, so the EU pack's daily rate import never posts into the demo; `company.open-fiscal-year` per later year; `period.close` for each month of the first fiscal year before Start, in order; `company.set-details` (legal name, VAT number, address, company IBAN) (owner) |
| Bank | One EUR current account at the demo bank (IBAN with bank code `99`, 5.2), the pack's bank G/L account (`bank-account.create`, owner) |
| Payment, project and calendar setup | `payment-setup.set` (write-off tolerance EUR 5.00 and its accounts), `project.set-posting-setup` (WIP accounts), `calendar.create` `STANDARD` (Mon–Fri, 8 h, the pack's holiday set) (owner) |
| USD | `currency.create` USD, then a synthetic rate (`currency.set-exchange-rate`) every Monday and on every month's last day: a random walk of at most ±1 % a week around 0.92 EUR per USD; never the ECB (owner) |
| Opening balances | One `journal.post` dated Start, "Opening balances" (accountant): bank EUR 180,000; IT equipment and furniture at cost with their accumulated depreciation; share capital EUR 25,000; retained earnings for the rest. No opening receivables or payables (decision 13) |
| Fixed assets | Recurring journal `DEPR` (`journal.create-recurring`, accountant): one line pair per asset group with remaining life, straight line, IT 36 months, furniture 60 months. When an asset group becomes fully depreciated its lines leave the template (`journal.update-recurring` in that month), so `DEPR` never takes an asset below zero |
| People | The starting headcount as resources (`resource.create`: role, cost and price from 3.2, calendar `STANDARD`) (owner) |
| Internal project | An internal customer, "{company} sisetööd" (`customer.create`, domestic, no registration number; it is never invoiced), and the project `INTERNAL` for it (no billing method that invoices) with tasks `ADMIN`, `SALES`, `TRAINING`, `VACATION`, `SICK` (agent) |
| Parties | The starting customers and vendors (`customer.create`, `vendor.create` without bank accounts) with contacts (`contact.create`, `contact.link-party`) (agent). VAT treatment acceptance (accountant). **Every vendor's bank account** by the four-eyes flow of 1.4, here in setup |
| CRM | `crm.define-pipeline`: lead, qualified, proposal, negotiation; won and lost (agent) |
| Running work at Start | 20–25 open projects and 10 retainer contracts that began before Start, so month one already invoices (`project.create`, `contract.create` with **`billFrom` = Start**, so no billing falls into the closed months before Start) |

### 3.2 People and roles

| Role | Share | Gross EUR/month | Price EUR/h | Billable share of hours |
| --- | --- | --- | --- | --- |
| Partner | 5 % | 6,500–8,000 | 120–150 | 50 % |
| Project manager | 10 % | 4,000–5,000 | 90–110 | 60 % |
| Senior consultant | 25 % | 3,800–4,800 | 85–105 | 75 % |
| Consultant | 35 % | 2,600–3,400 | 65–80 | 80 % |
| Junior consultant | 15 % | 1,900–2,400 | 45–55 | 70 % |
| Office and finance | 10 % | 2,000–2,800 | — (internal only) | 0 % |

The owner creates the six roles as resource roles with Estonian names (#508): PARTNER "Partner", PM "Projektijuht",
SENIOR "Vanemkonsultant", CONSULTANT "Konsultant", JUNIOR "Nooremkonsultant", OFFICE "Kontor ja finants".
`resource.create` passes `roleCode`. When a person's role changes, `resource.update` sets the new one. The first
time-and-materials project, in code order, that has billed time gets `project.set-invoice-line-person` `name` from the
owner (reason "Client asks for names") before its first invoice. The owner also sends `resource-role.create` and
`project.set-invoice-line-person` (1.4).

The hourly cost is `round(gross × 1.338 / 168, 2)`: gross plus social tax 33 % and employer unemployment insurance
0.8 %. Prices rise 4 % every January (`resource.set-price`, valid from 1 Jan).

**Headcount.** People active in month *i* (0 = Start's month, *n* = the run's months): `32 + floor(8 × i / (n − 1))`,
so 32 at Start and 40 at Today. Hires fill the increase plus 2 leavers (`resource.update` `blocked`, after their last
day, in months *n*/3 and 2*n*/3), so about 10 hires. Every hire brings a laptop purchase (an asset; `DEPR` is updated,
`journal.update-recurring`).

### 3.3 What happens when

| When | Stage, lane | What |
| --- | --- | --- |
| Every working day | 1, people | Each active person's time: 1–3 entries (`project-entry.record-time`) summing to 8 h, or 9–10 h on about 5 % of days. Billable project time follows the role's share and the season (3.5); the rest goes to `INTERNAL`. Vacation (20 working days a year: half in July, a week around Christmas, the rest spread) and sick days (about 1.5 % of days) as 8 h on `VACATION`/`SICK`. No entries on weekends or the pack's public holidays |
| Now and then | 1, people | Travel and other project expenses (`project-entry.record-expense`), billed at cost |
| Every Monday (or the next working day) | 1b, approve | The previous week's entries approved, per project (`project-entry.approve`, owner) |
| Every working day | 2, crm | New opportunities for new and existing customers (`crm.create-opportunity`), stage moves with logged interactions (`crm.move-opportunity`, `crm.log-interaction`, `crm.complete-task`). At *proposal* a quote (`sales.create-quote`, `sales.issue-quote`); then won (`crm.win-opportunity`, `sales.accept-quote`), lost (`crm.lose-opportunity`, `sales.decline-quote`) or expired (`sales.expire-quote`). New customers are created when their first opportunity is logged |
| On a win | 2, crm (the next day: sales) | A project (`project.create`): time and materials, fixed price with a milestone billing plan, or a retainer (`contract.create`, monthly, billed in advance). Sizes 40–1,500 h |
| First working day of each month | 2, sales | Time-and-materials projects invoiced up to the last day of the previous month (`project.invoice-time-and-expenses`, posting date the last day of that month, which is still open). Retainers billed (`contract.run-billing`). Retainer prices indexed by 3 % every January (`contract.index-prices`, accountant) |
| When a project's hours pass a milestone's share | 2, sales | `project.complete-milestone` and `project.invoice-billing-plan` the same day |
| As vendor invoices arrive | 2, purchases | `purchase.post-invoice` (posting date = arrival date, never in a closed month): rent (monthly on the 1st), utilities and telecom, software subscriptions per seat (EU vendors in EUR; US vendors in USD with reverse charge), subcontractors on busy projects, accounting and legal, travel, office supplies, laptops |
| Every working day | 3, bank | The previous working day's statement (`bank-statement.import`, opening balance = the previous closing balance). Each line is then cleared: customer receipts (`payment.record-received` with `bankEntryId` and the invoice applications, in full or in part), vendor payments (`payment.record-made`), salaries, taxes, VAT and bank fees (`bank-entry.post-to-account`). Remainders under EUR 5 written off a month later (`settlement.write-off`) |
| Last working day of each month | 4, close | Payroll: one `journal.post`, "Payroll {month}" (accountant). Salaries, social tax and unemployment insurance are expenses. Net pay, income tax withheld, employee unemployment insurance 1.6 % and funded pension 2 % are liabilities. Income tax is 22 % of gross less pension and unemployment insurance, after a basic exemption of **EUR 700 a month for every employee**: a constant of the scenario version (the 2026 rule, applied to 2025 too as a simplification). It is one aggregated journal; no employee's name is in the ledger. Net pay leaves the bank the same day as one batch line; taxes on the 10th of the next month |
| Last calendar day of each month, even on a weekend | 4, close | `journal.post-recurring` `DEPR` (accountant); `revaluation.post` of open USD items (agent; it reverses the next day as the month-end spec says) |
| 20th of each month (or the next working day) | 4, close | For month *M* (the previous month), in one sequence: `project.post-wip` with `asOf` = *M*'s last day for **every project active in *M*** (agent); the VAT return `KMD` (`vat.file-return`, channel `manual`, owner; decision 6); the EU sales list `VD` the same way when *M* has EU sales to declare; the VAT payment the same day; then `period.close` of *M* (owner). WIP is posted on the close day, not the month-end day, because time approved and invoices posted on the first days of the next month still change WIP as of *M*'s end |

### 3.4 Volumes

**Counts are quotas.** The engine enforces the count rules below exactly; randomness only chooses which customer,
which project, which amount. The 24-month totals are the rules evaluated for Today 4 Dec 2026 (*n* = 24) and are
checked as exact counts where the rule is exact, else as ranges (DD40). *s*(m) is the season factor of 3.5; *g*(i) =
1.15^(i/12) is growth.

| What | Rule per month *i* | 24 months, scale `standard` |
| --- | --- | --- |
| People (resources) | headcount of 3.2 | 42 created, 2 blocked |
| New customers | 1 in even months, 2 in odd months | 36 new, 96 in all (60 at Start) |
| New vendors | 1 in months divisible by 3, else 0 | 8 new, 53 in all (45 at Start) |
| Contacts | 1 per new customer (errata E1) | 150–170 |
| New opportunities | round(10 × *g*(i) × *s*(m+1)) | 230–270 |
| Of the opportunities that close in a month | 42 % won (by quota), the rest lost (errata E2); of those created in the last four months one in three stays open, stopping in each stage in turn | open at Today: 20–30 |
| Quotes | one per opportunity reaching *proposal*: every won one and 55 % of the lost, every fifth of which expires (errata E2) | 150–190 |
| Projects (without `INTERNAL`) | one per won opportunity, by the method rotation T&M, T&M, fixed, T&M, retainer, … (60/25/15 %) | 80–100 created, plus 22 at Start |
| Retainer contracts | 10 at Start plus one per retainer win | 22–26 |
| Time entries | 1–3 per person per working day | 32,000–42,000 |
| Expense entries | round(headcount / 2) | 430–480 |
| Sales invoices | one per T&M project with approved entries in the month, one per retainer, one per completed milestone, plus the re-invoices of 3.6 | 850–1,150 |
| Sales credit memos | the story of 3.6, then one in every second month | 12–13 |
| Purchase invoices | 15 recurring (rent, 2 utilities, telecom, accounting, 10 software of which 4 in USD), plus round(active projects / 5) subcontractor invoices on the month's last working day (amounts: errata E3), round(headcount / 6) travel, 2 office, 1 laptop per hire; arrivals share about nine working days a month (errata E6) | 750–900 |
| Bank statements | one per working day up to the day before Today | 480–510 |
| Bank lines | one per payment, plus payroll batch, 3 tax payments, VAT, bank fee per month | 2,000–2,700 |
| Payments received / made | per the payer profiles of 3.5 / every purchase invoice paid on its due date | 850–1,150 / 750–900 |
| Payroll journals | 1 | 24, plus one reversal and one corrected journal (3.6) |
| `DEPR` postings | 1 | 24 |
| USD rates | every Monday and month end | 120–130 |
| WIP postings | one per project active in the month | 500–800 |
| VAT returns filed | `KMD` every month; `VD` every month with EU sales | 23 `KMD` (Dec 2024–Oct 2026), 23 `VD`, plus one `KMD` amendment |
| Closed months | every month with filed returns, plus the first fiscal year's months before Start | 23 + 11 = 34 |
| Commands in all | — | 45,000–58,000, in 3,000–4,000 plans |

**Scale `small`** (CI): 6 people (5 at Start), 12 customers (+1 a month), 10 vendors, 3 months (`--months 3`), so with
Today 4 Dec 2026 Start is 1 Sep 2026. Its checked ranges:

| What | Small run |
| --- | --- |
| Resources / customers / vendors | 6 / 15 / 10 |
| Time entries | 500–900 |
| New opportunities | 6–10; at least one won, one lost, one open at Today |
| Quotes | at least one accepted and one declined or expired |
| Sales invoices | 18–32, including at least one T&M, one milestone and one retainer invoice per full month |
| Sales credit memos | 1 (the story of 3.6) |
| Purchase invoices | 30–50; at least one USD invoice and two EUR invoices each month |
| Bank statements | 68 (one per working day from Start to the day before Today: every working day from 1 Sep to 3 Dec 2026) |
| Payroll journals | 3, plus one reversal and one corrected journal |
| `DEPR` postings | 3 |
| VAT returns | `KMD` and `VD` for Sep and Oct 2026, one `KMD` amendment for Sep |
| Closed months | Jan–Aug 2026 (before Start), Sep and Oct 2026 |

**Small-scale calibration (D1 part 1).** The small scale books 60 % of each role's billable share (3.2) to customers, and
its monthly subcontractor invoice is 40 % of the month's billable value (45 % at first; lowered to 40 % when the random
streams were renamed `{module}/{name}`, which left one loss month in November for seed 406). These are calibration
constants for DD41; part 2 revisits them for the standard scale.

**Standard-scale calibration (D1 part 2).** The standard scale books 65 % of each role's billable share to customers,
times the month's season; 2 % of a person's project entries go to their second open project. Subcontractor invoices
together are 50 % (rising evenly to 70 % over the run) of the month's billable value above 60 % of the team's capacity
(price × 168 h × role share × 65 %, summed over active people), at least EUR 300 each (errata E3, E5).

**Financial shape** (checked by DD41; the quotas above and the price and salary tables give it, and the check proves
they still do):

| Measure | Standard | Small |
| --- | --- | --- |
| Revenue, first 12 months | EUR 2.4–3.0 million | — |
| Revenue, last 12 months ÷ first 12 months | 1.12–1.30 | — |
| Result of each full fiscal year and of the whole run | profit, 3–15 % of revenue | −10 % to +20 % of revenue |
| Months with a loss | only July or December | at most one |
| Personnel costs ÷ all costs | 60–72 % | 55–80 % |
| Receivables overdue at Today ÷ open receivables | 15–35 % | above 0 |

### 3.5 Seasonality, growth and payers

Billable hours are multiplied by the month's factor *s*. New opportunities follow the same curve one month earlier.

| Jan | Feb | Mar | Apr | May | Jun | Jul | Aug | Sep | Oct | Nov | Dec |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 0.95 | 1.00 | 1.05 | 1.00 | 1.00 | 0.90 | 0.55 | 0.85 | 1.05 | 1.10 | 1.10 | 0.80 |

Growth: the headcount grows by 25 % over the run, new opportunities by 15 % a year, and prices by 4 % every January.
So the home key figures show this month above the same month last year. Each customer has a payer profile, fixed at
creation by `Choose(70, 25, 5)`: punctual (within 5 days of the due date), slow (10–45 days late) or poor (in part,
late, or not at all).

### 3.6 Stories every run contains

| Story | What happens (dates for Today 4 Dec 2026, standard run; the small run's dates are in DD42) |
| --- | --- |
| **Overdue receivables** | At Today at least 8 sales invoices are open past their due date, at least 3 of them over 60 days and at least 1 over 90 days (a poor customer; never written off, because a write-off is only for remainders within the tolerance) |
| **Partial payment** | At least one invoice is paid in part and still open at Today |
| **Credit memo and re-invoice** | The disputed invoice *D* is the largest time-and-materials invoice of the run's second month. Its customer withholds payment. On the 15th of the next month (or the next working day), both months still open, the accountant: (1) credits *D* in full (`sales.post-credit-memo` without `lines`), which gives its entries back as unbilled; (2) the credit memo is applied to *D* automatically at posting (Payments Y2/Y3), so *D* is closed; no separate command is sent; (3) reverses the disputed entries (`project-entry.reverse`): the entries on *D* of the resource with the lowest price, dated in *D*'s last calendar week; (4) invoices the rest again (`project.invoice-time-and-expenses` with `entryIds` = *D*'s entries less the disputed ones, posting date the credit memo's date). The new invoice's net is *D*'s net less the disputed entries' billable value, and its VAT follows. The customer then pays it by profile. **The small credit memo every second month** follows the same four steps for the month's largest T&M invoice, disputing one entry |
| **Period reopened and corrected by reversal** | On the 25th (or the next working day) of the month two before Today's (Mon 26 Oct 2026), month *R* is reopened: the month four before Today's (Aug 2026), or Start's month if that is later. *R*'s returns are filed and *R* is closed. In order: (1) the owner reopens *R* (`period.reopen`, reason "Late subcontractor invoice and a payroll error found"); (2) the agent posts the late subcontractor invoice dated in *R* (`purchase.post-invoice`, posting date *R*'s last day), which raises `vat.amendment-due`; (3) the accountant reverses *R*'s payroll journal (`journal.reverse`, posting date in *R*), because the social tax on one bonus was wrong, and (4) posts the corrected payroll (`journal.post`); (5) the agent posts WIP again for *R*'s active projects (`project.post-wip`, no change expected); (6) the owner amends *R*'s `KMD` (`vat.amend-return`) and (7) closes *R* again (`period.close`). The extra social tax is paid with the next tax payment on the 10th (10 Nov 2026), as one more bank line. *R* is reopened once, and no other month is reopened |
| **VAT returns filed** | Every month's `KMD` (and `VD` when there are EU sales) filed on the 20th of the next month and paid the same day |
| **Closed periods** | Every filed month closed in date order; at Today the open months are exactly those whose returns are not due yet (Nov and Dec 2026) |
| **Bank inbox** | The lines of the last two imported statement days are left uncleared, as the accountant's inbox (`Recent`). Two or three receipts a year carry no reference from an unknown payer and stay open (`Unidentified`). The report lists both |
| **CRM pipeline** | At Today open opportunities in every stage, at least one won and one lost in the last month, and at least one quote accepted, one declined and one expired |
| **USD** | Every month has USD purchase invoices, a month-end revaluation, and realized exchange differences on payment |

### 3.7 Features that do not exist yet, and what stands in for them

| Feature | Exists? | Stand-in in `projects-company@1` |
| --- | --- | --- |
| Fixed assets and depreciation | No fixed-asset module or commands in `src/` | Assets on balance-sheet accounts (opening balances and purchase invoice lines). Depreciation by the recurring journal `DEPR` (3.1), updated when an asset is bought or an asset group is fully depreciated. A later scenario version uses the fixed-asset module once it exists |
| Payroll | No payroll module | One aggregated `journal.post` per month (3.3) with the Estonian rates as constants of the scenario version. Net pay and taxes leave the bank through `bank-entry.post-to-account` |
| Bank connection | None, and no fake of one | The generator is the bank: `DemoBank` produces each statement from the payments the scenario decided, with IBANs at the unassigned bank code `99`. Statements come in only through `bank-statement.import`, the same import command the upload route issues. No real bank is ever contacted |
| VAT filing channel | `emta` exists only as the local fake | Channel `manual` (decision 6) |
| E-invoicing, PDFs, e-mail | Exist | Not used: the demo company does not enable e-invoicing and sends no e-mail. When the server starts again on a `local` database, the render worker renders the invoices' PDFs as usual |
| Schedules | Exist | None created, and the EU pack's `ecb-rates` schedule is paused in setup (decision 11). The generator itself sends what a schedule would (`contract.run-billing`, `journal.post-recurring`) |

### 3.8 Errata (orchestrator, 4 Dec 2026)

Found while calibrating and building D1 part 2 (#406, PR #510), where the letter of this spec conflicts with its own
ranges or cannot be built as written. Accepted by the orchestrator; the tables above are updated.

| Id | Was | Is | Why |
| --- | --- | --- | --- |
| E1 | 1 contact per new customer, plus 1 more for every second | 1 contact (the company) per new customer | With the starting customers' contacts, the extra contacts put the total above DD40's 150–170 |
| E2 | 35 % of closing opportunities won, 45 % lost; quotes for 60 % of the lost | 42 % won, the rest lost; quotes for 55 % of the lost, every fifth expiring | 35/45 cannot give 80–100 new projects and at most 190 quotes together |
| E3 | Subcontractor invoices as a share of revenue | A share (50 % rising to 70 %) of the month's billable value above 60 % of the team's capacity, at least EUR 300 each | A fixed share of revenue made loss months outside July and December |
| E4 | Role shares of 3.2 applied to 32 people | 1 partner, 3 project managers, 8 seniors, 12 consultants, 5 juniors, 3 office and finance at Start | 5 % of 32 is 1.6 partners; this mix keeps personnel costs at 60–72 % of all costs |
| E5 | Billable time spread over a person's projects | A person books on their oldest open project (2 % on the next); a won project is done when its sold hours are booked | Spreading time left every project open and WIP postings above 800 |
| E6 | Purchase invoices on their own arrival days | Recurring and travel invoices arrive on about nine shared working days a month | One purchases plan per arrival day gave 4,135 plans, over DD60's 3,000–4,000 |
| E7 | State fingerprint and `verify` on every target | `api` gives the plan and ledger fingerprints only; no state fingerprint and no `verify` | The state fingerprint and V5 need the event store, which `api` does not expose |
| E8 | `verify` and the fingerprints read through the public HTTP routes (`TestServer` on `local` and `memory`) | They read in process from a snapshot of the company's audit, events, journal and record versions | One code path judges `memory` and `local` alike, without a `TestServer` over the embedded host |
| E9 | Fingerprints over "every stream" and "every journal entry" of the company | The state fingerprint covers the streams and records whose key starts with the company id; the ledger fingerprint hashes the line fields (posting date, account, amount, currency, dimensions) in a fixed order | Tenant-level streams (identity, packs) differ between targets for reasons that are not the run's; the line fields are what all three targets can read |
| E10 | The manifest identifies the run | The manifest holds scenario, seed, today, scale and months, not `--modules` | Add-on modules are planned after the built-in ones and leave their plans unchanged (DD70), so they do not change the company's history |
| E11 | Each command's scope from `GET /contracts` | From `ScopeCatalog.Default`, the same catalog the server uses | Generated from the same records (one contract), with no extra round trip |
| E12 | The token's `auth_time` counts | Age = (the wall clock when the run is prepared − `auth_time` from `GET /api/identity/me`) + how far `DemoRunSettings.SystemClock` has moved since | The sign-in happened in real time, not on the demo clock; the settings' clock moves the age in a test, which fixes that clock at a chosen date |
| E13 | A plan the policy holds for approval is not covered | The owner approves it (`approval.approve`) and the plan is sent again with the same id | The run must go on; the approval is recorded like any other |
| E14 | Every actor sends its own commands on `api` | When a token stands in for another actor, commands the same person may not do twice are left out (the agent's VAT-treatment acceptances; a vendor's callback when the requester would confirm it; the owner's confirmation when the owner requested), and the report lists them | Four-eyes rules refuse the same person on both sides; leaving the step out keeps the run going and visible |
| E15 | The guard checks of 1.3 in the order of the table (dev tenant before the running server on `local`) | `local`: Today, loopback host, caller's environment, running server, dev tenant only, real company, then the seeded permissions (`demo.not-permitted`). `api`: Today, https except to loopback (rule `https-only`, new), test host, `demoDataAllowed` and the server's date, tokens, real company, scopes | The running-server check needs only the database; the identity store is read after it, so a server holding the database is named first. Tokens travel only encrypted (review of #406) |
| E16 | DD73: `journal.post` and `vat.file-return` are refused for the demo client with `auth.not-permitted` | `journal.post` is refused `auth.not-permitted` (its token may hold `ledger.post`, the ceiling refuses the command); `vat.file-return` is refused `auth.missing-scope`, because the client's token never holds a scope its owner `accountant@dev` cannot hold (review of PR #510, minor 1) and the accountant cannot hold `vat.file` | The demo client's scopes follow its owner's reach, so the scope check refuses `vat.file-return` before the ceiling is reached |
| E17 | Tokens only from `NEWDAY_TOKEN`, `NEWDAY_ACCOUNTANT_TOKEN`, `NEWDAY_AGENT_TOKEN` | Each may come with its refresh token (`NEWDAY_REFRESH_TOKEN`, `NEWDAY_ACCOUNTANT_REFRESH_TOKEN`, `NEWDAY_AGENT_REFRESH_TOKEN`); on a 401 the generator redeems it once and sends the request again (1.4, DD125, DD126) | An access token lives 10 minutes and an `api` run takes longer: main's full CI failed DD124 after 11 min 40 s with `GET /queries/cost.pending answered 401`. The generator refreshes as the web client does; the token lifetimes stay as they are |

## 4. Scenario `trading-company@1` (increment D2)

A wholesaler of office and IT accessories, "Tähesaju Kontorikaup OÜ" by default (`--company-name`), with 13 to 15
people and two years of history. It buys from Estonian, Finnish, Latvian, Swedish and US vendors (the US ones in USD).
It keeps stock in a warehouse `MAIN` with bins and in a pick-up shop `SHOP`, and sells to businesses in Estonia,
Finland, Latvia and Sweden, all in EUR. Villem tests stock now. The scenario exercises:
- inventory A1 and A2: items, locations, bins, lots, serials, transfers, bin moves, issues and counts;
- orders O1 to O3: purchase and sales orders, receipts, shipments, invoices matched to them, returns and their
  credits;
- costing part B: average and FIFO, the costing worker, cost pending and the close blocker.

`trading-company@1` = `company@1`, `parties@1`, `people@2` (with the role table of 4.4), `trading@1`, `bank@1`,
`payroll@1`, `month-end@1`. It has no `crm@1`, `projects@2` or `contracts@1`. `crm@1` makes project opportunities and
quotes that become projects, and an accepted quote becomes an invoice, not a sales order: there is no quote-to-order
command (decision 30). A wholesaler's orders come straight in as sales orders.

### 4.1 Decisions on the D2 checklist

The outline's four open boxes, decided by the orchestrator under the delegation of 5 Nov and 3 Dec (logged on #194).

| Box | Decision | Why |
| --- | --- | --- |
| **Lane layout for stock** (decision 36) | One **serial stage 2b `stock`** for every command that moves stock or writes an order, receipt, shipment, return, stock document or (D3) production order or proposal set, and every invoice and credit memo that matches their lines (2.5). It runs after stage 2 and before the bank stage. Its plans run one at a time in the step order of 4.5 (and 4b.5), and a plan may use a number that an earlier plan of the stage drew | Receipts, shipments, price differences, returns, transfers and counts of one item write the same stock and cost stream. The order, receipt, shipment, return, invoice and stock-document series are company-wide, so a split by item would still share a series. A trading day is 8 to 25 plans, which one serial lane runs well within the budget (6). Serial also lets an order be created, released and shipped on consecutive plans without the engine guessing numbers |
| **The costing worker and `cost.adjust`** (decisions 24, 25) | **No demo actor sends `cost.adjust`.** The product's costing workers send it, as on a server, as the system actor `inventory.costing` (D3 also `manufacturing.costing`). In process the engine runs `CostingWorker` itself, to quiescence, after every stage that moved stock: the **costing pass** (2.5). Over `api` the server's `CostingService` costs, and the generator waits for its quiescence before every period close and before the fingerprints. The ledger fingerprint sums `CA` entries per date, account and party, so both ways give the same fingerprint (2.6) | The workers are the code a server runs, so the demo shows the real costing (system rows in the activity log, `CA` entries). The engine needs no model of stream versions, notice runs or batch limits, which it would have to keep exactly in step with the product. In process the pass runs after a serial stage with the workers' derived ids, so it is deterministic and resumes as duplicates. Over `api` the server's worker would race any `cost.adjust` the generator sent (refused `cost.stale-batch` or `cost.up-to-date`), so the generator sends none. The outline's note that the Accountant role lacks `cost.adjust` is out of date: the Bookkeeping set has had it since #481, but no demo actor needs it |
| **An engine-side quantity model** (decision 27) | The engine keeps on hand per item, location, bin, lot and serial (and, in D3, reserved per item, location and lot), updated only from the committed results of its own plans. Every outbound line is picked from it by one fixed rule, and a line it cannot cover stops the run before sending (`demo.insufficient-stock`). At Today the model must equal `stock.on-hand` row for row (4.6, V15) | Shipments, transfers, returns, issues, counts and consumption must never go negative, and the kernel would refuse one that did (`stock.insufficient`, `stock.reserved`). Deciding from its own model keeps 1.2: the engine does not read stock |
| **The missing content** | Items, prices, lots and serials (4.7); parties (4.8); quotas for `standard` and `small` (4.9); stories (4.10); the GRNI, SNI and inventory checks V11–V13 and the smoke list (7) | — |

### 4.2 How scenario modules plug in

- **A module** (`IDemoModule`) has a code, a version, `DependsOn`, the lanes it uses, `Setup` and `PlanDay`. It
  publishes facts to the world, such as the directory of customers, vendors and people, and reads the facts of the
  modules it depends on. Shared building blocks: `company@1` (setup, periods, access), `parties@1`, `people@2` (resource roles, #508),
  `bank@1` (DemoBank, payments, exchange rates), `payroll@1`, `month-end@1` (WIP, revaluation, depreciation, VAT,
  close), `crm@1`. Domain modules: `projects@2` (the name override, #508), `contracts@1`, `trading@1`; later `manufacturing@1`.
- **A scenario** (`IDemoScenario`) is a code and a version plus a list of `module@version` and its parameters (scale
  presets, lane counts, seasonality, stories): `projects-company@2` (#508; was `@1`) = company, parties, people, crm, projects,
  contracts, bank, payroll, month-end. `trading-company@1` = company, parties, people, trading, bank, payroll,
  month-end (no crm, decision 30). `manufacturing-company@1` = company, parties, people, trading, manufacturing, bank,
  payroll, month-end (4b).
- **Versions.** A module that changes what it generates raises its version, and so does every scenario that includes
  it. The version is part of every id (2.1) and of the manifest, so a new version is refused on an existing company
  (`demo.options-changed`). Old versions stay in the catalog, so an old demo can be rebuilt bit for bit.
  A product change can also alter what an unchanged module version generates. #508 changed the line texts of project
  invoices, so `projects-company@1` no longer reproduces its old invoices bit for bit on a product version after #508.
  An existing `@1` company cannot be continued with `@2` (`demo.options-changed`).
- **Add-on modules** (`--modules`) run after the scenario's modules, in dependency order. They must not change
  other modules' plans: the commands of every other module are identical with and without the add-on (DD70).
- **Manufacturing** ships `manufacturing@1` (depending on `trading@1`) and the scenario `manufacturing-company@1`
  (4b). D2 adds to the engine the serial stock stage, the quantity model and the costing pass (2.5, 4.6); D3 adds
  nothing to the engine but the planning read (1.2). `projects-company@2` does not change: it moves no stock, so its
  plans and fingerprints are the same before and after D2 and D3 (DD87).


### 4.3 Setup (before Start)

| What | Commands (actor) |
| --- | --- |
| Company, first VAT period, access, packs and periods, bank, payment setup, calendar, USD | As 3.1, with the trading company's name and figures. `countrypack.apply` EE and EU gives the `GOODS` product group with its inventory setup (inventory 1500, adjustment 4000), its order setup (GRNI 2110, SNI 1510, COGS 4000, price difference 4000) and the series `ST`, `PO`, `GR`, `SO`, `SH`, `CA`, `PRT` and `SRT`. No `project.set-posting-setup` |
| Inventory and order setup | **None sent.** Every item is in the pack's `GOODS` group, so the pack's setups apply (decision 26) |
| Locations | `location.create` `MAIN` "Põhiladu" with `binsRequired: true` and 31 bins: `A-01` … `A-24` (shelves), `B-01` … `B-06` (pallets) and `RET` (returns). `SHOP` "Kauplus", without bins (owner) |
| Items | `item.create` for every item of 4.7, group `GOODS`, with its unit, costing method and tracking (owner), in plans of at most 250 steps |
| Opening stock | `stock.post-receipt` dated Start (owner), one document per location and per 100 lines. Every line has `unitCost` (the item's cost at Start), `offsetAccount` 2900 and, for tracked items, its lots (with expiry) or serials (4.7). **Not `opening: true`**, which offsets to the inventory account without a stock reference and assumes a legacy balance this company does not have (`inventory.md`, *The opening receipt*; decision 28). Quantities: 30–60 working days of the item's planned demand at `MAIN` plus one band-maximum line (erratum DTE18), in its home bin; 7–14 days at `SHOP` for the `SHOP` items (4.7). The floor(10 % × group size) items with the highest numbers in each group start with none (none in the small scale) and arrive with their first purchase order (erratum DTE5). Items of the US vendors that have opening stock start at their reorder point plus 10 working days of demand (4.6, DTE18), so every run places a USD order in its first weeks |
| Opening balances | One `journal.post` dated Start, "Opening balances" (accountant): bank EUR 250,000; warehouse racks, a forklift and IT equipment at cost with their accumulated depreciation; share capital EUR 25,000 (2800); retained earnings (2900) for the rest. The opening stock's offset is also on 2900 |
| Fixed assets | Recurring journal `DEPR` as 3.1, with the groups racks (120 months), forklift (60) and IT (36) |
| People | 4.4 (`resource-role.create`, `resource.create`; owner) |
| Parties | 4.8, with contacts and the four-eyes vendor bank accounts as 3.1 (agent, accountant, owner) |
| Replenishment | None sent. The reorder rule is the engine's own (4.6). Planning records are D3's |

The costing pass runs after setup (2.5) and costs the opening stock, so Start opens with nothing pending.

### 4.4 People

| Role | Code, name | At Start → Today (standard) | Small | Gross EUR/month |
| --- | --- | --- | --- | --- |
| Managing director | `DIRECTOR` "Juhataja" | 1 | 1 | 5,500–6,500 |
| Sales | `SALES` "Müügijuht" | 3 → 4 | 1 | 2,600–3,400 |
| Purchasing | `BUYER` "Ostujuht" | 1 → 2 | 1 | 2,600–3,200 |
| Warehouse | `WAREHOUSE` "Laotöötaja" | 5 | 2 | 1,700–2,100 |
| Shop | `SHOP` "Klienditeenindaja" | 1 | — | 1,600–1,900 |
| Office and finance | `OFFICE` "Kontor ja finants" | 2 | 1 | 2,000–2,800 |

So 13 people at Start and 15 at Today (small: 6 throughout). The second salesperson is hired in month *n*/3 and the
second buyer in month 2*n*/3; one warehouse worker leaves in month *n*/2 and is replaced the same month
(`resource.update` `blocked` after the last day). Resources are created with their role and calendar `STANDARD`,
`unitCost` by the formula of 3.2 and `unitPrice` equal to it; nobody books time. Payroll is `payroll@1` as in 3.3,
over these people.

### 4.5 What happens when

| When | Stage, lane | What |
| --- | --- | --- |
| Working days | 2, `purchases` | `parties@1`'s expense invoices as in 3.3: rent, electricity, telecom, accounting, legal, freight, insurance, waste and four software subscriptions (one in USD), with no stock |
| Working days | 2b, `stock` | The steps T1 to T12 below, in this order |
| After 2b | 2c | The costing pass (2.5) |
| Working days | 3, `bank` | As 3.3: customers pay by their payer profile (3.5), vendors are paid on the due date (USD vendors in USD) |
| Month ends, the 20th | 4, `close` | As 3.3 without project WIP: payroll, `DEPR`, USD revaluation dated the month end (only while a USD invoice or credit memo is open whose total at the month-end rate differs from its booked EUR amount; otherwise the kernel refuses it with `revaluation.nothing-to-revalue`, so it is not sent; DTE23), sent on the next working day after that day's bank import (DTE31), VAT (`KMD`, and `VD` for the EU sales of goods), period close. Nothing in the close stage moves stock |

**The stock stage, step by step.** Each step is one plan or more, split by actor and at 250 steps.

| Step | When | What (actor) |
| --- | --- | --- |
| T1 Receive | Every working day | For every issued purchase order line with outstanding quantity whose expected date is on or before the day: `purchase.post-receipt` at the order line's location: into the item's home bin at `MAIN`, or at `PLANT` (no bins, D3), with new lots and serials (4.7) (agent). Every fourth purchase order (the 4th, 8th, …, counted from 1 in creation order; erratum DTE2) arrives in two parts: 50–70 % of each line on the expected date, the rest 3–8 working days later |
| T2 Purchase invoices | Every working day | Each receipt is invoiced 0–10 working days after it arrives (US vendors 2–10; drawn at the receipt): `purchase.post-invoice` with every line of the receipt matched by `receiptNo` and `receiptLineNo` for the line's **whole** received quantity, never part of a line. Document date the working day before, posting date the arrival day (agent). Price: the order price, except the price-difference lines of 4.7. US invoices in USD. If every receipt would be invoiced by Today, the latest receipt's invoice is held back, so a receipt is open at Today (DTE26) |
| T3 Return to a vendor | The 2nd working day of each month from Start's second month | One receipt line received 5–30 days earlier, fully invoiced, with at least 4 units on hand in its own lot or serials: `purchase.post-return-shipment` of 10–25 % of the line, at least 1 unit (accountant, reason "Damaged in transport"). On the next working day `purchase.post-standalone-credit-memo` with that return line (`returnShipmentNo`, `returnLineNo`) at the invoice price (accountant) |
| T4 New sales orders | Every working day | The day's quota of orders (4.9): `sales.create-order` with every line's `unitPrice` stated (agent). Customer by weight (4.8), 1–6 lines by `Choose(30, 25, 20, 12, 8, 5)`, items by popularity (4.7), quantity by the item's band (4.7). Location `MAIN`; every 10th quota order (DTE20) is a `SHOP` pick-up with `SHOP` items only. The run's first quota order goes to an EU customer, so a `VD` return is filed (DTE21). In D3 an order has products or accessories, never both: product orders are at `PLANT`, where MRP sees their demand (4b.6), accessory orders at `MAIN`. Requested date the next working day |
| T5 Release and ship | Every working day | `sales.release-order` of the orders created on the previous working day; then, for every released order line with outstanding quantity, oldest order first, `sales.post-shipment` of min(outstanding, available) picked by the rule of 4.6 (agent). A line with nothing available waits as a back order and is tried again every day |
| T6 Sales invoices | Every working day | Every shipment of the previous working day: `sales.post-invoice` with its lines (`shipmentNo`, `shipmentLineNo`) at the order's prices, posting date the day (agent). The day's own shipments stay shipped, not invoiced |
| T7 Customer returns | The 8th working day of each month from Start's second month | max(1, round(3 % of the previous month's shipments)) returns. Each takes a shipment line shipped 7–45 days earlier and already invoiced: `sales.post-return-receipt` of 1 to the line's quantity, with the lots or serials that line shipped, into bin `RET`, or for a `SHOP` pick-up at `SHOP` with no bin (erratum DTE8) (accountant, reason "Customer returned goods"); then, in the next plan, `sales.post-credit-memo` of the invoice with `lines`: the invoice line, the returned quantity, `returnReceiptNo` and `returnLineNo`, reason "Goods returned" (accountant) |
| T8 Transfer to the shop | Every Thursday, or the next working day | `stock.post-transfer` `MAIN` → `SHOP` of every `SHOP` item whose `SHOP` on-hand stock (open `SHOP` orders not subtracted; DTE19) is below its target (4.6), up to the target (owner) |
| T9 Damaged goods | The 10th working day of each month | `stock.post-issue` at `MAIN` of 1–3 units of one item, in a single line from a single bin (erratum DTE16): the item drawn among those with a row holding the quantity, the row the first such in the picking order of 4.6 (FEFO; DTE36), offset account 4000 (owner, reason "Damaged in the warehouse") |
| T10 Bin moves | The last working day of each month | `stock.move-bins` at `MAIN`: everything in `RET` back to its home bin, and 2–5 items moved to the next `A` bin in bin order (`A-24` wraps to `A-01`), which becomes their home bin (owner; erratum DTE6) |
| T11 Counts | The last working day of March, June, September and December | `stock.post-count` at `MAIN` for a quarter of the items (quarter q = 0–3 of the year: the items at 0-based position p in item number order with p mod 4 = q; erratum DTE7) and at `SHOP` for every `SHOP` item; `countDate` the posting date, `countedBy` [the accountant], reason "Quarterly count" (owner). Lines per (bin, lot, serial) with on hand above 0 in the model, with `expectedQuantity` from the model and `countedQuantity` by 4.6. In D3 also at `PLANT`: a quarter of the components the same way, skipping any with an open reservation; made items are not counted |
| T12 Purchase orders | Every working day | The reorder rule (4.6): `purchase.create-order` per vendor for the items at or below their reorder point, at the vendor's price, `expectedDate` = order date + the vendor's lead time; then, in the next plan, `purchase.issue-order` of each (agent) |

### 4.6 The quantity model

The engine keeps, per (item, location, bin, lot, serial), the quantity on hand. It changes only by the committed
results of the engine's own plans (in D3 also the follow-ups of an acceptance), applied after each plan of the serial
stage in engine order. The engine never reads stock to decide (decision 27).

- **Available** = on hand − reserved for production (D3, 4b.7) − what earlier lines of the same plan already take.
  Inbound lines of a plan do not count until the plan has committed.
- **The picking rule**, for every outbound line (shipment, transfer, return to a vendor, issue, count shortage, D3
  consumption): lots in the planning lot order (expiry date ascending, lots without expiry last, then the lot code
  ordinal: first expiry, first out), serials ordinal, and within a lot or serial the bins ordinal with `RET` last. One
  movement line per (bin, lot), with the serials listed.
- **The guard.** Before a plan is sent, every outbound line is checked against the model. A line above what is
  available stops the run with `demo.insufficient-stock` (args `item`, `location`, `bin`, `lot`, `requested`,
  `available`), and nothing of the plan is sent. It guards the scenario's own code: a correct module never triggers
  it.
- **Home bins and shop targets.** Each item has a home bin at `MAIN`: `B` bins for items with a unit cost of
  EUR 50 or more, else `A` bins, assigned in item order and shared: the k-th `A` item (0-based, item number order)
  gets `A` bin (k mod 24) + 1, and the k-th `B` item `B` bin (k mod 6) + 1 (erratum DTE6). Receipts go to the home bin,
  returns to `RET` (a `SHOP` return stays at `SHOP`, DTE8). The `SHOP`
  target of a `SHOP` item is 7 working days of its planned `SHOP` demand, rounded up to whole packs (erratum DTE19).
- **The reorder rule** (per item at `MAIN`). *r* = the item's planned demand per working day: its popularity's share
  of the month's order quota (4.7, 4.9) times its band's mean quantity, for the orders at `MAIN` and, for a `SHOP`
  item, also those at `SHOP`, which T8 refills from `MAIN`. Reorder point = *r* × (the vendor's lead time
  + 5 working days) + the band's maximum line quantity; order-up-to = reorder point + 20 × *r*, and at least twice the
  band's maximum (erratum DTE17). Available at `MAIN` is its on hand less what the open order lines of `MAIN` and of
  `SHOP` still want (DTE33). When available + open purchase quantity is at or below the reorder point, the engine
  orders (order-up-to − available − open), rounded up to the item's pack size; when one item of a vendor reaches its
  reorder point, every item of that vendor is topped up to its order-up-to level in the same way. The
  demand is the engine's plan, never a read (decision 29).
- **Counts.** Per counted row, counted = the model's quantity + Δ, with Δ drawn from stream `trading/count` by
  `Choose(90, 4, 3, 2, 1)` for 0, −1, +1, −2, +2, and never below 0. Serial items and lots with an expiry date always
  count Δ = 0: a surplus serial would be a unit no one received. Only rows with a quantity above 0 are counted, so a
  surplus is always on an existing row and needs no `unitCost`; none is stated. **Forced difference:** if every Δ of
  a count's location came out 0, the first counted untracked row (item number order) with at least 2 on hand gets
  Δ = −1, so every count has a difference.
- **Check.** At Today the model equals `stock.on-hand` row for row, and every serial is on hand at most once (V15).

### 4.7 Items, prices, lots and serials

| Group (item no.) | Standard | Small | Unit | Unit cost EUR | Method | Tracking | Pack | Line quantity |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Cables and adapters (`CBL-001` …) | 40 | 8 | PCS | 1.20–9.00 | average | — | 10 | 10–20 (DTE39) |
| Peripherals (`PER-…`) | 35 | 7 | PCS | 6.00–45.00 | average | — | 5 | 2–8 (DTE39) |
| Storage media (`STO-…`) | 20 | 4 | PCS | 8.00–95.00 | FIFO | — | 5 | 2–8 (DTE39) |
| Office supplies (`OFF-…`) | 30 | 6 | BOX | 2.50–40.00 | average | lot for the lowest-numbered 5 (small 1), no expiry | 10 | 10–20 (DTE39) |
| Batteries and toner (`CON-…`) | 10 | 2 | PCS | 4.00–80.00 | FIFO | lot with expiry | 10 | 5–15 (DTE39) |
| Docks and displays (`DSP-…`) | 15 | 3 | PCS | 70.00–320.00 | average | serial for the lowest-numbered 8 (small 2) | 1 | 1–3 (DTE39) |

So 150 items (120 average, 30 FIFO; 15 lot-tracked, 10 of them with expiry; 8 serial-tracked) and 30 in the small
scale (24 average, 6 FIFO; 3 lot-tracked, 2 with expiry; 2 serial-tracked). Every 4th item of the groups `CBL`, `PER`
and `OFF` (by number) is also a `SHOP` item: 25 standard (10, 8, 7), 4 small (2, 1, 1).

- **Descriptions** come from a hand-written list in the repository (`Data/trade-items.txt`: generic product words
  per group, no brand names).
- **Costs and prices.** Each item's unit cost at Start is drawn in whole cents in its band. Its list price is
  cost × a markup drawn in whole percent from 135–180 %, rounded to EUR 0.10 and less 0.01. `SHOP` sales are at list
  × 1.10, rounded to EUR 0.01, midpoint away from zero (erratum DTE9). Purchase and list prices rise 3 % every January (rounded as above). Between Januaries, a vendor's price for
  an item moves by −2 % to +2 % at the start of each quarter. A US vendor's price is in USD: the EUR cost ÷ 0.92 ×
  1.05, rounded to USD 0.01.
- **Price differences.** On a matched invoice, every seventh line in engine order, and the first matched line of a
  FIFO item in each month for which a `CA` line of that month is certain (DTE41), is priced 1–3 % (whole percent) over the order price, rounded to 0.01. Quantities are
  whole and prices have two decimals, so the difference is never 0 and the price-difference movement exists when the
  item is on hand.
- **Popularity.** Each item has a weight drawn from {1, 2, 3, 5, 8} by `Choose(30, 30, 20, 12, 8)` (stream
  `trading/items`). Lines pick items by weight.
- **Vendors per item.** Each item has one vendor, fixed at creation by group: `CBL` and `OFF` from Estonian vendors,
  `PER` and `STO` from Finnish and Swedish ones, `CON` from the Latvian one (small: the Swedish one; DTE41), `DSP` from
  the US ones. Lead time per vendor in working days: EE 2–4, FI, LV and SE 4–8, US 15–25.
- **Lots.** The opening stock of every `CON` item that has opening stock comes in two lots of half the quantity
  each: lot 1 received Start − 180 days, lot 2 Start − 90 days, so their expiry dates differ by exactly 90 days and
  the first shipment of a `CON` item proves first expiry, first out. Both are opening stock, on the opening receipt
  dated Start against 2900 (erratum DTE4). Code `L{yyMMdd}{nn}`: the lot's receipt date and the receipt line. A `CON` lot's expiry date is the receipt date + the item's shelf life, drawn in whole days from
  540–1,095.
- **Serials.** `{itemNo}-{nnnnnn}`, ascending per item across all receipts.

### 4.8 Parties

| Parties | Standard | Small |
| --- | --- | --- |
| Customers | 50 at Start, 2 new a month: 98 in all | 12 at Start, 1 new a month: 15 |
| Customer countries | EE, FI, LV, SE by `Choose(70, 12, 8, 10)`; the EU ones with VAT numbers by 5.2, so their sales are intra-EU supplies of goods on the `VD` list | the same, with at least one EU customer |
| Goods vendors | 12 at Start (EE 5, FI 2, LV 1, SE 2, US 2), one more in months 5, 11, 17 and 23 (EE, SE, EE, FI): 16 | 4 (EE 2, SE 1, US 1) |
| Expense vendors | 12 (rent, electricity, telecom, accounting, legal, freight, insurance, waste, four software of which one in USD) | 6 (rent, electricity, telecom, accounting, freight, one software) |
| Contacts | One per customer (`contact.create`, `contact.link-party`) | the same |

Payment terms are 14 days for Estonian parties and 30 for the others. Customers have the payer profiles of 3.5.
Customers are picked for orders by a weight drawn from {1, 2, 4, 8} by `Choose(40, 30, 20, 10)`. Identifiers, names
and bank accounts follow 5. US vendors are `FOREIGN`, in USD, without a VAT number. Their goods invoices take the
tax category `OUTSIDE-SCOPE`, because the EE pack has no `FOREIGN` mapping for goods (erratum DTE24); import VAT
through customs is not modelled (12).

### 4.9 Volumes

Counts are quotas, as in 3.4. *g*(i) = 1.10^(i/12) is growth, *i* the months since Start (0 in Start's month); the season *s*(m) is 1.4 in November and December, 0.8
in June, July and August, and 1.0 otherwise. In Today's month a monthly quota is taken pro rata to the working days up
to Today.

| What | Rule | Standard (Today 4 Dec 2026) | Small |
| --- | --- | --- | --- |
| Items | 4.7 | 150 | 30 |
| Locations, bins | 4.3 | 2, 31 bins | 2, 31 bins |
| Customers / vendors / contacts | 4.8 | 98 / 28 / 98 | 15 / 10 / 15 |
| People (resources) | 4.4 | 16 created, 1 blocked | 6 |
| Sales orders | round(*k* × *g*(i) × *s*(m)); *k* = 230, small 20 | **6,229** (exact) | **73** (exact) |
| Sales order lines | 1–6 a order | 15,000–16,600 | 150–220 |
| Shipments | One per order on its release day if anything is available, plus one per later back-order shipment | 6,000–7,000 (orders created on Today are not yet released) | 65–85 |
| Sales invoices | One per shipment of an earlier working day | 6,000–7,000 | 60–85 |
| Customer returns and their credit memos | T7 | 160–220 each | 2 each (Oct, Nov) |
| Purchase orders | The reorder rule | 500–800 | 12–30, at least one in USD |
| Purchase receipts | One per order, two for every fourth (split) order | 600–1,000 | 12–35, at least one split order |
| Matched purchase invoices | One per receipt arrived 0–10 working days before | 590–1,000 | 10–35, at least one in USD |
| Lines with a price difference | 4.7 | 1 in 7 lines, plus one FIFO line a month | at least 2, one of a FIFO item |
| Returns to vendors and their credit memos | T3 | 24 each | 3 each (Oct, Nov, Dec) |
| Transfers to `SHOP` | T8 | 90–105 (on Thursdays when a `SHOP` item is below its target; at least one a month) | 10–14, at least one a month |
| Bin moves | T10 | 24 | 3 |
| Damaged goods issues | T9 | 24 | 3 |
| Counts | T11 | 16 (8 quarter ends × 2 locations) | 2 (30 Sep 2026) |
| Expense purchase invoices | 4.5 | 280–320 | 15–25 |
| Payroll journals, `DEPR` postings, VAT returns, closed months | As 3.4 | as 3.4 | as 3.4's small table |
| Commands in all (engine plans) | — | 33,000–45,000 in 4,000–6,500 plans | 700–1,200 |
| Costing worker commands | The costing pass | at least one `CA` entry a month with a non-zero FIFO adjustment | at least one |

**Financial shape** (checked by DD88; calibration targets, which D2 may revise by an erratum as D1 did in 3.8):

| Measure | Standard | Small |
| --- | --- | --- |
| Revenue, first 12 months | EUR 2.0–3.2 million | — |
| Gross margin: (revenue − COGS) ÷ revenue, per full fiscal year | 28–38 % | 20–45 % |
| Result of each full fiscal year | profit, 1–10 % of revenue | −15 % to +25 % of revenue |
| November and December revenue ÷ the average month of the same fiscal year | at least 1.2 | — |
| Stock turnover: COGS of the last 12 months ÷ the inventory account at Today | 5–12 | — |

### 4.10 Stories every run contains

| Story | What happens (the small run's dates are in DD89) |
| --- | --- |
| **Split delivery** | A purchase order received in two parts on two days, each receipt invoiced on its own |
| **Price difference** | A matched invoice line priced over the order: the GRNI line clears the receipt's value, the difference goes to 4000 with the vendor, and the share still on hand moves to stock as a `price-difference` movement. For a FIFO item, the costing pass then gives that share from the receipt's own layer |
| **USD purchase** | A US vendor's order received at the receipt day's rate and invoiced later at another rate: the difference is part of the price difference (`orders.md`, *Exchange rates*); revalued at month end while open, realised on payment |
| **Back order** (forced) | On the first working day of Start's second month, T4 adds one order (the day's quota is unchanged) for the `MAIN` item with the smallest available quantity above 0 among items with an open purchase order, for its available quantity + half its open purchase quantity (rounded up to whole units); if no item has an open purchase order, the `MAIN` item with the least available stock (DTE22). It ships in part on release and the rest after the receipt |
| **Customer return** | Goods returned into `RET` with the shipped lots or serials, credited by a partial credit memo naming the return line; `RET` emptied by the month's bin move |
| **Return to a vendor** | Damaged goods sent back from their receipt's lot, credited by the vendor's credit memo matched to the return line |
| **Count** | Quarterly counts with differences (at least one per count, 4.6), posted at their value against 4000 |
| **Shop** | Weekly transfers to `SHOP` and pick-up orders shipped from it |
| **First expiry, first out** | Shipments of a lot-tracked `CON` item take the lot with the earliest expiry date first; the two opening lots (4.7) make it visible in every run |
| **Costing** | FIFO items have non-zero adjustments (`CA` entries by `inventory.costing`); average items have none; no month closes with `cost.pending` |
| **Open documents at Today** | Receipts not yet invoiced (the last 0–10 working days), the day's shipments not yet invoiced, issued purchase orders not yet received, back orders |
| **Reopened month** | As 3.6, with the late subcontractor invoice replaced by a late freight invoice (an expense, no stock, in lane `purchases`; DTE27) and without the WIP step. No stock document is ever dated in a reopened month after its first close |
| **VAT, closed periods, bank inbox, USD** | As 3.6 |

### 4.11 Features that do not exist yet, and what stands in for them

As 3.7, and:

| Feature | Exists? | In `trading-company@1` |
| --- | --- | --- |
| Quote to sales order | No: an accepted quote is invoiced, it does not become an order | No CRM; orders are created directly (decision 30) |
| Sales-order reservations | No (orders open question 6) | The engine's model allocates stock to the oldest order first (4.6) |
| Replenishment | Planning exists (D3) | A reorder rule in the engine (4.6), so D2 does not depend on planning |
| A warehouse role in the dev seed | No | The owner posts transfers, bin moves, issues and counts (1.4, decision 32) |
| Import VAT and customs | No | Not modelled; US goods invoices take the tax category `OUTSIDE-SCOPE` (12, DTE24) |

### 4.12 D2 errata (tests)

Found while writing the D2 tests (#583), where the letter of section 4 is ambiguous or conflicts with itself
(DTE1–DTE16), while building D2 (DTE17–DTE30, reported by the implementer and checked against the tests), and in the
review of the D2 code (DTE31–DTE38) and the DD88 calibration (DTE39–DTE41). Ruled by the orchestrator on 7 Dec 2026; the text above is updated.

| Id | Was | Is | Why |
| --- | --- | --- | --- |
| DTE1 | The forced back order (4.10) and "the day's quota is unchanged" | The forced order comes on top of the quota: small 73 + 1 = 74 orders created (October 21), standard 6,229 + 1 | DD88's exact quota could be read either way |
| DTE2 | "Every fourth purchase order, in the order they were created" | The 4th, 8th, …, counted from 1 in creation order | 1st, 5th, … was also a reading |
| DTE3 | DD97: the manifest names `trading-company@1` and `trading@1` | The manifest names the scenario `trading-company@1` and no module | E10 keeps modules out of the manifest |
| DTE4 | Opening lots both dated 90 days before Start, expiries at least 90 days apart | Lot 1 received Start − 180 days, lot 2 Start − 90 days; each expires at its receipt date + the item's shelf life, so exactly 90 days apart. Both are opening stock, on the opening receipt dated Start against 2900 | With one receipt date and one shelf life per item, the two expiries were equal |
| DTE5 | "The 10 % of items with the highest numbers start with none" | floor(10 % × group size), which can be 0 (none in the small scale; standard 14). The two-lot `CON` rule and the US-item rule apply only to items with opening stock | The rounding was undefined and conflicted with "every `CON` item has two lots" |
| DTE6 | Home bins "assigned in item order"; T10 moves to "another free `A` bin" | Bins are shared: the k-th `A` item (0-based, item number order) gets `A` bin (k mod 24) + 1, `B` the same with 6 bins. T10 moves an item to the next `A` bin in bin order, wrapping; "free" is dropped | About 120 `A` items share 24 `A` bins at standard scale, so no bin is free |
| DTE7 | Lot tracking "for 5 (small 1)", serials "for 8 (small 2)"; counts "a quarter of the items" | The lowest-numbered 5 `OFF` items (small 1) are lot-tracked and the lowest-numbered 8 `DSP` items (small 2) serial-tracked. Quarter q = 0–3 of the year counts the items at 0-based position p in item number order with p mod 4 = q | Which items was unspecified, and 30 or 150 items do not split evenly into quarters by share |
| DTE8 | Customer returns "into bin `RET`" | A `SHOP` pick-up's return is received at `SHOP`, with no bin; a `MAIN` return into `RET` | `SHOP` has no bins |
| DTE9 | `SHOP` sales at "list + 10 %" | list × 1.10, rounded to EUR 0.01, midpoint away from zero | The rounding was undefined |
| DTE10 | The financial shape "per full fiscal year" in both columns of 4.9 | The small run has no full fiscal year, so its financial shape is not checked; only the standard run's is | A check over no year proves nothing |
| DTE11 | DD96: V5 on `local` "reported, not failed" | Withdrawn with #581: V5 on `local` is an ordinary check; a finding fails it (status `failed`), the run's `passed` is false and the exit code is 1. There is no `reported` status | The exemption covered a fault in the rebuild, which #581 fixed |
| DTE12 | DD92: "a test version of `trading@1`" | A test add-on module in lane `stock`, planned after `trading@1` | There is no seam for a variant of a built-in module; an add-on uses the same engine guard |
| DTE13 | DD92 "its third day", DD95 "its 20th day" | The 3rd working day (Thu 3 Sep 2026) and the 20th working day (Mon 28 Sep 2026) | Calendar days were also a reading |
| DTE14 | `demo.insufficient-stock` and `demo.costing-timeout` args named only | `bin` and `lot` are always present, empty when null; `requested` and `available` are invariant decimals; `pending` lists the item numbers (or orders) with their blocker code | The tests pin the formats |
| DTE15 | DD87: "waited for quiescence" | The evidence is what the proxy sees: the `cost.pending` reads between stages and the `simulate` POST | The generator's wait is not otherwise observable on `api` |
| DTE16 | T9: "1–3 units of one item" | A single line from a single bin | Several bin lines were also a reading |
| DTE17 | Reorder point *r* × (lead time + 5); order-up-to = reorder point + 20 *r*; per item | The reorder point adds one band-maximum line; order-up-to is at least twice the band maximum; when one item of a vendor is at or below its reorder point, one order to that vendor tops up every item of the vendor that is below its order-up-to level, in pack sizes | In the small scale an item's daily demand is a fraction of one order line, so the spec's point is below a single line and nearly every second order would ship in parts; per-item orders would place two to three times the purchase orders of 4.9 |
| DTE18 | Opening at `MAIN` 30–60 days of demand; US items at reorder point + 5 days | One extra band-maximum line at `MAIN`; US items at reorder point + 10 days | The same small-scale demand: without the extra line the first orders ship in parts at once; with + 5 days a US item (lead time 15–25 days) can reach its reorder point only after its first order should have arrived |
| DTE19 | `SHOP` target 7 days of demand; T8 when `SHOP` stock is below it | The target is rounded up to whole packs; the trigger uses `SHOP`'s on-hand stock and does not subtract open orders | A transfer of part of a pack is not how a shop is filled; open `SHOP` orders are shipped from `SHOP` the next day, and subtracting them as well would transfer them twice |
| DTE20 | "10 % of orders are `SHOP` pick-ups" | Exactly every 10th quota order | A share drawn per order makes the small run's `SHOP` count vary with the seed (0 to 15 of 74); every 10th gives the exact count DD88 can check |
| DTE21 | Customers by weight only | The first quota order goes to an EU customer | With few EU customers by weight, a small run can have no EU sale, and then no `VD` return is filed for V4 and the smoke list |
| DTE22 | The forced back order takes an item with an open purchase order | If no item has a late open purchase order, the item with the least available stock (the filter and the quantity are in DTE34) | Lumpy demand in the small scale can leave no item with an open purchase order arriving after the release day, and the story must still happen |
| DTE23 | A USD revaluation every month end | Only while a USD invoice or credit memo is open whose total at the month-end rate differs from its booked EUR amount; otherwise the kernel refuses it with `revaluation.nothing-to-revalue`, so it is not sent. A vendor's credit memo for a return (T3) is never paid out, so it stays open and is revalued every month end. The amount is compared with the booked one, not the last revaluation's, because a revaluation reverses itself the next day | Goods from the US vendors come and go, so many month ends have nothing open; and the kernel's rule (`ledger` revaluations, period-close decision 13) is the booked amount |
| DTE24 | US goods invoices take the pack's `FOREIGN` mapping | Tax category `OUTSIDE-SCOPE` | The EE pack has no `FOREIGN` mapping for goods: import VAT is on the customs declaration (not modelled, 12), and the posting would be refused |
| DTE25 | The first matched line of a FIFO item each month has a price difference | Only once its receipt layer has been taken from, so a `CA` entry follows the same month; in the small run only November | A difference on an untaken layer only revalues the layer, so no `CA` entry follows and DD98 has nothing to check. Superseded by DTE41 |
| DTE26 | Receipts invoiced 0–10 working days after arrival | If every receipt would be invoiced by Today, the latest receipt's invoice is held back. "Today" here is the last stock day: Today, or the last working day before it when Today is not a working day (the stock stage runs on working days only) | With some seeds every draw falls due by Today, and then GRNI and `purchase.received-not-invoiced` are empty at Today (DD96 on `local`, the smoke list) |
| DTE27 | The late invoice of the reopened month, lane not stated | Lane `purchases` | It is a vendor's expense invoice, booked by the agent like the other expense invoices of 4.5; it moves no stock |
| DTE28 | On `api`, wait after "every stage that would get a costing pass" | After every stock stage, also one that moved nothing | Over `api` the generator cannot see whether the server's workers still have work from an earlier stage; a stage that moved nothing can still leave pending items (DD87 failed without the wait) |
| DTE29 | A rerun hands the duplicates' stored events to the workers again | Their period events (`period.opened`, `period.soft-closed`, `period.reopened`) are not handed again; their stock and cost events are | A period event makes the workers retry everything pending, which on a resume would cost a later day's movements at the earlier pass's instant (DD95) |
| DTE30 | V14 simulates `cost.adjust` "up to its newest movement" | Without `toVersion`; a `toVersion` of the newest version is refused `cost.version-invalid` when costing is up to date | The kernel refuses a stated version it has already passed, so the check would fail on a correct run |
| DTE31 | The USD revaluation in the close stage of the month end | The trading company sends the revaluation dated the month end on the next working day, after that day's bank import | A payment dated on the month's last working days is imported the next working day; a revaluation sent before it holds an invoice that is paid by the month end, and the period close then refuses it (the standard run's May 2025) |
| DTE32 | `max-stock-plans-a-day`: "the run stops before the stage is sent" | The add-ons' stock plans are counted before the stage is sent; the scenario's own are decided one at a time after the one before it applied (decision 36), so they are counted as they are decided and the run stops before the 361st is sent | A plan decided after the one before it cannot be counted before the first is sent |
| DTE33 | The reorder rule's "available" at `MAIN` | `MAIN`'s on hand less what the open order lines of `MAIN` **and of `SHOP`** still want, plus the open purchase quantity | `SHOP` is filled from `MAIN` (T8), so the shop's open orders are `MAIN`'s demand too; without them `MAIN` runs short for the next transfer |
| DTE34 | The forced back order (DTE22) | Among the `MAIN` items that are not `SHOP` items and have available stock above 0: those with an open purchase order whose next receipt comes after the release day, for available + half the open purchase quantity (rounded up); if there is none, the item with the least available stock, for available + what lifts it to its order-up-to level (plus its open `SHOP` orders, less its open purchase quantity), so T12 orders it the same day and about half of the order waits for that receipt | A `SHOP` item's stock is moved by T8, and an order whose receipt comes before the release ships in one part; the fallback needs a quantity that makes it a back order |
| DTE35 | Every 7th matched line has a price difference (4.7) | Except a line of a FIFO item whose receipt layer has not been taken from yet; the counter still counts it | As DTE25: an untaken layer would only be revalued, with no `CA` entry. Superseded by DTE41 |
| DTE36 | T9: one item, one line from one bin (DTE16) | The item is drawn among the untracked and lot items (not serial items, not the back-ordered item) with a row outside `RET` holding the quantity; the row is the first such in the picking order of 4.6, so damaged goods come from the lot that expires first | Every outbound line follows the picking rule (FEFO); a row drawn at random could take a later lot before an earlier one |
| DTE37 | The smoke list's "`sales.open-order-lines` (a back order)" | A line that has shipped in part and still has a quantity to ship | What a back order looks like in the list was not said |
| DTE38 | V14: "on `local` and `memory` a second costing pass over the whole run commits nothing" | V14's simulation of `cost.adjust` for every item and location is the second pass on every target, `verify` alone included: a pass decides per item and location exactly what the simulation decides, and the simulation commits nothing whatever it finds | Running the workers in `verify` would write to the target whenever costing was behind, and `verify` writes nothing (7) |
| DTE39 | 4.7's line quantities: `CBL` and `OFF` 10–60, `PER` and `STO` 2–20, `CON` 5–40, `DSP` 1–6 | `CBL` and `OFF` 10–20, `PER` and `STO` 2–8, `CON` 5–15, `DSP` 1–3 (each inside its old band); stock targets follow, as they derive from the band | The old bands gave about EUR 740 a line and EUR 5.6 million in the first 12 months, against 4.9's EUR 2.0–3.2 million for a 15-person wholesaler. Ruled by the orchestrator on 7 Dec 2026 |
| DTE40 | The smoke list's back order (DTE37) at Today | On the last stock day (Today, or the last working day before it when Today is not a working day; as DTE26), if no sales line would be left shipped in part with a quantity still to ship, the first line (oldest order first) that would ship in full and whose last pick is of at least 2 units without serials ships that last pick one unit less; its rest ships after Today | With the bands of DTE39 stock rarely runs short, so a back order at Today was luck; as DTE26 does for receipts, this keeps one open without changing any count |
| DTE41 | A FIFO line's price difference (DTE25, DTE35): only once its receipt layer has been taken from; `CON` from the Latvian vendor and the US ones (USD) | A FIFO line (the month's first and every 7th) gets a price difference only when a `CA` line for the item in that month is certain: (a) a shipment of it earlier this month was costed at least EUR 0.05 off its provisional, or (b) its first shipment today, after the invoice, will be, with this difference on the invoiced receipt's layer. The run replays the kernel's FIFO costing from the committed movements: a layer per inbound line, takes oldest first rounded to the cent, a purchase return first from its own receipt's layer, a sales return or transfer-in at the actual cost of the line it follows, a price difference on its receipt's layer; and the provisional value of a shipment line as round(stream value × quantity ÷ on hand). (b) is not used on T3's day, whose returns run between T2 and T5, nor on the last stock day (DTE40). `CON` is bought from the Latvian vendor only (small: the Swedish one), in EUR; the counter of the 7th line still counts a skipped line | The kernel revalues only the share on hand and books the consumed share to 4000, so a `CA` line follows only when a shipment's actual cost differs from its provisional; "layer taken" held by chance. A USD invoice of a FIFO item is a price difference by its rate alone, in a month the run cannot choose, so FIFO items are bought in EUR; the USD story stays with `DSP`. The replay leaves out what the scenario never posts (late-cost rule 2, landed costs, specific and standard items, method changes, reversals of a follows line); the EUR 0.05 margin covers any cent it might place differently |

## 4b. Scenario `manufacturing-company@1` (increment D3)

An office furniture maker, "Tähesaju Mööblitehas OÜ" by default (`--company-name`), with 22 to 25 people and two
years of history. It makes desks, shelving, cabinets and monitor arms from bought steel tubes, sheet steel, boards and
hardware in its plant `PLANT`, and sells them, with some bought accessories from its warehouse `MAIN`, to businesses in
Estonia, Finland, Latvia and Sweden, in EUR (the products to Estonian businesses only, DME18). The scenario exercises, as merged on main (23ea3a50):
- work centers with rate versions and overhead rules;
- BOMs on two levels and routings, with versions;
- standard cost: versions, planned costs, roll-up, activation and the yearly revaluation;
- the weekly MRP run (`planning.proposals`) saved and accepted, whose follow-ups create the production and purchase
  orders;
- production orders: release with reservations, consumption, time, output, close, and a reversal;
- WIP, the two costing workers and the variance settlement.

`manufacturing-company@1` = `company@1`, `parties@1`, `people@2` (role table of 4b.3), `trading@1` (parameters of
4b.4), `manufacturing@1`, `bank@1`, `payroll@1`, `month-end@1`. `manufacturing@1` depends on `trading@1` (4.2). It uses
trading's party directory, quantity model, receiving, purchase invoicing and selling. It adds the plant, the master
data, planning and production.

### 4b.1 The commands it uses

Every command below exists on main today (`docs/system/reference/`). The engine sends none that does not.

| Area | Commands (actor) |
| --- | --- |
| Master data | `item.create` (owner); `work-center.create`, `work-center.update` (rate versions); `overhead-rule.set`; `bom.save-version`, `bom.certify`, `bom.close-version`; `routing.save-version`, `routing.certify` (owner) |
| Standard cost | `standard-cost.create-version`, `standard-cost.set` (planned costs of bought components), `standard-cost.roll-up`, `standard-cost.activate` (owner) |
| Planning | `planning.set-item-parameters`, `planning.set-sourcing`, `planning.save-proposals`, `planning.accept-proposals` (owner); the read `planning.proposals` (4b.6) |
| Orders from planning | `production.create-order` and `purchase.create-order` as **follow-ups of the acceptance** (its sync reactor, same plan, same actor); `purchase.issue-order` (agent) |
| Production | `production.release-order`, `production.post-consumption`, `production.post-time`, `production.post-output`, `production.close-order`, `production.reverse-posting` (owner) |
| Costing | `cost.adjust` (`inventory.costing`), `production.adjust-cost` and `production.settle-variances` (`manufacturing.costing`): the costing pass (2.5), never sent by a demo actor |
| From `trading@1` | `purchase.post-receipt`, `purchase.post-invoice` matched to receipts, `sales.create-order`, `sales.release-order`, `sales.post-shipment`, `sales.post-invoice` (agent); `stock.post-receipt` (opening), `stock.post-count` (owner) |
| From the pack (not sent) | `manufacturing.set-posting-setup` for `GOODS` and `PRODUCTS` (WIP 1520, every variance 4050, abnormal loss 4070, cost difference 4050), `manufacturing.set-settings` (applied labour and machine and capitalisation 4400), the `PRODUCTS` inventory setup as of pack version 18 (1530, adjustment and standard revaluation both 4080, PPV 4040) and order setup (COGS 4030), and the series `MO`, `MP`, `SV`, `PLN` |

### 4b.2 What does not exist, and what stands in for it

| Wanted | On main? | In `manufacturing-company@1` |
| --- | --- | --- |
| A command that runs MRP and saves its result | No, by design (`planning.md` decision 4: no handler runs the planner; a schedule's `PlanningProposalsInput` reads and saves) | The engine reads `planning.proposals` and saves what it returns with its `basis`: the named read exception of 1.2 (decision 31). No schedule is used (decision 11) |
| A "finish" command for a production order | No; the last output and `production.close-order` finish an order | Final output, then `production.close-order` on the next working day (4b.7) |
| A production or warehouse role in the dev seed | No | The owner sends every production, planning and standard-cost command (decision 32) |
| Shop-floor time by person | No: `production.post-time` takes hours per operation, not a person | Hours per operation; payroll stays the aggregated journal of 3.7, and `production.absorption` shows labour absorbed against it |
| Re-settling a closed order's variances when a late cost notice reaches it | Until #598, the worker settled at close, and again only for a subcontract invoice on a closed order (`ProductionCostingWorker`); a later part-C notice left the order listed by `production.variance-unsettled` until someone sends `production.settle-variances` | Avoided by design: components are bought at their order price in EUR, and orders close only after the pass that costed every consumption (4b.8, decision 34). Reported to the manufacturing owner; fixed by #598 (`manufacturing.md` decision 93: the worker settles a closed order again at once). The avoidance stays, because DD112 checks it |
| Sales-order reservations, capacity planning | No | The engine's model allocates stock; MRP plans without capacity, as the planning spec says |
| Subcontracting, co-products, cycles, `specific` items, actual-cost outputs | Yes (M3, M3b, M4) | Not used in `@1`: every made item is `standard`, and the production graph has no cycle (12) |

### 4b.3 Setup and people

**Setup** follows 4.3 (company, packs, access, bank, `MAIN` with bins, opening balances, `DEPR` with a machinery group
of 84 months, parties), and adds, in this order (owner):
1. `location.create` `PLANT` "Tootmine", without bins.
2. The items of 4b.4 (`item.create`): made items `standard`, group `PRODUCTS`; components and accessories `GOODS`.
3. Work centers (`work-center.create`) with their first rate version valid from Start, and one `overhead-rule.set` per
   work center (`work-center-hour`, `variable`, valid from Start, absorption account 4400).
4. Per made item, BOM version `V1` (`bom.save-version`, `validFrom` = Start, kind `standard`) and routing version `V1`
   (`routing.save-version`, `standardLotSize` 20), then `bom.certify` and `routing.certify`. Frames before the
   products that use them.
5. Standard cost: `standard-cost.create-version` `STD-{yyyy}` (the year of Start; effective Start); `standard-cost.set`
   of every bought component's planned cost (element `material` = its sourcing price); `standard-cost.roll-up` of
   every product (which rolls the frames too); `standard-cost.activate` of every made item, `postingDate` Start.
6. Planning: `planning.set-item-parameters` at `PLANT` for every made item and every component (replenishment
   `production` or `purchase`, safety stock by 4b.4), and `planning.set-sourcing` for every component (4b.4).
7. Opening stock (`stock.post-receipt`, offset 2900): components at `PLANT` for 15–30 working days of their standard
   demand (the shortage story's component a single pack, 4b.10, DME19); products at `PLANT` for 5–10 days, **without `unitCost`** (a standard item is valued by its rule);
   accessories at `MAIN` as in 4.3.

**People** (`people@2`, as 4.4): `DIRECTOR` "Juhataja" 1; `PLANTMGR` "Tootmisjuht" 1; `OPERATOR` "Operaator" 11 → 13
(gross 1,900–2,500); `SALES` "Müügijuht" 3; `BUYER` "Ostujuht" 1; `WAREHOUSE` "Laotöötaja" 3; `OFFICE` "Kontor ja
finants" 2 → 3. So 22 at Start and 25 at Today; the small scale has 8 (1, 1, 3, 1, 0, 1, 1).

### 4b.4 Items, structures and rates

| Kind | Standard | Small | Method, group | Tracking |
| --- | --- | --- | --- | --- |
| Products | 10: `DESK-120`, `DESK-140`, `DESK-160`, `SHELF-080`, `SHELF-100`, `CAB-2`, `CAB-3`, `MARM-1`, `TABLE-080`, `STAND-1` | 4: `DESK-120`, `DESK-140`, `SHELF-080`, `CAB-2` | standard, `PRODUCTS` | — |
| Frames (subassemblies) | 3: `FRAME-120`, `FRAME-140`, `FRAME-160` | 2: `FRAME-120`, `FRAME-140` | standard, `PRODUCTS` | — |
| Components | 36: tubes and sheet (`M`, `KG`), boards (`PCS`), hardware (`BOX`), paint powder (`KG`); units upper case, as `item.create` requires (DME20), packaging (PCS), and `TRAY-01`, the cable tray of the BOM change story | 12 | 28 average and 8 FIFO (the tubes, sheet and boards), `GOODS`; small 9 and 3 | 4 paint and glue items lot-tracked with expiry (365 days); small 1 |
| Accessories (resale) | 20 at `MAIN`, from the bands `CBL`, `PER` and `OFF` of 4.7 | 6 | average, `GOODS` | — |

- **BOMs** (standard kind, per one unit). Desks: their frame 1, a top board 1, hardware, four glides and a box.
  Shelves, cabinets, arms, tables and stands: tubes or sheet, hardware, paint powder (except desks) and a box, 4–7
  lines. Frames: tube 4.0–6.5 m, welding wire and paint powder, 3–4 lines. `quantityPer` in the component's unit
  (3 decimals for `M`, `KG` and boxes), `scrapPercent` 0–3, `abnormalTolerancePercent` 5, `overOutputTolerancePercent` 0.
  The graph has two levels and no cycle.
- **Routings.** Frames: `CUT`, `WELD`, `PAINT`. Desks: `ASSY`. Shelves, cabinets, arms, tables and stands: `CUT`,
  `WELD`, `PAINT`, `ASSY`. `setupHours` 0.25–1.00, `runHours` 0.10–0.25 per unit (DME34), `crewSize` 1 (2 at `ASSY` for
  cabinets), `abnormalTolerancePercent` 25.
- **Work centers** (`internal`), rate versions valid from Start, raised 4 % every 1 January (`work-center.update`):

  | Code, name | Labour EUR/h | Machine EUR/h | Overhead rule (EUR/h) |
  | --- | --- | --- | --- |
  | `CUT` "Lõikus" | 30.00 | 12.00 | `OH-CUT` 6.00 |
  | `WELD` "Keevitus" | 32.00 | 8.00 | `OH-WELD` 7.00 |
  | `PAINT` "Värvimine" | 28.00 | 15.00 | `OH-PAINT` 8.00 |
  | `ASSY` "Koostamine" | 27.00 | 0.00 | `OH-ASSY` 4.00 |

- **Planning parameters** at `PLANT`: made items `replenishment` `production`, `leadTimeDays` 2 (frames) or 3
  (products), `safetyStock` 10–30 for products (by popularity) and 0 for frames, `minimumQuantity` 20,
  `orderMultiple` 10. Components: `safetyStock` 10 working days of standard demand for the FIFO ones, else 0.
- **Sourcing.** Every component has one vendor (8 of them a second one 2 % dearer), EUR only, `unitPrice` its cost,
  `leadTimeDays` 3–12, `minimumQuantity` its pack (standard scale: 15 working days of its standard demand at Start in
  whole packs, at least one pack; DME30) and `orderMultiple` its pack. Prices rise 3 % every 1 January (a new
  `planning.set-sourcing` version). Vendors: 8 Estonian, 2 Finnish, 1 Latvian, 1 Swedish goods vendors (small 3),
  **added to** `trading@1`'s goods and expense vendors of 4.8, which stay as they are: `manufacturing@1` does not change
  `trading@1`'s plans (DME8). Components are sourced only from these vendors.
- **Products' list prices**: standard cost × 1.60–1.75 (DME34), rounded as 4.7. Line quantities: desks and tables 1–20,
  shelves and cabinets 1–10, arms and stands 2–30.
- **The implementer's choice** (DME7): the numbers of the components and accessories, how the accessories split across
  `CBL`, `PER` and `OFF`, whether the small scale has `TRAY-01`, which components have a second vendor, and whether
  frames get opening stock are chosen by the implementer within the ranges above; the tests classify items by group,
  costing method and sourcing, not by number.

### 4b.5 What happens when

The stock stage (2b) of a day runs these steps, interleaved with trading's T steps of 4.5 in this order: M0, the BOM change story, M1, T1,
T2, T3, M2, M3, M4, T4, T5, T6, T7, T8 (not used: no `SHOP`), T9, T10, T11, T12 (accessories only; components are planned) (DME17).
Purchase orders of components are at `PLANT`, so T1 receives them there without bins. T1's "every fourth purchase
order" counts every purchase order together, the acceptances' and T12's, in creation order (DME13, as DTE2). Product
sales orders are at `PLANT` and accessory orders at `MAIN` (T4). A customer return is received where it was shipped
from: products at `PLANT` with no bin, accessories at `MAIN` into `RET` (DME14, as DTE8).

| Step | When | What (actor) |
| --- | --- | --- |
| M0 New year | The first working day of each January | In one plan or more: `work-center.update` (new rate versions, valid 1 Jan); `planning.set-sourcing` (new versions, valid 1 Jan); `standard-cost.create-version` `STD-{yyyy}` effective 1 Jan; `standard-cost.set` of the new planned costs; `standard-cost.roll-up` of every product; `standard-cost.activate` of every made item, `postingDate` the day, which revalues their stock (`SV` entries against 4080, the `PRODUCTS` revaluation account) (owner). In the standard run's second January also `bom.close-version` of `DESK-140` `V1` (the BOM change story) |
| M1 Close finished orders | Every working day | `production.close-order` of every order whose final output was on an earlier working day (owner, reason "Order complete"). The costing pass after the stage then settles its variances |
| M2 Plan (MRP) | Start's first working day and every Monday (or the next working day) | 4b.6: read, then `planning.save-proposals` (owner), then `planning.accept-proposals` (owner), then `purchase.issue-order` of every purchase order the acceptance created (agent) |
| M3 Release | Every working day | `production.release-order` of every draft order whose start date is on or before the day, oldest first (owner). Release reserves what is available; the rest is a shortage |
| M4 Produce | Every working day | One plan or more (owner), orders in the order frames first, then products, then order number: **consumption** of every component line once its open quantity is covered by its reservation plus what is available (else the order waits, 4b.7); **time** of the operations scheduled for the day; **output** on the order's last scheduled day. Inbound lines of a plan are not available until it commits, so a frame output today is consumed by a desk order tomorrow |
| — | The 2nd working day of month 12 of the standard run | The BOM change story: `bom.save-version` `DESK-140` `V2` (`validFrom` the next 1 January, adds `TRAY-01` 1) and `bom.certify` (owner) |

Components never get a price difference and are never bought in USD (decision 34). The counts (T11) at `PLANT` take
a quarter of the components in item number order and skip any with an open reservation, because a count shortage below the reserved quantity would cut the orders'
reservations.

### 4b.6 The weekly MRP run

1. **The read.** `planning.proposals` with `locationCode` `PLANT`, `itemNo` = every product (sorted, at most 20; the
   products are the made items with planning parameters at `PLANT`, including any an add-on module created, DME4),
   `asOf` = the day, `horizonDays` 28, `limit` 500, every page. In process through the module's query on committed
   state; over `api` through its query route. A refusal stops the run with `demo.planning-read-refused` (args the
   read's errors). The scope is the products, their frames and components: about 50 items, far below
   `planning.scope-too-large`.
2. **No proposals**: nothing is saved that day; a resumed run does not read such a day again while it replays the
   plans the first run committed (DME29).
3. **Save.** `planning.save-proposals` with `setId` `MRP-{yyyy-MM-dd}`, `locationCode`, `asOf`, `scope` (the item list
   and `horizonDays`), `basis` (the read's), `note` "Weekly plan {d MMMM yyyy}" in the invariant culture, e.g. "Weekly
   plan 7 December 2026" (DME6), and the read's proposals mapped
   field for field: production (`id`, `kind`, `itemNo`, `bomAlternative`, `quantity`, `startDate`, `dueDate`) and
   purchase (`id`, `kind`, `itemNo`, `vendorId`, `quantity`, `unitPrice`, `currency`, `orderDate`, `dueDate`). Every
   component has a sourcing, so no proposal is skipped.
4. **Accept** every proposal: `planning.accept-proposals` with `setId` (owner, reason "Weekly plan accepted"), as the
   next step of **the same plan** as the save, so nothing can change the basis in between (`planning.proposals-stale`
   cannot occur). A weekly set has 15–60 proposals, so the plan stays far below 250 steps; a set that would not
   fit stops the run with `demo.plan-too-large` (rule `max-250-steps`) rather than being split, because a second set
   would be stale after the first was accepted. The acceptance's follow-ups create one draft production order per production proposal and one draft purchase order
   per vendor, currency and order date, in the same plan. The engine takes their numbers from the plan's result.
5. **Issue** the new purchase orders (`purchase.issue-order`, agent). Trading's T1 receives them on their expected
   date (the next working day from the proposal's due date, or after the acceptance when that is later; DME27), T2 invoices them at the order price.

The plan fingerprint covers what was saved, so DD113 proves the read gave the same proposals on every target.

### 4b.7 Production orders

- **Release** on the start date (M3), or earlier on a month's last working day by the WIP story (4b.10); both are
  allowed (DME11). The model mirrors the reservation: per component line, min(expected −
  consumed, available) reserved at release, lowered by consumption, released at close (`manufacturing.md`,
  *Material reservations*).
- **Consumption.** When every component line's open quantity is covered (reservation + available), one
  `production.post-consumption` with every line. The quantity is the expected quantity × (1 + *u*), *u* drawn per line
  from −2 % to +4 % in whole percent (stream `manufacturing/usage`), whole units for PCS and BOX items (rounded half
  away from zero, at least 1, and *u* lowered while the rounding would take the quantity more than 5 % over expected;
  DME10) and 3 decimals for `M` and `KG`. Lots by the picking rule. An order not covered waits and is tried every day (a shortage).
- **Time.** The order's operations run in routing order. Each operation's hours are the routing's (setup + run ×
  quantity) × *f*, *f* drawn from 0.90–1.20 in whole percent (stream `manufacturing/time`), posted on the days the
  engine schedules: at most 14 hours per work center and order a day, starting the day of consumption, each operation
  on the working day after the one before ended (DME28). One
  `production.post-time` line per operation and day.
- **Output.** On the day the last operation's hours are posted: `production.post-output` of the order's quantity into
  `PLANT`; on a month's last working day the WIP story may hold it to a later working day (DME11).
- **Close** on the next working day (M1). By then the costing pass of every earlier day has costed every consumption
  and applied every notice, so the worker's settlement at close is final.
- **Dates** never go backwards within an order (`production.backdated` cannot occur): every posting is on the day it
  is planned.

### 4b.8 Costing, WIP and variances

- **Components.** Average components are consumed at their provisional value; their adjustments are 0. FIFO
  components (tubes, sheet, boards) get `CA` adjustments against WIP with the production reference, and their
  notices reach the order's production cost stream in the same costing pass.
- **Made items** are `standard` (decision 33). Output goes into stock at standard. The variances (material usage and cost, labour
  and machine efficiency and rate, overhead) are posted by `production.settle-variances`, which the production
  costing worker sends when the order closes, for every month up to the close's month, against 4050, and for an
  order still released at a month end, for that month in the first costing pass after it (the period-end pass, 2.5;
  #602). In `@1` an order is closed on the working day after its only output, in the stock stage before that day's
  costing pass, and no stock moves on a non-working day (so in process no pass runs then), so the close path settles
  first and the pass finds nothing to send; the run's settlements, their amounts, dates and `CA` numbers are those of
  before #602. A later step that moves stock on a non-working first of a month would let the pass settle before the
  close: the same amounts and dates, other `CA` numbers. Consumption
  over the BOM's normal scrap plus 5 % is abnormal loss on 4070 only on an actual-cost output; on a standard output it
  is part of the material usage variance on 4050, so 4070 stays 0 in `@1` (DME26).
- **WIP** of an order is the cost charged (consumption, time, overhead) less what its outputs recognised, and is 0
  once it is closed and settled. Orders that consumed and have no output yet at a month end carry WIP into the next
  month. WIP is on 1520 with the production reference (V16).
- **Why nothing reaches a closed order late** (decision 34). Components are invoiced at their order price in EUR, so
  no price difference or exchange difference revalues a consumed take. Orders close only on a working day after their
  output, after the pass that costed their last consumption. There are no subcontract operations, landed costs or
  cycles. So `production.variance-unsettled` never blocks a close.
- **Absorption.** Time postings credit 4400 (applied labour, machine and overhead). Payroll posts the operators'
  salaries as expense, so the monthly under- or over-absorption shows on `production.absorption`.
- **The new year** (M0) revalues the made items' stock at the new standard (`SV`, 4080). Orders released before it
  keep their cost sheet; their variances are against the standard they were released with.

### 4b.9 Volumes

*g*(i) as in 4.9; the season *s*(m) is 1.2 in August and September, 0.8 in July and December, and 1.0 otherwise.

| What | Rule | Standard (Today 4 Dec 2026) | Small |
| --- | --- | --- | --- |
| Items | 4b.4 | 69 (10 + 3 + 36 + 20) | 24 |
| Work centers, overhead rules | 4b.4 | 4, 4 | 4, 4 |
| BOM versions certified / routing versions certified | one each per made item, plus `DESK-140` `V2` | 14 / 13 | 6 / 6 |
| Standard cost versions, activations | one per calendar year of the run; every made item each time | 3 (`STD-2024`, `STD-2025`, `STD-2026`), 39 | 1, 6 |
| Product sales orders | Σ over months of round(*k* × *g*(i) × *s*(m)), *i* = 0 in Start's month, Today's month pro rata to its working days up to Today (4.9); *k* = 90, small 12 | **2,390** (exact) | **40** (exact) |
| Accessory sales orders | the same with *k* = 40, small 6; the forced back order (4.10) comes on top (DME3) | **1,062** (exact) + 1 = 1,063 created | **20** (exact) + 1 = 21 created |
| MRP runs (sets saved and accepted) | M2 | 105 runs; 100–105 sets | 14 runs; 12–14 sets |
| Production orders | from the accepted sets | 600–1,400 (DME32) | 25–60 |
| Production orders closed | M1 | all but the last 1–10 working days' | at least 15 |
| Consumption postings / output postings | 4b.7 | one per started order / one per finished order | the same |
| Time postings | 4b.7 | 2,000–6,000 (DME32) | 60–250 |
| Purchase orders from acceptances | follow-ups | 400–900 | 15–50 |
| Commands in all (engine plans) | — | 35,000–50,000 in 5,000–8,000 plans | 900–1,600 |

**Financial shape** (DD109; calibration targets as in 4.9):

| Measure | Standard | Small |
| --- | --- | --- |
| Revenue, first 12 months | EUR 3.0–4.5 million | — |
| Result of each full fiscal year | profit, 2–12 % of revenue, with the plant's operating overhead of DME31 | not checked: no full fiscal year (DME5) |
| Production variances (4050 and 4070) of a fiscal year ÷ that year's output at standard | −5 % to +5 % | not checked (DME5) |
| WIP (1520) at every closed month end ÷ that month's output at standard | above 0 and below 0.5, except the month Start falls in (DME33) | above 0 at the end of September or October |

### 4b.10 Stories every run contains

| Story | What happens |
| --- | --- |
| **Weekly plan** | Every Monday the plan is read, saved with its basis and accepted; its draft orders are released, issued, produced and received. At Today the last Monday's set is accepted and its orders are in progress: their output is after Today, and none is a draft, as MRP starts every order on or after its `asOf` (DME23) |
| **Two levels** | Frames are made, output, and consumed by desk orders on a later day |
| **Shortage** (forced) | The opening stock of the FIFO component with the longest lead time (on a tie, the lowest item number; DME9) is a single pack instead of 15–30 working days of its demand (DME19), so the first orders using it are released with a shortage and wait until the first receipt covers them |
| **WIP over a month end** (forced) | An order that consumed in a month's last five working days and would finish by its last working day posts its last time on that day and its output on the next working day (DME21); on the last working day M4 posts no output of an order that consumed that day, and if no order has consumed without output by then, M3 releases the draft with the earliest start date that day and M4 consumes it if covered. So every month end has an order with WIP unless no order could be covered (the small run's September and October ends are checked) |
| **Reversal** | Once a quarter (small: once, on 15 Oct 2026 or the next working day) a consumption is keyed with one line doubled: the first order consumed that day whose line, doubled, is still covered by its reservation plus what is available (else the next working day); the same day it is reversed (`production.reverse-posting`, reason "Wrong quantity keyed") in a plan of its own, and posted again with the right quantity in the next plan of the same day (DME12) |
| **Abnormal loss** | Once a half-year (small: once in November) one consumption line takes 12 % over the expected quantity, beyond scrap and the 5 % tolerance |
| **Variances** | Every closed order is settled; usage, efficiency and material cost variances are non-zero over the run |
| **New year** (standard run; the January run of DD106) | New rates, prices and standard version, roll-up and activation with the revaluation |
| **BOM change** (standard run) | `DESK-140` `V2` with a cable tray from the second January; orders with a start date before 1 Jan 2026 use `V1` (`production.create-order` takes the BOM version valid on the order's start date); `V1` closed on the first working day of January, which `bom.close-version` allows while released `V1` orders are open (it checks only that the version is certified) |
| **Trading** | 4.10's stories for the accessories and products: back orders, returns, counts, open documents at Today |

### 4b.11 D3 errata (tests)

Found while writing the D3 tests (#583), where the letter of section 4b is ambiguous or conflicts with itself. Ruled
by the orchestrator on 7 Dec 2026; the text above is updated. DME17–DME30 were found while implementing D3 (#583)
and are for the orchestrator's review; DME31–DME34 were ruled by the orchestrator on 7 Dec 2026. The text above is
updated for them too.

| Id | Was | Is | Why |
| --- | --- | --- | --- |
| DME1 | DD119: the manifest "names both module versions" | The manifest names the scenario `manufacturing-company@1` and no module | E10 (and DTE3) keep modules out of the manifest |
| DME2 | DD119: `trading-company@1`'s baseline "pinned in its test (D2's, built on main 23ea3a50)" | The test keeps the baseline as a clearly marked constant; the D3 implementer pins it from D2's merged main. The test fails until then | D2 was not merged when the D3 tests were written |
| DME3 | 4b.9: accessory sales orders 1,062 (small 20) "exact" | As DTE1, the forced back order (4.10) comes on top of the quota: exactly one more accessory order, on the back order's day. Small 21 created (1 Oct 2026), standard 1,063, the January run 26 (3 Nov 2025) | D2's rule was not restated for D3 |
| DME4 | DD115: "a test version of `manufacturing@1` … (a 21st item in the scope)" | On `memory` and `local`, a test add-on module after `manufacturing@1` (the vehicle of DTE12) creates made items with their planning parameters at `PLANT` in the setup stage, so the read's scope has 21 products. The read's `itemNo` is every made item with planning parameters at `PLANT` that is a product, including the add-on's. On `api` the read's route answers 400 | There is no seam for a variant of a built-in module |
| DME5 | 4b.9's small column: result −15 % to +25 % and variances ±10 % of a fiscal year | Not checked; of the small financial shape only the WIP row is | As DTE10: the small run has no full fiscal year |
| DME6 | 4b.6: `note` "Weekly plan {d. MMMM yyyy}" | Formatted in the invariant culture, without the dot: "Weekly plan 7 December 2026" | The culture and the pattern were open |
| DME7 | 4b.4: the item numbers of components and accessories, the band split, `TRAY-01` in the small scale, the second vendors, the frames' opening stock | The implementer's choice within the spec's ranges; not tested. The tests classify items by group, costing method and sourcing | None of these is given |
| DME8 | 4b.4: "Vendors: 8 Estonian … (small 3), plus the expense vendors of 4.8" | The 4b.4 goods vendors are added to `trading@1`'s vendors of 4.8 (goods and expense), which stay. Small: 10 + 3 = 13 vendors, one US (trading's); components are sourced only from the 3 | `manufacturing@1` depends on `trading@1` and must not change its plans |
| DME9 | 4b.10 Shortage: "the FIFO component with the longest lead time" | On a tie, the lowest item number | No tie rule was given |
| DME10 | 4b.7: "whole units for PCS and BOX items" | Rounded half away from zero, at least 1. While the rounded quantity is more than 5 % over expected, *u* is lowered by one point (not below −2 %) | The rounding was undefined; rounding a small expected quantity up (1.4 to 2) would read as abnormal usage |
| DME11 | 4b.7 and DD102: "released on its start date", output "on the order's last scheduled day" | Both the start date and an earlier release on a month's last working day (the WIP story) are allowed; so is output held to a later working day by that story | The WIP story of 4b.10 moves these dates |
| DME12 | 4b.10 Reversal and DD107: reversed "the same day" and posted again "in the next plan" | The reversal is a plan of its own; the right consumption is in the next plan of the stock stage on the same day | Whether the reversal shared a plan was open |
| DME13 | T1 in D3: "every fourth purchase order" | Counted across every purchase order together, the acceptances' and T12's, 1-based, in creation order (as DTE2) | D3 has two sources of purchase orders |
| DME14 | Customer returns "into bin `RET`" in D3 | A product return is received at `PLANT`, with no bin; an accessory return at `MAIN` into `RET` (as DTE8) | `PLANT` has no bins |
| DME15 | DD93's manufacturing half: "stops at the first wait after a stock stage with a consumption" | ~~Unchanged: the run stops at the first consumption day, even if a release alone could leave `production.wip` pending earlier~~ **Amended by #596** (manufacturing.md A2, MF289): `production.wip` lists an order from its release, with `costPending` true until the production costing worker applies the release row, so with `ProductionCostingService` stopped the run stops at the first wait after a stock stage with a **release or** a consumption, naming that order and `production.cost-pending`; nothing after that day's stock stage is sent | When DME15 was written an order without a cost stream was not listed, so a release alone could not stop the wait; since #596 it does, and that is the earlier detection the quiescence rule means |
| DME16 | V18 and DD117: every order is "in `orders`" and has "a `sourceRef` naming the set" | Every order is linked to its set through the set record's created orders (`createdOrders`, `planning.md` §7, fed by `planning.accepted-orders`, keyed by the follow-up), and every order, production and purchase, also has a `sourceRef` naming the set (its id or its `PLN` number) | The record's member is `createdOrders`; both `production.create-order` and `purchase.create-order` carry `sourceRef` on main (MRP84) |
| DME17 | 4b.5: the step order "M0, M1, T1, T2, M2, …" | M0, the BOM change story, M1, T1, T2, T3, M2, M3, M4, T4, … T12; the BOM change story runs after M0 | T3 was missing from the list, and the BOM change story had no place in it |
| DME18 | 4b (intro): products sold to businesses in Estonia, Finland, Latvia and Sweden | Product orders go to Estonian customers only; accessories as 4.7 | The EE pack maps no EU or non-EU VAT treatment and has no non-domestic posting setup for `PRODUCTS` (`tax.no-treatment-mapping`); reported as a pack gap |
| DME19 | 4b.3 step 7 and 4b.10 Shortage: the scarce component's opening stock is "3 working days of its demand" | A single pack | Three days of average demand could cover the first orders, which then were not short; a single pack makes them short whatever their size |
| DME20 | 4b.4: units "m", "kg" | `M`, `KG` (also `PCS`, `BOX`) | `item.create` refuses lower-case units (`item.unit-invalid`) |
| DME21 | 4b.10 WIP over a month end: only an order that consumed on the last working day | Any order that consumed in the month's last five working days and would finish by the last working day posts its last time on that day (a single time line on the consumption day is split in halves) and its output on the next working day | With 2–3 day orders an order consuming on the last day was rare, so month ends had no WIP |
| DME22 | 7 smoke list (D2's): a transfer, a `B-` bin, a shipped `CON` lot; V16 and V17 on lines up to Today | In D3 the smoke list skips the transfer and the `B-` bin (no `SHOP`, `PLANT` has no bins) and traces a component lot received and consumed; V16 and V17 read journal lines of every date | D3 has no transfer and no `B-` bin; a variance settlement is dated at its month's end, which may be after Today |
| DME23 | 4b.10 Weekly plan and DD110: a draft order at Today | The last set's orders are released and in progress at Today; their output is held to the working day after Today. No draft order remains | MRP starts every order on or after its `asOf`, and M3 releases on the start date |
| DME24 | 4.10 open documents at Today: a shipment not invoiced | When the working day before the last stock day has no sales order, the last stock day's orders are created a working day earlier (same month, same counts), so T5 ships them and T6 has not invoiced them at Today | T5 ships yesterday's orders |
| DME25 | 2.5: quiescence needs no `production.variance-unsettled` blocker | ~~The blocker counts only for an order that is not released (`production.order-list?status=released`)~~ **Replaced by DME35 (#602)** | An order with an output is listed until M1 closes it on the next working day; the worker settles at close, so the wait would never end |
| DME26 | 4b.8 and 4b.10 Abnormal loss: usage over scrap plus 5 % is abnormal loss on 4070 | On a standard output it is part of the material usage variance on 4050; 4070 stays 0, and V17 compares 4070 with the orders' `production.cost-applied` abnormal loss | The product computes abnormal loss only for actual-cost outputs |
| DME27 | 4b.6 step 5: a purchase order is received on "the proposal's due date" | On the next working day from it, or the next working day after the acceptance when the due date is not later | A late proposal is due on or before the day it is accepted |
| DME28 | 4b.7 Time: "in routing order" | Each operation starts on the working day after the one before it ended | How operations overlap was open |
| DME29 | DD120: a resumed run reads the stored set of every MRP day it planned and no `planning.proposals` | An MRP day whose read had no proposals saved nothing. A resumed run decides "already planned" from the engine's resume point, not from the stored sets: at start the engine reads once the newest command the run itself issued (the newest non-system entry of the activity log; in process through the kernel history, over `api` through `GET /queries/activity.list`). Until a plan's result holds that command, or a plan commits anew, the run is replaying: an MRP day with a stored set is planned from the set, and one without a set is skipped without a read. After the resume point an MRP day is read as on a fresh run | Nothing records that a day's read was empty, and the engine may only send commands. A read during replay sees today's state, not the state of that day, and could propose different orders; the rule rests on the engine's resume point (deterministic plan ids, replayed plans come back `Duplicate`) |
| DME30 | 4b.4 Sourcing: `minimumQuantity` its pack | Standard scale: 15 working days of the component's standard demand at Start, in whole packs, at least one pack (also in M0's new versions). Small scale: its pack, as written | With one pack, nearly every vendor was ordered from every week: 1,160 purchase orders from acceptances in the standard run against 400–900 (4b.9); with this, 855. The sourcing minimum wins over the item's in the planner. In the small run the larger minimum moved the reversal story and left no order with WIP at Today |
| DME31 | 4b.9: the result of a full fiscal year, 2–12 % of revenue | Unchanged; the standard scale adds the plant's monthly operating overhead as period cost: `trading@1`'s rent, utilities (`power`) and insurance vendors invoice EUR 40,000, EUR 18,000–24,000 and EUR 3,200–3,800 a month (to 4100, through trading's expense invoices), and sales and office staff are paid EUR 3,400–4,200 and 2,600–3,400 (payroll as 3.7). None of it enters standard cost or WIP. The small scale keeps trading's terms | Without it the standard run's 2025 result was 31.6 % of revenue: with no operating overhead, the plant's whole margin was result. The price band is not the cause: it is already narrowed for calibration (DME34). The small run is about −95 % (its 8 people against its quotas, DME5) and is not checked |
| DME32 | 4b.9: production orders 600–1,100, time postings 2,000–4,500 | 600–1,400 and 2,000–6,000 | One order per made item per weekly MRP run follows from 4b.4's fixed parameters (minimum 20, multiple 10, every order started on its `asOf`): 1,281 orders and 4,937 time postings in the standard run. DD100 keeps the minimum of 20 |
| DME33 | 4b.9: WIP at every closed month end below 0.5 of the month's output | The month Start falls in is exempt; every later month stays above 0 and below 0.5 | Start's month has a few days of output against the WIP of its first orders (Dec 2024: 1.07) |
| DME35 | DME25: the `api` wait ignores `production.variance-unsettled` of every order that is still released | **Amended by #602** (2.5). In process the costing pass calls the period-end pass (`SettleEndedPeriodsAsync`) with the stage day. Over `api` the wait ignores the blocker of a released order only when its `period` (the oldest unsettled month the blocker names) is the month of the last working day on or before the stage day; any earlier month counts like any other blocker. The working day, not the stage day: over `api` the wait also runs after the empty stock stage of a non-working day (DTE28), and on a non-working first of a month an order output on the last working day before it is still released until M1 closes it on the next working day. The test hosts keep the server's period-end pass off (`ProductionCosting:PeriodEndPassInterval` 0, #597): on the server's real clock every demo month before the real date has ended, so it would also settle Today's month for orders still released at Today, which the in-process pass leaves for the next month, and the ledger fingerprints would differ. In `@1` every ended month of an order is settled by its close, on the first working day after the month, before the first wait that counts it (4b.8). On a server with its pass on, the amounts per ended month are the same; Today's month may be settled too | DME25 ignored the blocker because only the close settled a released order; since #597 its ended months are settled per period, so only the month that has not ended stays exempt |
| DME34 | 4b.4: products' list prices standard cost × 1.6–2.2; routing `runHours` 0.10–0.80 per unit | Markup 1.60–1.75 in whole percent; `runHours` 0.10–0.25 per unit | Calibration of profit and volume: a markup up to 2.2 puts the 2025 result above 4b.9's 2–12 % even with DME31's overhead, and run hours up to 0.80 give orders that run longer than the 4b.9 time-posting band and the work centers' days allow at 4b.9's order volume. Both narrowed ranges lie inside the spec's |

## 5. Fake data

### 5.1 Names and contact data

- Names of people (resources, contacts) and companies come from hand-written lists in the repository
  (`tools/NewDay.DemoData/Data/`): Estonian, Finnish, Latvian and Swedish first names and surnames, company-name
  words, street names. Town names are real. Nothing is copied from a register or a real customer.
- No personal identification code is generated, and no natural person is a customer or vendor.
- E-mail addresses use the reserved domain `example.com` (RFC 2606).
- **Phone numbers are `+999 0000 NNNN`.** Estonia has no range reserved for fiction, so any `+372` number could be
  allocated to a real subscriber. The ITU-T country code 999 is reserved and assigned to no country, so no real
  subscriber can hold such a number. If a validator of the system refuses it, D1 says so and the field is left
  empty where it is optional.
- Every person's data goes through the normal commands, so the kernel seals it with per-subject keys (ADR 0024) like
  any real person's. Payroll journals are aggregated and name no one.

### 5.2 Identifiers (valid format, clearly not real)

The system checks Estonian registry codes and VAT numbers for format only, not check digits (Localization.EE), so the
generator uses numbers whose check digit is **deliberately wrong**. No real number has a wrong check digit, so these
can never belong to a real party, now or later.

| Identifier | Rule |
| --- | --- |
| Estonian registry code | 8 digits: `199` + 4 digits + a check digit that is **not** the modulus-11 check digit (weights 1–7, then 3–9; the correct digit plus 1, mod 10). This is the **fake range** of the production guard (1.3): a code starting `199` with a wrong check digit. Unique within the company |
| Estonian VAT number | `EE199` + 5 digits + a check digit that is **not** the valid one (weights 3, 7, 1, 3, 7, 1, 3, 7; check = (10 − sum mod 10) mod 10; the generator uses that plus 1, mod 10) |
| Foreign VAT numbers | The country's format with a wrong check digit: FI + 8 digits (mod-11 check), LV + 11 digits, SE + 10 digits + `01` (Luhn); US vendors have no VAT number. Only the prefix decides the VAT treatment (Localization.EU) |
| IBAN, for every party and the company | Always Estonian: `EE`, 20 characters, **bank code `99`** (positions 5–6, assigned to no bank), with valid ISO 13616 mod-97 check digits, because the system validates IBANs. Foreign parties also bank at the demo bank, so no IBAN can name a real foreign account |

## 6. Speed

- **Budget:** `projects-company@1`, scale `standard`, 24 months, target `local` on PostgreSQL 17 under `aspire run`,
  `--parallel 4`, on a developer laptop (8 cores, 32 GB, Docker): **under 10 minutes**, setup included (DD60).
- **Why it should fit:** 45,000–58,000 commands in 3,000–4,000 plans need about 100 steps a second. Plans batch one
  lane's day (up to 250 steps, ADR 0032). The people lanes (about 70 % of all steps) run in parallel. Each plan is one
  two-phase commit. This is an estimate: **D1 measures a 3-month standard-scale run as soon as the people and sales
  lanes work**, and extrapolates before building the rest; if the estimate misses by more than half, the spec's plan
  size or lane layout is revisited then, not at DD60.
- `memory`, small scale: under 60 seconds (CI). `api`: no hard budget; about 30 minutes is expected.
- The report gives the time per lane and per stage, the plans and steps per second, and the slowest 10 plans, so a
  regression has a place to look.
- **D2 and D3.** `trading-company@1` and `manufacturing-company@1`, scale `standard`, 24 months, on `local`: **under
  10 minutes each** (DD99, DD114). The serial stock stage runs about 60 % of their steps one plan at a time, and the
  costing pass adds one worker batch per item and location touched in a day. So, as in D1, **D2 measures a 3-month
  standard run as soon as the stock stage and the costing pass work**, and extrapolates; if the estimate misses by more
  than half, the plan split of 4.5 (more steps per plan) is revisited then. The report adds the stock stage's and the
  costing pass's time per day. `memory`, small scale: under 60 seconds each, the January run of DD106 included.

## 7. Verification

`newday-demo verify` runs after every `generate` (and on its own), with the same options. It reads only through the
public HTTP routes: over the network for `api`, through the in-process `TestServer` for `local` and `memory` (1.2).
Only V5 reads below the routes, and only on `local` and `memory`.

| Id | Invariant | Reads |
| --- | --- | --- |
| V1 | **The ledger balances.** Every journal entry sums to zero per ledger. The trial balance sums to zero for every month of the run. The balance projection rebuilt from the journal equals the stored one | `GET /reports/run/TB` per month; `GET /reports/gl-detail`; the rebuild (`RebuildAccountBalancesAsync`) on `local` |
| V2 | **Aged receivables match the open invoices.** As of Today, the aged receivables total = the sum of the open amounts of the customers' open items = the balance of the receivables control accounts. All sales are in EUR, so no revaluation is involved. The same holds per customer | `GET /reports/aged/receivables`; `open-item.list`; `GET /reports/gl-detail` of the control accounts |
| V3 | **Aged payables match the open purchase invoices.** As V2, with the control accounts' balance taken without the entries of `revaluation.*` commands | `GET /reports/aged/payables`; `open-item.list`; `GET /reports/gl-detail` |
| V4 | **VAT returns match the ledger, per return code, for the months from Start.** `KMD`: exactly one counting return per month from Start's month whose 20th of the next month is on or before Today, none for later months; its output and input tax equal the movements of the tax categories' payable and deductible accounts with tax dates in that month (settlement entries excluded), and its settlement entry equals its payable amount; *R*'s amendment covers exactly the late invoice. `VD`: one return for each such month with EU sales, none for a month without, and its rows' total equals the month's EU sales lines | the tax returns module's period and return routes; `GET /reports/gl-detail` of the VAT accounts |
| V5 | **Replay is identical** (`local`, `memory`): the company's streams, record versions, sync projections and list index entries rebuilt from the event log equal the stored ones (the kernel's rebuild, as in `ReadModelProjectorTests`; `Replay()` on `memory`), and the state fingerprint is unchanged | below the routes |
| V6 | **Bank.** The bank G/L balance = the last statement's closing balance less the lines still open. Each statement opens with the previous closing balance. The only open lines are those the report lists as `Recent` or `Unidentified` | `bank-statement.list`; `bank-entry.list`; `GET /reports/gl-detail` of the bank account |
| V7 | **Periods.** The closed months are exactly those of 2.4 and 3.6. *R* has one `period.reopened` and a later `period.closed`, and every entry dated in *R* that committed after *R*'s first close committed between the reopen and the close | `accounting-period.list`; `activity.list` |
| V8 | **WIP.** At every closed month end, WIP is fully posted: simulating `project.post-wip` with `asOf` = that month's end for every project active in it gives no journal entry (a change of 0) | `POST /simulate` of `project.post-wip` |
| V9 | **Actors and reasons.** Every audit record of the company has the actor 1.4 gives its command, a non-blank reason and a `demo` source | `activity.list` |
| V10 | **No schedule runs.** The `ecb-rates` schedule is paused, and the company has no schedule run | `schedule.list`; `schedule.run-list` |
| V11 | **Inventory equals stock** (D2, D3). As of Today, for each inventory account (1500; D3 also 1530) the balance equals the sum of `stock.position`'s `value` over the items of its product group; per item and location, the account's balance for that stock reference (`POST /explain` with a balance target of the account and `stock`) equals the position's value, and the account's unreferenced balance is 0. No position has `costPending`, and `cost.pending` returns nothing for the company. For every FIFO item and location, the remaining value of its open `cost.layers` equals its position's value | `stock.position`; `cost.pending`; `cost.layers`; `POST /explain` (balance target `account`, `stock`, `to` Today) |
| V12 | **Goods received not invoiced** (D2, D3). As of Today, the balance of 2110 = − the sum of `purchase.received-not-invoiced`'s value in the company currency, in total and per vendor. Today only: the read has no `asOf`, and month ends are covered by V1 and by `period.close`, which refuses nothing in the run | `purchase.received-not-invoiced`; `POST /explain` (balance target 2110, per `party`) |
| V13 | **Shipped not invoiced** (D2, D3). As V12 for 1510 and `sales.shipped-not-invoiced` (at cost), in total and per customer, with the sign positive; Today only | `sales.shipped-not-invoiced`; `POST /explain` (balance target 1510, per `party`) |
| V14 | **Costing twice changes nothing** (D2, D3). Simulating `cost.adjust` for every item and location with movements, without `toVersion` (so up to its newest movement; a `toVersion` of the newest version is refused `cost.version-invalid` when costing is up to date; DTE30), is refused `cost.up-to-date`; in D3 also `production.adjust-cost` for every order, refused `production.cost-up-to-date`. In process the simulation runs as `inventory.costing` and `manufacturing.costing`; over `api`, which has no token for a system actor, as the owner (who holds `cost.adjust` and the production scopes). The simulation is the second costing pass over the whole run on every target, and commits nothing (DTE38) | `POST /simulate`; on `local` and `memory` the kernel's simulate |
| V15 | **Stock never negative, model equal** (D2, D3). In `stock.ledger` order, the running quantity per item, location, bin and lot never drops below 0, and every serial is on hand at most once. After `generate`, `stock.on-hand` equals the engine's quantity model (4.6) row for row, reserved quantities included | `stock.ledger`; `stock.on-hand`; `stock.reservations` (D3) |
| V16 | **WIP equals open production** (D3). As of Today, the balance of 1520 = the sum of `production.wip`'s `wip`, in total and per order (the order's balance by `POST /explain` with a balance target of 1520 and the order as `costObject`); `production.wip-reconciliation` shows no difference; every closed order has WIP 0. Today only, as V12: `production.wip` has no `asOf`. The month-end WIP story is checked from the postings instead: at each closed month end some order has a consumption dated on or before it and its output after it | `production.wip`; `production.wip-reconciliation`; `POST /explain` (balance target 1520, `costObject`); `production.posting-list` |
| V17 | **Variances settled** (D3). Simulating `production.settle-variances` for every closed order (as `manufacturing.costing` in process, as the owner over `api`) is refused `production.cost-up-to-date`; so is simulating it for every order still released at Today with a standard output, for every month from its first standard output's month that ended before the last working day on or before Today (#602). The balance of 4050 per order (`POST /explain`, the order as `costObject`) equals its settled variances in `production.unit-costs`, and of 4070 its abnormal loss. No `period.close` of the run was refused | `POST /simulate`; `production.unit-costs`; `POST /explain` (balance targets 4050 and 4070, `costObject`) |
| V18 | **Planning acceptances complete** (D3). Every saved set is accepted in full. Each set's record (`GET /records/planning-proposal-set/{id}`) lists in `orders` (the member `createdOrders`, `planning.md` §7), for every accepted proposal, the production or purchase order its follow-up created, and that order exists with the proposal's item, quantity and due date and a `sourceRef` naming the set (DME16) | `planning.proposal-set-list`; `GET /records/planning-proposal-set/{id}`; `production.order-list`; `purchase.order-list` |
| V19 | **Production dates** (D3). Every production posting is dated on or after its order's release and on or before its close; per order, consumption, time and output dates never go backwards; no posting is reversed except the stories' (4b.10) | `production.posting-list`; `production.order-list` |

**V5 for D2 and D3, and #581.** On `local` the rebuild feeds the company's events to a fresh kernel one by one in
log position (commit) order across streams, as `memory`'s `Replay()` does, so a projection fed by several streams
(`projects.unbilled`, `stock.on-hand`, the received- and shipped-not-invoiced lists, the reservations,
`planning.accepted-orders`) folds its events in the order the commits made them. Until #581 the rebuild seeded stream
by stream, and V5 on `local` was only reported for `trading-company@1` and `manufacturing-company@1`; since #581 V5 is
asserted on both targets for every scenario, without a new scenario version (decision 35).

**Smoke list: reports that must show data at Today** (checked by `verify`, DD44):
- `GET /home/key-figures`: every section is present and non-zero (cash, receivables and overdue, payables,
  revenue this month and last, result, VAT to pay).
- `GET /reports/run/TB`, `BS`, `IS` for the last full fiscal year and the current one: revenue, personnel costs,
  bank, receivables and equity non-zero, and the balance sheet balances.
- `GET /reports/aged/receivables` and `/payables`: rows in the current bucket and in at least two overdue buckets.
- `GET /reports/gl-detail` for the bank account: lines in every month of the run.
- These lists are non-empty: `customer.list`, `vendor.list`, `contact.list`, `resource.list`, `project.list`,
  `project-entry.list`, `contract.list`, `crm.opportunity-list` (open, won and lost), `crm.interaction-list`,
  `sales.quote-list`, `sales.invoice-list`, `sales.credit-memo-list`, `purchase.invoice-list`, `open-item.list`,
  `bank-statement.list`, `bank-entry.list` (cleared and open), `journal.list` (payroll, `DEPR`, one reversed),
  `journal.recurring-list`, `currency.list`, `accounting-period.list` (closed and open), `activity.list` (person
  rows and agent rows), and the VAT returns (`KMD` and `VD` filed, one amendment).
- **D2 adds** (`trading-company@1`, and `manufacturing-company@1` for the same lists): `item.list` (average, FIFO,
  lot and serial items), `location.list` (bins at `MAIN`), `stock.on-hand` (every location, a bin `A-…`, `B-…`),
  `stock.position` (value non-zero), `stock.ledger` (receipt, shipment, price difference, transfer, bin move, issue,
  count, return in and out), `cost.layers` (open FIFO layers), `cost.pending` (**empty**), `stock.lots` and `lot.trace`
  of a `CON` lot (received, shipped), `item.availability`, `stock.document-list` (transfers, issues, counts, bin
  moves), `purchase.order-list` (issued and received), `purchase.receipt-list`, `purchase.received-not-invoiced`
  (non-empty), `purchase.return-list`, `sales.order-list` (open and shipped), `sales.open-order-lines` (a back order: a line shipped in part, DTE37, kept open at Today by DTE40),
  `sales.shipment-list`, `sales.shipped-not-invoiced` (non-empty), `sales.return-list`; the reports `BS` and `IS` with
  inventory, GRNI, SNI and the cost of goods sold non-zero; `activity.list` rows by `inventory.costing`.
- **D3 adds**: `work-center.list`, `bom.list` and `bom.where-used` (of a frame), `routing.list`,
  `standard-cost.list` and `standard-cost.version-items` (the active version), `planning.item-parameter-list`,
  `planning.sourcing-list`, `planning.proposal-set-list` (accepted sets), `planning.requirements` of a product,
  `production.order-list` (draft, released and closed), `production.posting-list` (consumption, time, output, one
  reversed), `production.wip` (an open order with WIP), `production.wip-reconciliation`, `production.unit-costs` (a
  closed order with variances), `production.absorption`, `stock.reservations` (an order's reservation),
  `item.availability` with `reservedForProduction`; `BS` with WIP and products non-zero, `IS` with variances;
  `activity.list` rows by `manufacturing.costing`.

## 8. The command line

```text
dotnet run --project tools/NewDay.DemoData -- generate|verify|scenarios [options]
  --scenario <code@version>      default projects-company@2 (the latest version when @ is left out; #508);
                                 also trading-company@1 (D2), manufacturing-company@1 (D3)
  --target local|api|memory      required
  --seed <integer>               default 1
  --company-name <text>          default per scenario: "Põhjatäht Konsultatsioonid OÜ", "Tähesaju Kontorikaup OÜ",
                                 "Tähesaju Mööblitehas OÜ"; 1–100 characters, no control characters
  --today <yyyy-MM-dd>           default the system date; never later than it
  --months <3–120>               default 24
  --scale small|standard         default standard
  --parallel <1–16>              default 4
  --modules <code@v,…>           add-on modules
  --connection-string <cs>       local (or NEWDAY_CONNECTION_STRING); see 1.2 for where to find it
  --url <api base url>           api; tokens only from NEWDAY_TOKEN, NEWDAY_ACCOUNTANT_TOKEN, NEWDAY_AGENT_TOKEN
                                 (and their refresh tokens NEWDAY_REFRESH_TOKEN, NEWDAY_ACCOUNTANT_REFRESH_TOKEN,
                                 NEWDAY_AGENT_REFRESH_TOKEN; 1.4)
  --check-simulate               simulate each plan before executing it and compare (slow; tests)
  --report <file.json>           write the run report
```

**D1 part 1 note.** Until D1 part 2 the default scale is `small`, and `--scale standard` is refused with
`demo.invalid-option` (rule `not-yet-available`), as is a non-empty `--modules`. `verify --target memory` on its own is
refused (rule `memory-needs-generate`): a fresh in-memory kernel holds nothing to verify, and `generate` verifies at the
end.

Errors are typed: `demo.option-required`, `demo.invalid-option` (rules `date`, `integer`, `one-of`, `range`,
`absolute-url`, `plain-text`), `demo.unknown-option`, `demo.duplicate-option`, plus the refusals of 1.3, 1.4 and 2.6.
A token is never accepted as an argument, so it cannot end up in shell history.

## 9. Scenarios

"The small run" is `--scenario projects-company@2 --scale small --months 3 --seed 406 --today 2026-12-04
--company-name "Testimise Konsult OÜ"`, on the `memory` target unless stated, so Start is 1 Sep 2026. "The standard
run" is the default options with Today 4 Dec 2026, on `local`.

**D2 and D3.** "The small trading run" is `--scenario trading-company@1 --scale small --months 3 --seed 583 --today
2026-12-04 --company-name "Testimise Kaubandus OÜ"`, and "the small manufacturing run" the same with
`manufacturing-company@1` and "Testimise Tootmine OÜ"; both on `memory` unless stated, so Start is 1 Sep 2026. "The
standard trading run" and "the standard manufacturing run" are the scenario's default options with Today 4 Dec 2026,
on `local`. "The January run" is `--scenario manufacturing-company@1 --scale small --months 4 --seed 583 --today
2026-02-06 --company-name "Testimise Aastavahetus OÜ"` on `memory`: Start 1 Oct 2025, and it crosses 1 January 2026.

The Estonian localization defines `KMD` and `VD` from 1 Jul 2025, so the standard run's Start is no earlier than the
localization's first return definition. Earlier `KMD` versions (22 % VAT) are a separate product issue.

### 9.1 Form and production guard

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD1 | — | `generate --target local --connection-string "Host=db.example.com;…"`; then `"Host=localhost,db.example.com;…"` | `demo.target-not-local` (field `--connection-string`) for both; no connection opened |
| DD2 | A local database whose identity store holds the tenants `dev` and `acme`; separately, `DOTNET_ENVIRONMENT=Production` | `generate --target local` | `demo.production-refused` (rule `dev-tenant-only`, arg `tenants` `acme, dev`); `demo.production-refused` (rule `environment`); no plan sent |
| DD3 | A test host in environment `Production` (its `GET /system/modules` says `demoDataAllowed: false`); a host whose answer lacks the field | `generate --target api --url http://localhost:5199` | `demo.production-refused` (rule `server-refuses`) for both; the only requests were `GET /system/modules` |
| DD4 | — | `--url` with the hosts `erp.example.com`, `latest.example.com`, `contest.example.com`, `devops-prod.example.com`, `staging-prod.example.com`; then `staging-erp.example.com` against a Staging host with `Seed:DemoData=true` | `demo.target-not-test` (field `--url`) for the first five; the last passes the guard |
| DD5 | A Production test host | A demo plan (source kind `demo`, id `projects-company@1/bank`) sent directly to `POST /plans`, to `POST /commands/customer.create`, to `POST /simulate` and as the MCP tool `customer_create`, without the tool | 403 `demo.not-allowed` each time (an error result on MCP), before any provenance or access error; nothing committed, no audit record |
| DD6 | A dev database where the tenant also holds a company other than Demo OÜ with the registration number `10000000` | `generate` on `local` or `api` | `demo.real-company-present` (arg `company` the other company); no plan sent |
| DD75 | A dev database where the server's seed created Demo OÜ (`DevTenant.DemoCompanyId`, registration `12345678`) and nothing else | The small run on `local` | Passes the guard and completes; Demo OÜ is unchanged |
| DD76 | A Production test host; an owner token with `company.create` | `POST /plans` with one `company.create` step and the source `demo:projects-company@1/setup?manifest&seed=1` | 403 `demo.not-allowed`; no company created. On a Development host the same plan commits, and its audit record holds the source |
| DD7 | `api`; the agent token lacks the scope of `bank-statement.import`; separately, the accountant's role does not cover the new company and the owner may not grant it | `generate` | First: `demo.not-permitted` (args the agent, the missing commands) before the first plan. Second: the company and the access step commit, then `demo.not-permitted` (args the accountant, the per-company commands) from `GET /me/commands`, before any business data. The same two cases on `local`, with the seeded permission sets changed to match, give the same errors at the same points |
| DD8 | The small run | Read the activity log | Every audit record's actor is the one 1.4 gives its command. At least 75 % of records are by the agent `newday-demo-data`. All of `journal.*`, `vat.*`, `period.*`, `bank-account.create` and the VAT treatment acceptances are by persons |
| DD9 | `api` with the owner's token only | The small run | Completes. Accountant and agent commands are recorded as the owner. Vendor bank accounts stay pending, and the report lists them and every substitution |
| DD78 | `local`; a server running on the database (its subscriber leases held) | `generate` | `demo.server-running` (arg the leases); no plan sent |

### 9.2 Determinism

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD10 | Two fresh kernels | The small run on each | Equal plan, ledger and state fingerprints, and equal reports apart from timings |
| DD11 | Two fresh kernels; then two fresh PostgreSQL 17 databases | The small run with `--parallel 1` and with `--parallel 8`, on `memory` and then on `local` | Equal plan, ledger and state fingerprints for each pair, and equal across the pairs; no `demo.lane-overlap` |
| DD12 | DD10 | The small run with seed 407 (and another company name) | Other fingerprints and other customer names; every quota and range of the small scale still holds |
| DD13 | — | The small run with Today 2026-11-17 (a Tuesday) | Start 2026-08-01. The last time entry is dated 17 Nov; no entry, invoice or posting is dated after 17 Nov; the last imported statement is of 16 Nov; the week of 16 Nov is not approved |
| DD14 | A PostgreSQL 17 database (Testcontainers) with the dev tenant | The small run on `local`, then on `memory` | Equal plan, ledger and state fingerprints |
| DD15 | The host on the test server (`WebApplicationFactory`, Testing) with tokens of `admin@dev`, `accountant@dev` and `newday-demo-data` | The small run on `api` and, in a second database, on `local` | Equal plan and ledger fingerprints; every plan's command outcomes (committed, numbers drawn) equal |
| DD16 | — | `DemoIds.For` for any inputs; `DemoRandom.For(406, "x")`: `NextUInt64` ×5, `NextInt(7)` ×5, `NextInt(10, 20)` ×5, `Choose(70, 25, 5)` ×5, `Shuffle` of 0…9 | Version 5 with the RFC variant, never version 8; different when any input differs. Every sequence equals its pinned vector in the test |
| DD17 | The first month of the small run | `--check-simulate` | For every plan, the simulation's events, journal entries and number previews equal the execution's, and the simulation wrote nothing |
| DD18 | — | `--today` one day after the system date, on each target | `demo.today-in-future` (field `--today`); nothing sent |
| DD19 | — | `--company-name` containing a line feed; one of 101 characters | `demo.invalid-option` (field `--company-name`, rule `plain-text`) |
| DD26 | `memory` | A kernel read of the clock outside any plan (a test reads `DemoClock` with no value set) | It throws; no wall-clock time is returned |
| DD27 | — | Build the server through `Program` | Its kernel's `TimeProvider` is `TimeProvider.System`; no configuration key changes it |

### 9.3 Idempotency, resume and failure

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD20 | The small run committed | The same command again | Every plan `Duplicate`; nothing appended (no event, journal entry, record version or audit record); the report says `complete` with the same fingerprints |
| DD21 | DD20 | The same company name with `--today 2026-11-30`; with seed 407; with `projects-company@2` (a test version); and, on another database, the same name for a company created by hand (no manifest) | `demo.options-changed` naming `today` (old and new value); then `seed`; then `scenario`; then `manifest` (old "none"); no plan sent in any case |
| DD22 | A run cancelled after 40 plans | The same command again | The first run ends with exactly the committed plans and a report naming each lane's last plan. The second run's first 40 plans are duplicates, and its fingerprints equal DD10's |
| DD23 | A test module that makes plan *k* refused (unknown account) on the first run only | Run; then run again without the fault | `demo.command-refused` (args lane, plan key, the kernel's errors). The other lanes stop at the barrier, and plan *k* wrote nothing. The second run completes with fingerprints equal to DD10's |
| DD24 | `api`; a proxy that drops the connection after plan 30 has committed, and answers one plan with 503 | The small run | Both plans are retried with the same ids: the first comes back `Duplicate`, the second commits once. Fingerprints equal DD10's |
| DD25 | `api`; a company policy that requires approval of `purchase.post-invoice` by agents above EUR 10,000 | The small run | Each such plan comes back stored for approval; the owner approves it (`approval.approve`); the run continues. The activity log shows the request and the approval by the owner |
| DD77 | `api`; a test scenario version that adds a vendor with a bank account in its second month; the accountant's token signed in 20 minutes earlier | The run | Stops before that vendor's `vendor.set-callback-phone` plan with `demo.sign-in-required` (args the accountant, the plan key). After a fresh sign-in, the same command resumes: earlier plans are duplicates, and the run completes |

### 9.4 Invariants after the run

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD30 | The small run; the standard run | `verify` | V1: every entry balanced, the trial balance zero for every month, the balance projection rebuild equal |
| DD31 | The same | `verify` | V2: the aged receivables total equals the open items and the control accounts, in total and per customer |
| DD32 | The same | `verify` | V3 for payables |
| DD33 | The same | `verify` | V4: the small run has `KMD` and `VD` filed for September and October 2026 and none for November or for any month before September. The returns equal the ledger. *R* = September 2026 has one `KMD` amendment covering the late subcontractor invoice |
| DD34 | The small run on `local` and on `memory` | `verify` | V5: the rebuild equals the stored state; the state fingerprint is unchanged |
| DD35 | The same | `verify` | V6: the bank balance ties out; the open lines are exactly the report's `Recent` and `Unidentified` lines |
| DD36 | The small run | `verify` | V7: closed Jan–Aug 2026 (before Start), Sep and Oct 2026; open Nov and Dec 2026; September reopened on Mon 26 Oct and closed again the same day, with the late invoice, the payroll reversal and the corrected payroll dated in September; the extra social tax paid on Tue 10 Nov |
| DD37 | The same | `verify`, and the run's audit | V8: simulating `project.post-wip` as of 30 Sep and 31 Oct for every project active then gives no entry. Every close day posted `project.post-wip` for every active project right before its `period.close`; no `period.close` was refused |
| DD38 | The same | `verify` | V9: every audit record has its actor, a reason and a `demo` source |
| DD79 | The same | `verify` | V10: `ecb-rates` is paused (paused in the setup plan with the packs), and there is no schedule run |

### 9.5 Volumes, stories and reports

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD40 | The standard run (explicit test, not in fast CI); the small run | Count through the lists | Every exact quota of 3.4 holds exactly, every range holds; the small run's table holds |
| DD41 | The same | Run `IS` per month and per fiscal year, and `project-entry.list` | The financial shape of 3.4 holds; in the standard run July's billable hours per person are below 0.7 × the next September's |
| DD42 | The small run | Read the documents | **Credit memo story:** *D* is the largest T&M invoice posted with date 31 Oct 2026 (sent on Mon 2 Nov). On Mon 16 Nov: one credit memo whose total equals *D*'s total (net and VAT), applied to *D*, so *D*'s open amount is 0; the disputed entries (*D*'s entries of its lowest-priced resource dated 26–31 Oct) each have `project-entry.reversed`; one new invoice dated 16 Nov whose entry ids are exactly *D*'s less the disputed ones, and whose net equals *D*'s net less the disputed entries' billable value. **Other stories:** at least one overdue invoice, one partly paid invoice, the reopen of September (DD36), an open, a won and a lost opportunity, and an accepted and a declined or expired quote. The standard run has every story of 3.6, including 11 or 12 more credit-memo cycles |
| DD43 | The small run; the standard run | `GET /home/key-figures` as of Today | Every section present and non-zero |
| DD44 | The same | The smoke list of 7 | Every report and list returns rows as stated |

### 9.6 Fake data

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD50 | The standard run's plan log (plain commands, before sealing) | Scan the name, e-mail and phone fields of every person and party | Every person's first name and surname is in the repository lists. Every e-mail ends in `@example.com`, every phone matches `+999 0000 NNNN`, and no such field holds a valid Estonian personal identification code (11 digits with a valid check digit) |
| DD51 | The same | Check every identifier | Every Estonian registry code is `199…` with a wrong check digit; every Estonian VAT number is `EE199…` with a wrong check digit; foreign VAT numbers have wrong check digits; every IBAN is Estonian with bank code `99` and valid mod-97 digits. They are unique within the company |
| DD52 | The small run on `local` | Read the `event` table | No resource or contact name occurs in plaintext; they are stored sealed (`pd1:`), as for any person (exception removed by invoice-line-person-names, #508; proved by its IL41) |

### 9.7 Speed and extensibility

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD60 | The standard run on a developer laptop (explicit test, run by hand before a scenario version is released; the time goes in the PR) | `generate` | Under 10 minutes in all. No plan has more than 250 steps; plans 3,000–4,000 |
| DD61 | The small run on `memory` | `generate` | Under 60 seconds in CI |
| DD70 | A test add-on `toy-coffee@1` after `projects@1`: in setup a dimension `TOYCOFFEE` with one value per customer; on each month's first working day a value `M{yyyyMM}` | The small run with it | Its values exist. Its plans carry its own lane and source. The commands of every other module are identical (by plan fingerprint per module) with and without it |
| DD71 | Modules with an unknown dependency; two depending on each other; two with one code | `generate` | `demo.unknown-dependency` (field the module, arg `dependency`); `demo.dependency-cycle`; `demo.duplicate-module`; nothing sent |
| DD72 | A module that sends `journal.post` as the agent | `generate` | `demo.actor-not-allowed` (field `journal.post`) before sending |

### 9.8 The demo agent client

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD73 | A host in Development; one in Testing; one in Staging with `Seed:DemoData=true`; one in Production | The dev identity seed runs (twice on the first host) | The client `newday-demo-data` and its principal `DevTenant.DemoDataAgentId`, owned by `accountant@dev`, exist in Development and Testing only. The second seed run issues no identity command. Its ceiling is the agent commands of 1.4: `journal.post` and `vat.file-return` are refused for it (`auth.not-permitted`) |
| DD74 | The small run on `local` | `activity.list` filtered to agent rows | Every agent row's actor is `DevTenant.DemoDataAgentId`, shown with the name *newday-demo-data* and the tag *AI agent*, on behalf of `accountant@dev` |

### 9.9 The trading company (D2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD80 | The small trading run; the standard trading run | `verify` | V11: the inventory account equals `stock.position`'s value in total and per item and location; no position is cost-pending and `cost.pending` is empty; the FIFO items' open layers equal their values |
| DD81 | The same | `verify` | V12: 2110 equals the received-not-invoiced value as of Today, in total and per vendor; the USD receipts are in it at their receipt-day rate |
| DD82 | The same | `verify` | V13: 1510 equals the shipped-not-invoiced value at cost, in total and per customer; at Today it holds exactly the shipments of 4 Dec 2026 |
| DD83 | The same | `verify`; then, on `memory`, a second costing pass over the whole run | V14: every simulated `cost.adjust` is refused `cost.up-to-date`; the second pass commits nothing and every fingerprint is unchanged |
| DD84 | The same | `verify` after `generate` | V15: no running quantity below 0; each serial on hand at most once; `stock.on-hand` equals the engine's model row for row |
| DD85 | Two fresh kernels; then two fresh PostgreSQL 17 databases | The small trading run with `--parallel 1` and with `--parallel 8`, on `memory` and on `local` | Equal plan, ledger and state fingerprints for each pair and across the pairs. Every command of the stock stage (2b) was sent in a serial stage, one plan at a time; no `demo.lane-overlap` |
| DD86 | The small trading run on `memory` and on `local` | Read the activity log; replay the run's close stages | Every `cost.adjust` was sent by the system actor `inventory.costing` with the worker's derived command id; no demo actor sent one. No `period.close` of the run was refused, and `cost.pending` was empty before each. V9 passes with the system actors exempt from the actor table of 1.4 |
| DD87 | The test host (`WebApplicationFactory`, Testing) with its `CostingService` running; tokens as DD15 | The small trading run on `api` and, in a second database, on `local`; then the small run of `projects-company@2` before and after D2 | The generator sent no costing command and waited for quiescence (2.5) after setup and after every stock stage. Plan and ledger fingerprints are equal across the targets (the `CA` lines aggregated by 2.6), while the number of `CA` entries may differ. `projects-company@2`'s plan, ledger and state fingerprints equal the baseline pinned in the test from main 23ea3a50 |
| DD88 | The standard trading run (explicit test, not in fast CI); the small trading run | Count through the lists; run `IS` and `BS` | Every exact quota of 4.9 holds exactly (6,229 and 73 sales orders, plus the forced back order: 6,230 and 74 created; DTE1), every range holds, and the financial shape of 4.9 holds |
| DD89 | The small trading run | Read the documents | **Split delivery:** one purchase order with two receipts on two days, each invoiced separately. **Price difference:** a matched line over the order price whose difference is on 4000 with the vendor, and a `price-difference` movement for the share on hand; one of a FIFO item. **USD:** a US order received and invoiced on different days at different rates. **Back order:** the forced order of Thu 1 Oct 2026 (4.10) shipped in two parts. **Returns:** to vendors on Fri 2 Oct, Tue 3 Nov and Wed 2 Dec 2026, each credited on the next working day against its return line; from customers on Mon 12 Oct and Wed 11 Nov into `RET`, credited with their return lines. **Count:** Wed 30 Sep at `MAIN` and `SHOP`, each with at least one difference (forced, 4.6). **Bin moves** on 30 Sep, 30 Oct and 30 Nov, after which `RET` is empty. **Issues** on 14 Sep, 14 Oct and 13 Nov. **Transfers** on Thursdays, 10–14 of them, at least one in each month. **FEFO:** the first shipment of a `CON` item took the opening lot with the earlier expiry |
| DD90 | The small trading run; the standard trading run | The smoke list of 7 with D2's additions | Every report and list returns rows as stated; `cost.pending` returns none |
| DD91 | A host in Development; one in Testing; a database seeded before D2 (the agent's ceiling without the order commands) | The dev identity seed runs | The client `newday-demo-data`'s ceiling now includes the seven order commands of 1.4, and the earlier seed (D1's list, now in `EarlierDemoDataAgentSeeds`) is updated in place (`IsEarlierDemoDataSeed`). Its other refusals of DD73 still hold. `stock.post-transfer`, `item.create` and `production.release-order` are not in `SeededDemoDataAgentCommands` (checked on the seed directly); over the gateway they are refused `auth.missing-scope`, because the client's scopes follow its owner's reach (erratum E16) and the accountant holds no stock, item or production scope. The small trading run on `local` then passes the access check |
| DD92 | A test add-on in lane `stock` after `trading@1` (erratum DTE12) that takes one unit more than the model holds on the run's third working day | `generate` | `demo.insufficient-stock` (args item, location, bin, lot, requested, available) before the plan is sent; nothing of that plan committed |
| DD93 | `api`; a test host whose `CostingService` is stopped | The small trading run | Stops right after the setup stage, at the first wait for quiescence, with `demo.costing-timeout` (args the pending items and locations with their blocker); no stock stage and no `period.close` was sent. The same with only the `ProductionCostingService` stopped and the small manufacturing run: stops at the first wait after a stock stage with a release or a consumption (DME15 as amended by #596), naming the order and `production.cost-pending` |
| DD94 | The small trading run | Read the setup and the opening ledger | Opening stock by `stock.post-receipt` dated 1 Sep 2026 with offset 2900, not `opening: true`; the opening journal and the opening stock together leave 2900 as the balancing figure; the trial balance of September opens balanced; the costing pass after setup leaves nothing pending |
| DD95 | The small trading run cancelled right after the stock stage of its 20th working day (DTE13), before that day's costing pass | The same command again | The rerun's plans up to there are duplicates. The costing pass runs over their stored events and commits what the first run had not; the batches that had committed come back as duplicates or are skipped. Fingerprints equal DD85's |
| DD96 | The small trading run on `memory`; the same on `local` with Today Mon 30 Nov 2026 | `verify` | V5 is asserted on `memory` and on `local` and passes on both (since #581, decision 35; DTE11 withdrawn); V11–V15 pass on both (V16–V19 are D3 only; the same holds for the small manufacturing run with V11–V19) |
| DD97 | — | `scenarios`; `generate --scenario trading-company@1` without `--company-name` | The catalog lists `trading-company@1` with its modules (no `crm@1`) and its scales; the company is "Tähesaju Kontorikaup OÜ" and its manifest names the scenario `trading-company@1` and no module (erratum E10, DTE3) |
| DD98 | The small trading run | Read `CA` entries and `cost.layers` | Average items have no adjustment beyond rounding (none in the small run). Each FIFO item with a price difference or several layers has `CA` lines in the month it occurred, and a shipment's cost equals the layer it took |
| DD99 | The standard trading run on a developer laptop (explicit test, run by hand; the time goes in the PR) | `generate` | Under 10 minutes; no plan over 250 steps; plans in the range of 4.9; at most 360 stock-stage plans a day (`demo.plan-too-large`, rule `max-stock-plans-a-day`, never hit) |

### 9.10 The manufacturing company (D3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| DD100 | The small manufacturing run | Read the master data | Location `PLANT` without bins; 4 work centers each with a rate version from 1 Sep 2026 and a variable overhead rule; the 6 made items with a certified BOM `V1` and routing `V1`, frames before desks; `STD-2026` effective 1 Sep 2026 with every made item activated; planning parameters for the made items and a sourcing for every component |
| DD101 | The same | Read `planning.proposal-set-list` and the plans | 14 MRP runs: Tue 1 Sep and the 13 Mondays 7 Sep … 30 Nov 2026; each that had proposals saved one set `MRP-{date}` with the read's basis and accepted it in the same plan by the owner; each created purchase order was issued by the agent in the next plan |
| DD102 | The same | Follow every production order | Each was created by an acceptance, released on its start date (or earlier on a month's last working day, DME11), consumed only when covered, timed per operation, output on its last day and closed on the next working day; a desk's frame was output on an earlier day than the desk's consumption |
| DD103 | The small manufacturing run; the standard manufacturing run | `verify` | V16: 1520 equals the WIP of `production.wip` at Today, in total and per order; the reconciliation shows no difference; at the ends of September and October 2026 (small) and of every closed month (standard) some order has consumption dated on or before the month end and its output after it |
| DD104 | The same | `verify` | V17: every closed order is settled; 4050 and 4070 per order equal `production.unit-costs`; usage, efficiency and material cost variances are each non-zero over the run |
| DD105 | The small manufacturing run on `memory` and on `local` | Read the activity log; `verify` | `production.adjust-cost` and `production.settle-variances` were sent only by `manufacturing.costing`, `cost.adjust` only by `inventory.costing`; V14 including `production.cost-up-to-date`; no close was refused for `production.cost-pending`, `production.variance-unsettled` or `cost.pending` |
| DD106 | The January run | Read the work centers, sourcing, standard cost and ledger | On Fri 2 Jan 2026, before any other step of the day: new rate versions (+4 %), new sourcing versions (+3 %), `STD-2026` created, set, rolled up and activated; the products' and frames' stock revalued by `SV` entries on 4080. Orders released in December keep their cost sheet; their variances are against `STD-2025`. The quotas are exact (49 product and 25 accessory sales orders: Oct 2025 to Jan 2026 whole, February 5/19; plus the forced back order of Mon 3 Nov 2025: 26 accessory orders created, DME3) |
| DD107 | The small manufacturing run | Read the postings of Thu 15 Oct 2026 | One consumption, of the first order consumed that day whose doubled line was covered, with that line keyed double, reversed the same day by `production.reverse-posting` (reason "Wrong quantity keyed") in a plan of its own, and the right consumption in the next plan of that day (DME12); V16 and V17 still hold |
| DD108 | The small manufacturing run; the standard manufacturing run | `verify` | V11 for 1500 and 1530, V12, V13 and V15 (reservations included) hold |
| DD109 | The standard manufacturing run (explicit test); the small manufacturing run | Count through the lists; run `IS` and `BS` | The exact quotas of 4b.9 hold (2,390 and 1,062 sales orders; 40 and 20 small; plus the forced back order: 1,063 and 21 accessory orders created, DME3), every range holds, and the financial shape of 4b.9 holds (small: the WIP row only, DME5) |
| DD110 | The same | The smoke list of 7 with D2's and D3's additions | Every report and list returns rows as stated |
| DD111 | The small manufacturing run | Read the stories | The forced shortage: the first orders using the 3-day component are released with a reservation below their need and consumed only after its first receipt. The abnormal loss in November on 4070. WIP at the September and October ends (DD103). The trading stories of DD89 for the accessories |
| DD112 | The small manufacturing run | Read every close and every production order's events | No cost notice reached a closed order (no `production.cost-applied` after `production.order-closed` of the same order); no component invoice has a price difference; every purchase invoice of a component is in EUR (decision 34) |
| DD113 | Two fresh kernels; a PostgreSQL 17 database; the test host on `api` | The small manufacturing run on each, `--parallel 1` and `8` on `memory` | Equal plan fingerprints on every target, so every planning read gave the same proposals; on `api` the generator waited for quiescence (2.5) after every stock stage, so no order closed before its consumption was costed; equal ledger fingerprints; equal state fingerprints on `memory` and `local` |
| DD114 | The standard manufacturing run on a developer laptop (explicit test, by hand) | `generate` | Under 10 minutes; plans in the range of 4b.9 |
| DD115 | On `memory` and `local`: a test add-on module after `manufacturing@1` (as DTE12) that in the setup stage creates made items with their planning parameters at `PLANT`, so the read's scope has a 21st product (DME4). On `api`: the read's route answers 400 | `generate` | `demo.planning-read-refused` (args the read's errors; on `memory` and `local` `query.parameter-invalid` on `itemNo`, max 20) on Start's first working day; nothing of that day's stock stage after the read was sent |
| DD116 | The standard manufacturing run | Read `DESK-140` | `V2` saved and certified on the 2nd working day of November 2025 with `TRAY-01`, valid from 1 Jan 2026; orders with a start date before 1 Jan 2026 use `V1`, later ones `V2`; `V1` closed on Fri 2 Jan 2026 while released `V1` orders were still open, which `bom.close-version` accepts |
| DD117 | The small manufacturing run | `verify` | V18: every saved set accepted in full; every accepted proposal has its order in the set record's `orders` (`createdOrders`), matching its item, quantity and due date, with a `sourceRef` naming the set (DME16). V19: no production posting out of date order; the only reversal is DD107's |
| DD118 | The small manufacturing run | The counts of 30 Sep 2026 at `PLANT` | A quarter of the components, in item number order, less those with an open reservation; no made item; every counted row had on hand above 0 and a reserved quantity of 0 |
| DD119 | — | `scenarios`; `generate --scenario manufacturing-company@1` without `--company-name` | The catalog lists `manufacturing-company@1` with `manufacturing@1` after `trading@1`; the company is "Tähesaju Mööblitehas OÜ"; its manifest names the scenario `manufacturing-company@1` and no module (DME1, as E10). `trading-company@1`'s plan fingerprint equals the baseline pinned in its test (D2's, pinned by the D3 implementer from D2's merged main, DME2), so D3 does not change it |
| DD120 | The small manufacturing run on `memory`, cancelled right after the stock stage of Mon 12 Oct 2026 (an MRP day); separately, the same on `api` | The same command again | The rerun reads no `planning.proposals` for 1 Sep to 12 Oct: it finds each set `MRP-{date}` and rebuilds its save-and-accept plan from the stored set, which comes back `Duplicate`, and takes the order numbers from the stored result. The run completes with plan, ledger and state fingerprints equal to DD113's |
| DD121 | The small manufacturing run on `memory`, with a test add-on in lane `stock` after `manufacturing@1` (as DTE12 and DME4) that in setup creates its own made item and component at `PLANT` with **no** planning parameters (outside the MRP read's scope), with opening stock of the component, a certified BOM and routing and an activated standard cost; and on Wed 30 Sep 2026 creates, releases, consumes for and outputs part of the quantity of a standard order of that item, and never closes it | `generate` | In the costing pass of Thu 1 Oct 2026 the period-end pass sends one `production.settle-variances` for that order and September as `manufacturing.costing`, with the id `ProductionCostingWorker.VarianceCommandId(tenant, company, order, 2026-09-01, fingerprint)`; it commits a `CA` entry dated 30 Sep. Every other `production.settle-variances` of the run is of an order closed on the business day of its plan (the close path). September's `period.close` commits, the run completes, and V17 passes for the order. Without the add-on, the run's plan, ledger and state fingerprints equal a baseline pinned in the test from main after #607 merged, before #602 (as DD119) |
| DD122 | DD121's run cancelled right after the stock stage of Thu 1 Oct 2026, before its costing pass; separately, cancelled right after the stock stage of Fri 2 Oct 2026 | The same command again | The first rerun's pass sends the September settlement once; the second rerun's pass of 1 Oct sends nothing (September is settled) or is a duplicate. Both reruns' fingerprints equal DD121's |
| DD123 | DD121's add-on on `api` (the test host with the server's period-end pass off, DME35) | `generate` | The wait after the stock stage of Thu 1 Oct 2026 counts the order's September `production.variance-unsettled` (released; Thu 1 Oct is a working day, so September is not the month of the last working day) and stops with `demo.costing-timeout` naming the order and `production.variance-unsettled`; no stage after that stock stage was sent |
| DD124 | The small manufacturing run on `api` (server pass off), in which an order outputs on Fri 30 Oct 2026 and is closed by M1 on Mon 2 Nov 2026 (Sun 1 Nov is not a working day) | `generate` | The wait after the empty stock stage of Sun 1 Nov ignores that order's October `production.variance-unsettled` (the last working day on or before 1 Nov is 30 Oct); the run completes with fingerprints equal to `memory`'s (DD113). If the run has no such order, the test uses DD121's add-on with its order output on Fri 30 Oct and closed (`production.close-order`) on Mon 2 Nov |
| DD125 | `api`; the owner's, the accountant's and the agent's token each with its refresh token; a proxy answers 401, as for an expired token, to every request that carries a token after that token has been used a fixed number of times, so each actor's token expires at least twice | The small run | Completes with the plan and ledger fingerprints of the same run without expiry (DD15). Each expired token is refreshed once: a 401 is followed by one `POST /connect/token` (at `--parallel 1`; with more lanes, requests refused on the same token share one refresh) with `grant_type=refresh_token`, that actor's current refresh token and its client id, and the refused request is sent again with the new access token (a refused `POST /plans` with the same plan id, never committed twice). The second refresh of an actor sends the refresh token the first one returned |
| DD126 | `api`; the owner's token without a refresh token; the same proxy lets it expire after setup | The small run | Stops as before this rule (the first 401 ends the run, `demo.target-unavailable` for a read and the plan's error for a plan); no request reaches `POST /connect/token` |

## 10. Plan

| Increment | Content | Depends on | Scenarios |
| --- | --- | --- | --- |
| **D1: engine and the project company** | `tools/NewDay.DemoData` (library and CLI): ids, random streams, demo clock, lanes and barriers, fingerprints, preflight, resume, the three targets with the in-process access check and `TestServer` reads, the production guard, the actor table, the run report, `verify`. The building-block modules and `projects@1`, `contracts@1`, `crm@1`; scenario `projects-company@1` with the scales `small` and `standard`. `tests/NewDay.DemoData.Tests`. **Product changes** (each with its component page, and the contracts regenerated: `contracts/`, `docs/system/reference/` by `tools/system-docs.py generate`): (1) `demoDataAllowed` in the system overview (`SystemOverview` in `NewDay.Kernel`, Kernel.md; filled by Host's `SystemModule`), with the rule moved from Server's `DemoCompanySeed.Enabled` to Host's `DemoData.Allowed` (Host.md, Server.md); (2) the provenance source kind `demo` and the gateway's 403 `demo.not-allowed` (Host, Contracts; Host.md, Contracts.md); (3) the code-only `TimeProvider` parameter of `ServerApp.Build` (Server.md); (4) the dev agent client `newday-demo-data` in the identity seed (Host.md) | main as of 1473aaa (all commands used exist) | DD1–DD79 |
| **D2: the trading company** | `trading@1` and scenario `trading-company@1` (section 4). Engine: the serial stock stage 2b, the quantity model and its guard (4.6), the costing pass 2c with the product's workers, the `api` wait for quiescence, the `CA` aggregation of the ledger fingerprint, V11–V15, the per-scenario default name. **Product change:** the seven order commands added to the dev seed's `newday-demo-data` ceiling, with the update of an earlier seed (`SeededDemoDataAgentCommands`, `IsEarlierDemoDataSeed`; Host.md) | D1 (merged); inventory A1/A2, orders O1–O3, costing part B (all on main 23ea3a50) | DD80–DD99 |
| **D3: the manufacturing company** | `manufacturing@1` and scenario `manufacturing-company@1` (section 4b). Engine: the planning read (1.2), `ProductionCostingWorker` in the costing pass, V16–V19. No product change | D2; manufacturing M1, M2, M3b (reservations) and planning P1, P3 (all on main 23ea3a50) | DD100–DD120 |
| Later: fixed assets and payroll | New versions of `projects-company` that use the modules once they exist (`projects-company@2`) | the modules | — |

D1 is built in two pull requests: **D1 part 1**, the engine with the `memory` target, the small run and the speed
measurement of 6; **D1 part 2**, `local` and `api`, the guard, the product changes and the standard run.
The PostgreSQL speed measurement of section 6 (a 3-month standard-scale run on `local`) is the first step of part 2,
before the standard world is built.

## 11. Dependencies

**No new package.** Bogus (MIT) was considered for fake names and is not used (decision 12). The tool uses what
the solution already has: `NewDay.Server` and the modules, `NewDay.Kernel.Testing` (in-memory kernel), Npgsql,
`Microsoft.AspNetCore.TestHost` (already used by the tests, for the in-process reads), and a small hand-written
argument parser (`System.CommandLine` is not referenced today and is not needed). Testcontainers stays in tests.

## 12. Not in this spec

Generating from the server's dev seed (it stays as it is); a host or Aspire command that runs the generator (a
later convenience); creating identities for the demo people; part-time work and parental leave; e-invoicing,
e-mail and payment files for the demo company; personal data erasure; a second bank or a USD bank account; real
ECB rates; a year-end closing entry; extending an existing demo company to a later Today (build a new one).
For D2 and D3: import VAT and customs, landed costs, sales-order reservations, quotes that become sales orders,
order approval policies, e-invoices of orders; subcontracting, co-products and by-products, production cycles,
`specific` items, made items costed at actual cost, serial-tracked outputs, standard-costed purchased items, fixed
overhead, capacity planning, and planning schedules (decision 11).

## 13. Decisions

Decided by the orchestrator under the delegation of 5 Nov and 3 Dec, logged on #194 for Villem's later review.
🔒 marks security choices. **[V]** marks decisions Villem approved (4 Dec 2026). Villem approved decision 23 on 7 Dec 2026. The review of PR #491 changed
decisions 3, 4, 8 and 10 and added 17–22.

1. **A CLI tool in `tools/`, no host command.** A generator in the shipped server is a production risk, and a tool
   that is never shipped cannot be called there.
2. **One engine with three targets: `local` (embedded host, default), `api` (REST plans), `memory`.** The embedded
   host is fast and uses the server's own kernel configuration, key store and erasure log; REST is the faithful path
   for remote test environments. In process the engine checks access against the seeded permission sets and reads
   through a `TestServer`, so all targets fail and read alike. Their equality is a test (DD15). MCP is not used,
   because it has no plans.
3. 🔒 **[V] The production guard is checked on both sides.** The client checks loopback hosts (all of them), a
   whole-token test label, a non-production environment, a stopped server and no real company (Demo OÜ exempt by
   id). The server answers `demoDataAllowed` with the seed's rule, now in Host, and refuses every request with a
   `demo` source when it is false, before any other check. A client-only guard fails open when the client is
   misconfigured; neither side stops a malicious caller.
4. **A mix of actors, fixed per command by permissions and person-only rules.** The agent does the routine work. The
   accountant does the person-only work Bookkeeping covers. The owner (Admin) does what the Accountant role and the
   agent lack, such as VAT, periods, setup and rates. No demo role is added. The actor never depends on database
   state. This revises #194 item 116's `demo-data`/`demo-accountant` principals.
5. **Reasons read like real work; a `demo` source marks the row.** The activity log looks real, and every row is
   still traceable. In process the source is vouched, so the policy engine does not treat demo rows as documents.
6. **VAT is filed with channel `manual`, `KMD` monthly and `VD` when there are EU sales.** A demo filing can never
   reach an authority, now or after a real channel exists. No worker is needed, and `FiledByHand` is a real final
   state. This revises #194 item 116, which used the local EMTA stand-in.
7. **The generator is the bank (`DemoBank`), and statements come in only through `bank-statement.import`.** There is
   no bank fake to call. Bank code `99` cannot match a real bank.
8. **Ids are UUID version 5; the company id from the name only.** All other ids include seed, scenario@version and
   Today. One name is one company, so any change of options is caught by the manifest. SplitMix64 streams per module,
   with pinned bounded draws, weighted choice and shuffle, are stable across .NET versions.
9. **A rerun resumes. Changed options, or a company without a manifest, are refused** (`demo.options-changed`). The
   manifest is committed with `company.create` itself. Resuming through the kernel's own idempotency needs no state
   outside the system.
10. **Parallel lanes share no event stream, record or number series; shared projection rows must be commutative.**
    Time is split by resource, because the resource-day row has one writer. The lane count is a constant of the
    scenario version. One instant per parallel stage keeps `committed_at` in commit order.
11. **No schedules.** The generator sends what a schedule would, with the occurrence's date. The EU pack's `ecb-rates`
    schedule is paused in setup, because it would post real-time rates into the demo.
12. **No Bogus; name lists in the repository.** Bogus has no Estonian locale, and its output changes between versions,
    which would change the fingerprints on a package update. The lists are a few hundred lines that we control.
13. **Opening balances by one journal, without opening invoices.** Receivables and payables start at zero, and the
    projects running at Start invoice in the first month (retainers with `billFrom` = Start), so V2 and V3 hold from
    the first day.
14. **Fixed assets and payroll by journals** (3.7) until their modules exist, with the income-tax exemption pinned at
    EUR 700 a month; a new scenario version switches.
15. **Period stories are relative to Today** (*R* = four months back, reopened two months back), so every run, the
    small one included, contains them.
16. **The 10-minute budget applies to `local` with `--parallel 4`,** measured early in D1 part 1. `--parallel 1` must
    give the same result, not the same speed.
17. 🔒 **[V] The dev identity seed gets its own agent client `newday-demo-data`, in Development and Testing only**
    (1.5). Agent rows name the generator from the first run, without a browser consent. Its ceiling is limited to the
    agent's commands.
18. **A disputed invoice is credited in full, the disputed entries are reversed and the rest is invoiced again.**
    Project entries keep a clean link to exactly one live invoice; a partial credit memo of a project invoice would
    leave entries half-credited.
19. **WIP is posted for every active project on the close day, right before `period.close`.** Invoices and approvals
    of the first days of the next month still change WIP as of the month's end.
20. 🔒 **Identifiers are clearly fake: wrong check digits, Estonian IBANs at bank code 99 for every party, phones in
    the ITU-reserved `+999`.** Format-valid numbers with correct check digits could belong to real parties now or
    later.
21. **The server must be stopped for `local`,** detected by its subscriber leases. Two writers on one database would
    make the run nondeterministic and the workers would act on half-built data.
22. **Counts are quotas the engine enforces,** so the volume checks test exact rules, and the profit shape is checked
    rather than hoped for.

Added 7 Dec 2026 under #583 (D2, D3):

23. 🔒 **[V]** (Villem, 7 Dec 2026) **The demo agent's ceiling grows by the seven order commands** (`purchase.create-order`, `purchase.issue-order`,
    `purchase.post-receipt`, `sales.create-order`, `sales.release-order`, `sales.post-shipment`,
    `sales.post-invoice`), which its owner's Bookkeeping set already covers; an earlier seed is updated in place. Order
    work is the routine work agents do. Item, location, stock-document, production and planning commands stay off the
    ceiling.
24. **Costing by the product's own workers, never by a demo actor** (2.5). In process the engine runs
    `CostingWorker` and `ProductionCostingWorker` to quiescence after each stage that moved stock; over `api` the
    server costs and the generator waits. A model of the workers in the engine would drift from the product; a
    generator's `cost.adjust` would race the server's worker.
25. **`CA` entries are summed per date, account and party in the ledger fingerprint** (2.6), because their split into
    batches follows timing on a server, while their sums do not.
26. **D2 sends no inventory or order setup.** The pack's `GOODS` setups are what a new company gets; the demo shows
    them working.
27. **The engine keeps its own quantity model and never reads stock to decide** (4.6). It keeps 1.2, and its guard
    turns a module bug into a typed stop before a refused plan.
28. **Opening stock is a dated receipt offset to retained earnings, not `opening: true`**, so every inventory line has
    a stock reference and V11 holds from Start.
29. **D2 replenishes by a reorder rule in the engine**, not by planning, so the trading company does not depend on
    the planning module and its numbers stay exact quotas.
30. **No `crm@1` in the stock scenarios.** There is no quote-to-order command; an accepted quote is invoiced, which
    would bypass the stock. Wholesale orders arrive directly.
31. **The planning read is the second named exception of 1.2.** The product has no command that runs MRP by design;
    `planning.save-proposals` records the read's basis and the plan fingerprint proves equal reads (DD113). On resume
    a stored set replaces the read, so a later state is never read for an earlier day (DD120).
32. **The owner does warehouse, production, planning and standard-cost work**, because the dev seed has no such role
    and adding one is a seed change outside D2 and D3. The actor still never depends on state.
33. **Made items are `standard`; the production costing worker settles variances at close.** It is the common case
    for a furniture maker and exercises standard cost versions, roll-up, revaluation and every variance.
34. **Components are bought in EUR at the order price, and orders close the working day after their output.** So no
    late cost notice reaches a closed order, whose variances the worker would not settle again (a product gap
    reported to the manufacturing owner).
35. **V5 on `local` is asserted for every scenario since #581** (7). Until #581 the rebuild seeded the replay kernel
    stream by stream, so V5 on `local` was only reported for D2 and D3; the rebuild now replays in log position order,
    as `memory` does, and the exemption is gone.
36. **One serial stock stage** (2.5). Stock streams, cost streams and company-wide series cannot be split into
    parallel lanes without overlap; a serial stage also lets a plan use the numbers earlier plans drew.

## 14. Error codes

| Code | Field, rule, args | en | et |
| --- | --- | --- | --- |
| `demo.production-refused` | rule `environment`, `dev-tenant-only` (arg `tenants`), `server-refuses` | Demo data is never generated into production or a database with other tenants. | Demoandmeid ei looda kunagi toodangusse ega teiste rentnikega andmebaasi. |
| `demo.target-not-local` | `--connection-string` | The local target needs a database on this machine. | Kohalik siht vajab selle masina andmebaasi. |
| `demo.target-not-test` | `--url` | The address is not a local or test environment. | Aadress ei ole kohalik ega testkeskkond. |
| `demo.server-running` | arg `leases` | Stop the server on this database before generating demo data. | Peata selle andmebaasi server enne demoandmete loomist. |
| `demo.not-allowed` | — (HTTP 403) | This environment does not accept demo data. | See keskkond ei võta demoandmeid vastu. |
| `demo.real-company-present` | arg `company` | The tenant holds a real company; demo data is not mixed with real books. | Rentnikul on päris ettevõte; demoandmeid ei segata päris raamatupidamisega. |
| `demo.not-permitted` | args `actor`, `commands` | The actor may not run every command the scenario needs. | Tegija ei tohi käivitada kõiki stsenaariumi käske. |
| `demo.actor-not-allowed` | field the command | This command is not sent as this actor. | Seda käsku ei saadeta selle tegijana. |
| `demo.sign-in-required` | args `actor`, `planKey` | The next step needs a recent sign-in. Sign in again and run the same command to continue. | Järgmine samm vajab hiljutist sisselogimist. Logi uuesti sisse ja käivita sama käsk jätkamiseks. |
| `demo.today-in-future` | `--today` | Today cannot be later than the current date. | Täna ei saa olla tänasest kuupäevast hilisem. |
| `demo.options-changed` | args per option `old`, `new` | This company was built with other options, or not by the generator; use a new company name. | See ettevõte on loodud teiste valikutega või mitte generaatoriga; kasuta uut ettevõtte nime. |
| `demo.command-refused` | args `lane`, `planKey`, the kernel's errors | A command of the scenario was refused; nothing of that plan was saved. Run again to resume. | Stsenaariumi käsk lükati tagasi; selle plaanist ei salvestatud midagi. Jätkamiseks käivita uuesti. |
| `demo.lane-overlap` | args `lanes`, `stream`, `record` or `series` | Two parallel lanes touched the same stream, record or number series. | Kaks paralleelset rada puudutasid sama voogu, kirjet või numbriseeriat. |
| `demo.plan-too-large` | args `lane`, `plan`, `steps`; rule `max-250-steps` | A plan was built with more than 250 steps; the run stops before the stage is sent. | Plaanis on üle 250 sammu; käivitus peatub enne etapi saatmist. |
| `demo.plan-too-large` | args `day`, `plans`; rule `max-stock-plans-a-day` (D2) | The stock stage of one day needs more than 360 plans; the run stops before the stage is sent. | Ühe päeva laoetapp vajab üle 360 plaani; käivitus peatub enne etapi saatmist. |
| `demo.insufficient-stock` | args `item`, `location`, `bin`, `lot` (always present; empty when there is no bin or lot), `requested`, `available` (invariant decimals) (D2, DTE14) | A module planned to take more stock than the engine's model holds; nothing was sent. | Moodul kavandas võtta rohkem kaupa, kui mootori mudelis on; midagi ei saadetud. |
| `demo.costing-refused` | args `worker`, `subject`, the kernel's errors (D2) | A costing worker's command was refused; the run stops so that no period closes with uncosted stock. Run again to resume. | Kuluarvestuse töötaja käsk lükati tagasi; käivitus peatub, et ükski periood ei sulguks arvestamata kuluga. Jätkamiseks käivita uuesti. |
| `demo.costing-timeout` | arg `pending`: the first ten pending item numbers with their location (or the orders), each with its blocker code, e.g. `cost.pending` (D2, `api`, DTE14) | The server's costing has not caught up; check that its costing workers are running. | Serveri kuluarvestus ei ole järele jõudnud; kontrolli, et selle kuluarvestuse protsessid käivad. |
| `demo.planning-read-refused` | the read's errors (D3) | The read the scenario uses for order proposals was refused. | Päring, millest stsenaarium tellimuste ettepanekud loeb, lükati tagasi. |
| `demo.unknown-dependency`, `demo.dependency-cycle`, `demo.duplicate-module` | field the module | The scenario's modules do not fit together. | Stsenaariumi moodulid ei sobi kokku. |
