# Kernel (`src/NewDay.Kernel`)

> The kernel is the only code that changes state. It builds the module catalog, runs every plan through the pure
> `PlanRunner` (shared by the in-memory test kernel and the PostgreSQL kernel), and commits the outcome with two-phase
> execution on PostgreSQL 17. It also owns the built-in commands every company needs (periods, number series,
> record restore, schedules, feature flags, policies and approvals, custom fields, personal data), the audit trail, and
> the read-side explain, history, activity log and balance reads. It knows no business domain and no country. Callers:
> the contract surfaces (`NewDay.Contracts`) for people and agents, host workers (`ScheduleWorker`,
> `PersonalDataMaintenanceWorker`, module subscribers), and tests through `NewDay.Kernel.Testing`. It depends only on
> [Kernel.Abstractions](Kernel.Abstractions.md) and the packages Npgsql, Cronos, Cel.NET and BouncyCastle.

**Specs:** [kernel-ids-audit](../../specs/kernel-ids-audit.md), [kernel-event-command-index](../../specs/kernel-event-command-index.md),
[paged-read-models](../../specs/paged-read-models.md), [balance-projection](../../specs/balance-projection.md),
[provenance-and-activity-log](../../specs/provenance-and-activity-log.md), [provenance-shared-key](../../specs/provenance-shared-key.md), [period-close](../../specs/slice-4/period-close.md),
[policy-engine](../../specs/slice-4/policy-engine.md), [reactor-follow-up-policy](../../specs/reactor-follow-up-policy.md), [policy-order-totals](../../specs/policy-order-totals.md), [feature-flags](../../specs/slice-4/feature-flags.md),
[custom-fields](../../specs/slice-4/custom-fields.md), [personal-data](../../specs/slice-4/personal-data.md),
[company-time-zone](../../specs/slice-4/company-time-zone.md), schedules in [currencies](../../specs/slice-2/currencies.md) §2,
[system-modules](../../specs/system-modules.md), [company-archive](../../specs/company-archive.md),
[agent-journals](../../specs/agent-journals.md), [second-person-setting](../../specs/second-person-setting.md).
**ADRs:** [0001](../../adr/0001-solution-foundation.md), [0002 audit and explain](../../adr/0002-audit-and-explain.md),
[0003 PostgreSQL kernel](../../adr/0003-postgresql-kernel.md), [0006](../../adr/0006-master-data-projections-simulate.md),
[0013 account names](../../adr/0013-chart-of-accounts-and-account-names.md), [0015 list indexes](../../adr/0015-list-indexes.md),
[0017](../../adr/0017-multi-event-projections-and-follow-up-retries.md), [0018](../../adr/0018-multi-key-sync-projections.md),
[0022 record directories](../../adr/0022-record-directories.md), [0023 warnings](../../adr/0023-kernel-warnings.md),
[0024 personal data](../../adr/0024-personal-data-crypto-shredding.md), [0028 provenance](../../adr/0028-provenance-envelope-and-activity-log.md),
[0029 balance projection](../../adr/0029-balance-projection.md), [0043 company archive](../../adr/0043-company-archive-gate.md),
[0063 person-only commands](../../adr/0063-person-only-commands.md).
**Reference:** [period](../reference/period.md), [schedule](../reference/schedule.md), [feature](../reference/feature.md),
[release-ring](../reference/release-ring.md), [policy](../reference/policy.md), [approval](../reference/approval.md),
[notice](../reference/notice.md), [schema](../reference/schema.md), [queries](../reference/queries.md), [policy facts](../reference/policy-facts.md) (generated).

