# Kernel correctness — tenant-scoped derived ids, in-plan audit reads, names on retried results

**Goal.** Three kernel fixes found in reviews. A module-derived command or plan id names its tenant, so one
tenant can never block another's company setup. The audit says which version of a record a decision actually
used, including a version written earlier in the same plan. A retried command returns exactly what its first
execution returned, on both kernels, account names included.

**Status.** Draft by the test author, 10 Nov 2026, from the orchestrator's decisions on #254, #252 and #259.
Agents build from it; Villem reviews it afterwards and changes become follow-up issues.

**Issues.** #254 (derived ids without the tenant: `SetupPacks.StepCommandId`, the fiscal-year period ids,
`EstonianDemoCompany`), #252 (audit records an in-plan read at the pre-plan version), #259 (retried commands on
PostgreSQL lose account names; in-memory keeps them).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
rows, values or a typed error (`code`, field). Tenants T1 and T2; company C (the same GUID in both tenants when
stated); toy accounts and records as in the kernel tests.

## 1. Derived ids include the tenant (#254)

The model is `Schedules.PlanId` (currencies spec, decision 15): a derived id is a UUID version 8 (RFC 9562
variant) from the first 16 bytes of the SHA-256 of `{kind}\n{tenant:D}\n{part 1}\n…\n{part n}`. One public
helper in `NewDay.Kernel.Abstractions` computes it for every module:

- `DerivedIds.For(TenantId tenant, string kind, params string[] parts)` — the id. `kind` is not empty; neither
  `kind` nor a part may contain a line feed (`ArgumentException`), so the encoding is injective; nulls throw
  `ArgumentNullException`.
- `DerivedIds.IsReserved(Guid id)` — true for version 8, the rule the gateway already applies
  (`kernel.reserved-id`, field `commandId` / `planId`).

`Schedules` ids are this helper's output already (step index as text, empty when there is none), so no stored
schedule id changes.

