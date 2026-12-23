# Projects (`src/NewDay.Modules.Projects`)

> Resources with dated cost and sales prices, projects with tasks, budget, billing method and billing plan, time and
> expense entries approved by a person, project billing through `sales.post-invoice` (time and materials, fixed price,
> milestones), crediting through `sales.post-credit-memo`, and project work in progress (WIP) posted to the ledger and
> enforced at period close. People record and approve through the web; agents may record (an agent's entry is a
> proposal) but never approve. Depends on Finance (company, accounts, posting groups, tax categories, dimensions,
> calendars, period close slots) and Sales (customers, `PostSalesInvoice`, `PostSalesCreditMemo`). Country-neutral.

**Specs:** [slice-3/services.md](../../specs/slice-3/services.md) (scenarios J1–J74; §12 capacity on the resource
record, J81–J93, #297),
[slice-4/period-close.md](../../specs/slice-4/period-close.md) (PC30–PC35, WIP close blocker),
[slice-4/personal-data.md](../../specs/slice-4/personal-data.md),
[invoice-line-person-names.md](../../specs/invoice-line-person-names.md) (IL1–IL42, #508),
[posting-groups-setup.md](../../specs/posting-groups-setup.md) (PG10–PG14, #58).
**ADRs:** [0017 follow-up steps and multi-event projections](../../adr/0017-multi-event-projections-and-follow-up-retries.md),
[0018 multi-key sync projections](../../adr/0018-multi-key-sync-projections.md),
[0022 record directories](../../adr/0022-record-directories.md).
**Reference:** [commands and events](../reference/projects.md) (generated).

## Concepts

- **Resource** — a person who records time: name (personal data, subject `resource`), calendar, optional sign-in user,
  blocked flag, optional role (`roleCode`, a resource role of the company), optional resource posting group
  (`postingGroup`, from Finance — its product group overrides the project's on T&M time lines), price list. The creation row (no valid-from) applies before every dated row; an entry takes the row
  with the latest valid-from on or before its date (`ProjectRules.PriceOn`).
- **Project** — code, name, customer, billing method, product posting group, tax category, tasks, budget lines,
  billing plan, per-project resource prices, dimensions, optional start/end dates. Customer, method, product group and
  tax category are fixed after creation.
- **Billing method** — `TimeAndMaterials` (approved billable entries are invoiced at their value), `FixedPrice` (plan
  lines are dated instalments), `Milestones` (plan lines are invoiced once completed). On the last two, entries track
  cost only and are never billable.
- **Entry** — time (hours, ≤ 24 per resource per day) or expense (amount, billable amount). Status `Submitted` →
  `Approved` / `Rejected`; `Approved` → `Reversed`. Cost and value are rounded per entry to the base currency, half away
  from zero.
- **Unbilled work** — approved, billable entries not on an uncredited invoice.
- **Resource role** — a company list of roles (`code`, `name`), e.g. CONSULTANT "Konsultant". Invoices name the role
  instead of the person by default.
- **Person on invoice lines** — `role` (default), `none` or `name`: what a time line of a project invoice says about
  the person. The company setting `projects.billing-settings/{company}` holds it (no record = `role`); a project may
  override it (`ProjectState.PersonOnInvoiceLines`, null = the company's). Only a person sets either, with a reason.
- **WIP** — sales value of earned, unbilled work as of a date; posted as the change against the WIP posted so far.
- **Capacity** — the hours a resource's calendar makes available in a month: hours per day × the month's working days
  (working weekdays that are neither a public holiday of the calendar's set nor a company day off). Computed on every
  read of the resource record for this month and next (spec services §12); never stored, never decided on. Absences
  and working days shortened before holidays are not subtracted.

## Streams and state

All keys start with `{company}:`.

| Stream / record | Kind | State |
|---|---|---|
| `projects.resource/{company}:{resourceId}` | versioned record | `ResourceState` |
| `projects.project/{company}:{code}` | versioned record | `ProjectState` |
| `projects.directory/{company}` | record directory (ADR 0022) | `RecordKeys` of the company's project records |
| `projects.resource-role/{company}:{code}` | versioned record | `ResourceRoleState` (code, name) |
| `projects.resource-role-directory/{company}` | record directory | the company's role records |
| `projects.billing-settings/{company}` | versioned setting | `ProjectBillingSettingsState` (`PersonOnInvoiceLines`); no record = `role` |
| `projects.setup/{company}` | versioned setting | `ProjectPostingSetupState` (WIP account, WIP revenue account) |
| `projects.wip-accounts/{company}:{code}` | versioned record | `ProjectWipAccountsState`: the accounts the project's posted WIP sits on |
| `projects.entry/{company}:{entryId}` | event stream | `ProjectEntryState` (also the record receipts attach to) |
| `projects.ledger/{company}:{code}` | event stream | `ProjectLedgerState`: plan-line progress, invoices, credits, posted WIP and its as-of date |
| `projects.billing/{company}:{salesCommandId}` | event stream | `ProjectBillingState` (the billing request of one invoice step) |
| `projects.position/{company}:{code}` | sync projection (entry and ledger events) | `ProjectPosition`: submitted/approved hours, actual cost, unbilled hours/value, invoiced net, posted WIP |
| `projects.unbilled/{company}:{code}` | sync projection | `ProjectUnbilledEntries` (summaries of unbilled entries) |
| `projects.task-use/{company}:{code}:{task}` | sync projection | `ProjectTaskUse` (entries ever recorded on the task, rejected and reversed included) |
| `projects.resource-day/{company}:{resourceId}:{date}` | sync projection of `project-entry.time-recorded` | `ResourceDayState` (entry ids) |
| `projects.invoice/{company}:{escaped invoiceNo}` | sync projection of `project.invoiced` | `ProjectInvoiceLink` (project, net, entries, plan lines) |
| `projects.wip-open/{company}:{bucket}` | sync projection keyed on state (#318) | `ProjectWipOpenRow`: per project of the bucket, its unbilled entry count and whether posted WIP is not 0 |
| `projects.invoiced-month/{company}:{yyyy-MM}:{bucket}` | sync projection keyed on state (#318) | `ProjectInvoicedMonthRow`: per project invoiced in the month, the latest posting date |
| `projects.invoiced-months/{company}:{bucket}` | sync projection keyed on state (#318) | `ProjectInvoicedMonthsRow`: the months with an `invoiced-month` row of the bucket |
| `projects.billing-plans/{company}:{bucket}` | record projection of `projects.project` (#318) | `ProjectPlanLinesRow`: plan line codes of fixed-price and milestone projects |
| `projects.plan-invoiced/{company}:{bucket}` | sync projection keyed on state (#318) | `ProjectPlanLinesRow`: the plan line codes invoiced now |

## Commands

### Master data and setup

| Command | What it does | Main errors |
|---|---|---|
| `resource.create` | Version 1 with the creation price row, optional role and optional posting group. | `finance.company-not-found`, `resource.id-required`, `resource.name-required`, `resource.unit-cost-invalid`, `resource.unit-price-invalid` (≥ 0, ≤ 6 decimals), `finance.calendar-not-found`, `resource.exists`, `resource.role-not-found` (`roleCode`), `posting.group-not-found` (`postingGroup`) |
| `resource.update` | Name, calendar, user, role and posting group (explicit null clears), blocked. | `resource.not-found`, `resource.version-conflict`, `resource.role-not-found`, `posting.group-not-found` |
| `resource-role.create` / `resource-role.update` | A role: code (as a project code), name (≤ 100). Update changes the name. | `resource-role.code-invalid`, `resource-role.exists`, `resource-role.not-found`, `resource-role.name-required`, `resource-role.name-invalid`, `resource-role.version-conflict` |
| `project.set-billing-settings` | The company's person on invoice lines; person only, requires a reason; setting the value in effect saves nothing. Scope `setup.admin`. | `project.person-only`, `kernel.reason-required` |
| `project.set-invoice-line-person` | The project's override (null = the company's); person only, requires a reason; a new project version. | `project.person-only`, `project.not-found`, `project.version-conflict` |
| `resource.set-price` | Adds or replaces the dated price row of `validFrom`. | price errors |
| `project.create` | Version 1. | `project.code-invalid`, `project.exists`, `project.name-required`, `project.tasks-required`, task code/name/duplicate errors, budget errors, `project.billing-plan-not-allowed` (T&M) / `project.billing-plan-required`, plan line errors, resource price errors, `project.end-before-start`, `finance.posting-group-not-found`, `finance.tax-category-not-found`, `sales.customer-not-found` |
| `project.update` | Lists given replace the stored ones (a list left out keeps them); dates cleared by explicit null. Only lines that changed against the stored ones are checked (#360 item 2, [ADR 0061](../../adr/0061-update-handlers-check-changed-lines.md)): a line equal in value (40 = 40.00) to a stored line not matched yet is unchanged (moved or kept; a copy is new), so an Edit that sends every list as stored is not refused for a resource or dimension value that no longer exists; edited and added lines are checked as on create. Rules over a whole list always hold: at least one task, unique task and plan line codes, one price per resource, a dimension once, the plan by billing method, every budget line's task among the project's tasks. Nothing changed → nothing saved. | `project.version-conflict`, `project.task-in-use` (task with entries, from `projects.task-use`), `project.plan-line-locked` (invoiced line or completed milestone), the create errors of changed lines |
| `project.set-posting-setup` | Sets the WIP (balance sheet) and WIP revenue (income) accounts; requires a reason. | `PostingSetup.DirectPostingAccount` errors, `project.wip-accounts-same` |

### Entries

| Command | Event | Rules |
|---|---|---|
| `project-entry.record-time` | `project-entry.time-recorded` | Hours > 0, ≤ 24, ≤ 2 decimals; the resource's submitted + approved hours that day plus these ≤ 24 (`project-entry.day-over-24-hours`, read from `projects.resource-day`); resource exists, not blocked; project and task exist; date within project dates; `billable: true` refused on plan-billed projects. Unit cost from the resource's price for the date; unit price from the project's resource price, else the resource's. Billable defaults to the task's flag. |
| `project-entry.record-expense` | `project-entry.expense-recorded` | Amount > 0 at currency precision; billable amount ≥ 0 (default = amount); same project/task/date checks; optional resource. Receipts are attached with `attachment.add` on the entry stream. |
| `project-entry.approve` | `project-entry.approved` per entry | Actor must be a person (`project-entry.approval-needs-person`); each entry submitted, named once. |
| `project-entry.reject` | `project-entry.rejected` | Submitted only. |
| `project-entry.reverse` | `project-entry.reversed` | Requires a reason; approved and not invoiced (`project-entry.invoiced`, suggests crediting the invoice). The compensating command of approval. |

### Billing

| Command | What it bills | Main errors |
|---|---|---|
| `project.invoice-time-and-expenses` | T&M only. The named entries, or every unbilled entry dated ≤ `upTo` (from `projects.unbilled`, each re-read from its own stream). One line per entry, ordered by date, time before expense, id: hours × unit price for time, 1 × value for an expense. The line text is composed by the decision rule `projects.invoice-line-text` (below). Supply date = `upTo`. | `project.billing-method-mismatch`, `project-entry.entries-required`, `project-entry.duplicate`, `project-entry.not-found`, `project-entry.not-in-project`, `project-entry.not-approved`, `project-entry.not-billable`, `project-entry.already-invoiced`, `project-entry.after-up-to`, `project.nothing-to-bill` |
| `project.invoice-billing-plan` | Fixed price or milestones. The named plan lines, one line each (1 × amount). Supply date = the line's date (fixed price) or completion date (milestone); all lines must share it. | `project.billing-method-mismatch`, `project.plan-lines-required`, `project.plan-line-duplicate`, `project.plan-line-not-found`, `project.plan-line-invoiced`, `project.milestone-not-completed`, `project.plan-line-dates-differ` |
| `project.complete-milestone` | Milestones only: emits `project.milestone-completed` into the ledger. | `project.billing-method-mismatch`, `project.plan-line-not-found`, `project.milestone-already-completed` |

Invoice lines carry the project's product group (or, on a time line whose resource has a resource posting group with a
product group, that group's product group — PG12), tax category and dimensions. Both billing commands emit
`project.billing-requested` into `projects.billing/{company}:{salesCommandId}`, with
`salesCommandId = DerivedIds.For(tenant, "project-invoice", company, commandId)`. Then (same pattern as
[Modules.Contracts](Modules.Contracts.md)):

1. `BillingHandlers.Reactor` (`ISyncReactor<ProjectBillingRequested>`) returns `PostSalesInvoice` as the next step of
   the same plan (customer, posting/document/supply/due dates, lines). The request's entry lines carry only the
   entry's own description and `lineRefs` (entry id, kind, date, resource id), so no name is in the request. The
   reactor reads the effective person setting (project override, else company, else `role`), each line's resource
   and role, and asks `projects.invoice-line-text` for `(text, personText)`: `text` becomes the line's `description`,
   `personText` its sealed `personText` (subject `resource`). An erased resource reads as no name. A rule error refuses
   the billing step (kernel M1).
2. `InvoiceContributor` (`IContributor<PostSalesInvoice>`), for a reserved derived id with a request: refuses
   `project.invoice-mismatch` if the posted net differs from the request's net; otherwise emits `project.invoiced` into
   the ledger and `project-entry.invoiced` into each entry.
3. `CreditContributor` (`IContributor<PostSalesCreditMemo>`): when a credit memo names an invoice found in
   `projects.invoice/…`, emits `project.invoice-credited` (the link's full net) and `project-entry.invoice-credited` per
   entry; the entries and plan lines are unbilled again and can be billed again.

The invoice's ledger postings are Sales' (see [Modules.Sales](Modules.Sales.md)). Crediting the invoice is the
compensating action of billing.

### WIP

`project.post-wip` {projectCode, asOf, postingDate?}:

- Needs the project posting setup (`finance.setup-missing-account` otherwise) and an as-of date not before the last
  posted one (`project.wip-as-of-before-last`).
- WIP as of the date (`WipHandlers.Wip`):
  - T&M: value of approved billable entries dated ≤ as-of that were not invoiced as of that date — today's unbilled
    entries plus entries on invoices posted after as-of, minus entries on invoices posted ≤ as-of that were credited
    only after as-of.
  - Fixed price: plan lines dated ≤ as-of not invoiced by as-of. Milestones: lines completed ≤ as-of not invoiced by
    as-of.
- Change = WIP − posted WIP. No change and no account move → accepted, nothing written.
- Journal entry on the posting date (default as-of), with the project's dimensions:
  **Dr WIP account** (party `project:{code}`) / **Cr WIP revenue account**, by the change (signs flip for a decrease).
  If the posting setup changed since the last posting, the posted WIP is first moved off the old accounts and the full
  WIP posted onto the new ones; `projects.wip-accounts/…` is then saved with the new accounts.
- Emits `project.wip-posted` {asOf, postingDate, wip, previous, change}. Corrections are by the next posting (WIP is
  recomputed and the difference posted); there is no separate reversal command.

## Events

| Event | Consumers |
|---|---|
| entry events (`project-entry.*`) | entry fold; sync projections position, unbilled, task-use, resource-day |
| `project.billing-requested` | `BillingHandlers.Reactor`; billing fold read by `InvoiceContributor` |
| `project.invoiced`, `project.invoice-credited`, `project.milestone-completed`, `project.wip-posted` | ledger fold; position projection; `project.invoiced` also feeds `projects.invoice/…` |

No other module consumes them.

## Read side

| Name | Kind | What it shows |
|---|---|---|
| `project` | record | project with position figures beside the budget; actions change, record time, record expense, invoice time and expenses, invoice billing plan, complete milestone, post WIP |
| `resource` | record | resource with price list and capacity this month and next; action set price |
| `project-entry` | record (history, attachments) | entry; actions approve (submitted), reject (submitted), reverse (approved and not invoiced) |
| `project.list` | query | all projects (cap 5000), filter billing method, default by code |
| `resource.list` | query | resources, filter blocked |
| `project-entry.list` | query | entries, filters project, kind, billable, status, date range; default date descending |
| `resource-role` | record | role; action change |
| `project-billing-settings` | record (any id reads the company's) | the company's person on invoice lines (`role` without a record); action set billing settings (`setup.admin`) |
| `resource-role.list` | query | the company's roles by code |
| `project.billing-settings` | query | the one row of the company's billing settings |
| `project`, `resource`, `resource-role` | lookups | |

The `project` record also shows the effective person on invoice lines with "from the project" or "from the company"
and the action *Person on invoice lines*; `resource` shows its role and posting group (prefilled on Edit).

**Capacity on the resource record (#297, spec services §12, J81–J93).** `ResourceView` ends with `capacity` (two
`ResourceCapacityView` rows, this month first: `from`, `to`, `workingDays`, `publicHolidays`, `companyDaysOff`,
`hours`), `holidaySet` (the calendar's set, or null) and `capacityProblem` (`calendar-not-found` or
`holidays-unavailable`, else null; when set, `capacity` is an empty list). `ResourceCapacity.ReadAsync` computes it on
each read:

1. The months come from `ReadScope.Today` (the company's zone, Z18–Z20); December's next month is January.
2. With committed reads (`ReadScope.Committed`, else the state store or the host's services when they are the kernel),
   the calendar record and `WorkingCalendars.TryHolidays` over both months run in one `ReadCommittedAsync`, so they
   come from one snapshot. A missing calendar is `calendar-not-found`; a year the slot `finance.public-holidays` does
   not answer is `holidays-unavailable` (no capacity rather than one without the holidays).
3. Without committed reads the calendar comes from `scope.State`: missing is `calendar-not-found`, a calendar with a
   set is `holidays-unavailable` (the slot cannot be asked), a calendar without a set is answered.
4. A provider or committed read that throws (anything but `OperationCanceledException`) logs one warning naming the
   resource, the calendar and its set, and answers `holidays-unavailable`; `holidaySet` is null when the calendar was
   not read. The record itself always opens.

Working days and hours are Finance's rule (`WorkingCalendars.WorkingDays` and `WorkingHours`); the read only counts
which working weekdays a public holiday or a company day off took away (a day that is both counts as a public
holiday). The read writes nothing; no command or state carries capacity, and the record actions' prefills are
unchanged. The web shows the rows from the generated metadata (no hand-written UI).

Views: grids `project.list`, `resource.list`, `project-entry.list` (section "Projects and services"); forms
`project.create`, `project.update`, `resource.create`, `resource-role.create`, `project-entry.record-time`,
`project-entry.record-expense`, `project.invoice-time-and-expenses`. The roles and the billing settings have no
navigation entry (RN60's table has none); they open from the resource form's role field and as records.

**Record existence probe (#745).** `project-billing-settings` declares `RecordReadDefinition.Locate`: one record per
company keyed by the company alone (no `{company}:` prefix), so every id names it, set or not, as the read answers.
`resource` and `project-entry` say `GuidIds` (their reads parse the id as a GUID, so the key-form probe finds them by
any spelling of it, in "D" form). The other project records use the key-form probe.

## Extension points

- **Fills:** `PeriodSlots.CloseBlockers` (chained) with `WipCloseBlockers`: when a posting setup exists, for every
  candidate project (below) whose WIP as of the period end differs from what is posted (or whose accounts moved), and
  whose last WIP as-of is not after the period end, adds a **hard** blocker `project.wip-not-posted` suggesting
  `project.post-wip` (spec period-close PC30–PC35). Since #318 it reads no directory.
- **Fills:** `PersonalDataSlots.Subjects` with `ResourcePersonalData`: subject kind `resource` is a natural person, with no
  linked subjects but those a module before it gave (#909).
- **Fills:** contributors on `sales.post-invoice` and `sales.post-credit-memo` (above).
- **Declares:** the decision rule `projects.invoice-line-text` (`ProjectSlots.InvoiceLineText`, request
  `InvoiceLineTextRequest`, result `InvoiceLineText`), replaceable with `rule-binding.set`. Built-in: expense
  `"{d} {description}"`; time `"{d} {role}: {description}"` (or `"{d} {description}"` without a role) and, under `name`
  with the name available, person text `"{d} {name}: {description}"`. The kernel's check refuses an empty text, a text
  that names the person as a whole word (unless the description or role does), and a person text outside `name`.
- **Fills:** `ICommandValidator<RestoreRecordVersion>` (`InvoiceLinePersonHandlers.RestoreGuard`): refuses restoring
  any billing-settings version (`project.billing-settings-restore-not-supported`) and a project version whose override
  differs (`project.restore-changes-invoice-line-person`).
- Accounts come from the project posting setup and finance; tax from the sales engine.

## Workers and integrations

None. WIP is posted by command (manually or from a schedule); billing runs as follow-up steps in the same plan.

## Invariants

| Invariant | Proved by |
|---|---|
| An entry is never billed twice; position and WIP stay right over random months | `ProjectPropertyTests.Random_months_never_bill_an_entry_twice_and_keep_the_position_and_WIP_right` |
| Retrying a committed project command returns its stored result and changes nothing | `ProjectPropertyTests.Retrying_any_committed_project_command_returns_its_stored_result_and_changes_nothing`, `ProjectCreditAndRetryTests` |
| WIP as of a date matches an independent oracle, also after credits | `WipAsOfOracleTests`, `WipAsOfCreditTests`, `WipTests` |
| WIP account balance per project = WIP of its last posting, also after the setup moves | `WipAccountChangeTests` |
| Period close is blocked while WIP is not posted | `PeriodCloseWipTests`, `PeriodCloseWipPostgresTests` |
| No resource name in plaintext in `project.billing-requested`; the name only in the sealed `personText`; settings, override, role, name and binding changes conflict with a decided billing plan | `InvoiceLinePerson*Tests`, `InvoiceLineTextRuleTests`, `InvoiceLinePersonPostgresTests` (IL30) |
| The resource record's capacity is the calendar's working hours (hours per day × working days; working days + public holidays + company days off = working weekdays); the two rows are this month and the next | `ResourceCapacityPropertyTests`, `ResourceCapacityTests` (J81–J89, J92, J93), `ResourceCapacityWireTests` (J81, J90, J91, J93 on the host) |
| Concurrency and PostgreSQL parity | `ProjectsPostgresTests`, `ProjectEntryIndexPostgresTests`, `ProjectUpgradePostgresTests` |
| An Edit sending every list as stored is accepted and saves nothing, also with a stale resource or dimension value in it; a changed line is checked as before | `ProjectEditTests` (J75–J80), `ProjectEditChangedLinesTests` (PL1–PL4, #360) |
| `project.update` matches sent lines to stored ones by value, each stored line at most once: a moved, kept or rescaled stored line is not checked, a copy or a changed line is; a dimension given twice is refused whichever entry changed | `ProjectEditMultisetTests` (PL5–PL8; properties PL9 budget, PL10 dimensions, simulate = execute; ADR 0061) |

## Known limits and follow-ups

- A completed milestone has no compensating command; it can only be invoiced (and the invoice credited).
- `project-entry.approve` from a record does not pre-fill the entry: the person picks entries (comment in
  `ProjectReads`, follow-up).
- The project, resource and entry lists read all records of the company, capped at 5000 rows.
- Capacity is shown only on the resource record and only for this month and next (spec services open question 26):
  no capacity on the resource list, per project or over a range. Absences and shortened working days before holidays
  are not subtracted (open questions 23, 24). A calendar change applies to whole months (open question 25).
- A name inside an entry's own description is not detected (spec "Known limits").
- A credit memo naming a project invoice always marks the whole invoice credited (`project.invoice-credited` carries
  the invoice's full net). A partial credit memo (with `lines`, orders S4) of a project invoice is refused
  `project.partial-credit-not-allowed` by `CreditContributor`.

## Language-aware resource list (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md) (LV97, LV98). `resource.list` sorts names in memory with the company's collation (`ReadScope.CollationAsync`),
so an Estonian company lists Saara Saar, Zoja Zeman, Tiit Tamm, Õie Org, Ülo Uus; search is accent-insensitive. The
other in-memory lists sort with `ReadScope.Collation`, which the read endpoints set, so on the host they follow the
company's collation too.

## The close reads only projects that can block (#318)

Spec [period close](../../specs/slice-4/period-close.md) decision 19 (PC77–PC83, PC89, PC90, PC94).

- **Buckets.** Each candidate row is one of 16 per company: the unsigned 64-bit FNV-1a hash of the project code's UTF-16
  code units (offset basis 14695981039346656037, prime 1099511628211) modulo 16, written `00` to `15`
  (`ProjectCloseFolds.Bucket`). Rows hold project codes, plan line codes, counts, flags and dates, in ordinal order of
  the code; never a name or an amount.
- **The rows** (`ProjectCloseFolds`, registered in `ProjectsModule`; pure, no reads): `wip-open` follows each entry
  event's change of `IsUnbilled` (before vs after the entry's state) and each `project.wip-posted` that changes whether
  the posted WIP is 0; a project leaves the row when its count is 0 and its flag clear. `invoiced-month` takes the
  latest posting date of a project's invoices in the month; `invoiced-months` is keyed only on a project's first
  invoice in a month (the ledger before it has none) and lists the months. `plan-invoiced` follows the plan lines the
  ledger shows invoiced after `project.invoiced` and `project.invoice-credited`. `billing-plans` is folded from the
  saved project versions (ADR 0023 record projection): the plan line codes of a fixed-price or milestone project. No
  key without a change: an event or save that changes nothing a row stores writes no row and locks none. The
  categories are folded on first use from the log and the change log (no schema migration).
- **The candidates** (`WipCloseBlockers.Candidates`) for period end E: the projects in the 16 `wip-open` rows (posted
  WIP or unbilled entries), those with an invoice posted after E (for each bucket, the `invoiced-month` rows of the
  months its `invoiced-months` row lists from month(E) on), and those with a plan line in `billing-plans` that is not in
  `plan-invoiced`. All 16 rows of each index are read every time, so the close's fixed reads do not depend on the data.
  Each candidate is then decided as before (`BeforeLast`, `WipHandlers.Change`); `Change` takes `readHeld`: the close
  passes false and reads `projects.wip-accounts` only when posted WIP is not 0, `project.post-wip` passes true. The
  blockers equal the full scan's (PC81); idle and fully invoiced projects cost nothing.
- **Write side.** An approval, a reversal, an invoice or credit memo of entries and a WIP posting that changes the flag
  also lock one of 16 `wip-open` rows; a project invoice one `invoiced-month` row of its month (and the bucket's
  `invoiced-months` row on the project's first invoice of that month); a project save that changes its plan lines
  one `billing-plans` row. Two such commands on projects of the same bucket serialise on that row.
- **Tests:** `PeriodCloseCandidateTests`, `PeriodCloseCandidatePropertyTests` (PC81: equal to the full scan over random
  histories), `PeriodCloseCandidatePostgresTests` (PC82 rerun between the phases, PC83 rebuild and first-use build),
  `PeriodCloseScalePostgresTests` (PC89–PC91, PC94, PC95).
