# Archiving a company (#699)

**Goal.** A company nobody works in any more (a trial copy, a demo company, a business that has ended) can be
archived. An archived company is left out of the company list that people and agents choose from, accepts no further
commands from people, agents and plugins, and is left alone by the scheduler and by the other work the system starts
on its own. Everything in it stays readable, and `company.unarchive` brings it back. Nothing is deleted: the event
log, the ledger and the documents stay exactly as they are (design rules 1 and 4). Archiving is not deletion: the
personal data in an archived company is kept, and stays subject to erasure and retention like any other.

**Status.** Ordered by Villem on #699, 10 Dec 2026: he asked for two trial copies of a company to be removed, a
company cannot be removed without breaking the append-only log, and he chose archiving instead. Scenarios and
decisions by the orchestrator (delegation of 5 Nov; logged on #194), reviewed by `code-reviewer` on 10 Dec. Villem
confirmed the spec, with the three questions at its end, on 10 Dec 2026. The design doc describes no company lifecycle
after creation (`docs/design/documents-reporting-migration.md` names a "migrating" and a "live" status for the
migration commands, which the code does not have); this spec adds archiving only and none of that.

**Issues.** #699.

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** a command, a read or a tick · **Then**
records, events or a typed error (`code`, field). Every kernel scenario is also simulated: the simulation returns the
same records, events and errors and writes nothing (design rule 3). "Person", "agent", "plugin" and "system" are the
actor kinds of the command context, which come from the authenticated session or from in-process code, never from the
request. Every command in a scenario carries a reason unless the scenario says otherwise.

Test data: companies **A**, **B** and **C** of one tenant. Kernel scenarios use a toy module with one company-scoped
command, `toy.note` (text), which emits `toy.noted`; host and web scenarios use shipped commands (`customer.create`).

## Model

- **The archive record** is a kernel-owned versioned record (`IModuleBuilder.Record`, change log, no event stream),
  like the tenant's feature set: category `company-archive` (owned by the kernel module), one record per company,
  `CompanyArchive.RecordOf(company)` = `company-archive/{company:D}` in the tenant of the command context, state
  `CompanyArchiveState(Archived)`. No record = not archived. The change log says who archived or unarchived, when and
  why. No kernel migration: the record lives in the existing record tables.
- **Reading.** `CompanyArchive.IsArchived(reads, company)` (kernel abstractions) records a value read
  (`IReadContext.Use`) of the record, so a decision that used it is rerun when the company is archived or unarchived
  before the decision commits, and the audit record lists the read. No clock, no cache, no I/O.
- **The commands** `company.archive` and `company.unarchive` are kernel commands, surfaced by a kernel module the
  server installs (as the feature and schedule commands are). Their only member is the command id: they act on the
  company of the command context, so a person archives the company they are in. Both carry `[RequiresReason]`. They
  are each other's compensating command. Any actor kind may archive, the system included, under the reason rules of
  its kind; `company.unarchive` is for a person only (decision 9).
- **The gate.** In the plan runner's step, beside the feature gate — after the plan-level checks that come first
  today (reason, step-up, add-only, governance) and before the command's defaulters, custom fields, validators and
  handler — a command whose context names an archived company is refused with `company.archived`. The gate reads the
  plan's own earlier steps (CA17, CA18). It covers every way in (REST, MCP, plans, the follow-up steps of a plan) and
  simulation and execution alike. It does not apply to the commands marked `[AllowedInArchivedCompany]` (kernel
  abstractions), to a command whose context names no company, or to the system actor (decisions 3 to 5).
- **The error** `company.archived`: rule `company-not-archived`, no field, args `command` (the refused command's
  contract name), suggested command `company.unarchive` with the reason "A person with the company setup role can
  unarchive the company." Texts and next steps in English and Estonian. Over REST and MCP it is answered like any
  other command the kernel refuses (422), not as a missing or forbidden command.
- **The company list** (`GET /companies`, MCP `list_companies`) leaves archived companies out unless the caller asks
  for them with `includeArchived`; every row says `archived`.

## 1. Archiving and unarchiving

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA1 | Company A, never archived | `company.archive` in A, by a person, reason "Trial copy" | Record `company-archive/{A:D}` version 1: `Archived = true`; no events. The change log entry names the person and the reason |
| CA2 | A archived (version 1) | `company.unarchive` in A, by a person | Version 2: `Archived = false`; no events |
| CA3 | A archived (version 1) | `company.archive` in A again (a new command id) | Accepted; nothing saved (still version 1) |
| CA4 | A never archived / A unarchived (version 2) | `company.unarchive` in A, by a person | Accepted; nothing saved (no record / still version 2) |
| CA5 | CA1 committed | The same command (same id) again | A duplicate: version 1, one change in the log |
| CA6 | A, not archived | `company.archive` without a reason, by a person or a plugin / by an agent | `kernel.reason-required`, field `provenance.reason`, rule `requires-reason` / rule `agent-reason`; nothing saved. The simulation carries the same code as a warning. The same for `company.unarchive` by a person |
| CA7 | — | `company.archive` / `company.unarchive` with no company | Over REST and MCP: 400 `auth.company-required`, field `companyId` (the access check, as for every company-scoped command). In-process, with an empty company in the context: the kernel refuses `auth.company-required`, field `companyId`, rule `company-required`, and that is the only error (finance's check of CA8 skips the empty company); nothing saved |
| CA8 | The finance module installed; a company id that `company.create` never created | `company.archive` / `company.unarchive` in that company | `company.not-found` (rule `company-exists`): finance validates the kernel's command, as modules validate `record.restore-version`; nothing saved |
| CA9 | A archived | `company.unarchive` in A, by an agent (also one acting for an administrator), a plugin or the system | `company.unarchive-needs-person` (rule `person-required`); A stays archived. *[erratum #859]* The person rule is the kernel's now ([ADR 0063](../adr/0063-person-only-commands.md)): a person with no known sign-in time gets the same refusal, a follow-up gets `kernel.person-only-in-follow-up`, and a schedule cannot hold the command. The contracts mark the command as person-only, so its hint no longer says it |
| CA10 | A archived; B and C not | `toy.note` in B | Accepted, `toy.noted`: archiving one company changes nothing for another |
| CA11 | — | — | Withdrawn: what keeps one tenant from another's archive record is the rule of one tenant in a database, which this feature neither adds to nor weakens (see "Not in this spec") |
| CA12 | A unarchived (versions 1 and 2) | `record.restore-version` of `company-archive/{A:D}` to version 1, by anyone | `company.archive-restore-not-supported` (`record`), suggesting `company.archive`. Archiving and unarchiving are the only ways to change the record |

## 2. The gate

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA13 | A archived | `toy.note` in A, by a person / an agent / a plugin | `company.archived`: rule `company-not-archived`, args `command` = `toy.note`, suggested command `company.unarchive`; nothing committed. Over REST: 422 with the command result as its body, as for any command the kernel refuses |
| CA14 | A archived | `toy.note` in A, simulated | The same error; nothing written |
| CA15 | A archived; the toy module has a defaulter and a validator that would refuse this `toy.note` with their own error | `toy.note` in A | `company.archived` only: the gate runs before the command's hooks |
| CA16 | A archived | A plan of two `toy.note` steps in A | The whole plan is refused `company.archived` (the first step's); nothing commits |
| CA17 | A archived | One plan in A by a person: `company.unarchive`, then `toy.note` | Both commit: the gate sees the plan's own unarchive |
| CA18 | A not archived | One plan in A: `company.archive`, then `toy.note` | The second step is refused `company.archived` and the whole plan with it: A is not archived and there is no `toy.noted` |
| CA19 | A not archived; `toy.note` in A has been decided but not committed | `company.archive` in A commits first | The decision is rerun (the archive record is a value read) and refused `company.archived`; no `toy.noted` |
| CA20 | A archived | Kernel commands in A by a person: `period.close`, `schedule.create`, `record.restore-version`, `approval.approve` | `company.archived`: kernel commands are gated like module commands *(erratum #885: but for a waiting request to unarchive)* |
| CA21 | A archived | `toy.note` in A without a reason, by an agent | `kernel.reason-required` (rule `agent-reason`): the plan-level checks come before the gate. Simulated, the plan carries that code as a warning and is refused `company.archived` |
| CA22 | A archived; the caller's session names A | A tenant-level command (`feature.enable`, `identity.invite-person`, `company.create`), alone or in a plan of tenant-level commands only, over REST or MCP | Accepted: it runs with no company in its context, as the command routes of the host already run it (identity ADR 0003). So it is not in the named company's activity log, and that company's policy rules do not apply to it. `person-data.*` and a plan that mixes in a company-scoped command keep the company |
| CA22a | The caller's `X-Company-Id` header already names the id of the company about to be created | `company.create` with that id; then the same command (same id) again | The company is created in its own context with its first fiscal year and periods, exactly as when the header names another company or none; the retry is a duplicate |
| CA23 | A archived; a person whose data is in A; the caller, a person, names A | `person-data.erase` / `person-data.export` for that person | Accepted as before: the two commands carry `[AllowedInArchivedCompany]`. A person's right to erasure does not wait for a company to be unarchived |
| CA24 | A archived; a person whose data is in A and in B; the caller names B | `person-data.erase` for that person | The erasure reaches the data in A as it does today (the key is destroyed for the whole tenant); an archive never shelters personal data |
| CA25 | A archived; an event in A committed before the archive, which a worker that follows events has not yet answered | The worker commits its follow-up command in A as the system actor | Accepted (decision 3): what was started before the archive is finished |
| CA26 | Catalog build | A command of a module carries `[AllowedInArchivedCompany]` | `ModuleCatalogException`: only kernel commands may be exempt. A test lists the exempt commands: `company.archive`, `company.unarchive`, `person-data.erase` and `person-data.export`, nothing else |

### Erratum #885 (22 Dec 2026): a request to unarchive can be answered

A company's policy may hold `company.unarchive` for approval. While the company was archived nobody could then answer the
request, so the company stayed archived for good. The approval rule stays; the gate lets the answer through.

- While a company is archived, `approval.approve` and `approval.reject` pass the gate when the approval they name waits
  in that company and its plan is exactly one command, `company.unarchive`. Any other approval is refused
  `company.archived` as before: one that holds anything beside it, one that approves another approval (even one to
  unarchive), one that is already answered, and one that does not exist. That also holds for a request asked for while
  the company is archived: whoever wants it unarchived asks for the unarchiving alone.
- The two commands do not carry `[AllowedInArchivedCompany]`; the list of CA26 is unchanged. `policy.update` stays
  refused. The gate reads the approval through the read context, so an answer given at the same moment reruns the decision.
- Everything else about an approval holds: the approver's rights (policy-engine decision 16), four eyes, and that both the
  asker and the approver are persons signed in. Those refusals keep their own codes.
- Once the approval has run, the company is not archived, also for the later steps of the same plan (as CA17).

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA65 | A's policy holds `company.unarchive`; A is archived; Ann asks to unarchive it, and it waits | Ben approves | A is unarchived, simulated and executed alike; the approval is approved. The same command again is a duplicate. The policy still holds the command: the next time it waits again |
| CA66 | as CA65 | Ben rejects; Ann asks again and Ben approves | Rejected, A still archived; then unarchived |
| CA67 | A request asked for before A was archived: `company.unarchive` with a memo after or before it, twice `company.unarchive`, a memo alone, or a plan that approves a waiting request to unarchive and writes a memo | Ben approves it / rejects it | `company.archived` (args `command` the command sent); nothing changes. After A is unarchived it can be rejected. The same for `company.unarchive` with a memo after it, asked for while A is archived; a request for `company.unarchive` alone is then approved |
| CA68 | as CA65 | Ann approves her own / an agent approves / Ben with no known sign-in time approves | `approval.self-approval` / `approval.person-required` / `company.unarchive-needs-person`; A stays archived. An agent that rejects it: `approval.person-required`. Ann may withdraw her own (`approval.reject`) |
| CA69 | as CA65, approved; then A is archived again | That approval is approved or rejected once more | `company.archived`; A stays archived |
| CA69a | as CA65; Ben's approval has been decided but not committed (PostgreSQL) | Cy's rejection commits first | Ben's is decided again and refused `company.archived`; the request is rejected and A stays archived |
| CA70 | as CA65 | Ben approves, and then writes a memo, in one plan; the memo first | Both run; `company.archived` for the memo |
| CA71 | as CA65 | A person who may approve but not unarchive approves, over REST, simulated and executed; then one who may do both | 403, the access policy's error naming `company.unarchive`, and A stays archived; then A is unarchived |

### Erratum #994 (23 Dec 2026): no archiving without a way back

*Amended by [second-person-setting](second-person-setting.md) decision 11 (#1107) for a company that needs no second person.*

While a company is archived its policy cannot be changed, so a policy by which nobody may unarchive it would keep it
archived for good. Decided by the orchestrator, 23 Dec 2026:

- `company.archive` is refused `company.nobody-can-unarchive` (no field, rule `somebody-can-unarchive`, arg `policyRule`
  with the rule's code, suggesting `policy.update`) while the company's policy lets no person run `company.unarchive`: the
  rule that applies to everybody is suggest-only, for the command, for `company.*` or for `*`, and no rule for a person it
  names says otherwise. Simulated and executed alike, whoever archives, the system included.
- Who has the right to a command is the identity module's to know, not the kernel's. So where the policy leaves a way that
  not everybody can take alone, the company is archived with the warning `company.unarchive-depends-on-policy` (the same
  rule and arg): the policy asks for a second person, lets only persons it names, or a condition decides.
- A condition is not worked out: a rule that has one may hold or not, and one that cannot be evaluated refuses the
  unarchiving. So a rule for everybody with a condition gives the warning whatever its level, and never the refusal.
- `policy.update` is not refused for this, and warns of nothing: only the archiving is checked, against the policy as it is
  then, also when the same plan changed it. Archiving an archived company again saves nothing and is not checked (CA3).
- A company that was archived before this change, with a policy that lets nobody unarchive it, is not repaired by it.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA72 | For persons, `company.unarchive`, `company.*` or `*` is suggest-only | `company.archive`; the rule is removed; `company.archive` again | `company.nobody-can-unarchive`, nothing saved; then archived without a warning |
| CA73 | For persons, `company.unarchive` needs approval / is suggest-only for all but Ben / is suggest-only, or runs with a notice, under a condition | `company.archive` | Archived, with `company.unarchive-depends-on-policy` naming that rule |
| CA74 | For persons, `*` is suggest-only and `company.unarchive` runs with a notice / `company.unarchive` is suggest-only for Cy only / `*` is suggest-only for agents | `company.archive` | Archived without a warning |
| CA75 | A not archived | `policy.update` that makes `company.unarchive` suggest-only for persons, then `company.archive` in the same plan / the update alone, then an archiving by the system | The plan is refused as CA72 / the update is saved without a warning, and the archiving refused as CA72 |
| CA76 | The archiving has been decided but not committed (PostgreSQL) | The rule of CA72 commits first | The archiving is decided again and refused as CA72 |
| CA77 | `company.archive` needs approval; Ann asks to archive A, and it waits | The rule of CA72 is saved; Ben approves | Refused as CA72; the approval stays pending and A is not archived |
| CA78 | The rule of CA72 | `policy.update` without it, then `company.archive`, in one plan | Both run, without a warning |

## 3. Reading and the company list

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA27 | A has posted documents and is then archived | Every read in A by a caller whose role covers A: a view, a query, a history, a posted document's file, a report, the activity log | The same answers as before the archive: no read in a company is refused or changed because the company is archived. The activity log shows `company.archive` with its reason |
| CA28 | A archived; B and C not; the caller may work in all three | `GET /companies` / MCP `list_companies` | B and C, by name, each with `archived` false. A is not listed |
| CA29 | As CA28 | `GET /companies?includeArchived=true` / `list_companies` with `includeArchived` true | A, B and C by name; A with `archived` true |
| CA30 | As CA28, but the caller's roles cover only A and B | `GET /companies?includeArchived=true` | A and B: which companies a caller may see is decided as before |
| CA31 | A unarchived | `GET /companies` | A is listed again, `archived` false |
| CA32 | A archived | The picker of a role's companies (`identity.invite-person`, `identity.assign-role`) | Lists A as before: a role can still be given for an archived company, for example to someone who audits it |

## 4. Schedules

The scheduler leaves out a schedule whose company is archived before anything else it does for a schedule today
(before it resolves rejected occurrences and before it works out what is due). After an unarchive, an occurrence is
considered only when it is later than all three of: the time the schedule was last enabled (today's rule), the
schedule's last recorded occurrence (today's rule), and the commit time of the company's latest unarchive (read from
the archive record's versions, as a schedule's enabling is read from its own).

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA33 | A has an enabled schedule S, daily at 17:00; A is archived on day 1 at 12:00 | The scheduler ticks on day 1 at 17:01 and on day 2 at 17:01 | S does not run and nothing is recorded: no `schedule.run-recorded`, neither `Refused` nor `Missed`. The tick reports no failure for A |
| CA34 | CA33; A is unarchived on day 3 at 12:00 | The scheduler ticks on day 3 at 12:01 | Nothing runs and nothing is recorded: the occurrences of day 1 and day 2 came due while A was archived and are dropped, not caught up |
| CA35 | CA34 | The scheduler ticks on day 3 at 17:01 | S runs for day 3 at 17:00 and is recorded `Succeeded`, once |
| CA36 | S was due on day 1 at 17:00 and no tick had run it; A is archived at 17:05 and unarchived at 17:30 | The scheduler ticks at 17:31 | The 17:00 occurrence does not run and is not recorded; the next occurrence is day 2 at 17:00 |
| CA37 | S is due and A is not archived when the tick starts; `company.archive` in A commits before S's plan does | The plan is refused `company.archived` | Nothing is recorded for the occurrence (as for a paused schedule): no `Refused` record is written into the archived company |
| CA37a | A archived | `schedule.record-run` in A, as the scheduler (the system actor), for any outcome (`Missed`, `Refused`, a rejected approval's outcome) | Accepted; nothing saved and no `schedule.run-recorded`: the command reads the archive record, so whatever the timing between a tick and an archive, the scheduler writes no run into an archived company |
| CA38 | S's occurrence of day 1 ran and waits for a person's approval; A is archived on day 2 and unarchived on day 3 | A person approves it on day 3 / tries to approve it on day 2 | Day 3: the approved plan runs, as after any approval — that is the person's decision, not the scheduler's. Day 2: `company.archived` (CA20) |
| CA39 | A archived; B has an enabled schedule due now | One tick | B's schedule runs and is recorded as before |
| CA40 | A archived | `schedule.create`, `schedule.pause` or `schedule.resume` in A, by a person | `company.archived` (CA20) |

## 5. Other work of the system

The gate does not stop the system actor (decision 3), so every piece of work that acts as the system is classified,
and an architecture test holds the list: each actor of kind system declared under `src/` and each hosted background
service is named in the test with its class or classes, and one that is not named fails the test. A worker that does
two kinds of work has two classes (the costing workers follow events and also run a pass of their own; the documents
worker follows events and also runs the seller-details upgrade), and each kind follows its own rule. The implementer
checks every entry of the test's table against the code and reports any that is wrong; the table is changed by the
test author, not to make a test pass.

- **Follows events** — it answers an event that is already committed (settles the cost of a movement, records a
  rendered document, hands a received message on). It is not stopped: what was committed before the archive is
  finished. An archived company gets no new events from people, so this work runs dry by itself. Today: the
  inventory and production costing workers, document rendering, e-mail sending, the inbox hand-on, the bank inbox,
  the e-invoice inbox and sending workers, and tax return filing.
- **Starts on its own** — at start-up, on a timer, by asking an outside service. It leaves an archived company out:
  no command is committed in it, no refusal is recorded for it, no outside service is asked on its behalf, and no
  warning or error is logged for it on every pass. Today: the scheduler (section 4); the country pack update run; the
  e-invoice poll, with the delivery-status refresh inside it; the mailbox poll and the pass that assigns inbox
  addresses; the inventory cycle pass; the production period-end pass; the development seed of the demo company (its
  pack upgrade, its e-invoicing set-up and its demo-data plans).
- **Runs in every company** — it is part of installing a version or of the law, changes no books, and must reach an
  archived company too so that the company stays readable after an upgrade: the start-up upgrade of seller details,
  the number-series index, and the kernel's personal-data maintenance.
- **Reads only** — an actor that read code uses and that never commits (`read`, `inventory.read` and the like).
- **No company** — start-up work that acts in no company (the identity seed, the e-invoice poll's lease table).

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA41 | A country pack update is waiting for A (archived) and for B | The pack update run (at start-up and hourly) | B gets its additions (`countrypack.additions-applied`). A gets nothing: no additions and no refusal record. After `company.unarchive` the next hourly run brings A up to date |
| CA42 | A (archived) and B both receive e-invoices and both have an inbox mailbox and no inbox address yet | The e-invoice poll (with its delivery-status refresh), the mailbox poll and the address pass run | The fake operator and the fake mailbox are asked for B only; B gets its address; nothing is fetched, assigned or committed for A |
| CA43 | The inventory cycle pass and the production period-end pass have work in A (archived) and in B | The passes run | B's work is done; nothing is committed in A |
| CA44 | The development seed is on and the demo company is archived | The server starts | The seed commits nothing in the demo company and logs no refusal for it |
| CA45 | The start-up upgrade of seller details has work in A (archived) and in B; neither has a number-series index yet | The server starts | Both are upgraded and indexed, as today. In A the only commits are the upgrade's `company.set-details` and the index's `number-series.index-prefixes`, by their system actors; A's journal and documents are unchanged |
| CA46 | A goods movement in A was committed, then A was archived before the costing worker reached the movement | The costing worker reaches it | The cost is settled in A as the system actor (CA25); replaying A's costs gives the same result to the cent |
| CA47 | A host with every shipped module and the development seed on; A is archived, has no upgrade waiting, and has an enabled schedule, e-invoice receiving and an inbox mailbox (and a waiting pack update where the test host can set one up; CA41 proves the pack run on its own); B is active | The host restarts and time moves across two scheduler ticks and one hourly pack run | A's event count and record versions are what they were before the restart; B's work goes on; the log holds no warning or error about A |
| CA48 | The source tree | The architecture test | Every system actor and hosted background service under `src/` is in the test's list with its class; adding one without listing it fails |

## 6. Web

The web app asks for the company list with `includeArchived` and splits it by `archived`. Both commands are among
the commands after which the app reads the company list again.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA49 | A archived; B and C not | The person opens the company switcher | B and C; below them a closed group "Archived (1)" (et "Arhiveeritud (1)"), which lists A when opened |
| CA50 | No archived company the person may see | The switcher | No group |
| CA51 | CA49 | The person picks A from the group | The app is in A and every page shows a banner: "This company is archived. Everything can be looked at; nothing can be changed." (et "See ettevõte on arhiveeritud. Kõike saab vaadata, midagi muuta ei saa.") with the action "Unarchive company" (et "Taasta arhiivist"), which opens the `company.unarchive` form. Views, documents and reports load as in any company |
| CA52 | The person is in A (archived) | Any command form, e.g. `customer.create` | The simulation panel and a submit show `company.archived` with its text and its next step, as any typed error is shown |
| CA53 | The person is in B; C is active | "Archive company" from the palette (found by "archive", "hide", et "arhiveeri", "peida"), with a reason | The command commits; the list is read again; the app moves to the first active company by name (C), remembers it, opens C's Home page (it does not stay on the archive form, now pointing at C) and shows there a notice until the person closes it or goes to another page: "{B} was archived. You are now in {C}." (et "{B} arhiveeriti. Oled nüüd ettevõttes {C}.") |
| CA54 | B is the only active company | "Archive company" in B | The command commits; the app stays in B, on the page it is on, and shows the banner (there is no active company to move to) |
| CA55 | The person is in A (archived) | "Unarchive company", with a reason | The command commits; the list is read again; the banner is gone and A is among the active companies |
| CA56 | The browser remembers A as the last company; A is archived (the person picked it from the group, or someone else archived it since) | The app loads | The app opens A with the banner: a remembered company is opened whether it is archived or not, so a reload never moves the person out of the company they chose |
| CA57 | Nothing is remembered, or the remembered company is no longer in the list; A is archived, B and C are active | The app loads | The app opens the first active company by name (today it opens the first of the whole list). "By name" is the order the switcher shows, which the app makes itself, whatever order the list arrives in |
| CA58 | Nothing is remembered; A is archived and no company is active | The app loads | The app opens A with the banner (with several archived companies, the first by name) |
| CA59 | — | The forms of the two commands | Each shows its hint from the UI metadata under the form's title, a fixed text saying that it acts on the company the person is in, whose name is in the top bar (a form with nothing to fill in shows its command's hint, in the person's language; forms that have fields are unchanged and show no command hint); both ask for the reason as other `[RequiresReason]` commands do. A command with no members is still sent with its command id |

## 7. Metadata and permissions

| # | Given | When | Then |
| --- | --- | --- | --- |
| CA60 | The generated contracts | — | `company.archive` and `company.unarchive` are in REST, the MCP tools and the UI metadata, with labels ("Archive company" / "Arhiveeri ettevõte", "Unarchive company" / "Taasta ettevõte arhiivist"), keywords and hints in English and Estonian. `company.archived`, `company.unarchive-needs-person` and `company.archive-restore-not-supported` have a text and a next step in both languages. `GET /companies` and `list_companies` describe `includeArchived`, and `CompanyResponse` has `archived` |
| CA61 | The scope catalog | — | Both commands fall under `company.*` in `setup.admin` and are company-scoped: the caller needs a role that covers the company. Neither is tenant-level |
| CA62 | The seeded roles: an administrator (every command, every company) and an accountant (the bookkeeping set, company A) | Each sends `company.archive` in A | The administrator's is accepted. The accountant's is refused `auth.missing-scope` (403): a bookkeeping role cannot carry `setup.admin`. A caller who carries the scope but has no role that covers A is refused `auth.not-permitted` |
| CA63 | An agent whose person is an administrator, with the `setup.admin` scope and a permission set that allows `company.*` (the seeded development agent keeps its bookkeeping set and is not changed) | `company.archive` in A with a reason / `company.unarchive` in A | The archive is accepted, like any other `setup.admin` command; no built-in policy rule asks for approval, a tenant's policy can. The unarchive is refused `company.unarchive-needs-person` (CA9) |
| CA64 | An agent over MCP, A archived | `list_companies`, then a command in A | The list leaves A out; a command that names A anyway is refused `company.archived`, whose next step tells the agent that a person can unarchive the company |

## Invariants (property-tested)

Modelled on the feature-flag properties: random plans of one to three steps (`toy.note`, `company.archive`,
`company.unarchive`) with random actor kinds in two companies, some decided before and committed after another
plan, each run checked with the standard kernel properties (`KernelProperties.Check`: simulation equals execution,
replay equals state, duplicates commit once). *[erratum #859]* That check runs as a person signed in now (its
`context`): as its default person, whose sign-in time is not known, no company would ever be unarchived.

- A company is archived exactly when the last committed command of the two was `company.archive`.
- No `toy.noted` of a person, an agent or a plugin is committed in a company while it is archived — including a
  `toy.note` that was decided before the archive and would commit after it.
- Only a person's `company.unarchive` ever turns `Archived` from true to false.
- Archiving and then unarchiving a company changes nothing but the archive record: every stream and every other
  record of the company is the same as before.
- Archiving company A never changes what a command in company B decides.
- A company is never archived when its policy certainly lets no person unarchive it (#994).
- The scheduler never runs, on its own, an occurrence that was due at or before the company's latest unarchive (a
  person approving a waiting occurrence is outside this, CA38).

## Decisions

1. **A kernel record, not a field of the company.** The company itself is the finance module's (`company.create`),
   but refusing every command of a company and holding its schedules back are the kernel's job, as closed periods
   and feature flags are. A kernel record needs no slot between the kernel and finance, is read by the gate as a
   value read (CA19), and gives the scheduler the commit time it needs (section 4) the way a schedule's enabling
   already does. Finance only adds the check that the company exists (CA8). The record is named for what it is; if
   a company status for migration is built later (design doc), it can take this record over.
2. **A record, no events.** Like the feature set: the change log carries who, when and why, and nothing needs to
   follow an archive as an event today.
3. **The system actor is not gated.** Workers that follow events act as the system and should finish what was
   committed before the archive: a follow-up that is refused is not tried again after an unarchive (the costing
   worker logs a refusal and moves on), so gating them would leave, for example, a movement uncosted for good. The
   kernel already treats the system actor this way elsewhere (policy rules do not apply to it). The price is that
   work the system starts on its own must leave archived companies out by itself; section 5 names each such path and
   the architecture test (CA48) makes a new one fail until it is classified. Considered and not chosen: gating the
   system too and exempting only contexts the event subscriber hands out — safer by construction, but it changes
   every worker that follows events and the subscriber's interface for a race that lasts seconds. Actor kinds are
   never taken from a request.
4. **Only kernel commands can be exempt** (CA26), and the list is four: the two archive commands and the two
   personal-data commands a person sends. `person-data.*` is tenant-level but keeps the company the caller names in
   its context, so without the exemption an erasure asked for from inside an archived company would be refused.
5. **Tenant-level commands are not gated**, because their context names no company (CA22). Inviting a person or
   creating a company must work whatever company the caller happens to be in.
6. **The commands act on the context's company** and carry no company id. A person archives the company they are in,
   whose name is in the top bar; an agent names the company the way it names it for every other command.
7. **Repeating saves nothing** (CA3, CA4), like the other update commands: a retry or an agent that archives twice
   gets an accepted answer, not an error.
8. **A reason, no step-up, no built-in approval for archiving.** Archiving is undone by one command and loses
   nothing, so it is treated like other settings changes, and an agent may do it.
9. **Only a person unarchives.** `company.archived` suggests `company.unarchive`; an agent that follows suggested
   commands would otherwise reopen a company a person closed, just to get its own command through. Archiving closes
   things and is safe to leave to an agent; opening them again is a person's decision, as switching a feature on is.
   Open question 3.
10. **Schedules do not catch up** (CA34, CA36). After a long archive, running the latest occurrence of every
    schedule at the moment of unarchiving (the rule after downtime) would post a recurring journal or bill a
    contract nobody asked for. Open question 1.
11. **Hidden by default, shown on request.** An agent or integration that lists companies gets the ones in use;
    `includeArchived` is for the web app's archived group and for audit.
12. **No read in a company changes** (CA27): an archived company is as readable as it was. Only the company list
    reads the archive record.
13. **The last active company may be archived** (CA54): the web app stays in it, and the archived group and the
    banner lead back.
14. **Restore is refused** (CA12), as for the feature set: otherwise `record.restore-version` would be a second way
    to archive and unarchive, around the person-only rule.
15. **Upgrades reach archived companies** (CA45). Start-up upgrades and indexes are part of installing a version;
    skipping them would leave an archived company unreadable or stale after an upgrade, and they run only at
    start-up, so an unarchived company would otherwise wait for the next restart.
16. **A remembered company is opened even when archived** (CA56): moving the person out on every reload would make
    looking through an archived company impossible.

## Not in this spec

- Deleting a company or its data, and a tenant leaving with its data (design doc: full export on exit).
- A status for migration ("migrating", "live") as the design doc sketches it.
- Sending requests that were committed before the archive: an e-mail, an e-invoice or a tax return that was asked
  for before the archive and not yet sent is still sent by the worker that follows the event (decision 3). Open
  question 2.
- The company a caller gets when no `X-Company-Id` is sent and their roles name exactly one company: unchanged, also
  when that company is archived (commands are then refused with `company.archived`).
- Marking archived companies in the picker of a role's companies (CA32 lists them unmarked).
- Showing in the banner who archived the company, when and why (the activity log has it).
- Hiding the commands of an archived company from the palette: they are refused with a clear next step instead.
- Retention: how long an archived company's data is kept. Archiving changes nothing about it.
- Separating tenants that share a database. The archive record is keyed by the company, like the kernel's other
  records of a company (schedules, the policy, periods), and the kernel does not tell tenants apart inside one
  database. The boundary is one tenant in a database: outside development and testing the host refuses to serve a
  second tenant from the same database (#449), until each tenant is routed to its own (#266, #37).

## Questions put to Villem

Villem confirmed the spec as written on 10 Dec 2026, so each of these stands as recommended.

1. **Occurrences that came due while the company was archived:** dropped (as written, decision 10), or caught up as
   after downtime (the missed ones recorded as missed and the latest one run)? Decided: dropped.
2. **Requests to send something outside that were committed just before the archive** (an e-mail, an e-invoice, a tax
   return): still sent (as written), or held back? Decided: still sent; in normal running the window is
   seconds, and holding them back would need each sending worker to record a refusal in the archived company.
   *(22 Dec 2026, #84: for an e-invoice whose operator cannot be reached the window is a day or two, because the send
   then waits and is tried again: up to 24 hours as a posting and, once it is requested, up to 24 hours again; `docs/specs/e-invoice-channel-seams.md`, decision 12.)*
3. **Agents.** As written, an agent may archive a company (with a reason and the `setup.admin` scope; a tenant's
   policy can ask for approval) and only a person may unarchive one. The alternatives were: both for a person only (as
   feature switches are), or both open to agents. Decided: as written.