The command path end to end is described in [architecture](../architecture.md#how-a-command-runs); this page lists
what lives where.

## Concepts

- **Catalog** (`ModuleCatalog`): everything the installed modules registered, checked as a whole at startup.
  A declared endpoint (`IModuleBuilder.Endpoint`) is checked as it is registered (method, path and parameters,
  duplicates, query members, GR5's agent rules) and, once every module has registered, for its `Command`: a command
  that no installed module registers (nor a surfaced kernel command) is a problem. Since
  [mcp-parity](../../specs/mcp-parity.md) decision 8 (#578) these are problems too: `AgentReadable` and `AgentWritable`
  both set; `AgentWritable` on a method other than POST; an agent endpoint without `Operation` or `Command`; any
  endpoint with both `Operation` and `Command` (`MapContract` checks only one); an empty `Command`; an `Upload` on a method other than POST, with `MaxBytes` ≤ 0, without a file field, with
  a JSON `Request` too, or whose form or query has a member `fileName` or `content`; a `Binary` answer with a
  `Response` record too or without a media type.
  `Build` registers `KernelModule` first under the reserved name `kernel`, then each module in order.
- **Plan**: an ordered list of commands that commit together or not at all (`CommandPlan`); its id and every command
  id are idempotency keys (`KernelIdempotency`).
- **Plan runner** (`PlanRunner`): the pure decision path. No I/O; returns a `PlanOutcome` (steps, events, records,
  projections, number advances, policy decision) that a store commits or discards.
- **Add-only plan** (`CommandPlan.AddOnly`, #505, spec auto-pack-updates §5): after the first step, a step that
  appends to a stream that existed when the plan started (`overlay.BaseVersion(stream) > 0`), saves a record that
  existed, posts a journal entry or draws a number is refused `kernel.add-only-violation` (field = the command's
  contract name, rule `add-only`, arg `stream`), and the whole plan with it. An add-only plan must start
  with a command marked `[AddOnlyPlan]` (`kernel.add-only-plan-invalid`, field `steps[0]`, rule `add-only-first-step`),
  and a marked command runs only as that first step: in a plan that is not add-only, at a later step, or added by a
  reactor it is refused `kernel.add-only-plan-required` (field `steps[i]`, rule `add-only-plan`). The flag is not part of the plan's fingerprint.
  A save to a record on the explicit exempt list `PlanRunner.AddOnlyExemptRecords` by the command that appends to it is
  not a write to existing data: today only `number-series.define`'s save of `number-series.prefixes/{company}`, the
  kernel's derived series index (#549). Every other existing record, kernel-internal ones included, and every other
  command's save of a listed record (e.g. `number-series.index-prefixes`) is still refused.
- **Stream order** (#549): `PostgresKernel.StreamsAsync`, `ReplayAsync`, `KernelRebuild.Streams` and the in-memory
  kernel's `Streams()` list streams in ordinal order of `{category}/{key}` (`KernelRebuild.InStreamOrder`), so the
  stored streams and a replay or rebuild enumerate identically even when a record was saved between two event
  streams' first events.
- **Overlay** (`OverlayStateView`): committed state plus what earlier steps of the plan appended, so later steps see
  them; reads are still recorded against committed versions.
- **Reads in one round trip** (#786): before a decided step is folded, `OverlayStateView.PrefetchWrites` loads the
  committed rows known before folding together when the store is an `IPrefetchingView` (`PgStateView`): the streams
  appended to, the records saved, and the projection rows of its events. Still loaded one by one in phase 1: every
  projection row of an event that at least one state-aware keyed projection folds (ADR 0045, `KeysReadStates` is per
  event), and the record directory and record projection rows of a `Save` (which rows change depends on the record's
  state, a directory row only when the record is new). Phase 2 reads every row the decided plan folds, those included,
  in the same batch as the read set. Neither records a read: the read set, the plan footprint and every outcome are
  the same as without them.
- **Prefetch hint** (`IReadContext.Prefetch`, #786, [ADR 0047](../../adr/0047-prefetch-hint.md)):
  `RecordingReadContext.Prefetch` passes the first 1000 distinct streams on to the view when it is an
  `IPrefetchingView`, and does nothing else (the in-memory kernel's view is none). `OverlayStateView` leaves out the
  streams the plan has changed; `PgStateView.Prefetch` leaves out what it holds and loads the rest in one statement when
  they are two or more. The rows wait as stored JSON and are deserialized by the `Load` that needs them, so a stream named
  in vain neither fails nor asks the keyring for a personal data key.
- **Read set**: `VersionRead`, `ValueRead`, `NumberRead` recorded by `RecordingReadContext`; phase 2 validates it. `GetWithVersion` records a
  `VersionRead` like `Get` and also returns the stream version the read saw (overlay included). `Exists` (#407) loads
  the stream without a state type and records `ValueRead(stream, exists, state is not null)`, or the committed
  `VersionRead` when an earlier step of the plan changed the stream (as `Use`); for a category with no registered state
  type it answers false and records nothing (the footprint counts nothing either). Phase 2 flags the read only when the
  answer changes: a "does not exist" read once the stream appears, never for a new event in an existing stream
  (`ExistsReadTests`; on PostgreSQL `AttachmentRecordBetweenPhasesTests`, no rerun). `TakesAttachments` answers
  `ModuleCatalog.TakesAttachments`: the categories of the record reads marked `Attachments`, a frozen set built once
  from `RecordReads`; it records nothing.
- **Named hooks, advisory validators and defaulter field ownership** (`ModuleCatalog.NamedHooks.cs`, #34, #35): modules (such as `WasmPluginModule`) can register validators (enforcing or advisory, attaching findings to `StepResult.Warnings`), defaulters (with per-`(command, field)` conflict checks), contributors, providers, decision-rule providers and sync reactors by contract name, resolved after all modules register. `PlanRunner` catches `HookRefusedException` to turn sandboxed hook failures into typed refusals while keeping recorded reads.
- **`ServerFilledMembers` and `CommandInputChecks`:** the `[ServerFilled]` members of a command type and the first one a JSON
  input names; the decimals a number really has as it is written, the numbers with more than their member takes, and what is
  wrong with a partner command's value. Whoever reads a command that comes from outside asks them: the API's `CommandReader`,
  the plugin host (#854) and a schedule (below), so all refuse the same. `KernelJson.InputOptions` are the JSON settings a
  command from outside is read with, and `TypedJson` walks JSON along the type it is read as.
  `ModuleCatalog.IsOffered(name)` says whether a caller from outside can send a command at all: a module's or
  partner module's, or one of the kernel's that a module offers with `Surface<T>`, and not an internal one.
- **Partner modules (`ModuleCatalog.Partner.cs`, #552):** partner modules register manifest-driven records, commands and
  events under their own `{moduleId}.` prefix; `PlanRunner.CheckDecision` enforces category ownership so a partner
  command cannot write to core categories or another partner's categories (`kernel.reserved-stream`), while cross-plugin
  hooks can target partner commands and events by contract name. It asks the same (`partner-owns-category`,
  `partner-owns-event`) of whatever an `IPartnerModule` writes, also of one that registers none of these (#1012).
- **UI extensions (`ModuleCatalog.UiExtensions.cs`, #553):** `IModuleBuilder.ExtendRecord(entity, RecordExtension)` and
  `IModuleBuilder.ExtendView(ViewExtension)` merge record sections, field ordering, hidden fields, grid columns/filters/
  listActions and form sections during catalog build, validating against duplicate IDs and protecting header fields.
- **Hot stream**: a stream that had a read-set conflict within `HotStreamWindow` (10 s); plans touching it run
  lock-first (`HotStreamTracker`).
- **Record**: versioned master data (a table with a change log, not an event stream), saved with `Decision.Save`.
- **Sync projection / record projection / record directory / list index**: kernel-written derived rows kept in the
  commit transaction.
- **Read model**: an asynchronous projection folded after commit (`ReadModelProjector`).
- **Audit record**: one per committed command (`AuditTrail.Build`), written in the same transaction.
- **Subscriber**: a named, at-least-once reader of committed events (`EventSubscriber`).

## Streams and state

The kernel stores every stream's state in the `stream` table. Its own categories (only kernel handlers may write
them, `KernelModule.OwnsCategory`; anything else is refused `kernel.reserved-stream`):

| Category | Key | Kind | State |
|---|---|---|---|
| `period` | `{company}` | events | `PeriodCalendar` (periods with status and allowed commands) |
| `number-series.definition` | `{company}:{code}` | events | `NumberSeriesState`; the counter is in table `number_series` |
| `number-series.prefixes` | `{company}` | internal record | `NumberSeriesPrefixesState` (`Indexed`; every series of the company with its prefix and kind `base`, `member` or `legacy`, an unordered set; #549) |
| `schedule` | `{company}:{code}` | record | `ScheduleState` |
| `schedule-run` | `{company}:{code}` | events | `ScheduleRunState` |
| `feature-set` | `{tenant}` | record | `FeatureSetState` |
| `release-ring` | `{tenant}` | record | `ReleaseRingState` |
| `company-archive` | `{company}` | record | `CompanyArchiveState` (`Archived`; no record = not archived; #699) |
| `policy` | `{company}` | record | `PolicyState` (rules per actor kind and command) |
| `second-person` | `{company}` | record | `SecondPersonState` (`Required`; no record = required; #1107) |
| `approval` | `{company}:{approvalId}` | events | `ApprovalState` (stored steps and follow-ups, requester, scopes, status) |
| `notice` | `{company}:{noticeId}` | events | `NoticeState` |
| `schema.fields` | `{company}:{entity}` | record | `CustomFieldSet` |
| `person-data.subject` | `{kind}:{id}` | events | `PersonalDataSubjectState` (erased, restricted until, document key shredded) |
| `person-data.ledger` | | events | `PersonalDataLedger` |

Kernel synchronous projections: `queue-item` (one row per open approval or notice, list index `approval.queue`
partitioned by company, read by `GET /queue`) and `approval-command` (`{company}:{commandId}` → the pending approval a
stored command waits in, so a command id waits in at most one approval).

## Commands

Built-in commands live in every catalog. The `SchedulerModule`, `FeatureFlagsModule`, `CompanyArchiveModule`, `PolicyModule`,
`CustomFieldsModule` and `ActivityLogModule` (in this project) only offer them on REST, MCP and the UI
(`IModuleBuilder.Surface<T>`) and register their lists and views.

**Periods** (`period.*`): `period.open` (refuses `period.invalid-range`, `period.overlaps`), `period.soft-close`,
`period.close` (asks slot `period.close-blockers`; hard blockers refuse `period.close-blocked` plus each blocker's
error; soft ones are stored as warnings on `period.closed`), `period.reopen` (needs a reason; as a sync reactor's
follow-up of a command with a reason member, e.g. `year-end.reopen`, it is audited with that member's reason, below). Refusals:
`period.not-found`, `period.already-closed` (suggests `period.reopen`), `period.already-open`. Postings into a period
that is not open are refused by the runner's period check: `period.closed`, `period.soft-closed`, `period.not-open`
(suggesting the catalog's period opener, e.g. finance's `company.open-fiscal-year`). Compensating command: reopen.

**Number series:** `number-series.define` (code, prefix, width, last sequence; `number-series.exists`,
`number-series.invalid-code`, `number-series.invalid-format`; create-only). Writes the definition event and inserts the
`number_series` row in the commit. Since #549 ([reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md)
Model §3, `NumberSeriesFamilies`) a code with "." is a **family member** `X.{suffix}` (suffix 1–20 of
`[A-Za-z0-9_-]`, else `number-series.invalid-code`), and every definition reads and saves the company's prefixes record
`number-series.prefixes/{company}`: a member needs the record indexed (`number-series.prefixes-not-indexed`) and a
prefix that collides with no series of the company, a base one that collides with no member
(`number-series.prefix-collides`, args `series`; two prefixes collide when equal or one is the other plus ASCII
digits). A base creates the record with `Indexed` false when absent. `number-series.index-prefixes`
(`[InternalCommand]`, the system actor only, else `auth.internal-command`) adds the given codes the record does not list
(a code with "." as `legacy`, never a rule's answer; otherwise `base`) and marks it indexed; Finance's host worker runs
it at start-up and after `company.create`. Finance surfaces both commands (`builder.Surface`), so they are in the
contracts; the gateway still never offers the internal one.

**The number series rule** `numbering.series` (`KernelSlots.SeriesChoice`, a decision rule the kernel declares; built-in
rule: the site's default series). A handler draws a number only with a `ChosenSeries` from `Numbering.SeriesFor`, which
asks the rule, checks the answer is the default or `{default}.{suffix}` (`Numbering.Check`) and, for a member, that the
prefixes record lists it as `member` (read into the command's read set), else refuses `kernel.rule-result-invalid`. The
counter, the format, gaplessness and uniqueness stay in the plan runner's draw; only the choice of series is bindable.

**Records:** `record.restore-version` saves an earlier version of any record as a new version (`record.not-found`,
`record.version-not-found`); refused for schedules, feature records and the policy record, which must go through their
own commands. An **internal record** category (`IModuleBuilder.InternalRecord`, ADR 0038; e.g. Inventory's and
Manufacturing's costing worker rows, Manufacturing's pre-#515 production cost rows) is stored like a record but is not
master data: `record.restore-version` refuses it `record.not-a-record` and `IRecordHistory` returns its current version
with no changes (`ModuleCatalog.IsInternalRecord`), reading only the latest version via
`IKernelHistory.ReadLatestRecordVersionAsync` (`SELECT COALESCE(MAX(version), 0::bigint) FROM record_version ...` on
PostgreSQL) without loading past states.

**Schedules** (`schedule.*`): `create`, `update` (a recurrence without a zone takes the company's,
`ScheduleHandlers.ZoneDefaulter`), `pause`, `resume`; `schedule.record-run` is issued only by the scheduler. A
schedule stores a 5-field cron expression in an IANA zone (`Recurrences`, Cronos), the steps to run, the saver as
principal and the saver's token scopes. A step's arguments are read as strictly as REST and MCP read a command, when the
schedule is saved and when the step is due (`ScheduleHandlers.Decode`, X93, #1042): else `schedule.invalid-arguments` with the member
as field and the rule `server-filled`, `scale` or `arguments-read-as-command`. A member the command requires must be given,
one that may be null as null, unless an `IScheduledInput` fills it in (`schedule.step-invalid`, X8). What the input fills may be
given, also a member only the server fills, since the input writes over it (Contracts C60); the input gets the command without
such a member. At a run without a registered input its members are held to the same rules as the others. The args of both errors
name the command and the member (`member` and, for another casing, `expected`; `members`), so the item of a refused occurrence
says what to correct. They hold only names of the contract (`CommandInputChecks.NameOf`).
The schedule's record (`ScheduleView`) has each step's arguments as JSON text, marked `[StoredArguments]`, so a reader that
does not see text from outside gets them by the rules of the step's command (#960); `schedule.list` has only the commands' names.
An `IScheduledInput` that answers `ScheduledInputResult.Nothing(reason)` (no
command, no errors, a reason; planning P3, MRP79b) runs no step: the runner records the occurrence **`Skipped`** with
that reason, alone as for `Missed`, and the schedule's `lastOutcome` is `skipped` (*Skipped* / *Vahele jäetud*). An
input that returns no command, no errors and no reason is still refused `schedule.invalid-arguments`. Nobody is signed
in when a schedule runs (#813, below): `create`, `update` and `resume` refuse a step whose command is declared
`[RequiresSignedInPerson]` (`schedule.command-not-schedulable`, field `steps[i].command`, rule `signed-in-person`;
`resume` became an instance handler to read the catalog), the runner refuses such a step of a schedule saved earlier
before it authorises the principal (recorded Refused, no approval asked), and its run context has no `SignedInAt`.
`approval.approve` and `approval.reject` are never a step either (rule `approval-by-person`, same code and field; decision
17 of [policy-engine](../../specs/slice-4/policy-engine.md), #921): refused at `create`, `update` and `resume`, and for a
schedule saved earlier when it runs. A person sees that refusal as for any refused occurrence: an item in the work queue
(`schedule.open-refusals`, below), and *refused* with the error on the schedule and in its runs. They save the schedule
without the step (`schedule.update`), or pause it when it was the only one, which also takes the item out of the queue; the
approval still waits in the queue for a person to decide.

A run that the policy sends to a person is recorded alone as `awaiting-approval`, only by a plan with the scheduler's actor
(`ScheduleRunner.SystemActor`; in any other plan the record is refused `kernel.invalid-plan`). The stored plan ends with the
Succeeded record, so approving it runs the steps and records the run together, also after later occurrences. A rejected run is
recorded `refused` by the next poll, whether the schedule is paused or not; approving a run of a paused schedule is refused
`schedule.paused` and the run goes on waiting. After a stop between storing the plan and that record, the next poll writes the
record if it builds the same plan for the same occurrence; otherwise the approval can only be rejected.
**`ScheduleRunner.LastStepNeedsNoRightAsync`** says whether an approver needs no right to the last step of an approval: it is
the record of a run, and the schedule says that the run waits for that plan, or the approval is answered already, so nothing of
it runs again. The gateway asks it, so that the approver needs the right to the steps but not to that record, which nobody can
have ([policy-engine](../../specs/slice-4/policy-engine.md) decision 19, #940).

**Feature flags:** `feature.enable`, `feature.disable`, `release-ring.set` (person only, reason required). A command
whose module or type carries `[Feature]` is refused `feature.not-enabled` before any hook while its feature is off.

**Archiving a company** (#699, [company-archive](../../specs/company-archive.md), ADR 0043): `company.archive` and
`company.unarchive` (reason required, no company id: they act on the context's company) save the record
`company-archive/{company}` only when the value changes, so a repeat saves nothing. `company.unarchive` is declared
`[RequiresSignedInPerson]` (#859, below): by anyone but a person signed in now it is refused
`company.unarchive-needs-person` (rule `person-required`) before its handler. Either command with an empty company is
refused `auth.company-required` (field `companyId`). `record.restore-version` on the category is refused
`company.archive-restore-not-supported`. `company.archive` reads the company's policy (#994, `UnarchiveRules`): it is
refused `company.nobody-can-unarchive` while the rules let no person run `company.unarchive`, since an archived company's
policy cannot be changed, and warns `company.unarchive-depends-on-policy` when they ask for a second person, let only
persons they name, or have a condition (rule `somebody-can-unarchive`, arg `policyRule`). In a company that needs no second
person (#1107) a rule without a condition that asks for approval is not a reason to warn: that person may answer it. The kernel does not know who has
the right to the command. **The gate:** in `PlanRunner.RunStep`, after the feature gate and before
defaulters, custom fields, validators and the handler, a step whose context names a company is refused
`company.archived` (rule `company-not-archived`, arg `command`, suggests `company.unarchive`) while that company is
archived. The archive record is read with `IReadContext.Use`, a value read, so it is in every company command's read set
and audit and an archive committed between the phases reruns the decision. Not gated: the empty company (tenant-level
commands run without one), the system actor (workers that follow events finish committed work; work the system starts
on its own leaves archived companies out itself, below), commands whose type carries
`[AllowedInArchivedCompany]`: the two archive commands and `person-data.erase` / `person-data.export`, and
`approval.approve` / `approval.reject` of an approval that waits in that company for exactly one command,
`company.unarchive` (#885; read as a value, so an answer given at the same moment reruns the decision). Every other
approval is refused like any command, and the approver's rights, four eyes and the signed-in rule hold as always.
`ModuleCatalog.CheckArchiveExemptions` makes the attribute on a module's command a catalog problem. **Schedules:**
`ScheduleRunner` skips an archived company's schedules before resolving rejected occurrences (no `Missed` rows), never
catches up after an unarchive (the run window starts no earlier than the latest unarchive's commit time), and a step
refused `company.archived` (an archive that won the race) records nothing. The runner reads the tenant's archive records
once per tick, and a company's latest unarchive time at most once per tick and only when its record exists.
`schedule.record-run` reads the archive record itself and saves nothing in an archived company (CA37a), so no `Missed`
row, rejected approval's outcome or refusal is written there whatever the timing. Helpers for passes outside a handler
(`CompanyArchive.ArchivedAsync`, `IsArchivedAsync`, `LeaveArchivedOutAsync`) are in
[Kernel.Abstractions](Kernel.Abstractions.md).

**Policies and approvals:** `policy.update` (needs a recent sign-in), `approval.approve`, `approval.reject`,
`notice.dismiss`; `approval.request` is kernel-only (a direct call is refused). `PlanPolicy.Apply` evaluates the
company's rules (CEL conditions, `PolicyConditions`) and the consequence classes of the plan's commands, and turns the
plan into: run silently, run with `notice.raised`, store as `approval.requested` (nothing else commits), or refuse as
a suggestion (`AutonomyLevel` `SuggestOnly`). An approval runs exactly the stored commands, with their ids, as the
stored actor on behalf of the person that actor worked for (the approver is named in the policy decision), within the
scopes that the asker's and the approver's tokens both have. When a stored plan approves another approval (decision 16 of
[policy-engine](../../specs/slice-4/policy-engine.md), #921), that step runs as whoever asked for the plan, and the kernel
also holds whoever approves now to four eyes (`approval.self-approval`), a recent sign-in and a person signed in, at every
depth; the inner commands run within the scopes of their asker, of every asker around them and of the approver. A missing
or answered inner approval refuses the whole plan and the outer one keeps waiting. A defaulter on a governance command
(`Policies.ExemptCommands`) is a catalog problem (decision 18): such a command runs as it was sent. Rules and consequence classes
judge every command the plan runs, sync-reactor follow-ups at any depth included (#562, below). `approval.requested`
records `requestedBySignedInPerson` (#813): whether the asker was a person signed in now; only then, and only with an
approver signed in now, does approving run a command declared `[RequiresSignedInPerson]`.

### An agent's general journals (#1105)

Spec: [agent-journals](../../specs/agent-journals.md).

- **The class `manual-journal`** (`ConsequenceClass.ManualJournal`; the ledger's `journal.post` and `journal.reverse`) raises a
  command that runs as an agent to *approval required*, whatever its sources, vouched or not, and with or without a policy
  record. It raises nobody else's. A follow-up and a scheduled step of an agent count too. No rule loosens it; *suggest-only*
  stays stricter. A rule that itself asks for approval names the decision (`rule` its code, `consequenceClass` false); the
  other classes name the decision before such a rule (PV90).
- **`approval.requested.ownPersonMayApprove`** says whether the person the asking agent acts for may approve the request.
  `PlanPolicy` works it out once, when the request is made, over every command: the asker is an agent acting for a person;
  every submitted command carries this class and no other; no follow-up was added; no rule for the agent holds any of them
  at *approval required*; and the rules for people, matched for that person with the same sources (with and without the claimed
  ones), would let them run each alone. A condition that cannot be evaluated means no, and so does a rule for the person
  that reads derived facts nobody derived for the agent. The read of the policy record goes with the request, also when there is
  none yet (version 0, for this class only), so a policy saved before the commit decides it again. Rules saved later change nothing (AJ28). Null, on a request stored
  before the flag, means no.
- **Who approves.** `PolicyHandlers.SelfApproval` is the only place that decides four eyes. While the company requires a second
  person (the next section says what holds otherwise) it lets that person approve when
  the flag is set, their `approval.approve` runs at once and they are signed in now; without a known sign-in time it refuses
  with `kernel.signed-in-person-required`. Inside another request the flag counts neither for whoever asked for that request, as whom the stored
  `approval.approve` runs, nor for whoever approves it now. A plan that
  approves one's own agent's request and would itself have to wait is refused `approval.self-approval` when it is asked for,
  simulated too, so nothing is stored.
- **The audit** of the journal names the agent, the person it acted for and the approver, who may be the same person.

### Whether a second person is needed (#1107)

Spec: [second-person-setting](../../specs/second-person-setting.md).

- **The command** `policy.set-second-person` (`required`) saves `second-person/{company}`; the same value saves nothing. Turning
  it off warns `policy.second-person-off`. It is a governance command: no policy rule names it, no defaulter touches it, no
  schedule, follow-up or plugin runs it, and `record.restore-version` of its record is refused
  `policy.restore-through-update`. A plan with any other command beside it is refused `kernel.invalid-plan` (rule
  `second-person-alone`) before the policy is judged.
- **Four eyes.** `PolicyHandlers.SelfApproval` reads the setting when somebody approves their own or their agent's request that
  the flag of #1105 does not cover. Required, or no record: `approval.self-approval`. Not needed: a person with a known sign-in
  time may approve; anybody else is refused `kernel.signed-in-person-required`. Nothing changes for other people's requests.
- **Requests inside requests.** `PlanRunner.StoredCommands` checks, at every depth, the approver of now and everyone whose stored
  plan leads there, each with the sign-in they had (a stored step has that of the time it was asked). So a plan stored while
  the setting was off is refused once it is on again; another person who approves it is told that it approves a request of the
  plan's own asker, and to reject it. `PlanPolicy.OwnApproval` makes the same check when a plan that would itself
  wait is asked for, and stores nothing on a refusal.
- **Reads.** The setting is a recorded read of the step that used it, also when there is no record, so a setting
  committed between decision and commit decides the plan again.

### Policy on sync-reactor follow-ups (#562)

Spec: [reactor-follow-up-policy](../../specs/reactor-follow-up-policy.md).

- **Lineage.** `PlanRunner.Decide` records, per step reached (the refused one included), a `StepLineage` on the
  internal `PlanOutcome.Lineage`: the command as submitted or as its reactor returned it (before defaulters and
  `[ClockDate]`), the step index of its root (the submitted command whose chain added it), whether it is a follow-up,
  and the innermost approval whose run it belongs to. It is not on the result or the wire.
- **What is judged.** `PlanPolicy.Apply` now decides the plan first, then judges every lineage entry except the
  governance commands (`policy.update`, `policy.set-second-person`, `approval.approve`, `approval.reject`, `notice.dismiss`, `approval.request`)
  and the steps an approval runs (its stored commands and their follow-ups). Submitted commands after a refused step,
which the decision never reached, are judged too, after the reached steps, so their policy refusal still comes first.
Rule matching and consequence classes see
  the reactor output in the submitter's context. Condition failures come first, in final-plan order
  (`policy.condition-failed`, arg `followUpOf` on a follow-up); then the strictest level wins, and on a tie a submitted
  command names it before any follow-up. `PolicyDecision.FollowUp` (`PolicyFollowUp(Command, CommandId, FollowUpOf)`,
  on the wire `policy.followUp`) names the follow-up that set the level, null when a submitted command did. A
  suggest-only follow-up refuses the plan on its step with args `command` and `followUpOf`. Every command a rule let
  run, follow-ups included, gets the rule's `Allow` decision on its audit record.
- **Reads.** Without a policy record and without any level, nothing more is read (the outcome is today's). When only a
  follow-up's consequence class yields a level, the decision-10 checks run on the same view and their reads (the
  approval stream, the submitted commands' `approval-command` rows) go on the plan's first step, so a retry finds the
  waiting approval. Follow-up ids are not indexed in `approval-command`.
- **Storing.** An approval-required plan stores `approval.requested.followUps`: every follow-up of the proposal in step
  order, each as decided (after defaulters, with its derived id), `[]` when none; `ApprovalState.FollowUps` folds it
  (null only for an approval stored before #562). They are sealed and erased like the stored steps (`ProposedStep`).
  A proposal whose steps plus the approve step exceed the kernel's step cap is refused `kernel.invalid-plan` and no
  approval is stored.
- **Approving.** `approval.approve` runs the stored commands, and each follow-up their reactors derive is compared,
  after its defaulters and before its validators and handler, with the approval's next stored follow-up (contract
  name and canonical input, id included). A difference refuses the approve step `approval.follow-ups-changed` (field
  `approvalId`, rule `approved-follow-ups-unchanged`, args `command`, `change` = `added`, `changed` or `removed`;
  `removed` is found when the approval's run ends), and nothing commits. An approval without a stored `followUps`
  member runs its follow-ups as derived now. Approval-run steps are not judged again.
- **Governance.** A follow-up that is a governance command is refused `kernel.governance-not-follow-up` (rule
  `governance-not-follow-up`, arg `command`) before any hook and before the step-up rule.
- **Reused follow-up ids.** When a step an approval runs has an id an earlier plan committed (the same trigger stored
  in two approvals), both kernels refuse the plan `kernel.command-id-reused` (field `commandId`) on that step
  (`KernelIdempotency.ReusedFollowUp`) and the approval stays pending. Other follow-ups that reuse a committed id still
  throw, as a module bug.
- **PostgreSQL.** Phase 2 decides again when a read changed, including a reactor's or defaulter's read of a record
  that did not exist; `SamePolicy` compares `FollowUp` too, so a changed follow-up that names the decision starts over
  from phase 1.

**Custom fields** (`schema.*`): `schema.add-field`, `schema.update-field`, `schema.remove-field` on the company's field
set per entity. Commands with a `[CustomFields]` slot have their values checked against the set in force
(`CustomFieldRules.CheckValues`) before validators run.

**Personal data:** `person-data.erase` and `person-data.export` (need a recent sign-in; erase needs an erasure log,
else `personal-data.erasure-log-missing`; other refusals `personal-data.*`; a module that cannot say what it knows about a person refuses both, and
`FindSubjectsAsync`, with `personal-data.provider-failed`, which names it and holds nothing of the person:
`PersonalDataSubjectFactsReader`, #969; a `PlatformFaults` exception passes through as it is), and the internal `person-data.shred-document-key` and
`person-data.reapply-erasure`. Personal texts in events, records, commands and provenance are sealed with per-subject
keys (`PersonalDataKeyring`, `PersonalDataCipher`); a provenance text of two or more people is sealed once with a key
they share (`PersonalDataSharedCipher`, the `pd2:` form, #811, below); erasure shreds the keys after commit and appends to the
hash-chained erasure log; a restart re-applies pending erasures before any public call (`StartPersonalDataAsync`).

**Kernel error codes** (`KernelErrorCodes`): `kernel.unknown-command`, `kernel.command-id-reused`,
`kernel.unbalanced-entry`, `kernel.unknown-event`, `kernel.unknown-number-series`, `kernel.invalid-plan` (over
`CommandPlan.DefaultMaxSteps` = 250 steps since ADR 0032, before 100; duplicate ids), `kernel.no-provider`, `kernel.reserved-stream`, `kernel.wrong-stream-kind`,
`kernel.invalid-projection-key`, `kernel.invalid-index-key`, `kernel.reserved-id`,
`kernel.recent-sign-in-required`, `kernel.step-up-in-follow-up`, `kernel.governance-not-follow-up`, `kernel.reason-required`,
`kernel.signed-in-person-required` and `kernel.person-only-in-follow-up` (#813, below),
`kernel.policy-facts-failed` (#566), `kernel.plan-too-large` and `kernel.locks-exhausted` (#318, below), and `provenance.invalid-reason` (`KernelErrorCodes.ReasonInvalid`, #201, below).

## Events

Kernel events: `period.opened`, `period.soft-closed`, `period.closed`, `period.reopened`, `number-series.defined`,
`schedule.run-recorded`, `approval.requested`, `approval.approved`, `approval.rejected`, `notice.raised`,
`notice.dismissed`, the queue item event, and the `person-data.*` events. Only kernel projections and the activity log
consume them; no module reacts to them.

## Read side

- **`IKernelHistory`** (`KernelHistory.cs`): entries, audit records, events by command (index
  `event_command_position`), record versions, journal line pages and totals, and where committed plans sit in the
  event log (`FindPlanLogPositionsAsync` → `PlanLogPositions`: each step's first and last event position and, for a
  plan that appended none, what was committed before it: `Before`, the last event's position, and on PostgreSQL
  `StreamsBefore`, each requested stream's version; #270). Implemented by both kernels: the in-memory kernel commits
  one plan at a time and records it as a plan commits (exact). PostgreSQL reads `command_log` and the events'
  positions (no payloads), filtered by `plan_log.tenant`, and places a plan without events by the transaction of its
  journal entries, in the order subscribers read the log (`tx_id`, then position): `Before` is the last event of an
  earlier transaction (`event_delivery` index), `StreamsBefore` each stream's last version an earlier transaction
  appended (backward scan of the stream's version index; one statement over the plans × streams). Exact when commits
  do not overlap; known limit (ADR 0013 item 4, follow-up #767): a rename of an account the posting did not read, by
  a transaction with a lower `tx_id` that committed after the posting decided (or was still in flight at its commit),
  counts as before it; the reference is the first result's names, taken from the decision snapshot. `Before` does not
  cut off a stream listed in `StreamsBefore`; called without streams, PostgreSQL gives position order only. The
  interface default
  (a test double's) knows no plans; `KernelHistoryImplementationTests` checks that every `IKernelHistory` in the
  product's assemblies declares the method itself.
- **`PostgresKernel.FindTenantAsync`**: the tenant of a committed command, or null. It reads `audit_record.tenant` alone, so it
  also answers for a command that this version cannot restore; `FindAuditAsync` restores the command and throws for such a one.
  It is for the host's workers, which follow the log of every tenant: it takes no tenant (allow-list TN10), is on no interface,
  and an architecture test lets only the workers call it (#998, spec
  [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md), *whose event it is*, WL28, WL29).
- **`ExplainService`**: `IExplainService` (explain a balance, entry, line or document: entries, lines with facts from
  `ILineExplainer`s, which get the catalog's `DescribeSlot` on their context for rule provider titles (#549), the
  command trace with actor, provenance and read set) and `IRecordHistory` (a record's versions
  as field changes; the reason and source labels an approval keeps of its plan are left out of its states and fields
  unless free text is asked for, as a command's own are,
  [ADR 0005](../../adr/0005-record-and-explain-ui.md) decision 2). Account names come from `AccountNameFold`, as the account stood when the entry was posted:
  every target (entry, line, balance, document) cuts a posting's names off with `AccountNameCutoff.ForStep`, the
  rule a retried command's stored result uses on PostgreSQL, so explain, the result and a retry name a line alike
  (spec [kernel-ids-audit §3](../../specs/kernel-ids-audit.md), K20–K22, #259, #270;
  [ADR 0013](../../adr/0013-chart-of-accounts-and-account-names.md) item 4). The cut-off is a place in the log, never
  a time, whenever the log can place the plan: the posting's own last event when it appended events (explain reads no
  plan for it; a plan appends its steps' events in step order); else the last event of an earlier step of its plan;
  else the last event before the plan's first event; else, for a plan that appended no events, what was committed
  before it (in memory the last position; on PostgreSQL each account stream's version before it in transaction
  order). Exact when commits do not overlap (see the known limit above). It falls back to the commit time of the
  posting alone when the plan cannot be placed: a test double's history, explain on PostgreSQL under another tenant
  than the plan's (the tenant filter; possible only in a shared Development database), or a plan without events that
  has no journal entries either.
  `BalanceTarget.Stock` narrows a balance to one stock reference; `StockBalancesAsync` sums an account by stock
  reference from the journal lines' `stock_item` / `stock_location` columns (migration adds them to `journal_line`;
  `KernelJson` round-trips `JournalLine.Stock`), spec inventory, #140. `BalanceTarget.CostObject` (and
  `EntryQuery.CostObject`) narrows a balance to the lines carrying one cost object, e.g. a production order's
  reference; Postgres reads them through the partial index `journal_line_cost_object` (migration 14), so the read is
  O(that object's lines) whatever the account's history (#515, ADR 0039). `BalanceTarget.CommandId` (and
  `EntryQuery.CommandId`) narrows it to the entries one command posted, read through the `journal_entry_command`
  index (erratum E86). Explain reads the page first and, when it holds every matching entry (a first page, not
  truncated), totals it in memory instead of running the aggregate as well, so a small explanation reads each entry
  once (E93).
- **`CarriedCommands`**: the contract names of the commands an approval (its steps and follow-ups) or a schedule (its
  steps) carries, from its state, its view or the command and event that make it. One stored step, and a command, count
  themselves. A `schedule.create` or `schedule.update` counts with the steps of the schedule it saves, stored or not. Null when
  they cannot be told: a type it does not know, or a stored schedule command that no longer reads. Pure; who may read such a
  record is the host's to say
  ([Host](Host.md#records-about-access-and-personal-data), spec [identity](../../specs/slice-2/identity.md), I61).
- **Balances** (`BalanceReads`, `PostgresKernel.Balances.cs`): a range is split into whole months, answered from
  `account_period_balance`, and the partial months at its ends, answered from journal lines; G/L detail pages along
  `journal_line_by_account` and `account_cost_object_balance` (migration 18, #538: O(1) primary-ledger referenced vs unreferenced balance per `(company, account)`). `RebuildAccountBalancesAsync` rebuilds all three from the journal; `EntryQuery.WithoutCostObject` filters to lines with `cost_object_kind IS NULL`.
- **Activity log** (`ActivityLog`, `ActivityReads`): query `activity.list` (a kernel query in every catalog), a
  company's audit records newest first with filters on actor, on-behalf-of, command and time, keyset cursor bound to
  company and query. Reasons and source labels go only to a person. Since #324 (view version 2) each row also carries
  the step's stored `warnings` and `hasWarnings`, a `[Filter]` Yes / No: a residual filter bounded by
  `ActivityQuery.ScanBudget`; `ActivityLog.Fingerprint` appends it only when set, so cursors made before stay valid.
  The `record` filter (`{entity}/{id}`) finds the record's stream with the record type's existence probe
  (`RecordReadDefinition.LocateAsync`, #745), from its state row, never the full record read (but for
  `tax-return-start` without a recorded first period); a value that names no
  installed record type is still refused on `record` (`query.invalid-filter`), and a record the company does not have
  gives an empty page.
- **State store** (`IStateStore`): `GetStateAsync` (null without asking PostgreSQL for a key with U+0000, which no stream can have, #1062), `ListStatesAsync`, `ListIndexAsync` (pages of list index entries in
  sort order), `LastNumberAsync`. Used by the read endpoints. On PostgreSQL a `ListStatesAsync` page is one range of
  `stream`'s primary key (category, key) in code point order, and a list index page probes that key once per entry
  (schema 19, below).
- **Read models** (`ReadModelProjector`): folds events into `read_model_row` in batches, one transaction per batch with
  the cursor, an advisory lock per model; a higher registered version rebuilds the rows. `CatchUpReadModelStore`
  catches a model up before each read.
- **Read-side providers** (`ReadSideProviders`): asks a provider slot over committed state outside any command (e.g.
  the company's time zone for "today").
- **System overview** (`SystemOverview.cs`, `ModuleCatalog.System.cs`): installed modules, country packs, extension
  points and who fills them, for the System and modules page. Each company pack has a `SystemPackStatus` (#505, the
  first rule that applies): `NotApplied`; `UpToDate` at or above the latest version (or none installed);
  `UpdateRefused` when the latest version's automatic update was refused; `NeedsConfirmation` when it ran and steps
  wait now (`HeldNow`, or the stored held keys when it is null, > 0), else `UpToDate`; otherwise `UpdateAvailable`. `UpdateAvailable` (the flag) is true for
  every status but `UpToDate`. `AutoUpdate` carries the notice with each added command's catalogue labels; it is null for a refusal once the pack is
  up to date.

- **`SystemModulesResponse.DemoDataAllowed`** (#406): `GET /system/modules` answers a top-level `demoDataAllowed`;
  `SystemOverview.Build(core, catalog, company, demoDataAllowed = false)` takes it from the host's `DemoDataAllowance`
  ([demo data spec](../../specs/demo-data.md) 1.3). The demo data generator refuses a server that answers false or omits it.

## Extension points

The kernel declares these provider slots: `period.close-blockers` (chained; finance and other modules add close
steps), `person-data.subjects` (chained), `person-data.retention` (exclusive), `company.time-zone` and
`company.default-time-zone` (chained). It runs every module hook registered in the catalog: defaulters, validators,
handlers, contributors (a contribution's events, entries and record versions are added to the decision in that order
and checked as the handler's; a contributed event or record never goes into a kernel category, #523), providers, sync reactors and line explainers (see
[Kernel.Abstractions](Kernel.Abstractions.md#extension-points)). `PostgresKernelOptions.RecordSinks`
(`IRecordCommitSink`) lets the host project records of chosen categories into its own tables inside the commit (used by
identity).

**What the earlier providers reported stays (#909, [period close](../../specs/slice-4/period-close.md) erratum #909).** In most
chained slots a provider may replace the answer. Ten protect something (close blockers, protected accounts, a filed tax
period, a revoked membership, a refused line; the erratum lists them) and are declared with `keeps`. After each provider's
step `RecordingReadContext.Provide` compares its answer with what was reported before, copied before the step, so a list
changed in place is found too. Something missing or weaker refuses the command with `kernel.provider-dropped-answer`
(rule `earlier-answers-kept`, no field, args `slot`, `provider`, `problem`) before the next provider is asked; no answer
(null) counts as the empty one. An answer from which this cannot be told, such as a list with nothing in one place, is
`kernel.provider-answer-invalid` (rule `provider-answer-valid`, args `slot`, `provider`), from the only provider too; the
exception goes to the trace, not into the refusal. Simulate and execute answer the same. The catalog refuses such a slot as a decision rule,
and `ChainedSlotGuardTests` makes every new chained slot choose a side.

## Workers and integrations

The kernel runs no background thread of its own. It provides the pieces hosts run:

| Piece | Run by | What it does |
|---|---|---|
| `EventSubscriber` | module workers (inventory and production costing, documents, email, e-invoicing, tax filing, inbox hand-on), each from `PostgresKernel.Subscriber(name)` | at-least-once delivery below the high-water mark, cursor in `subscriber_position`; follows the migration setting (below) |
| `AsyncReactorDispatch` | nobody in the server (tests only) | runs registered `IAsyncReactor`s for an event |
| `ReadModelProjector` | `CatchUpReadModelStore` on each read | folds read models |
| `ScheduleRunner.RunDueAsync` | host `ScheduleWorker` (default every 60 s) | finds due occurrences with the injected clock, authorizes each for the schedule's principal (`ISchedulePrincipals`), lets an `IScheduledInput` fill I/O-derived members, and executes a plan with ids derived from tenant, company, code and occurrence, so repeated or concurrent ticks commit once |
| `IPersonalDataMaintenance.RunPersonalDataMaintenanceAsync` | host `PersonalDataMaintenanceWorker` (default every 24 h) | runs `person-data.shred-document-key` for every restricted subject whose retention ended |

**Subscribers and migration** ([migration off](../../specs/migration-off.md), #643). `PostgresKernel.Subscriber(name)`
builds an `EventSubscriber` with the kernel's database, catalog and personal-data keys whose first delivery waits on the
kernel's start check, as `ReadModels` does (the whole check: the first-use build and the personal-data start of PD56,
pending erasures applied before anything is delivered): with `MigrateOnFirstUse` on it migrates; with it off it throws, creating
nothing, while the schema is missing or older than `CurrentVersion` (the worker's loop logs, backs off and polls again
until the migration job has run). A subscriber built directly takes `migrateOnFirstUse` (default true; false checks with
`KernelSchema.EnsureCurrentAsync` and never migrates). Only `NewDay.Kernel` constructs `EventSubscriber`; an
architecture test (`EventSubscriberConstructionTests`) enforces it.

**Key store and migration** (#666). `PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse)`: with
`false` the first use only checks (`EnsureCurrentAsync`: the key database and `personal_data_key` exist) and throws
`InvalidOperationException` naming `NewDay.Server migrate` otherwise, creating nothing; the same instance works once
the job has run. `Open(connectionString)` keeps creating on first use. `MigrateAsync(ownerConnectionString)` creates
the database when missing and the table, safe to repeat and run concurrently. Every default store in the kernel
(`PersonalDataProtector.DefaultKeys`, used by `PostgresKernel`, `PostgresKernel.CreateAsync`, `ReadModelProjector`
and `EventSubscriber`) follows the opener's migration setting, and takes the password from a connection the data
source makes (`CloneWith`). `KernelSchema.InstalledVersionAsync` returns the installed version, null without a kernel
schema (also on an open connection). `PostgresPersonalDataKeyStore.MigrateAsync(connection, transaction)` creates the
table inside a caller's transaction (the `migrate` job, after its takeover); the table's definition lives only here. `PostgresKernel.CreateAsync` with `MigrateOnFirstUse` off only checks the schema.

**Transaction counter after a restore** (#430). Events, journal entries and the subscriber and read-model cursors
keep raw PostgreSQL transaction ids (`xid8`), and delivery orders by `(tx_id, position)`. After `pg_restore` onto
another server whose counter is behind the restored ids, new events would sort before the cursors and never be
delivered. So every migration (`KernelSchema.MigrateAsync`, `MigrateToAsync`, migrate-on-first-use in
`PostgresKernel`, a standalone `EventSubscriber` or `ReadModelProjector`, and the `migrate` job; a subscriber or
projector the kernel built waits for the kernel's own migration instead of running one), before anything else writes
and also when the schema is already current, reads in one snapshot the highest `tx_id` of the tables in
`KernelSchema.TxIdTables` (`event`, `journal_entry`, `subscriber_position`, `read_model`; those that exist yet, each
resolved with `to_regclass`; each is `ORDER BY tx_id DESC LIMIT 1`, an index scan for `event`, one pass for
`journal_entry`) and the server's next id, `pg_snapshot_xmax(pg_current_snapshot())`, which assigns none. A test
compares the list with every `xid8` `tx_id` column of a freshly migrated schema, so a new table cannot be forgotten.
When the next id is past the highest stored one (the normal case) it does nothing more. Otherwise it runs one `DO` loop
outside a transaction block, `WHILE pg_current_xact_id() < '<highest>'::xid8 LOOP COMMIT; END LOOP`, without a command
timeout, which stops with the next id one past the highest. For the loop it sets `synchronous_commit` off and
`statement_timeout` and (PostgreSQL 17+) `transaction_timeout` to 0 at session level, and sets them back to the
session's defaults afterwards. Two migrations at once need no lock: each loop stops as soon as its own id reaches the
target. An interrupted loop keeps the ids it used; the next migration goes on from there. The limit is
`maxTransactionCatchUp` (`KernelSchema.MigrateAsync(dataSource, maxTransactionCatchUp, ct)`;
`KernelSchema.DefaultMaxTransactionCatchUp`, 50 million, for the other overloads and standalone subscribers and
projectors; `PostgresKernelOptions.MaxTransactionCatchUp` for the kernel's own migration). It must be 0 to
`KernelSchema.MaxTransactionCatchUpCeiling` (one billion), or the call throws `ArgumentOutOfRangeException`; 0 never
moves the counter. When the gap (`highest - next + 1`) is over it, migration throws `TransactionCounterBehindException`
(`HighestStoredTxId`, `NextTxId`, `Gap`, `MaxTransactionCatchUp`; the message gives them in plain digits and names the
two ways out: raise `Database:MaxTransactionCatchUp` and migrate again, or run the loop by hand as in
[the backup runbook](../../runbooks/local-backup.md)) before it changes anything, the schema included. Each burned id
costs about 40-50 bytes of WAL; the runbook gives the time and the job timeout.

**PostgreSQL kernel details** (`Postgres/`): `PostgresKernel` (two-phase execution, stored results, reads),
`PgStateView` (phase-1 snapshot and phase-2 locked view, values cached per view), `LockSet` (advisory lock keys,
ascending order, shared or exclusive), `EventStore`, `JournalStore` (posting and balance rows), `KernelSchema`
(21 migrations, the 21st a mark only: a comment on `audit_record.provenance` naming the `pd1:` and `pd2:` forms (#811, below), the 20th `journal_entry.kind` with its `CHECK` (#277, below), the 19th makes `stream.key` `COLLATE "C"` (#426, below), the 18th `account_cost_object_balance` (#538), the 17th marks `planning.acceptance-orders` for a refold after its row key moved to SHA-256 (#680), the 16th marks every folded synchronous projection category for a refold (`UPDATE sync_projection SET built_at = '-infinity'`, below), the 15th `journal_entry.closing`, the 14th the partial index `journal_line_cost_object` on `(cost_object_kind, cost_object_id)`, the 13th `audit_record.warnings`; the 10th the stock reference columns with their pair check added `NOT VALID` then validated; append-only triggers, the deferred balance constraint trigger `journal_entry_balanced`, forward-only
number series), `PostgresPersonalDataKeyStore` (keys in a separate database, default `{tenant database}_keys`),
`PostgresKernelOptions` (`MaxAttempts` 100, `MaxSteps` `CommandPlan.DefaultMaxSteps` (250, ADR 0032), `MaxPlanFootprint` `CommandPlan.DefaultMaxPlanFootprint` (5,000, #318, below), `HotStreams` lock-first, `HotStreamWindow` 10 s,
`MigrateOnFirstUse`, `MaxTransactionCatchUp` (default `KernelSchema.DefaultMaxTransactionCatchUp`, #430, above), `ForgettableProjections` (default null: any, #826, below), `Logger` (the host passes its `ILogger<PostgresKernel>`; default none), test hooks between the phases and before commit). `PostgresKernel` implements `IPlanLimits`
(its `MaxSteps`, which `GET /contracts` reports as `limits.planMaxSteps`, spec operations-web OW59, and its `MaxPlanFootprint`, which is not in the UI metadata). On first use the kernel folds sync projection
categories registered after history exists or marked for a refold (`sync_projection.built_at = '-infinity'`) and rebuilds
list indexes whose definition version changed (`BuildOnFirstUseAsync`). The first-use build and `RebuildProjectionsAsync`
read the event log and the change log and write their batch without a command timeout, and log what they did and how
long it took (Information, event ids 1 `ProjectionsBuiltOnFirstUse` and 2 `ProjectionsRebuilt`). A state left out of a
search index is an Error, event id 4 `LeftOutOfSearchIndex` ([below](#search-indexes-122)).

**What a start would build, asked before it** (#826). A build happens once, at the first start of a kernel that
registers the category or list index. What a kernel without it commits afterwards is missing from the rows until
`RebuildProjectionsAsync` runs once the last such kernel has stopped (`OldServerGapTests` shows both). So a release must
know beforehand: `PostgresKernel.PendingProjectionBuildsAsync` names, in ordinal order, every synchronous projection
category (record projections and directories included) and every list index that a first start with this catalog would
build on the database, also those a migration marked for a refold; empty means a start builds nothing. It does not start
the kernel: it checks the schema (`KernelSchema.EnsureCurrentAsync`: a missing or not current one throws
`InvalidOperationException` and nothing is created), then reads `sync_projection` and `list_index` in one read-only
repeatable-read snapshot and compares them as the start itself does (`PendingBuildAsync`), so the two agree. It takes no
lock that makes a commit wait, no tenant, and returns no tenant data. [Server](Server.md)'s `check-new-projections`
prints the answer for the release. Not in it (#877): a category or index the catalog no longer has, which a start forgets
and whose rows it deletes, and a fold that changed without a mark for a refold, which nothing in the database shows.

**What a kernel may forget** (#826). The first use forgets a category or list index that the database records and the
catalog does not have, and deletes its rows (ADR 0015 item 4). That is how a version retires one, but an earlier version
started by hand would delete what the version that runs keeps. With `PostgresKernelOptions.ForgettableProjections` set to
a list of names, also an empty one, the first use and `RebuildProjectionsAsync` refuse any other with
`UnknownProjectionsException` (`Names`), before they build, record or delete anything; the rebuild asks again under its
own locks. Null, the default and what the server uses, refuses nothing. [Host](Host.md)'s `rebuild-projections` sets it.

## Invariants

| Invariant | Proved by |
|---|---|
| Every journal entry sums to zero per ledger; no entry without lines | `PlanRunner.CheckDecision`; DB trigger; `DatabaseGuardTests.K4_*`; `LedgerAssert` in every property test |
| No update, delete or truncate on ledger, event, log and audit tables | triggers; `DatabaseGuardTests.K5_rows_of_append_only_tables_cannot_be_updated_deleted_or_truncated` |
| No postings into closed periods | runner period check; `TwoPhaseTests.Closing_the_postings_own_period_between_the_phases_reruns_it_and_refuses_it` |
| A decision commits only if nothing it read changed | `TwoPhaseTests.K7_*`, `ReadSetTests`, `PhaseTwoTests`, `LockFirstTests` |
| Invoice numbers gapless and unique per series under concurrency and retries | `ConcurrencyTests.K6_two_writers_with_injected_failures_and_retries_issue_SI_1_to_SI_200_without_gaps_or_duplicates` |
| Replaying events rebuilds identical state | `ReplayAssert` (every property test); `ReadModelProjectorTests.RebuildProjectionsAsync_rewrites_the_stream_table_to_identical_rows` |
| What a first start builds is what `PendingProjectionBuildsAsync` named before it, and asking writes nothing (#826) | `PendingProjectionBuildTests` |
| A kernel that may not forget a projection refuses before it changes anything (#826) | `UnknownProjectionsTests` |
| Simulate equals execute and changes nothing | `Scenario.SimulateThenExecute`; `PropertyTests.Any_command_sequence_keeps_the_ledger_balanced_replayable_and_simulatable` |
| Both kernels give the same results | `ParityPropertyTests`, `PartTwoParityTests`, `HistoryParityTests` |
| Subscribers see every event once, streams in version order | `SubscriberTests`, `HighWaterMarkTests` |
| Read models apply every event exactly once | `ReadModelProjectorTests.Two_projectors_catching_up_at_once_and_a_small_batch_size_still_apply_each_event_once` |
| One audit record per committed command | `AuditAssert`; the batch check in `WriteAsync` |
| Only a person commits a command's person rule (a number series member or continued series); an agent's or plugin's simulation is a person's plus the warning (RDN215) | `NumberingPersonPropertyTests`, `NumberingPersonTests` (Orders.Tests), `NumberSeriesPersonScenarios` (both kernels) |
| Only a person signed in now runs a command declared `[RequiresSignedInPerson]`, whatever the route; a refusal writes nothing and simulate decides as execute (#813, #859) | `PersonOnlyCommandScenarios` and `PersonOnlyProperties` (both kernels), `PersonOnlyScheduleTests`; the seven commands of #859 with their real modules: `SignedInPersonOnlyCommandTests` (a base class in Kernel.Tests, also compiled into the banking, inbox and purchasing tests) |

Tests live in `tests/NewDay.Kernel.Tests` (in memory, toy modules in `Toy/`) and `tests/NewDay.Kernel.Postgres.Tests`
(Testcontainers).

## Schema 11 (#151)

Kernel schema 11 adds `cost_object_kind`, `cost_object_id` and `earlier_sale` (default false) to `journal_line`, read
and written by the journal store and the balance reads, so a journal line keeps its cost object (a WIP line's
production order) and whether a COGS adjustment belongs to a sale of an earlier period.

## Schema 12: projection rows that keep their versions (#151, ADR 0036)

A synchronous projection registered with `SyncProjectionByKeys<TState>(category, eventTypes, keys, apply,
keepVersions: true)` keeps every version of every row. Kernel schema 12 adds `projection_row_version` (`category`,
`key`, `version`, `state`; append-only): `Project` collects each folded version of such a row (`ProjectedRows.Versions`)
and the commit inserts them next to the `stream` upsert. `PgStateView.LoadVersion` reads `record_version` and then
`projection_row_version`, so `LoadVersion` answers for these rows as for records. `ModuleCatalog.KeepsVersions(category)`
says which categories do. The first user is the Inventory lot row (`inventory.lot`), whose attributes are corrected
without a version read of the movements that fold into it (MF233, INV83). A fold of an existing row to null is a version
too, stored as SQL `NULL` and returned by `LoadVersion` with a null state; a fold from nothing to null writes nothing
(below). `RebuildProjectionsAsync` refolds `stream` only and leaves `projection_row_version` as it is (append-only; a
deterministic fold of the same log gives the same versions; ADR 0036).

## Schema 16: no projection row for nothing (#627)

Spec: [kernel-ids-audit](../../specs/kernel-ids-audit.md) section 3a; ADR 0036.

- **The rule.** A synchronous projection row that does not exist (version 0) and whose fold returns null is not
  written: no `stream` row, no `projection_row_version` row, no list-index entry. The next fold that gives a state
  creates it at version 1. A row that exists and folds to null is a version with a null state, as before. Record
  projections and record directories are not affected.
- **One helper.** `ModuleCatalog.FoldRow(before, apply)` returns the row's next snapshot, or null for "write nothing".
  Every path that folds sync rows uses it: `PostgresKernel.Project` (a skipped row gets no final row), the in-memory
  kernel's commit (no version-0 entry), `OverlayStateView.Append`, `KernelRebuild.Streams` and
  `KernelRebuild.SyncProjectionRows` (rebuilds and the first-use build).
- **Locks and reads unchanged.** The overlay still lists every keyed row among the plan's projected rows; one that stays
  absent is `(row, 0, null)` in `PlanOutcome.Projections`, so `LockSet.For` locks it exclusively. The overlay does not
  mark the step for it: a later step reads version 0 and no `PlanStep`.
- **Upgrade.** Migration 16 marks every category in `sync_projection` for a refold (`UPDATE sync_projection SET
  built_at = '-infinity'`; a few bookkeeping rows, no table rewrite). `PendingBuildAsync` counts a marked category that a
  module registers as not folded, so the first start after the upgrade refolds every registered synchronous projection
  category from the event log under the rule (the first-use build, one transaction holding `stream` in ACCESS EXCLUSIVE
  mode): rows an earlier kernel wrote for a fold from nothing to null are gone, and stored state equals a replay at once.
  Recording the category as folded sets `built_at` to the build time, which clears the mark. A marked category that no
  module registers any more is still found and forgotten, and its `stream` rows removed, as for any retired category
  (KN9d). The full refold reads the whole event log at that first start, so it takes as long as a
  `RebuildProjectionsAsync` of those categories; the log line says how long. It holds the whole event log and every
  record version (`record_version`) in memory while it folds, in one transaction that keeps commits waiting; no
  statement on the build path has a command timeout (the advisory lock, the table locks, the reads, the kept-version
  guard and the writes).
- **Stop all instances before upgrading to schema 16.** An instance of an earlier release still running against the
  upgraded database does not know the mark and would keep writing rows for nothing until the refold; stop every
  instance, migrate, then start the new release.
- **Kept-version guard.** The first-use build and `RebuildProjectionsAsync` refuse with an `InvalidOperationException`
  naming the category and key, before writing anything, when a keep-versions row's rebuilt version is below its highest
  version in `projection_row_version` (the next commit's version would collide with a kept one).
- **Kept versions below a rebuild (recovery).** The guard's error names the row. `projection_row_version` is append-only
  (trigger `projection_row_version_append_only`), so only the database owner can correct it: disable the trigger
  (`ALTER TABLE projection_row_version DISABLE TRIGGER projection_row_version_append_only`), delete the row's kept
  versions an earlier kernel wrote for a fold from nothing to null and renumber the rest so the highest kept version is
  the rebuilt one (compare with a replay of the log), enable the trigger again (`... ENABLE TRIGGER ...`) and start the
  kernel again or rerun the rebuild. Nothing was written by the refused build, so the database is as before until then.

## Schema 19: stream keys in code point order (#426)

`stream.key` is `COLLATE "C"`, as `read_model_row.key` and `list_index_entry.key` already were. Before, the column had
the database's default collation (a language order, e.g. `en_US.utf8`), while `ListStatesAsync` filters and orders by
`key COLLATE "C"` and a list index page joins its "C" keys to `stream`; PostgreSQL could use the primary key
(category, key) for neither, so a page of a category sorted the whole table (a sequential scan and a top-N sort) and a
list index page hashed every `stream` row. Now a page is an index range scan of `stream_pkey` that reads about one page
of entries (a key prefix bounds the range too, which `starts_with` can do only in "C"), and a list index page is a
nested loop of primary-key probes. Since #122 `ListIndexStatement` cuts the page before it joins `stream` and bounds a key
prefix by a range only: PostgreSQL underestimated how many entries share a prefix and then read and sorted all of them for
every page (`ListIndexPagePlanTests`).

- **Order.** Nothing a reader sees changes order: the paged scan was already "C", keyset cursors stay valid, and
  equality is byte equality in both collations (a stream's point read and `PgStateView`'s batch read are as before). The
  explicit `COLLATE "C"` stays in `ListStatesAsync`'s statement and equals the column's. Statements that order `stream`
  by `key` with no collation, of which the product has none (two tests compare such reads between databases at the same
  schema), now get "C" order.
- **Upgrade.** `ALTER TABLE stream ALTER COLUMN key TYPE text COLLATE "C"`, run by the migration role (the tables'
  owner) like every migration. The heap is not rewritten (same bytes); `stream_pkey` is rebuilt under the ALTER's
  ACCESS EXCLUSIVE lock: about 0.1 s for 100 000 streams and 1.6 s for 1 000 000 on a laptop.
- Tests: `StreamKeyCollationTests` (EXPLAIN of both pages on a category of 3 000 streams; an upgrade from 18 keeps every
  row and the page order; the table keeps its relfilenode).

## Stored warnings (#324, ADR 0023)

A committed step's warnings are kept on its audit record ([command-warnings](../../specs/command-warnings.md)):
`AuditTrail.Build` copies `StepResult.Warnings` to `AuditRecord.Warnings`, and kernel schema 13 adds
`audit_record.warnings jsonb` (nullable; `[]` for none; `NULL` means committed before schema 13 and reads as none, no
backfill). A duplicate returns the stored warnings: the in-memory kernel from its stored step, `PostgresKernel.LoadStepsAsync`
from `audit_record` (a committed step without its audit record throws). An `approval.request` step carries the
proposal's warnings (`PlanPolicy.Requested`). Explain (`CommandTrace.Warnings`) and history (`RecordChange.Warnings`)
return them to every reader, agents included (they are module output built from state, not free text). Nothing reads a
stored warning to decide.

`PersonalDataRules.CheckStep` refuses a step whose warning's message or args contain, as a whole word, a sealed
personal-data value that contains a letter: `personal-data.in-warning`, rule `no-personal-data-in-warnings` (stored
warnings outlive an erasure). `KernelJson` serializes `StreamId` (as an object, and as a `category/key` dictionary key); malformed input is a
`JsonException` (a 400), never another exception.

## Schema 15: closing entries (#71, ADR 0040)

Spec: [year-end close](../../specs/year-end-close.md) decision 18, increment A.

- **The mark.** `journal_entry.closing` (migration 15, constant default false, no row rewritten) stores
  `JournalEntry.Closing`. The plan runner refuses a closing entry from a command no module registered with
  `ClosingEntries<T>()` (`kernel.closing-entry-not-allowed`, rule `closing-command`) and a closing line on a secondary
  ledger (same code, rule `closing-primary-ledger`). The check runs after the decision checks and before the period
  rule. Reversal keeps the mark; explain shows it on entries and lines.
- **Projection key.** `account_period_balance` gains the key column `closing`; the unique key is (company, account,
  period, global_dim_1 … 4, closing), `NULLS NOT DISTINCT`, and the commit batch sorts upserts with `closing` last.
  `RebuildAccountBalancesAsync`, the in-memory projection and `Replay()` key rows the same way.
- **Modes.** Balance reads, journal line queries, entry queries and explain filter by `ClosingEntries`
  (`Include`/`Exclude`/`Only`): projection rows by their key, partial-month lines by their entry's flag.
- **`IReadContext.LedgerBalances`.** `RecordingReadContext` sums the committed rows (`ILedgerBalanceView`, implemented
  by `PgStateView` in one SQL statement over projection rows and partial-month lines, and by the in-memory view) and
  the plan's earlier steps (`OverlayStateView.JournalEntries`). It records a `LedgerBalanceRead` holding the committed
  rows; the audit value is `{from, to, mode, rows, sha256}`. `LockSet` takes the company's period calendar stream
  **exclusive** for it, so postings (which take it shared) wait; `ReadSet.FindChanged` re-queries it and the plan is
  decided again when the rows differ.
- **One tenant per database.** `PgStateView.LedgerBalances` filters by company only, like the other PostgreSQL balance
  reads (`account_period_balance` has no tenant column), so it relies on a database holding one tenant. The in-memory
  view also filters by tenant.

## Schema 19: the kind of an entry (#277, ADR 0044)

Spec: [payments §6](../../specs/slice-2/payments.md) decisions 1, 2, 5 and 8.

- **The column.** Migration 19 adds `journal_entry.kind text NULL` with no default and no backfill: the table is
  append-only, so every row committed before reads back with kind null and no row is rewritten. The `CHECK`
  `journal_entry_kind_form` is `kind IS NULL OR (kind ~ '^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$' AND length(kind) <= 64)`,
  the rule of `JournalEntry`'s constructor, so a row written straight in SQL cannot hold a kind the code refuses.
- **Write and read.** `JournalStore.Post` inserts `JournalEntry.Kind` with the entry; `JournalStore.ReadAsync` reads it
  back onto the entry, so the journal, command results (stored duplicates included) and explain return it as posted.
  `ExplainService` copies it onto `ExplainedEntry`. Simulate shows it because it is on the decided entry.
- **Deployment.** The journal insert names the column, so a server of this release cannot post on schema 18: run
  `NewDay.Server migrate` before the new binary serves.

## A follow-up audited with its command's reason (#71, #562)

Spec: [year-end close](../../specs/year-end-close.md) YE50, erratum YEE26; extended to every depth by
[reactor-follow-up-policy](../../specs/reactor-follow-up-policy.md) decision 11. A follow-up that is itself
`[RequiresReason]` is audited with the first reason found: the plan's provenance reason (it wins, PV46), its own
filled reason member (the audit trail reads it), else the filled reason member (`[RequiresReason(Member = …)]`) of the
nearest command up its chain. The plan runner (`PlanRunner.Decide`) carries that nearest member reason down the chain
and gives such a follow-up an origin context with it (sources and vouched kept from the plan's provenance). So the
`period.reopen` that `year-end.reopen` adds is audited with the same reason as the reopen, and a marked follow-up of
an unmarked follow-up gets its grandparent's reason. Follow-ups
of approved commands keep the approval's origin, as before. `PlanPolicy` keeps an origin context it finds when it
records a rule's allow decision for that step. Follow-ups still skip the reason check itself (open question 5 of
provenance-and-activity-log).

Because a filled reason member becomes an audit reason, it follows the rules of `provenance.reason` (#201):
`ReasonRules.MemberReasonProblem` runs `ReasonRules.TextProblem` on the member's trimmed text and refuses a step whose
member is over 1000 characters (`max-length`) or not plain text (`plain-text`, a U+0000 included) with
`provenance.invalid-reason` at the member's field (e.g. `reason`). `PlanRunner.Decide` checks it for every step, follow-ups
and approval runs included, in execute and simulate alike, before the step's hooks, and again on the command as decided
when a defaulter changed it; so a NUL in the member never reaches the provenance constructor in the plan runner or the
audit trail. A blank member is not checked here (the reason-required rule covers it). A NUL anywhere else in a command
payload is #777. `ProvenanceSealing` maps every opened (or sealed, hidden) reason and label through
`ProvenanceText.WithoutNul`, so a text sealed before provenance refused U+0000 reads back with U+FFFD instead of
throwing.

## Provenance texts of several people: one shared key (#811)

Spec: [provenance-shared-key](../../specs/provenance-shared-key.md); it corrects ADR 0024 item 4, ADR 0028 items 6 and
10, provenance-and-activity-log sections 6 and 7 and personal-data decision 3 (errata listed in the spec). Before #811
the PostgreSQL kernel sealed a step's reason and each source label once per person in turn (`pd1:` inside `pd1:`), so a
text grew by about a third per person and a command that named many people could fail.

- **Forms.** Whom a text is sealed for and with which key is unchanged (`ProvenanceSealing.SealsOf`, people in kind, then
  id order). One person: `pd1:` as before. Two or more: `pd2:{kinds}:{body}:{shares}` (`PersonalDataSharedCipher`), one
  letter `m`/`d` per person, the text sealed once (AES-256-GCM-SIV of BouncyCastle, zero nonce, the `pd1:` padding) with
  a random text key, and per person a 48-byte share (the 32-byte share sealed with that person's key). The text key is
  the XOR of all `n` shares, so any `n - 1` say nothing. Associated data binds the body to the member path and the list
  (`pd2/{path}` and a line `{person}/{m|d}` per person) and share `i` to `{person}/{path}/pd2-share/{i}/{n}`. Only the
  canonical unpadded base64url is the form (`SealedWith` is null otherwise; `TryOpen` never throws). Length is
  `6 + 65n + ceil(4/3 * (16 * (floor(b/16) + 1) + 16))`, linear in `n`.
- **Randomness only in the commit.** `PersonalDataSharedCipher.Seal(path, text, people)` draws the shares from
  `RandomNumberGenerator` and clears its buffers; it runs while the commit serialises (`PersonalDataKeyring.SealShared`),
  never in a decision or simulation. The internal overload that takes the shares exists for the pinned vectors (PSK1);
  an architecture test (`SharedCipherSharesArchitectureTests`) fails when any product assembly references it. The
  kernel's `approval.request` carries the provenance, so its fingerprints in `plan_log` and `command_log` are computed
  with the provenance texts masked (`*`, `PersonalDataInventory.Transform` with a shared-text callback).
- **The surface.** `SharedPersonalText` (member path, stored value, people: `PersonalTextHolder` with a key kind for an
  exact list, null for candidates) is what `PersonalDataInventory.Transform` / `Walk` and `PersonalDataViews.Deserialize`
  hand to their optional shared-text callback, once per text with its whole list; without one each person is asked as
  before (`[erased]` from anyone wins). `ProvenanceSealing.Seal` / `Open` take that callback; `ProvenanceSealing.WithoutSealedForms`
  turns a reason or label that already has either sealed form into `[erased]`, called by `AuditTrail.Build` (through
  `AuditTrail.ProvenanceOf`) and `PlanPolicy` (the approval request), so a copied ciphertext is never sealed or opened
  again. `ReasonRules.TextProblem` refuses a typed reason with a sealed form (`provenance.invalid-reason`, rule
  `plain-text`) on every surface, reason members and schedules included; a schedule saved without its own reason copies
  the context's and the schedule handler checks the copy the same way. "pd2: see the note" is plain text.
- **Reading** (`PersonalDataKeyring.OpenShared`). Old nested `pd1:` texts open from the last person backwards, each person
  at most one layer; a result that still has a sealed form reads `[erased]` (PV104). With an exact list (an approval's
  `provenanceSealedFor`) each share opens with its own person; with candidates (an audit record's read set) the shares are
  matched to the candidates in order, each candidate tried about once, and the first share nobody opens gives `[erased]`.
  Anybody erased or restricted reads `[erased]` first; then a lost key, letters that do not match the list or a body
  that does not open are a fault (`PersonalDataKeyMissingException`) with an exact list and `[erased]` with candidates.
  Sealing when a person's key is erased, or the person is being erased in the same commit, stores `[erased]`. An
  approval whose list names nobody kept its texts as written; a text there that has a sealed form (pasted before
  decision 3 refused one) is handed to the keyring with no people and reads `[erased]` (`ProvenanceSealing.WalkCarrier`).
  A stored value that is no longer exactly a form (damaged) is plain text and shows as written (spec Known limits).
- **Keys in batches.** `IPersonalDataKeyStoreSync.LookupMany` (PostgreSQL: one statement) fetches the keys a read needs
  at once; a deferred read notes every person of a text; `FetchForAsync` / `SubjectsSealedIn` recognise both forms.
  The commit creates, in its one key call, the keys of every step whose provenance has a reason or a label
  (`SealingKeys`); `FindAuditAsync` reads its rows first and then fetches all keys in one call.
- **Export** (`person-data.export`, both kernels alike). A provenance text is listed for each exported person of its
  list when every share opens; a restricted person's share opens only with restricted data and when that person is
  exported too; the item is marked restricted when any of its people is. The reason and source labels of every other
  command are listed too, from its audit record (#815, [personal-data](../../specs/slice-4/personal-data.md) decision 8):
  source `command`, member `provenance.reason` or `provenance.sources[n].label`, and `At`, the time it was committed. Whom
  a text is sealed for is known once it opens among the people the command read (`PersonalDataKeyring.OpenShared`). A text
  kept as written belongs to nobody and is not listed; one that does not open although no candidate is erased is a
  `PersonalDataKeyMissingException`. The shape is `PersonalDataExportDocument` (`IPersonalDataExport`);
  no REST or MCP route returns it yet.
- **Schema 21** is a mark only: `COMMENT ON COLUMN audit_record.provenance` naming both forms; no column or row changes.
  A kernel before it refuses to start on the database ("newer than this kernel") instead of showing `pd2:` ciphertext.
- **Proved by** PSK1-PSK32 and PSK-P1-PSK-P5 (`PersonalDataSharedCipherTests`, `PersonalDataKeyringSharedTests`,
  `ProvenanceSharedSealingTests`, `ProvenanceSealingNulTests`, `ScheduleReasonTests`, `ScheduleContextReasonTests`;
  `SharedKeyProvenanceScenarios` on both kernels, `SharedKeyProvenancePostgresScenarios`, `SealedReasonMemberScenarios`;
  `ProvenanceWireTests`; `ProvenanceNulUploadHostTests`).

## Decision rules and rule bindings (#549, ADR 0041)

Spec: [rule bindings](../../specs/rule-bindings.md); decision record [ADR 0041](../../adr/0041-replaceable-decision-rules.md).

- **Catalog.** `ModuleCatalog` keeps the declared rules (`DecisionRules`, `RuleOf`, `DescribeSlot`;
  `ModuleCatalog.Rules.cs`). `DescribeSlot` also returns the named providers' titles per language
  (`SlotDescription.RuleProviderTitles`, #549), so a read can name the provider that answered (Banking's `proposedBy`). At build it checks the rule types (decision 17), that a rule's slot is chained and
  declared once, and that provider names look like contract names, are unique per slot, are never `built-in` and have
  an `en` title. Named providers and statutory refinements on a slot no installed module declares a rule are a notice
  (they never run). A provider, refinement, rule provider or rule declaration on a slot of `HostSlots` (`company.member`) from a module that is not
  an `IHostModule` is a problem that names the module and the slot (`ModuleCatalog.HostSlots.cs`, #945). Each module that provides a rule gets one System page provision: titled with its named providers'
  titles, or with the module's title when it only refines.
- **Evaluation (`RuleEngine`).** `reads.Provide` on a decision rule runs, in order: the company check (a request for
  another company is refused with `kernel.rule-company-mismatch`; a tenant-wide ask skips it and reads no binding), the
  binding read, the built-in rule (the slot's initial value), the ordinary refinements, the bound provider (when the
  binding names one other than `built-in`; an uninstalled one is `kernel.rule-provider-missing`), then the statutory
  refinements. The slot's result check runs after each provider step (`kernel.rule-result-invalid`). A fault of the platform
  (`PlatformFaults`: a database error or timeout, a lost key, a cancellation, #1044) leaves the step as it leaves a handler,
  so a conflict runs the plan again and the caller may retry. Any other
  exception from a step (its prefetch or provider), or a null answer, becomes `kernel.rule-provider-failed`, without
  the exception's text; a check that throws counts as an invalid result. The exception is recorded on the current trace
  (`Activity.Current?.AddException`, RB43), never in the refusal. `PlanRunner` turns a
  `RuleRefusedException` into a refusal with the reads so far.
- **Read set.** On the command side the binding stream is read before any step, so it is in the command's read set
  (version 0 when absent) even when an earlier step refuses; a changed binding re-decides a running plan like any other
  read. A slot that is not a decision rule behaves exactly as before.
- **`rule-binding.set`.** `RuleBindingHandlers.Set` (kernel module, record category `rule-binding`): refuses an agent
  (`needs-person`), a command without a company (`auth.company-required`), a reason over 200 characters, an unknown slot, a slot that is not a rule (`slot-not-bindable`,
  e.g. an exclusive slot) and an unknown provider; saves a new version only when the provider changes. `record.restore-version`
  refuses the category (`rule-binding.restore-not-supported`).
- **Read-side sessions (`ReadSideRules.For`).** A session loads the bindings of the slots it opens once, then answers
  through the same `RuleEngine` over the streams loaded so far. With prefetching providers it runs a discovery pass
  (steps whose streams are not loaded are skipped and their output discarded), loads everything they named in one
  batch, then real passes, each loading the one stream it stopped on. Loads other than bindings are capped at
  `64 + 2 × n` (`kernel.rule-reads-exceeded`). `Reads` lists the existing bindings plus the streams the last real pass
  read, as `stream@version`, ordinal-sorted. `BoundProvider(slot)` names the provider the binding loaded at open
  names (null for none, `built-in` or a slot not opened), so a computation can say who answered without reading the
  binding again (planning's `planning.sourcing-declined`, #549). Nothing is written or validated.
- **System overview.** `SystemOverview.Build(..., bindings, ...)` adds the company's rules: the provider answering
  each (latest binding version; `built-in` without one), whether it is installed, and every registered provider.

## Commands only a person commits (#549 decision 26)

Spec: [reservation, due-date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) decision 26,
section 9 (RDN96–RDN105), invariant RDN215.

- **Declared by the command.** A command implements `IPersonCommitRule` (`NewDay.Kernel.Abstractions`):
  `TypedError? PersonRequired()`, pure, from its own members alone. The first is `number-series.define`: a code
  containing "." (a family member) gives `number-series.needs-person` with field `code`, else `lastSequence` > 0 gives
  it with field `lastSequence`; rule `person-required`, no suggestion.
- **Checked per step by `PlanRunner.Decide`** (`PersonCommitRequired`) for the step's **run context**: the plan's
  context, or for a command an approval runs the requesting actor (`origin.Run`), never the approver. Only `Agent` and
  `Plugin` actors are checked; a person (also a person's own token in an AI client) and the system are not. Unlike the
  reason rule it also holds for sync-reactor follow-ups and approval runs; a schedule occurrence runs as the schedule's
  `RunAs`, so it is checked as that actor and its refusal is recorded as a refused occurrence. No policy lowers it.
  It is checked again on the command as decided, so a defaulter or decision rule that changed the command cannot
  turn an agent's plain define into a member after the first check.
- **Execute** refuses the step before its hooks and handler: no reads, no numbers, nothing written, the whole plan
  refused. **Simulate** runs the step as for a person and appends the error to the step's warnings, also when the
  handler refused the step (`StepResult.Warnings`).
- **Order and policy.** The plan-level agent-reason refusal comes first. The policy still judges the plan: suggest-only
  refuses it `policy.suggest-only`; approval-required stores an approval only for a plan that succeeded, so a refused
  define never waits. A refused outcome keeps only its steps' own reads (`PlanPolicy.WithReads` adds the policy's
  reads only to a plan that succeeded; a refused plan commits nothing).

## Commands only a person signed in now may run (#813, ADR 0063)

Decisions: the orchestrator's on #813, the decision lead's and the orchestrator's on #859 (all logged on #194);
[ADR 0063](../../adr/0063-person-only-commands.md).

- **Declared by the command.** `[RequiresSignedInPerson(Code, Rule)]` ([Kernel.Abstractions](Kernel.Abstractions.md));
  `ModuleCatalog.Build` reads the declarations once (`ModuleCatalog.PersonOnly.cs`: by command type for the plan
  runner, by contract name for the scheduler). A declared `[InternalCommand]` and a code that is not an error code are
  catalog problems. Fourteen commands declare it today (the table below); the modules' own person checks for them are
  gone.
- **Checked per step by `PlanRunner.Decide`** (`PersonOnly`), in simulate and execute alike, after the step-up rule and
  before the reason checks and the step's hooks: a follow-up at any depth is refused `kernel.person-only-in-follow-up`
  (rule `person-only-not-follow-up`, no args) and nothing of the plan commits; any other step passes only for a
  `Person` whose `SignedInAt` is known (no window), else it gets the command's own code, field and rule, without args
  or suggestion. A step an approval runs passes only when the approval's `RequestedBySignedInPerson` is `true` and the
  approver is a person signed in now; an approval stored before the flag (null) is refused with the command's code and
  stays pending. Asking for approval decides the plan first, so an agent's or an unsigned person's proposal is refused
  and stores nothing. The idempotency check comes first: a retry of a committed id returns its stored result.
- **Before anything is read.** The refusal is the only error, and it does not say whether the vendor, payment file or
  pending import the caller named exists (#859).
- **Step-up first.** For a declared command that also needs a recent sign-in, a person with no known sign-in time gets
  `kernel.recent-sign-in-required` and a follow-up `kernel.step-up-in-follow-up`; an agent, a plugin and the system get
  the command's own code.
- **Schedules** never run such a command (above); `ScheduleRunner` clears `SignedInAt` from the principal's context.

| Declared command | Code | Rule | Field | Step-up too |
|---|---|---|---|---|
| `vat.file-return`, `vat.amend-return`, `vat.set-first-period` | `vat.person-required` | `file-by-person` | | |
| `annual-report.record-filing` | `annual-report.person-required` | `file-by-person` | | |
| `year-end.reopen` | `year-end.person-only` | `person-only` | `start` | |
| `year-end.hard-close` | `year-end.person-only` | `person-only` | `start` | yes |
| `payment-file.create`, `payment-file.regenerate` (#859) | `payment-file.needs-person` | `payment-file-by-person` | | yes |
| `bank-import.confirm` (#859) | `bank-import.needs-person` | `import-confirmed-by-person` | `proposalId` | |
| `vendor.confirm-bank-account-change` (#859) | `vendor.bank-account-change-needs-person` | `confirm-by-person` | | yes |
| `vendor.record-bank-account-callback` (#859) | `vendor.callback-needs-person` | `callback-by-person` | | |
| `vendor.set-callback-phone` (#859) | `vendor.callback-phone-needs-person` | `callback-phone-by-person` | `phone` | yes |
| `company.unarchive` (#859) | `company.unarchive-needs-person` | `person-required` | | |
| `policy.set-second-person` (#1107) | `policy.person-required` | `person-required` | | yes |

`PersonOnlyCommandTests` (Architecture.Tests) pins these commands with their codes, rules and fields, and the commands
decided to keep their module's or the kernel's own check (listed in the ADR).

## Derived policy facts (#566)

Spec: [policy-order-totals](../../specs/policy-order-totals.md); reference: [policy facts](../reference/policy-facts.md).

- **Declaring.** A module calls `IModuleBuilder.PolicyFacts<TCommand, TFacts>(IPolicyFacts<TCommand, TFacts>)`
  (Kernel.Abstractions). `ModuleCatalog.PolicyFacts.cs` checks each declaration when the catalog is built (POT5): the
  facts type has a `[ContractName]`, is a sealed positional record with one public constructor and en and et labels;
  every member is a `decimal`, `int`, `bool`, `DateOnly` or `string` (or nullable), has en and et labels, a string
  member has `[Reference]` or `[Option]`, `[Money]` names a member of the record, no member is personal data; fact
  names are unique per command and a contract name names one record. A declaration on a command no installed module
  handles is a catalog problem (`CheckPolicyFacts`), and for a feature-flagged module the hook counts as a hook on the
  command (FF24). `ModuleCatalog.PolicyFactsDeclarations` and `PolicyFacts(commandType)` expose
  them.
- **Conditions.** `PolicyConditions` declares `derived.<member>` with the member's CEL type for every facts record of
  the rule's command, next to `payload.<member>`; `policy.update` type-checks them at save. A facts rule is a rule
  whose condition names `derived` (`PolicyConditions.NamesDerived`).
- **When facts are derived.** `PlanPolicy.Apply` reads the policy record (on the same state view, not recorded) before
  deciding and passes the *wanted* commands to `PlanRunner.Decide`: the exact command names of facts rules for the
  actor's kind (and id). The system actor wants none. Without a wanted command nothing changes, the read set included
  (POT-P2). For a wanted step that is not run by an approval, `PlanRunner` derives the facts after the handler,
  contributors and the personal-data check, from the decided command (after defaulters) over the overlay before the
  step; the derivation's reads join the step's read set. A derivation that throws refuses the step
  `kernel.policy-facts-failed` (rule `policy-facts-derivable`, args `command`, `facts`; the exception goes to the
  trace, `Activity.Current?.AddException`, never into the refusal); a `RuleRefusedException` or
  `MissingProviderException` refuses with the rule's error, and a fault of the platform (`PlatformFaults`, #1049) leaves
  the kernel as from a handler. Follow-ups are derived like submitted commands, from the
  decided follow-up (decision 9).
- **Judging.** A rule that names `derived` is not a candidate for a step whose command declares facts but has none
  (refused, refused by its sync reactor, or not reached; facts are set on the lineage only once the step ran). On a
  command that declares no facts (declaration removed, module uninstalled) the condition is evaluated and fails
  closed, `policy.condition-failed` (POTE10). The condition gets `derived.<member>` from the entry's facts (null for an
  absent member). A rule without `derived` is unchanged.
- **Storing.** An approval-required plan stores `approval.requested.facts` (`PolicyFactsEntry(CommandId, Command,
  Facts, Values)` per facts record, in step order, submitted commands and follow-ups); `ApprovalState.Facts` folds it
  (null for an approval without facts). The values are the record as JSON, in the clear (no personal data allowed).
- **Approving.** `approval.approve` derives the facts again for every run step whose command id has stored facts, after
  the step ran, and compares them member by member (numbers as decimals). The first difference, or a record no longer
  declared, refuses the approve step `approval.facts-changed` (field `approvalId`, rule `approved-facts-unchanged`,
  args `command`, `fact`, suggestion `approval.reject`) and nothing commits. A changed follow-up is still
  `approval.follow-ups-changed` first, because follow-ups are compared before their hooks.

## Rule errors in sync reactors (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md) (M1). When a sync reactor asks a decision rule and the provider is missing (`MissingProviderException`) or
its result fails the slot's check (`RuleRefusedException`), `PlanRunner` refuses the **triggering step** with the
error (`kernel.no-provider` / the rule's typed error) and lists the step's reads plus the reactor's reads; nothing of
the plan is written. Other exceptions from reactors are unchanged. `PersonalDataRules.ContainsWords` moved to
`PersonalDataText.ContainsWords` (Kernel.Abstractions).

On PostgreSQL, when a decided plan is decided again because a read changed and one of the changed streams is a
personal-data subject stream (`person-data.subject`), the attempt restarts with a fresh keyring instead of reusing the
attempt's keys (an erasure committed between the phases is then seen; IL22d).

## Activity sources and reasons (#576)

Spec [agent-redaction](../../specs/agent-redaction.md). `ActivityRow.Sources` is now a list of `ActivitySource(kind, id, label)` objects (the label untrusted,
the id through `SourceIds.Shown`), and `ActivityRow.Reason` is untrusted. Both are filled for every reader; the read
surface nulls them for a redacted reader, so the read model no longer checks the reader's kind. An approval's history
shows the ids of its provenance's sources the same way, to every reader (`ExplainService`, #977).

## Known limits and follow-ups

- One kernel database serves every tenant today, although the PostgreSQL kernel's reads assume "a database holds one
  tenant" and do not filter by tenant; database per tenant is #266 and #37.
- `IAsyncReactor` is declared and dispatchable (`AsyncReactorDispatch`) but no host runs it.
- A provider that drops what others reported (#909) refuses a command with a typed error; a read outside a command that
  asks such a slot (e.g. for a person's linked records) fails instead, as with any failing provider of a plugin.
- Only the primary ledger (`Ledger = null`) is used; parallel ledgers are reserved.
- No WebAssembly plugin host.

## Company collation in list index keys (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md). `ModuleCatalog` keeps a collated flag per list index (registered with the `(stream, state, collation)`
overload). `ListIndexEntries(stream, state, collations)` and `CheckListIndexEntries(stream, state, collations)` give a
collated index the collation of the stream's company (the stream key's first part, `{company}:…`; invariant for a
stream of no company); the two-argument forms use the invariant collation. `Collations(IStateView)` asks the slot
`company.collation` once per company through a `RecordingReadContext` over the view (nothing recorded; with no provider
installed it answers invariant without reading). The plan runner checks entries with the overlay's collations; the
PostgreSQL kernel writes them at commit with the commit's projected rows over the locked view (`RowsStateView`), on a
full rebuild over every folded state, on a first-use rebuild and after an erasure over the rows plus a `PgStateView`.
`CompanyCollationCache` (one per kernel) remembers each company's answer once every stream the providers read exists
in committed state (`CompanyCollation(company, view, committed, out settled)`; at a commit the PostgreSQL kernel passes
the locked committed view, so a company that exists only in the commit's own rows, which may roll back, is not
remembered), so commits do not ask the slot again; the plan runner still asks per
run over its overlay. A collated key holding any C0 control character, NUL, `ListKeys.Separator` or `ListKeys.FixedMark`
included (a broken collation; the mark since #752), is refused by `CheckListIndexEntries` as `kernel.invalid-index-key`
(rule `index-key-valid`), and nothing is stored. The two-argument `CheckListIndexEntries` is internal; the
two-argument `ListIndexEntries` (tests and tools) gives collated indexes the invariant collation.

**Rebuild when the collation changes (review M1).** `ModuleCatalog.CollationFingerprint` lists the slot's providers in
order (module, type, and for an `ITextCollationSource` the names and versions of its collations); `CollatedListIndexes`
names the collated indexes. The PostgreSQL kernel records a collated index in `list_index.category` as
`{category}|collation:{fingerprint}` (the bare category while no provider is installed, as every index built before
#327), and `PendingBuildAsync` rebuilds an index whose recorded value differs: a pack or refining module installed or
removed, or a collation at a new version, re-keys the indexes on the next start without a definition version of their
own module ([ADR 0015](../../adr/0015-list-indexes.md) item 4), so written keys equal an in-memory replay. No schema
change. The indexes changed by #327 also raised their definition versions.

`ReadSideProviders.CompanyCollationAsync` answers the slot on the read side over an `IStateStore`, remembered per state
store, tenant and company once settled (the read endpoints use it).

## Fixed-format key segments and the personal-data checks (#752)

Spec [personal-data "Added for #752"](../../specs/slice-4/personal-data.md) (decisions 13-16, PD85-PD100). The key helpers
close every run of digits they write between two `ListKeys.FixedMark` (U+0003) characters (see
[Kernel.Abstractions](Kernel.Abstractions.md#fixed-format-key-segments-752)), and only they write the mark.

- **`PersonalDataRules.CheckListIndex`** searches each sort key and partition in three forms: *raw* (GUIDs blanked),
  *masked* (the raw form with every closed run `␃[0-9-]*␃` replaced by a space, then the partition's declared labels
  and codes masked) and *unmarked* (the raw form with the marks deleted and GUIDs blanked again, labels and codes
  masked). A sealed text without a letter (a postal code, a registration code) is looked for whole in the masked form,
  so a party's postal code inside a document number, date or moment no longer refuses the posting; an unclosed mark or
  a run holding any other character masks nothing, and digits written straight after a closed run are searched. The
  four-character pieces of a text with a letter (taken from the text with its marks deleted) are looked for in the
  unmarked form, so a mark cannot split a window. A sealed text that itself holds the mark is also looked for whole in
  the raw form (a person's text written into a key by hand cannot pass as a closed run). When the masked form still
  holds a mark (an open run, or a closing mark whose opening one a module wrote by hand or with `LookupPrefix`), every
  letterless sealed text is also looked for in the raw form, so `LookupPrefix("SI-101") + phone + Date(d)` is refused
  (implementation review minor 1). A key without a mark is searched once as it is. The refusal is unchanged:
  `personal-data.in-list-index`.
- **`PersonalDataRules.CheckStep`** compares only sealed texts with a letter with the journal entry and line texts
  (`personal-data.in-ledger-text`), as it already did for warnings (decision 15): an invoice number equal to a party's
  postal or registration code posts. A text naming the person is still refused.
- **`ModuleCatalog`** refuses a company collation key holding any C0 control character (the mark included) as
  `kernel.invalid-index-key`.
- **Rebuild once (`PostgresKernel.BuiltFrom`).** `list_index.category` records `{category}[|collation:{fingerprint}]|keys:{ListKeys.FormatVersion}`
  (2 since #752). Every index recorded without it, or at another key format, is built again at the next start, with no
  index version of any module raised; a later start builds nothing. The rebuild stores the entries of committed states
  and runs no personal-data check. The in-memory kernel builds its entries at every start.
- **Guards.** The sentinel sweep (`PersonalDataKeySentinelTests`, PD96) seeds every shipped module with distinct
  sentinels in the sealed members of customers, vendors and contacts and finds none in any raw list index entry or
  journal text; PD97 is a lint that only `ListKeys`, `PersonalDataKernel` and `ModuleCatalog` name the mark; PD100 finds
  no C0 character but the separator in any row or lookup option of that world.
- **Residual risk (decision 15, needs Villem).** A letterless personal text a module or a user writes into a journal
  text (a personal code typed as a bank posting's description) is no longer refused there; a letterless sealed text
  equal to a run of a lookup option's own document number is masked in that option's keys (only in a word whose runs
  are all the id's; a word mixing them is searched in full, so it may be refused wrongly, never leak).

## Refused schedule occurrences: codes and the open-refusals index (#741, #740)

Spec [currencies §8](../../specs/slice-2/currencies.md) (decisions 1–8; X75–X87, X89–X92).

- **Codes only.** `ScheduleRunner` records every error of a Refused occurrence, the reason of a Skipped one and the
  `approval.rejected` error of a rejected approval (arg `reason`) as `ScheduleRunError.Of(error)`: code, field, rule,
  args and the suggested command's name, never a message or a suggestion's reason. `ScheduleRunReport.Errors` stays
  `TypedError`: it is returned in memory and never stored.
- **The guard.** `ScheduleHandlers.RecordRun` refuses a record whose error carries a message or a suggestion with
  `schedule.error-not-stored-as-code` (field `errors[i]`, one error per such index, rule `errors-stored-as-codes`) after
  the archive check; nothing is written.
- **The stamp.** The handler reads the schedule record with `GetWithVersion` and stamps its version on the event
  (`scheduleVersion`). The read joins the read set, so a save racing with the record conflicts and the record is decided
  again. Simulate and commit give the same event (X92).
- **The fold** (`ScheduleHandlers.ApplyRun`): every record sets `LastScheduleVersion` to its stamp, except a
  late-resolved one (an approval resolved after a later occurrence), which changes neither it nor `RefusedSince`.
  `RefusedSince`: a Refused record continues the open streak only when its stamp equals the streak's (the state's
  `LastScheduleVersion`), else starts one at its occurrence; a rejected approval (`approval.rejected` first) clears it;
  Missed keeps it at the same stamp and ends it under another (the schedule was saved since); Succeeded, Skipped and
  AwaitingApproval clear it. A record stored before #740 has no stamp and opens no streak, so a replay or
  `RebuildProjectionsAsync` folds exactly the state the old kernel stored (X78 (b)); its queue item is created at the
  state's `LastOccurrence`.
- **Text and stored errors on reads** (`SchedulerModule`): `ScheduleView.LastErrors` and `ScheduleRunRow.Errors` read
  `{code} ({field})` (or `{code}`) joined with `; ` for new records and `{code} ({field}): {message}` for old ones; both
  are `[UntrustedText]`, so redacted readers (agents, MCP) get them null and listed in `redacted`.
  `ScheduleView.LastStoredErrors` is read from the run state, so old records have it too; `ScheduleRunRow.StoredErrors`
  (`[Hidden]`, not a column) is folded from the event, so rows written before #741 gain it only when the projections
  are rebuilt.
- **The list index `schedule.open-refusals`** (`ScheduleReadNames.OpenRefusals`), registered by `SchedulerModule` over
  the kernel's `schedule-run` states: one entry while the latest outcome is Refused and its first error is not
  `approval.rejected`, partition `ListKeys.Company(company)`, sort key `ListKeys.Moment(RefusedSince ?? LastOccurrence)`.
  It is written in the commit transaction and built from the stored states at the first start (ADR 0015), so schedules
  that are already refused are listed at once. Whether the schedule is enabled and unsaved since is not folded: the
  queue source reads it from the schedule record ([Contracts](Contracts.md)).

## The plan footprint limit and the lock-table refusal (#318)

Spec [period close §6](../../specs/slice-4/period-close.md) (decisions 17 and 18; PC70–PC76, PC91, PC92).

- **The footprint** of a plan is the number of distinct names it touches over all its steps, reactor follow-ups and the
  policy's additions included: every stream it reads (the kernel's own reads count, e.g. each step's
  `company-archive/{company}` value read), every stream it appends to, every record it saves, every synchronous
  projection and directory row its events and saves fold into, every number series it draws from (once, however many
  numbers) and the company's period calendar when it posts. A name read and written counts once. The names are those
  of the advisory locks (`PlanFootprint.StreamName` `s:{stream}`, `SeriesName` `n:{company}/{series}`, as `LockSet`).
- **The limit** is `CommandPlan.DefaultMaxPlanFootprint` (5,000) unless configured: `PostgresKernelOptions.MaxPlanFootprint`,
  `InMemoryKernel.MaxPlanFootprint` (init), the host's `Kernel:MaxPlanFootprint`; both kernels report it as
  `IPlanLimits.MaxPlanFootprint`. A value below 1 is refused at construction.
- **Counting while deciding** (`PlanRunner.Decide`, `PlanFootprint`): one counter per decide, shared by every step. The
  `RecordingReadContext` touches it on each stream load, number draw (counted before the series is looked up or its
  last sequence read, `CountSeries`) and balance read (the calendar); after a step's
  events and records are applied to the overlay, the written streams and the rows they folded into are added. A read
  that would add name limit + 1 throws `PlanFootprintExceededException` (Kernel.Abstractions), which the rule engine,
  the policy facts and the Wasm host let through; the runner catches it, drops the step's partial result and refuses
  that step `kernel.plan-too-large` (field null, rule `plan-footprint`, no suggestion, args `command` and `limit`)
  with no recorded reads, so a rule provider or a plugin that reads past the limit gives the same refusal. After
  `PlanPolicy.Apply`, a plan whose total names exceed the limit is refused the same way on its last step.
- **On PostgreSQL** the refusal is answered from phase 1, before the hot-stream check and before `BetweenPhases`: no
  advisory lock is taken and no hook runs (PC75, PC91). A plan that grows over the limit when it is re-decided in
  phase 2 is rolled back and refused without taking more locks. Like any refusal it stores nothing.
- **The lock table** (decision 18): SQLSTATE 53200 (`out of shared memory`) while the attempt takes its advisory locks
  (`LockAndReadAsync`, `TryLockAsync`), or anywhere in the attempt with a hint naming `max_locks_per_transaction`, rolls
  the transaction back and refuses the plan `kernel.locks-exhausted` (field null, rule `lock-table-full`, no suggestion,
  args `command`, the first step's contract name, and `locks`, the number of advisory locks the attempt needed). It
  stores nothing, so the same ids run the plan again once the table has room; the kernel logs a warning
  (event id 3 `LocksExhausted`). Nothing throws to the caller (PC76). The catch covers the whole call: the stored-result
  lookup and every attempt (one `LockProgress` per call, reset per attempt, so a 53200 in a later attempt's snapshot
  reads reports the lock count of the attempt before). When the table is full before any lock set of the plan is known
  (the first attempt's phase-1 reads) `locks` is left out. `SimulateAsync` maps a 53200 whose hint names
  `max_locks_per_transaction` to the same refusal (mode simulate, no `locks`: a simulation takes no advisory locks).
- **Transient, not a refusal of the command** (decision 18, "as with a conflict"): `ExecutionResult.IsTransient` is
  true for a result that did not commit and has a `kernel.locks-exhausted` error on any step; false for a commit, a
  duplicate and every other refusal, `kernel.plan-too-large` included. A caller that records a refusal for good does
  not record such a result: the `ScheduleRunner` records nothing and leaves the occurrence due (the next tick runs it
  under the same plan id); workers and subscribers throw `TransientResultException` (Kernel.Abstractions,
  `TransientResultException.ThrowIfTransient(result)`), the same way a `KernelConflictException` propagates, so the
  event is delivered again. The hosts' transient-failure predicates (costing, production costing, number-series
  index, render and email retries) count it as transient. The callers changed are listed in the module pages
  (EInvoicing, Documents, Inventory, Manufacturing, Finance, TaxReturns).
- **Measured footprints** (decision 17, with §7 and #301 in place; the #318 limit and performance tests excluded):
  the whole solution's tests on 14 Dec 2026 (both kernels, the demo data runs included) gave, per command, at most
  10,009 for `bank-statement.import` (`BankLargeStatementTests`, 5,000 lines: 5,000 `bank.entry` streams and 5,000
  `bank.entry-reference` rows), 5,098 for `period.close` (`CycleLateCostTests` MF264: 2,507 `inventory.cost-movement`
  and 2,507 `inventory.cost-cycle-line` streams read by the inventory close blocker), 5,069 for `cost.settle-cycle`
  (the same 2,500-line cycle), 4,006 for `cost.adjust`, 2,023 for `production.post-consumption`, 1,515 for
  `stock.post-receipt`; every other command stayed under 1,100. Villem decided on 16 Dec 2026 (#318, spec decision
  17): the default stays 5,000 and the ceiling 7,800; the plans above the default are split instead, the bank statement
  import by a line cap (#787) and the cost-cycle settlement (and with it the inventory close blocker's read) into pages
  (#788), which land together with #318. The migration tool's plans were not replayed (not available locally).
  After #788 (measured with the in-memory kernel on MF264's history, the product's page budget): `cost.settle-cycle`
  settles the 2,500-line cycle in three pages of 2,003, 2,004 and 1,155 names (1,998, 1,999 and 1,150 of them module
  names; the rest is the page's `CA` entry and number), `period.close` touches 86 names (was 5,098; since #771 it is 391,
  256 of them the rows of the last movements of ADR 0064) and a `cost.adjust` batch costs at most 500 lines (was 1,000;
  about 2,000 names by the spec's count, decision 101). MF341's 2,500 single-line documents (a limit scenario) give eleven
  pages of about 3,040 names and a close of 2,581. The plans that still grow with a cycle's size are listed in
  Modules.Manufacturing ("Known limits").

## Synchronous projections keyed on the stream's state (#318)

`IModuleBuilder.SyncProjectionByKeys<TState>(category, eventTypes, keys, apply)` with a `SyncFoldInput` key function
and fold (spec [period close](../../specs/slice-4/period-close.md) decision 20): the kernel hands both the stream, the
event and the stream's state before and after the event (`ModuleCatalog.SyncProjectionRowsOf(stream, event, before,
after)`, both required), so one event can move an item from one row to another and a key function returns no key for an
event that changes nothing a row stores. Decision record: [ADR 0045](../../adr/0045-state-aware-projection-keys.md).
The two-argument `SyncProjectionRowsOf(stream, event)`, for a caller that does not know the states, throws
`InvalidOperationException` when a state-aware projection folds the event instead of routing it by null states.
`PlanRunner.CheckDecision` folds the states while it checks a step's decision, so the keys are validated with the same
input the commit folds with; it folds a stream's events only when an event of it reaches a state-aware projection
(`ModuleCatalog.KeysReadStates`), so other decisions fold nothing there, and only the key routing is inside the
`ArgumentException` catch that answers `kernel.invalid-projection-key` (a fold that throws is a bug and surfaces).
`KernelRebuild.SyncProjectionRows` (replay, `RebuildProjectionsAsync`, first-use build) computes the states before the
keys. A category registered after history exists is folded on first
use like any other (`PendingBuild`), with no schema migration. The users are the Projects close rows
([Modules.Projects](Modules.Projects.md)) and Manufacturing's `manufacturing.production-open`
([Modules.Manufacturing](Modules.Manufacturing.md), [ADR 0046](../../adr/0046-production-close-rows.md)), whose events come
from two streams, the order's and its cost row's.

## Search indexes (#122)

Spec [global-search](../../specs/global-search.md), [ADR 0015](../../adr/0015-list-indexes.md) item 13. What a search is and
how it reads: [Kernel.Abstractions](Kernel.Abstractions.md#global-search-122).

- **Catalog.** `IModuleBuilder.Search` adds the source to `ModuleCatalog.Searches` and registers the list index
  `search.{entity}`, whose entries the kernel builds from the card. The build fails (`ModuleCatalogException`) for a second
  source of an entity, an entity without a record read, a record read over another category, a state type that is not the
  category's, and any module's list index named `search.…` (the prefix is the kernel's). A module behind a feature flag may
  register a source over its own categories only.
- **Written like every list index**: in the commit of the change, never by a simulation or a refused plan, moved by an
  erasing commit, rebuilt by `RebuildProjectionsAsync` and by replay.
- **Existing databases.** There is no schema migration. At the first start with a new or changed source
  `BuildOnFirstUseAsync` finds `search.{entity}` missing from `list_index` (or at another version) and builds it from the
  stored states before the first command or read is served. It runs in one transaction that locks `stream` in SHARE mode
  **for the whole build**: reads by another kernel go on, every commit waits until the build ends (one that waits over its
  30 s command timeout fails and must be sent again). It took 17 s for 90,000 parties ([SearchBench](SearchBench.md)), and
  the time grows with their number. The states are read and their entries written 1,000 at a time, and the personal-data
  keys of a page are fetched in one round trip, so the build's memory does not grow with the category. Only the indexes
  that are missing or changed are computed and checked.
  A **lost key** (a subject's key missing from the key store although it was never erased) stops the first start with
  `PersonalDataKeyMissingException`, as it does for every other list index over states with personal data: restore the key
  store. The build is rolled back, so the next start does it again. Old and new servers must not run side by side (ADR 0015 item 4).
- **Personal data.** `CheckListIndexEntries` skips the entries that a term declared not personal gives; those texts are
  plaintext in the stored state anyway. The others go through `PersonalDataRules.CheckSearchIndex`: no four runes of a
  sealed text, folded, may appear in a key or a partition (a window needs a letter; a text without letters counts only as a
  whole, from four runes); GUIDs and the labels
  `|codes`, `|starts` and `|words` are masked. The refusal is `personal-data.in-list-index`. The kernel's own entries hold
  three runes, so only a broken layout is refused. A card that returns a personal term although its source does not declare
  `PersonalTerms` is refused with the same code: a search would never read that term's group.
- **Rebuilds** have no command to refuse: a state that fails either check is left out of that search index and logged by
  index and stream, without text, and start goes on.
- **Not checked at run time:** a card that declares a sealed member as not personal. `SearchSourceSentinelTests`
  (Architecture.Tests) proves it for every shipped source, and that each declares `PersonalTerms` exactly when its cards
  return them.

| Invariant | Proved by |
|---|---|
| A search finds what the spec's oracle finds, in the same order, on both kernels, after replay and rebuild | `SearchPropertyTests`, `SearchPostgresTests` (Kernel.Postgres.Tests), `PartySearchPropertyTests` (Modules.Sales.Tests) |
| A type with `more` false, or without a group, has exactly the matches, however large its three-character groups | `SearchCompletePropertyTests` (Kernel.Postgres.Tests), `SearchGroupTests` (Modules.Sales.Tests) |
| A search reads a bounded number of rows whatever the number of records | `SearchReadBoundTests` (Modules.Sales.Tests) |
| No more than three runes of a personal text in a search index | `SearchIndexCheckTests`, `SearchSourceSentinelTests`, `PartySearchTests` |