| # | Given | When | Then |
| --- | --- | --- | --- |
| K1 | — | `DerivedIds.For` on any tenant, kind and parts | Version 8, RFC 9562 variant; the same inputs give the same id; ids differ when the tenant, the kind, any part, or the number of parts differ; a line feed in the kind or a part is refused |
| K2 | — | `Schedules.PlanId/StepId/RecordId/PrecedingStepId` | Equal to `DerivedIds.For(tenant, "schedule-plan" / "schedule-step" / "schedule-record" / "schedule-preceding-step", company, code, occurrence key, step or "" )` — schedule ids unchanged |
| K3 | — | `SetupPacks.StepCommandId(tenant, company, pack, version, key)` | `DerivedIds.For(tenant, "setup-pack-step", company:D, pack, version, key)`; differs by tenant, company, pack, version and key. *Amended by auto-pack-updates (#505): the automatic path uses the kind `setup-pack-step-auto` (`SetupPacks.AutoStepCommandId`), distinct from `setup-pack-step`; the property covers both (AP9)* |
| K4 | — | `FiscalYears.OpenPeriodCommandId(tenant, company, start)` | `DerivedIds.For(tenant, "fiscal-year-period", company:D, start yyyy-MM-dd)` |
| K5 | Tenant T1, empty kernel | `company.create` C in C's context, then `countrypack.apply` EE | Every `period.open` step has id `OpenPeriodCommandId(T1, C, month start)`; every pack step (finance's and payments' `payment-setup`) has id `StepCommandId(T1, C, "EE", version, key)` |
| K6 | Tenants T1 and T2, each its own database (PostgreSQL) or kernel (in-memory) | Both run `company.create` C and `countrypack.apply` EE **with the same client command ids** | Both commit. Apart from the two client ids, every committed command id is version 8, and the derived ids of T1 and T2 are disjoint |
| K7 | — | `EstonianDemoCompany.Plan/OpenYearPlan/DemoDataPlan/EuPackPlan/DemoVendorsPlan/CurrentPackPlan(tenant, company, …)` | Plan id and every command id are version 8, deterministic, and differ between T1 and T2; demo customer and vendor **record** ids do not change (see open question 3) |
| K8 | Fresh kernel, tenant T1 | Run the tenant demo plan | Commits under its new plan id; running it again is a duplicate |

**Ids already stored (dev data).** Only the demo seed resubmits plans with derived ids on every start (pack and
period step ids are derived inside a command, and a retry of that command returns its stored result without
deriving again). So: `CommandPlan` gets `LegacyId` (init-only, `Guid?`, kernel API only — never on REST, MCP or
the generated contracts). When a plan with `LegacyId = L` is submitted and a plan was committed under `L`, the
kernel returns that stored result as a duplicate (`Committed`, `Duplicate`, `PlanId = L`, the stored steps) and
runs nothing; the fingerprint is not compared, since the legacy plan's command ids differ by construction. When
nothing was committed under `L`, the plan runs and is stored under its own id. Each tenant demo plan sets
`LegacyId` to the id the same plan had before #254, which the tenant-less builders still compute.

| # | Given | When | Then |
| --- | --- | --- | --- |
| K9 | Plan P committed under id L (both kernels) | Plan Q with id N, other command ids, `LegacyId = L` | Duplicate of P: `Committed`, `Duplicate`, `PlanId = L`, P's steps; no event, entry or audit record added |
| K10 | Nothing committed under L | Plan Q (id N, `LegacyId = L`), then Q again | Q commits under N; the second run is a duplicate with `PlanId = N`; nothing is stored under L |
| K11 | A dev database seeded with the tenant-less demo plans | The tenant demo plans (`Plan`, `DemoDataPlan`) | Each is a duplicate of its tenant-less predecessor; nothing appended, no second set of demo customers |
| K12 | — | The generated contracts | No `legacyId` member anywhere |

## 2. The audit records the version a decision observed (#252)

`IReadContext.Get` in step *k* of a plan sees the plan's overlay: the committed state plus the events of steps
0…k−1. The **read set** keeps the committed version (`VersionRead.Version`), so phase 2 and conflict detection
are unchanged. `VersionRead` also carries what the handler saw: `ObservedVersion` (the stream's version in the
overlay) and `PlanStep` (the index, from 0, of the last earlier step of the plan that appended to the stream;
null when no earlier step did). `AuditTrail.ToAuditRead` stores the observed version: `AuditRead.Version =
ObservedVersion`, `AuditRead.PlanStep = PlanStep`. Explain's command reads carry `version` and `planStep` on the
wire; a screen shows it as "version 2 (this plan, step 1)" — the step counted from 1 for people.

A synchronous reactor runs after its step's events are folded into the overlay, and its reads are recorded on that
step. So a reactor's read of a stream its own step appended to observes that step's events and names the step itself
as `PlanStep` (not an earlier one). Record saves and the synchronous projection rows an event changes count as
changes of the step too.

| # | Given | When | Then |
| --- | --- | --- | --- |
| K13 | Customer C at version 1 | Plan [`customer.update` C (v2), `sales.post-invoice` to C] | The invoice snapshot is version 2; the posting's audit reads C at version 2 with `PlanStep = 0`; its read set holds `C@1` (committed). Both kernels |
| K14 | Account A at version 1 | Plan [deposit A, deposit A, deposit A] | Audit reads of A: (1, null), (2, 0), (3, 1); read sets: all `A@1` |
| K15 | No account B | Plan [open B, deposit B] | The deposit's audit reads B at version 1, `PlanStep = 0`; read set `B@0` |
| K16 | A read not touched by an earlier step | Any plan | Audit version = committed version, `PlanStep` null (as before) |
| K17 | Plan [deposit A, deposit A] decided on A@1; another command commits to A before phase 2 | Phase 2 | The read set `A@1` is stale (`ReadSet.FindChanged` reports it) and the plan reruns, as before; a `VersionRead` whose committed version still holds is not reported, whatever its observed version |
| K18 | K14 | `POST /explain` the second deposit's entry | `reads` has `{ stream: "toy.account/A-1", version: 2, planStep: 0 }` |
| K19 | — | `AuditTrail.ToAuditRead(new VersionRead(s, 1, observedVersion: 2, planStep: 0))` | `AuditRead(Version, s, 2, PlanStep: 0)` |

Audit records stored before this change have no `planStep` and read back with null.

## 3. A retried command returns its first result, account names included (#259)

A duplicate's `StepResult.AccountNames` equals the first execution's. On PostgreSQL the stored result is rebuilt
from the logs, so the names are folded from each account's events **up to the posting step's cut-off**, never
from current state (that would show today's names). The cut-off is the position of the last event appended by
this step or an earlier step of its plan; when none of those appended events, the last event before the plan's
first event (or, when the plan appended none, everything committed before it). This is the fold explain uses
(ADR 0013 item 4), extracted into one shared helper. Both kernels return identical results.

| # | Given | When | Then |
| --- | --- | --- | --- |
| K20 | 1200 named "Receivables"; posting P to 1200 and 3000 (3000 unnamed) | Rename 1200 to "Trade receivables"; retry P | The retry's `AccountNames` = the first result's: `{1200: Receivables}` (3000 left out). Both kernels, identical |
| K21 | 1200 named "Receivables" | Plan [rename 1200 "Trade receivables", post P]; retry the plan; retry P alone | All three show `{1200: Trade receivables}` |
| K22 | 1200 named "Receivables" | Plan [post P **without events**, rename 1200]; retry the plan and P alone | `{1200: Receivables}` — the name as P saw it, not the plan's end |
| K23 | SI-1 posted with the Estonian chart | `account.update` 1200 to another name; retry the posting | The retry's names equal the first execution's (the Estonian names before the rename); both kernels |

## 4. Invariants (property-tested)

- **Derived ids** (K1, K3, K4): deterministic, version 8, injective over tenant × kind × parts; the module
  helpers are injective over tenant × company × (pack, version, key) or (start).
- **Audit = observed** (K13–K16): for random toy plans of up to four steps, every version read in every audit
  record has `Version` = the stream's version after the earlier plans and the earlier steps of its own plan, and
  `PlanStep` = the last earlier step that appended to it; the read set keeps the pre-plan version; simulate and
  execute agree on both. Both kernels.
- **Party snapshot** (`docs/specs/party-snapshot.md`): the exception for in-plan updates is gone — the audit
  read is the snapshot's version, marked with the earlier step when the plan changed the party.
- **Idempotent retries** (K20–K22): for random plans of renames and postings, retrying every committed plan and
  every committed posting alone returns the first result, names included; both kernels give the same.

## Not in this change

- Partitioning streams, number series and the command log by tenant inside one database. A database holds one
  tenant (ADR 0003); the host currently serves every identity tenant from one database, so two tenants there
  still collide on stream keys (company `C` exists). Tenant-to-database routing is separate work.
- Showing reads on screen: the web app does not render command reads yet; the wire carries what it needs.
- Marking value and number reads as in-plan: a value read already records the value used.

## Open questions (decided here; Villem may change them)

1. **How old ids keep working.** `CommandPlan.LegacyId`, matched only when the kernel has a plan stored under
   it; the tenant-less builders stay (they compute the legacy ids, and tests use them to make "old" databases).
   Alternative: the seed checks state before each plan; rejected because the data plans would then be refused
   (customer exists) on every start and log as failures.
2. **Pack and period ids need no compatibility.** They are derived inside a command; a retry returns the stored
   result, and re-applying a pack skips existing records by key.
3. **Demo record ids** (customers, vendors) keep their company-only derivation. They key streams inside the
   tenant's database, not the shared logs, and changing them would seed a second set of demo customers into every
   existing dev database.
4. **Step numbering.** `PlanStep` is 0-based like `AuditRecord.Step`; screens add 1.
