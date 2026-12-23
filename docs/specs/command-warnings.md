# Command warnings: shown in the web app, kept in the audit (issue #324)

**Goal.** Since #248 (ADR 0023) a command can be accepted *with* warnings: typed advice such as "another customer
(C-0001) already has this VAT number". The kernel returns them on every step of a simulation and of an execution, over
REST and MCP. Two gaps remain:

1. **The web app does not show them.** A person who saves a customer with another customer's VAT number is told
   nothing; the form preview, the result after saving and the *Each* plan dialog ignore `warnings`.
2. **They are not kept.** The PostgreSQL kernel rebuilds a retried result from the command log, which keeps the
   command, its events, records, entries and numbers but not its warnings, so a retry (the same `commandId`) comes back
   without them; nothing in the audit, the activity log or a record's history says that someone saved despite a
   warning. (The in-memory kernel keeps the whole result and returns them: the two kernels differ today.)

This change shows warnings in the form preview, after saving and in plans, and stores them with the commit on the
command's audit record, so a retry returns the same warnings and the activity log, a record's history and explain say
who saved despite which warning. Because stored warnings outlive an erasure, a warning may name parties and people by
kind, id and number only; the one shipped warning that names a party (the VAT annex warning) changes accordingly. It
is a usability fix: the warning contract and the meaning of a warning (it never changes what is saved) stay.

**Status.** Draft by the spec author, 4 Dec 2026; revised the same day after the `code-reviewer` review of PR #518 with
the orchestrator's rulings (*Decisions (orchestrator)*, to be logged on #194; Villem reviews afterwards). Amends ADR
0023, ADR 0024, `slice-4/parties.md`, `slice-4/personal-data.md`, `provenance-and-activity-log.md`,
`issued-numbers-and-annex-warnings.md`, `ui-polish.md` and `operations-web.md` in the same commit (*Amends*).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
values, what the person sees, or a typed error (`code`, field, rule). Ids start at **CW1**. Every command scenario is
also simulated: the simulation returns the same warnings and errors and writes nothing (design rule 3).

## Test data

- **The warning fixture (kernel, both kernels, host).** Moved from `tests/NewDay.Kernel.Tests/DecisionWarningTests.cs`
  to `src/NewDay.Kernel.Testing/WarningFixture.cs`, so the kernel, PostgreSQL and host test projects share it: a public
  module `WarningFixtureModule` (name `warnfx`, self-contained: its own account stream `warn-account/{accountNo}`) and
  a public static class `WarningFixtureErrors` whose public code constants carry en/et `[Text]`, so the texts
  invariant holds for them:

  | Code | Field, rule | Args | en | et |
  | --- | --- | --- | --- | --- |
  | `warnfx.large-deposit` | `amount`, `large-amount` | `amount` (amount), `receipt` (number, left out without one) | A large deposit of {amount:amount}[ (receipt {receipt})]. | Suur sissemakse {amount:amount}[ (kviitung {receipt})]. |
  | `warnfx.very-large` | `amount`, `very-large` | — | A very large deposit. | Väga suur sissemakse. |
  | `warnfx.account-not-found` (refusal) | `accountNo`, `account-exists` | `accountNo` (code) | Account {accountNo} does not exist. | Kontot {accountNo} pole. |
  | `warnfx.account-exists` (refusal) | `accountNo`, `account-unique` | `accountNo` (code) | Account {accountNo} already exists. | Konto {accountNo} on juba olemas. |

  Commands: `warnfx.open-account` (`accountNo`, `opening`): opens the account, refused `warnfx.account-exists` when it
  exists, warns like a deposit on `opening`; `warnfx.deposit` (`accountNo`, `amount`, `receipt`, `followUp`): appends a
  deposit, warns `warnfx.large-deposit` above 1 000 and also `warnfx.very-large` above 10 000, draws a number of series
  `WR` (prefix `R-`) when `receipt` is set (inside the `WithNumber` continuation, so the warning names it); with
  `followUp` set a sync reactor answers the deposit with a follow-up `warnfx.deposit` of `followUp` (derived id).
  **A1** = account A1 opened with 0. **W1** = deposit 1 500 to A1 (one warning); **W2** = deposit 12 000 to A1 with a
  receipt (two warnings, the first naming R-1); **N** = deposit 50 to A1 (none).
- **Personal data.** `PdModule` of `tests/NewDay.Kernel.Postgres.Tests`: person **P** "Mari Maasikas" with postal code
  "1500" and phone "+372 5555 1500" in sealed `[PersonalData]` members.
- **Parties.** Company EE with the Estonian pack; customer **C** "Acme OÜ" (C-0001, registration 10000001, VAT
  EE100000001) as in `slice-4/parties.md` P26. **D** = `customer.create` "Saare Kala OÜ" with VAT number EE100000001
  and no registration number: saved as C-0002 with one warning `customer.duplicate-vat-number` (field `vatNumber`, rule
  `unique-vat-number`, args `number` C-0001, `customerId` C's id).
- **Web.** The real message catalogue's texts, quoted exactly below. The mock server's customers (cust-1 *Põhja Puit
  OÜ*, registration 10293847, VAT EE100293847). The mock's `customer.create` and `customer.update` warn like the server:
  another mock customer with the same VAT number gives `customer.duplicate-vat-number`, with the same registration
  number `customer.duplicate-registration-number`, each with args `number` "cust-1" and `customerId` "cust-1" (the
  mock's customers have no numbers of their own: the id stands in).

## Decisions (orchestrator, 4 Dec 2026, on the review of PR #518)

1. **B1: no sealing; warnings name parties and people by kind, id and number only.** The privacy-preserving option,
   with no new mechanism. A warning's `message` and `args` never carry a name or other free text: a party is named by
   its kind, id and number, a person by principal id, a document by its number. Stored warnings are plaintext.
   - **The VAT annex warning changes** (section 7): `vat.annex-identifier-missing` (and the refusal
     `vat.annex-identifier-unconfirmed`, which shares its args) carry `partyKind`, `partyId` and `partyNumber` instead
     of `party` (the name). The VAT period page keeps showing the name, from its own read.
   - **The kernel guard stays as a second line:** a step whose warning's `message` or any arg contains, as whole words
     (the ledger-text match, PD61), a personal text the step seals (`PersonalDataInventory.Texts` of its command,
     events and records, longer than the sort-key prefix) is refused **`personal-data.in-warning`** (rule
     `no-personal-data-in-warnings`, no field), in simulate as in execute. Personal texts **without a letter** (a postal
     code, a phone number) are not compared: amounts, numbers and dates in args would match them by chance (CW16).
     This is the one way a warning refuses (ADR 0023 item 2 is amended).
   - **The rule is tested** (section 8): every shipped warning code is listed with its args and each arg's kind; the
     property runs fail on a warning not listed or with an arg outside its kind, and a contract test checks every
     listed code's args.
2. **M1–M5 and the minor findings are accepted** as specified below: the exact UI metadata and JSON Schema (CW35),
   concurrency (CW23–CW26), real codes and exact strings in the web scenarios, the shared fixture, approval and waiting
   (section 3), and the minor points (cursor fingerprint, the PostgreSQL residual, `LoadStepsAsync` strictness, a
   simulated duplicate, the adapted step's `command`, a live region, the field label, the system docs list).

## Decisions (spec author)

1. **The contract does not change.** A warning stays a `TypedError`: `code`, `message` (English), `field`, `rule`,
   `args`, optional `suggestion`; its en/et texts come from the error catalogue by code (`[Text]`, `[NextStep]`), as
   for refusals. What is new is where warnings travel: the audit record, the stored result for retries, the activity
   row, a record's change, an explain command trace, and the web types.
2. **No warning needs a confirmation in the web.** Warnings never block saving, in the form, the result or a plan; the
   web shows them, never as a modal dialog. A rule that must be acknowledged before saving is a refusal with a confirm
   member, as the VAT annex warnings do (`confirmedWarnings`, `issued-numbers-and-annex-warnings.md` decision 10): the
   acknowledgement is then part of the command and its audit.
3. **Stored on the audit record, not as events.** A warning is advice about a decision, not a business fact: no event,
   no record; replay, projections and rebuilds never see it. The audit record of each committed step gains `warnings`
   (the step's `StepResult.Warnings`, in order), written in the commit transaction like `reads` and `numbers`. A retry
   rebuilds them from the audit record (one per committed step, unique `command_id`); the command log keeps no copy.
   Nothing is re-decided for a retry: state may have changed since (CW42).
4. **Replay does not need them.** Warnings come from pure handlers, so the same command on the same state gives the
   same warnings (design rule 2); that is what lets simulate show exactly what execute stores. Nothing reads a stored
   warning to decide.
5. **Empty array, not null, for "no warnings".** Every commit after the migration stores `[]` when the step had none;
   `NULL` means "committed before warnings were kept" and reads as none (no backfill).
6. **Readers.** Warnings are module output built from state, not free text from outside (design rule 7 covers reasons
   and source labels), so explain, history and the activity log return them to every reader, agents included, as the
   command result already does. Two consequences, accepted: every member of the company who reads the activity log or
   a record's history sees the *numbers and ids* of the other customers or vendors a duplicate warning names (members
   read those lists anyway); and the count warning shows the approver's principal id, as `audit_record.actor` already
   does.
7. **The activity log.** `activity.list` rows gain `warnings` and `hasWarnings` (a `[Filter]`, Yes / No, like
   `hasReason`). The filter is residual (a filtering scan bounded by `ActivityQuery.ScanBudget`), no new index.
   `ActivityLog.Fingerprint` includes `HasWarnings` **only when the filter is set**, appended after the existing
   members, so a cursor made before this change still continues.
8. **Record history and explain.** A record change (`GET /history/...`) and an explain entry's command trace gain
   `warnings`: the stored warnings of the command that made the change or posted the entry.
9. **The form preview shows warnings; the form does not simulate more.** A form with a preview lists the simulation's
   warnings in it. A form without a preview (the customer card) still does not simulate; its warnings show after saving.
   *Alternative rejected:* simulating every form on leaving a field just for warnings.
10. **After saving, a notice, not a dialog.** The landing on the record (U50) carries the warnings under the *Saved*
    notice; the result page (a commit without a landing) lists them; both stay until the person leaves the page. The
    record's History keeps them (decision 8).
11. **Several steps.** The form shows every step's warnings in step order, each once. A plan (*Each*) shows each step's
    warnings on its row, follow-ups' warnings after the table named by the command's label, and a count above the
    table; the count and rows show again after executing, and in the *waiting* state.
12. **Warnings on a refusal are not shown.** A refused result commits nothing; the web shows its errors only.
13. **The next step shows without a suggestion.** When the catalogue has a `[NextStep]` text for a warning's code, the
    web shows it under the warning (refusals keep their behaviour). A code with **no catalogue text** shows the
    warning's `message` as sent (English) in both languages, without a next step, as refusals fall back today.
14. **The field label.** A warning whose `field` names a field of the command shows that field's label and ": " before
    its text wherever the web knows the command: the form preview, the result page and the landing (the form hands the
    labels to the landing with the warnings). History, the activity log, explain and *Each* rows show the text alone.
15. **Approval.** An `approval.request` step carries the proposal's warnings (every proposed step's, in step order), so
    its audit record says the request was made despite them; the commands an approval runs are decided again and store
    their own (section 3).
16. **Migration 13**, nullable column, no rewrite; if another branch merges a migration 13 first, this one takes the
    next number.
17. **MCP instructions** gain one sentence (texts); the tool result is unchanged (it already carries `warnings`).

## 1. The warning contract

Unchanged (decision 1). On the wire (`CommandResult.warnings`, `StepOutcome.warnings`) a warning is:

```json
{ "code": "customer.duplicate-vat-number", "message": "Customer C-0001 already has this VAT number.",
  "field": "vatNumber", "rule": "unique-vat-number", "args": { "number": "C-0001", "customerId": "…" },
  "suggestion": null }
```

New members (all generated from the C# records, design rule 5):

| Where | Member | Notes |
| --- | --- | --- |
| `AuditRecord` (Kernel.Abstractions) | `Warnings` (`IReadOnlyList<TypedError>`, init, default empty) | the step's warnings as decided at commit |
| `ActivityQuery` | `HasWarnings` (`bool?`) | residual filter (decision 7) |
| `ActivityRow` (`activity.list`) | `Warnings` (`IReadOnlyList<TypedError>`, `[Warnings]`), `HasWarnings` (`[Filter]`, options) | CW35 |
| `RecordChange` / `RecordChangeOutcome` | `Warnings` | from the change's command's audit record; empty for data given without a command |
| `CommandTrace` / `CommandTraceOutcome` | `Warnings` | from the posting command's audit record |
| `PersonalDataErrorCodes` | `InWarning` = `personal-data.in-warning` | orchestrator decision 1 |
| `WarningsAttribute` (Kernel.Abstractions, read surface) | — | marks a row member that lists warnings (CW35) |

Doc comments corrected: `Decision.Warnings` ("a warning never refuses" → except the personal-data guard; stored with
the commit), `StepResult.Warnings` ("not stored, so a duplicate's stored result may have none" → a duplicate returns
the stored warnings) and `ExecutionResult.Duplicate` (read sets are not persisted; warnings are).

## 2. Kernel: warnings stored with the commit

Both kernels: `AuditTrail.Build` copies each step's `Warnings` onto its audit record. The PostgreSQL kernel writes
them to `audit_record.warnings` in the same batch as the other audit columns; `LoadStepsAsync` reads
`audit_record.warnings` for the loaded command ids and **throws** `InvalidOperationException` when a loaded command has
no audit record (every committed step has one). The in-memory kernel keeps them on its `AuditRecord`s and returns its
stored steps, whose warnings equal the audit record's. Every path that returns a stored result uses them: a plan
retried, a command id retried alone, a legacy id, a concurrent loser (`WriteAsync` false → `StoredAsync`;
`RefusedAsync` → `StoredAsync`), and a simulation of a committed plan (a simulated duplicate).

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW1 | A1 | Execute W1 | Committed; the step's `Warnings` = [`warnfx.large-deposit` (field `amount`, rule `large-amount`, `amount` 1500, no `receipt`)]; its audit record has exactly that list (code, message, field, rule, args, suggestion equal) |
| CW2 | A1 | Execute N | Committed; no warnings; the audit record's `Warnings` is empty (PostgreSQL: `'[]'`, not NULL) |
| CW3 | CW1 | Execute W1 again (same command id and payload) | `Duplicate` true, `Committed` true; the step's `Warnings` and `ExecutionResult.Warnings` equal CW1's; nothing new written (no event, audit record or number) |
| CW4 | W2 committed (receipt R-1) | Retry W2; then simulate W2's payload under a new command id | The retry returns both warnings in order, the first with `receipt` R-1; the simulation's first names R-2 (the next preview): a retry returns what was stored, never a new decision |
| CW5 | A1 | Execute the plan [W1, N, W2] (plan id P1) | Steps' warnings: [large-deposit], [], [large-deposit, very-large]; `ExecutionResult.Warnings` = the three in step order; three audit records with those lists |
| CW6 | CW5 | Retry plan P1 | The same three steps with the same warnings, in order |
| CW7 | CW5 | Execute W2's command alone: a one-command plan whose plan id is W2's command id, same payload | `Duplicate`; exactly one step, W2's, with its two warnings; neither W1's nor N's step |
| CW8 | A1 | Execute deposit 2 000 with `followUp` 1 500; retry it | Two steps (the deposit, the reactor's follow-up), each with its own large-deposit warning; two audit records with them; the retry returns both steps with the same warnings (services J51) |
| CW9 | CW5 | Simulate P1's body (same plan id) | `Duplicate` true, `Committed` false, mode simulate; the stored steps with their stored warnings |
| CW10 | A1 | Deposit 5 000 to unknown account A9 | Refused `warnfx.account-not-found`; the step has no warnings; no audit record; nothing stored |
| CW11 | A1 | Simulate W1, then execute it | The simulation's warnings equal the execution's equal the stored ones (design rule 3) |
| CW12 | An agent context without a reason | Simulate W1; execute it | The simulation carries `kernel.reason-required` first, then large-deposit (unchanged, PV20); the execution is refused `kernel.reason-required`; nothing stored (a simulation's warnings are never stored) |
| CW13 | A database where W1 was committed under a legacy plan id (kernel-ids-audit K9, the id it had before ids named the tenant) and warned | Execute W1's plan again with `LegacyId` = that id | `Duplicate`; the stored step comes back with its stored large-deposit warning (read from its audit record like any stored step) |
| CW14 | `PdModule`; a fixture command that saves person P and warns with arg `name` = "Mari Maasikas" | Simulate and execute it | Both refused `personal-data.in-warning` (rule `no-personal-data-in-warnings`); nothing written |
| CW15 | As CW14, the warning's `message` "Saved Mari Maasikas." and no args | Execute | Refused `personal-data.in-warning` (the message is checked too) |
| CW16 | As CW14, the warning's args `amount` "1500" and `partyId` P's id, `message` "A large amount 1500." | Execute | Committed with the warning: P's postal code "1500" and phone "+372 5555 1500" have no letter and are not compared |
| CW17 | CW16 committed; P erased during retention | Read the audit record; retry the command | The stored warning is unchanged (it holds no personal data) and the retry returns it |
| CW18 | A1, W1 and N committed | Replay the in-memory kernel; on PostgreSQL rebuild projections | Identical state; no event and no projection row holds a warning; the audit records keep theirs |
| CW19 | A PostgreSQL database where the owner role removed a committed command's `audit_record` row (test setup, trigger disabled) | Retry that command | `InvalidOperationException`: a committed step without an audit record is corruption, not "no warnings" |

### 2a. Concurrency (PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW23 | A1 | Two connections execute W1 with the same command id at once (a barrier before phase 2) | One commits (`Duplicate` false); the other's claim finds the id taken (`WriteAsync` false) and it returns `StoredAsync`'s result: `Duplicate` true with the winner's stored warning; one audit record |
| CW24 | No account A2 | Two connections execute `warnfx.open-account` A2 with `opening` 2 000 and the same command id; the second decides on a snapshot after the first committed | The second's decision is refused `warnfx.account-exists` by the first's own effect; `RefusedAsync` finds the stored result and returns it: `Duplicate` true with the winner's large-deposit warning, no refusal |
| CW25 | A1 | W2 and another receipt deposit W2′ (12 500, its own id) executed at once, so one conflicts on series `WR` and is decided again in phase 2 | Each commits with the receipt it actually drew (R-1 and R-2 in commit order); each one's large-deposit warning names its own drawn number in its result, its audit record and on retry; never the number the other drew |
| CW26 | CW25 | Retry both | Each returns its own stored warnings |

## 3. Approval and waiting

`PlanPolicy` copies the proposal steps' warnings (in step order) onto the `approval.request` step it commits (decision
15). The result shown while waiting is the proposal (`ResultSteps`), with its warnings, as today.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW27 | A policy that requires approval of `warnfx.deposit` above 1 000 | Execute W1 | Not committed, waiting; the result's step is W1 (the proposal) with the large-deposit warning; the committed `approval.request` step's audit record stores [large-deposit] |
| CW28 | CW27, pending | Retry W1 (same plan id) | Waiting again; the proposal is **decided fresh** (as today, `PlanPolicy.Retried`), not read from storage: its warnings are those of the current state (here the same) |
| CW29 | CW27; a person approves | `approval.approve` | The approver's result: the approve step (no warnings) and W1 decided again at approval, with its large-deposit warning; W1's audit record stores it |
| CW30 | CW29 | The requester retries W1's command id | `Duplicate`; W1's stored warning, from its audit record |

## 4. PostgreSQL schema

Migration 13 (`KernelSchema.CurrentVersion` 13; decision 16):

```sql
-- 13: the warnings a committed command was accepted with (docs/specs/command-warnings.md, #324): a JSON array of
-- TypedError, [] when none; NULL for an audit record written before this migration (read as none).
ALTER TABLE audit_record ADD COLUMN IF NOT EXISTS warnings jsonb;
```

Nullable, no default: no rewrite, the lock is brief; `audit_record` stays append-only. The `KernelSchema` summary lists
the column. Warnings are serialized with `KernelJson.Options` (camelCase, `args` an object of strings, `suggestion`
null when absent). The in-memory equivalent is `AuditRecord.Warnings`. The activity residual for `hasWarnings` is
`coalesce(jsonb_array_length(a.warnings), 0) > 0` (true) or `= 0` (false), so a NULL row counts as without warnings.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW31 | A database at schema 12 (`MigrateToAsync(…, 12)`) with W1 and N committed | Migrate to 13; retry W1; read its audit record; `activity.list?hasWarnings=false` | The column is added, other columns untouched; the retry is a duplicate **without** warnings (NULL reads as none); `Warnings` empty; both W1 and N are listed under `hasWarnings=false` |
| CW32 | Schema 13 | Execute W2 and N; `SELECT warnings FROM audit_record` | W2's row: a JSON array of the two warnings in order; N's: `[]` |
| CW33 | Schema 13 | `UPDATE audit_record SET warnings = '[]'` | SQLSTATE 23001 (append-only) |

## 5. Parties: the duplicate warning kept

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW40 | C | Execute D (both kernels) | Saved C-0002 with `customer.duplicate-vat-number` (`vatNumber`, `unique-vat-number`, `number` C-0001, `customerId` C's id); its audit record stores it |
| CW41 | CW40 | Retry D | `Duplicate`; the same warning, equal on both kernels |
| CW42 | CW40, then C's VAT number changed to EE100000002 | Retry D | Still the warning naming C-0001: stored as decided, though deciding D now would not warn |
| CW43 | CW40 | Simulate D's payload under a new customer id and command id | Two warnings, C-0001 and C-0002 (D is in the index now): a new decision sees the current state |
| CW44 | CW40 | `GET /queries/activity.list?hasWarnings=true` as a person and as an agent | One row, D's create, `hasWarnings` true, `warnings` [the warning]; the same for both readers (decision 6); `hasWarnings=false` lists C's create, not D's |
| CW45 | CW44 | Page `hasWarnings=true` with limit 1 and use its cursor without the filter; page with no filter using a cursor made by the kernel before this change (fixture cursor text) | 400 `query.invalid-paging` (another filter); the old unfiltered cursor continues (decision 7) |
| CW46 | CW40 | `GET /history/customer/{D's id}` | One change (0 → 1) with `warnings` [the warning] |
| CW47 | CW40, then SI-1 to D posted (no warnings) | Explain SI-1's receivable line | The trace's `warnings` is empty; the warning stays on D's history |
| CW48 | Company in EUR, the rate table USD 1.0832 on 5 Nov; `payment.record-received` from C of 100.00 USD with `bankAmount` 80.00 (implied rate 1.25) | Execute; explain its bank line | Committed with `payment.bank-rate-deviates` (field `bankAmount`, rule `bank-amount-near-rate`, `rate` 1.25, `tableRate` 1.0832); the trace's `warnings` = [that warning] |

## 6. Host and MCP

The gateway returns the kernel's result as today; a duplicate now carries the stored warnings. History, explain and
`activity.list` map the new members. The MCP server instructions gain the sentence in *New texts*.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW50 | C (host test, PostgreSQL) | `POST /commands/customer.create` with D; the same request again | Both 200; the second `duplicate` true; `warnings` (top level and `steps[0].warnings`) equal in both |
| CW51 | C | `POST /commands/customer.create/simulate` with D | 200, `committed` false, the same `warnings` as CW50's execution |
| CW52 | C, an agent token | MCP `tools/call` `customer.create` with D and a reason; the same call again | `structuredContent.warnings` and the text content carry the warning both times; the second `duplicate` true; the one audit record has the warning and actor kind agent |
| CW53 | CW52 | `GET /queries/activity.list` as a person | D's row: actor kind agent, `hasWarnings` true, `warnings` [the warning], the agent's reason |
| CW54 | — | MCP `initialize` | The server instructions end with the warnings sentence |
| CW55 | `POST /plans` with [W1, N] (fixture host) | The same body again | Both responses have the same per-step warnings; the second `duplicate` true |
| CW35 | — | `GET /contracts`; `contracts/openapi.json` | Exactly the JSON below; the generated `web/src/api/generated` files are up to date |

**CW35, UI metadata of `activity.list`** — two columns appended after `sources`, in this order, and `hasWarnings`
appended to `filters` after `hasReason`. `[Warnings]` on a list of `TypedError` makes `ReadMetadata` emit type `lines`
with the hint and **no `fields`** (the web knows the error shape); the generator reports a problem for `[Warnings]` on
any other type:

```json
{ "name": "warnings", "type": "lines", "required": true, "label": { "en": "Warnings", "et": "Hoiatused" },
  "hints": { "warnings": true } }
{ "name": "hasWarnings", "type": "enum", "required": true, "label": { "en": "Has warnings", "et": "Hoiatustega" },
  "options": [ { "value": "true", "label": { "en": "Yes", "et": "Jah" } },
               { "value": "false", "label": { "en": "No", "et": "Ei" } } ] }
```

The view `activity.list` goes to version 2: `{ "field": "warnings" }` after `{ "field": "sources" }` in `columns`,
`{ "field": "hasWarnings" }` after `{ "field": "hasReason" }` in `filters`. Query rows carry `warnings` as an array of
the error objects (query rows have no JSON Schema; the column metadata is the contract).

**CW35, JSON Schema** — `RecordChangeOutcome.warnings` (in `HistoryResponse.changes[]`) and
`CommandTraceOutcome.warnings` (in `ExplanationResponse.entries[].command`) are generated as a reference to the
existing `TypedError` component, not an inline copy, and are `required`:

```json
"warnings": { "title": "Warnings", "type": "array", "items": { "$ref": "#/components/schemas/TypedError" },
              "x-labels": { "en": "Warnings" } }
```

`CommandResult.warnings` and `StepOutcome.warnings` keep their generated form (unchanged).

## 7. The VAT annex warning names no party (amends `issued-numbers-and-annex-warnings.md`)

`TaxReturnModel.AnnexWarnings` builds `vat.annex-identifier-missing` with args `annex`, **`partyKind`** (`customer` or
`vendor`), **`partyId`** (the party of the partner's latest document, document date then number — the party whose name
the warning carried before), **`partyNumber`** (that party record's number, left out when it has none), `amount`,
`threshold`, `documents`, `confirmKey`; no `party`. Reading the number is a recorded read of the party record (only of
warned partners), in the period read and the filing alike. `vat.annex-identifier-unconfirmed` carries `annex`,
`partyKind`, `partyId`, `partyNumber` and `confirmKey` of the first warning with its key. The English `message`
follows the new text ("A party (C-0006) reaches …"). The VAT period read (`PeriodAsync`) adds, per annex warning in
the same order, `preview.warningParties` `[{ confirmKey, partyKind, partyId, name }]` with the party's **current** name
read now (the reader may read it; nothing stores it), and the VAT period page shows that name in bold before each annex
warning's text.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW56 | The issued-numbers test data with F's November; F's number C-0006 | Read KMD November | `preview.warnings` = [`vat.annex-identifier-missing` (`annex` INF-A, `partyKind` customer, `partyId` F's id, `partyNumber` C-0006, `amount` 7378.00, `threshold` 1000.00, `documents` "SI-7, SI-8", `confirmKey` `INF-A:p:customer:{F's id}`)], no `party` arg, a `message` without "Foxtrot"; `preview.warningParties` = [{ that key, customer, F's id, "Foxtrot Net OÜ" }] |
| CW57 | CW56 | `vat.file-return` with `confirmedWarnings` [the key]; read its audit record | Committed; the stored warning is CW56's, without the name |
| CW58 | CW56 in the web (en, et) | Open `/vat-returns/KMD/2026-11-01` | **Foxtrot Net OÜ** then *A party (C-0006) reaches the INF-A threshold with 7,378.00, but has no registration number the annex can list, so its documents SI-7, SI-8 are left out.* / **Foxtrot Net OÜ** then *Osapool (C-0006) ületab lisa INF-A piirmäära (7 378,00), kuid tal pole registrikoodi, mida lisas näidata, seega jäävad tema dokumendid SI-7, SI-8 lisast välja.* |

## 8. Warnings name no person: the rule and its test

`NewDay.Kernel.Testing` gains `ShippedWarnings`: a table of every warning code the shipped modules emit, with each
arg's kind. Kinds and their forms: **id** (a GUID), **number** (a document, party or series number: no white space),
**numbers** (numbers joined by ", "), **code** (no white space), **amount** (invariant decimal), **date**
(yyyy-MM-dd), **dates** (dates joined by ", "), **enum** (one of the listed values), **principal** (a principal id: no
white space). A name with a space ("Acme OÜ") fits no kind.

| Code | Args (kind) |
| --- | --- |
| `customer.duplicate-registration-number`, `customer.duplicate-vat-number` | `number` (number), `customerId` (id) |
| `vendor.duplicate-registration-number`, `vendor.duplicate-vat-number` | `number` (number), `vendorId` (id) |
| `payment.bank-rate-deviates` | `rate` (amount), `tableRate` (amount) |
| `count.approver-is-counter` | `person` (principal) |
| `vat.annex-identifier-missing` | `annex` (code), `partyKind` (enum customer, vendor), `partyId` (id), `partyNumber` (number), `amount` (amount), `threshold` (amount), `documents` (numbers), `confirmKey` (code) |
| `vat.bank-posting-without-vendor-document` | `annex` (code), `documentNo` (number) |
| `vat.first-period-hides-periods` | `returnCode` (code), `periods` (dates) |
| `vat.before-first-period` (erratum 27) | `returnCode` (code), `documentNo` (number), `taxDate` (date), `firstPeriod` (date), `reverses` (number) |
| `contract.period-not-billed` (contracts §9, #304) | `contract` (code), `periodStart` (date), `error` (code) |
| `company.sent-e-invoices-keep-country` (parties section 9, #1017) | `previousCountry` (code) |
| `company.unarchive-depends-on-policy` (company-archive, #994) | `policyRule` (code) |
| `cost.late-cost-first` (manufacturing, *Forwarding is paged*, #943) | `item` (code), `location` (code), `version` (number) |
| `kernel.reason-required` (simulation only) | its args as the refusal's |

(The implementer confirms the vendor id arg's name from `PartyFieldCodes.IdArg` of the vendor codes.) Checks:

- `KernelProperties.Check` fails when a step carries a warning whose code is not in `ShippedWarnings` (or a fixture's
  own table passed to it), whose args are not the table's (an arg may be left out), or whose arg value does not have
  its kind's form. It also fails when a warning code has no `[Text]` in every catalogue language (as for next steps of
  refusals, N1–N7).
- A contract test (`tests/NewDay.Contracts.Tests/ShippedWarningsTests.cs`) produces each listed code through its
  module's existing scenario and asserts its args by kind, and asserts by a source scan that every `src/` file calling
  `AndWarn(` builds only codes listed in the table: a new warning without a row fails the tests.
- The rule is written into ADR 0023 item 1, ADR 0024 item 5 and `slice-4/personal-data.md` decision 3; the guard of
  orchestrator decision 1 is the runtime backstop.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW59 | A fixture module that warns `customer.duplicate-vat-number` with an extra arg `name` "Acme OÜ" | `KernelProperties.Check` over it | Fails, naming the code and the arg |
| CW60 | A fixture warning `warnfx.unlisted` not in the fixture's table | The same | Fails: code not listed |
| CW61 | A fixture warning `customer.duplicate-vat-number` whose `number` is "Acme OÜ" | The same | Fails: `number` does not have the number form |

## 9. Web

`CommandResult` gains `warnings: TypedError[]` (the body's `warnings`, else every step's in order); `PlanStepOutcome`
gains `command` (the step's contract name) and `warnings`; `PlanOutcome` gains `warnings`. A shared `WarningList`
(`widgets/`, next to `ErrorDisplay`) renders warnings: a heading (*Warnings* / *Hoiatused* unless given), then per
warning a tag *Warning* / *Hoiatus* (not by colour alone), the field label and ": " when decision 14 applies, the
localized text, and on the next line the next step when the catalogue has one (decision 13); class
`notice notice-warning` inside a `role="status"` region (mounted empty and filled after mount, as the landing notice,
so screen readers announce it). It never takes the focus and never blocks. In the scenarios *…* are the exact rendered
strings.

### The form

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW70 | The *Record received payment* form (`payment.record-received`, view `payment.receive`, preview `journal-lines`); a simulate double returning the payment with `payment.bank-rate-deviates` (field `bankAmount`, `rate` 1.25, `tableRate` 1.0832) | Leave a field | The preview lists *Warnings*, *Warning* and *Amount in account currency: The amount in the account currency implies a rate of 1.25, more than 10% away from the rate 1.0832 valid on the posting date; check the amount.* above the number and the journal lines; no next step (the code has none); *Record received payment* stays enabled |
| CW71 | CW70 in Estonian | The same | *Hoiatused*, *Hoiatus*, *Summa konto valuutas: Summa konto valuutas annab kursiks 1.25, mis erineb kande kuupäeval kehtivast kursist 1.0832 rohkem kui 10%; kontrolli summat.* (the template gives the args no kind, so they show as sent) |
| CW72 | CW70, then a simulation without warnings | Change a field | The warning list is gone |
| CW73 | A simulation refused `payment.amount-invalid` (field `amount`) whose double also carries CW70's warning on the step | Leave a field | *Would be refused* and the error only; no warning list (decision 12) |
| CW74 | A simulate double with a warning of code `fixture.unknown` (no catalogue text), `message` "Something to check.", no field | Leave a field (en, then et) | *Something to check.* in both languages, no next step (decision 13) |
| CW75 | The customer form (`customer.create`, no preview), the mock | Fill in VAT number EE100293847 | No simulation is sent while editing (decision 9) |
| CW76 | CW75 | *Save*; the mock commits with `customer.duplicate-vat-number` (`number` cust-1) | Lands on the new customer (U50): the notice *Saved*, under it *Warnings*, *Warning*, *VAT number: Another customer (cust-1) already has this VAT number.* and *Check that this is not the same customer.*; the heading has the focus |
| CW77 | CW76 in Estonian | The same | *Salvestatud*; *Hoiatused*; *Hoiatus*; *KMKR number: Selle KMKR numbriga klient on juba olemas: cust-1.*; *Kontrolli, et see pole sama klient.* |
| CW78 | CW76 | Reload the record page, or Back then Forward | Neither the notice nor the warnings show again (taken once from the history entry) |
| CW79 | `CommittedResult` given a committed `payment.record-received` result with CW70's warning and no event on a record stream (every shipped command that warns lands on a record today; this pins the fallback) | Render | *Committed*, the number, then CW70's English warning list with the field label |
| CW80 | A result double of a two-step plan: `customer.create` with `customer.duplicate-vat-number` (`number` C-0001), then a follow-up `customer.update` with `customer.duplicate-registration-number` (`number` C-0001) (no shipped command has a warning follow-up today) | *Save* | Both warnings in step order, each once: *VAT number: Another customer (C-0001) already has this VAT number.*, then *Registration number: Another customer (C-0001) already has this registration number.*, each with *Check that this is not the same customer.* |
| CW81 | *Save* failed after the server committed (a lost answer); *Save* again with the same command id | The server answers the duplicate with the stored warning | The landing shows CW76's warning |
| CW82 | A commit without warnings | *Save* | No warning list anywhere |

### Plans (*Each*)

The one shipped *Each* action (`standard-cost.activate`, *Activate all*) warns about nothing, so these drive
`EachAction` with a test-built action *Record all* (`each` over a list of bank entries, command
`payment.record-received`) and plan doubles that return the real warning `payment.bank-rate-deviates` (`rate` 1.25,
`tableRate` 1.0832).

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW85 | Three rows E-1, E-2, E-3; `simulatePlan` returns step 2 with the warning | *Simulate* | Above the table *1 warning — check it before you execute.*; row E-2's outcome cell shows its journal text, then *Warning* and *The amount in the account currency implies a rate of 1.25, more than 10% away from the rate 1.0832 valid on the posting date; check the amount.* (no field label); *Execute* enabled |
| CW86 | CW85 in Estonian | The same | *1 hoiatus — vaata see enne käivitamist üle.*; *Hoiatus* and *Summa konto valuutas annab kursiks 1.25, mis erineb kande kuupäeval kehtivast kursist 1.0832 rohkem kui 10%; kontrolli summat.* |
| CW87 | CW85 with the warning on steps 1 and 3 too | *Simulate* | *3 warnings — check them before you execute.* / *3 hoiatust — vaata need enne käivitamist üle.* |
| CW88 | CW85 | *Execute*; `executePlan` commits with the same warning | *Done: 3 committed.*, then *With warnings:* and *E-2: The amount in the account currency implies a rate of 1.25, more than 10% away from the rate 1.0832 valid on the posting date; check the amount.* (et: *Hoiatustega:*, *E-2: Summa konto valuutas …*) |
| CW89 | A simulated result whose follow-up step (command id not in the plan, `command` `payment.record-received`) has the warning | *Simulate* | After the table: *Record received payment: The amount in the account currency implies …* / *Registreeri laekumine: Summa konto valuutas annab …* (the command's label from the adapted step's `command`) |
| CW90 | `executePlan` returns waiting (policy) with the proposal's step 2 warning | *Execute* | *Waiting for approval: the plan of 3 steps runs once a person approves it.*, then *With warnings:* and the E-2 line (decision 11) |
| CW91 | A refused plan whose earlier step had the warning | *Simulate* | Only the refusal (`each.refused`), no warnings (decision 12) |
| CW92 | `adaptPlanResult` of a body with `command` and `warnings` on the steps and at the top | Adapt | Each step's `command` and `warnings`; `PlanOutcome.warnings` = the top-level list, else every step's in order |

### History, activity log and explain

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW93 | A customer's history: the create with `customer.duplicate-vat-number` (`number` cust-1), an update without | Open History (en, et) | A column *Warnings* / *Hoiatused*; the create's cell *Another customer (cust-1) already has this VAT number.* / *Selle KMKR numbriga klient on juba olemas: cust-1.*; the update's cell empty |
| CW94 | A history without warnings | Open it | No *Warnings* column |
| CW95 | The real `activity.list` metadata (CW35), Estonian, a row with `customer.duplicate-vat-number` (`number` C-0001) | Render the log | A column *Hoiatused* whose cell is *Selle KMKR numbriga klient on juba olemas: C-0001.*; the filter *Hoiatustega* with *Jah* / *Ei* |
| CW96 | An explain entry whose trace has CW48's warning | Open explain on the line (en) | Under the command's reason, *Warnings* and *The amount in the account currency implies a rate of 1.25, …; check the amount.* |
| CW97 | `adaptResult` of an execute body (plan shape) with step warnings, and of a duplicate | Adapt | `warnings` = every step's in order; on the duplicate the same |
| CW98 | `adaptHistory` / `adaptExplanation` of bodies with and without `warnings` | Adapt | `warnings` arrays; absent means empty |

### Mock e2e (`web/e2e/command-warnings.spec.ts`)

The mock records a change's warnings in its history and returns them on a duplicate command id.

| # | Given | When | Then |
| --- | --- | --- | --- |
| CW99 | The mock, English | Create a customer with VAT number EE100293847 | CW76's landing and texts |
| CW100 | The mock, Estonian | Create a customer with registration number 10293847 | *Salvestatud*; *Hoiatused*; *Hoiatus*; *Registrikood: Selle registrikoodiga klient on juba olemas: cust-1.*; *Kontrolli, et see pole sama klient.* |
| CW101 | CW99 | Open the new customer's History | The creating change shows *Another customer (cust-1) already has this VAT number.* |
| CW102 | The mock | Create a customer with unused numbers | *Saved*, no warnings |

## Invariants (property-tested)

- **Stored warnings are the decided warnings** (CW1–CW9, CW23–CW26, CW40–CW42): for random plans of the fixture
  (amounts around the thresholds, receipts or not, follow-ups, refused steps), run **sequentially and concurrently with
  retries** on both kernels (concurrency on PostgreSQL), every committed step's audit record holds exactly the warnings
  its execute result returned, in order; a `receipt` arg always equals the number the step drew; a simulation just
  before (nothing in between) returned the same; a retry of the plan, of any committed command id, a simulated
  duplicate and a retry after restarting the PostgreSQL kernel return them equal; a concurrent loser returns the
  winner's; refused plans store nothing; the two kernels give identical results, audit records and `activity.list`
  pages (PV78 extended with `hasWarnings`).
- **Warnings never change what is saved** except the personal-data guard (ADR 0023 item 2, amended).
- **Replay gives the same state** whatever warnings were stored (CW18).
- **Every warning is listed, by kind, with its texts** (section 8): every module property run checks it.
- **No personal data in a warning** (CW14–CW16): for random persons (names, postal codes, phones) and fixture warnings
  that do or do not repeat a sealed text, a step commits exactly when no warning contains a sealed text that has a
  letter, in simulate and execute alike.

## New texts (en / et)

| Code / label | en | et |
| --- | --- | --- |
| `personal-data.in-warning` | A warning would contain personal data. | Hoiatus sisaldaks isikuandmeid. |
| `vat.annex-identifier-missing` (replaces) | A party[ ({partyNumber})] reaches the {annex} threshold with {amount:amount}, but has no registration number the annex can list, so its documents {documents} are left out. | Osapool[ ({partyNumber})] ületab lisa {annex} piirmäära ({amount:amount}), kuid tal pole registrikoodi, mida lisas näidata, seega jäävad tema dokumendid {documents} lisast välja. |
| `vat.annex-identifier-unconfirmed` (replaces) | The return leaves a party[ ({partyNumber})] out of {annex}; confirm it or correct the party's documents first. | Deklaratsioon jätab osapoole[ ({partyNumber})] lisast {annex} välja; kinnita see või paranda enne osapoole dokumendid. |
| `warnings.title` (web) | Warnings | Hoiatused |
| `warnings.tag` (web) | Warning | Hoiatus |
| `each.warningsOne` (web) | 1 warning — check it before you execute. | 1 hoiatus — vaata see enne käivitamist üle. |
| `each.warningsMany` (web) | {count} warnings — check them before you execute. | {count} hoiatust — vaata need enne käivitamist üle. |
| `each.doneWarnings` (web) | With warnings: | Hoiatustega: |
| `history.warnings` (web) | Warnings | Hoiatused |
| `explain.warnings` (web) | Warnings | Hoiatused |
| `ActivityRow.Warnings` | Warnings | Hoiatused |
| `ActivityRow.HasWarnings` | Has warnings (Yes / No) | Hoiatustega (Jah / Ei) |
| MCP instructions (en only) | A result may carry warnings: the command was accepted (or would be); tell the person each warning's text with the outcome. | — |

One and many are two keys, as the web's other count messages (`home.figures.items.overdueOne` / `…Many`). The other
warnings' texts are the catalogue's, already in both languages; the fixture's are in *Test data*.

## Tests that change

- `tests/NewDay.Kernel.Tests/DecisionWarningTests.cs`: uses `WarningFixture` from `NewDay.Kernel.Testing` (codes
  `warnfx.*` instead of `toywarn.*`); any assertion that a duplicate has no warnings now expects the stored ones.
- `tests/NewDay.Modules.Sales.Tests/PartyDetailsPostgresTests.cs` and the vendor equivalents: a duplicate of a warned
  save expects the warning.
- `tests/NewDay.Kernel.Postgres.Tests`: expected `AuditRecord`s gain `Warnings` (`[]` where nothing warns);
  `KernelSchema.CurrentVersion` 13 and `audit_record`'s columns; PV78's property gains `hasWarnings`.
- `tests/NewDay.Modules.TaxReturns.Tests/IssuedNumbers/*` (IN30, IN31, IN37, IN46, IN46a, IN47,
  `AnnexWarningPropertyTests`): `party` → `partyKind`, `partyId`, `partyNumber`; the period read's `warningParties`.
- Contract snapshots (`contracts/ui-metadata.json`, `contracts/openapi.json`, `tests/NewDay.Contracts.Tests`) and the
  generated web contracts: `activity.list` columns and view version 2, `warnings` on history and explain.
- Web: `api/adapt` tests gain `warnings: []` (and `command` on plan steps); `EachAction`, `FormRenderer`
  (`CommittedResult`, preview), the landing, `HistoryTable`, `ExplainPanel` and the activity log's PV79 test; the VAT
  period page's IN52/IN54 tests; the MCP instructions test if it pins the text.

## Not covered

- **Field-level marks.** Warnings are listed, not shown next to their input.
- **Bespoke pages** (bank statement upload, system modules' pack updates, others calling `execute` directly) get
  `warnings` in their `CommandResult` but do not show them yet; the VAT period page keeps its own annex warnings.
- **New warnings.** No handler gains or loses a warning; contributors still cannot add warnings.
- **Soft close blockers** (`period.closed` keeps its own warnings in the event) are unrelated and unchanged.
- **Backfill** of commits before migration 13.
- **Links in warnings** (opening the customer a warning names) need a record-reference placeholder kind; later.
- **Notifications** (home queue, daily digest).
- **Declared module routes** (`generated-module-routes.md`) are reads and have no warnings.

## System documentation to update (with the implementation)

`docs/system/components/Kernel.md` (audit record warnings, migration 13, retries, the guard), `Kernel.Abstractions.md`
(`AuditRecord.Warnings`, `[Warnings]`, `ActivityQuery.HasWarnings`), `Kernel.Testing.md` (`WarningFixture`,
`ShippedWarnings`, the property checks), `Contracts.md` (history, explain, `activity.list`, MCP instructions), `Web.md`
(`WarningList`, where warnings show) and `Modules.TaxReturns.md` (the annex warning's args, `warningParties`).

## Amends (changed in the same commit)

- **ADR 0023:** item 1 gains the rule that a warning names parties and people by kind, id and number only (no name, no
  free text), listed in `ShippedWarnings`; item 2: a warning never refuses *except* through the personal-data guard
  (`personal-data.in-warning`); item 5 ("Not stored") is superseded: stored on the audit record, returned by a retry,
  migration 13.
- **ADR 0024** item 5: stored warnings join "no personal plaintext anywhere else", with the guard.
- **`slice-4/personal-data.md`** decision 3: the same, next to ledger texts.
- **`slice-4/parties.md`** decision 4: warnings are stored and returned by a retry.
- **`provenance-and-activity-log.md`** section 5: row members `warnings`, `hasWarnings`; the screen's column and filter.
- **`issued-numbers-and-annex-warnings.md`** decisions 9, 10 and 12, IN30, IN31, IN37, IN46, IN52, IN54 and the
  texts: `partyKind`, `partyId`, `partyNumber` instead of `party`; the page shows the name from `warningParties`.
- **`ui-polish.md`** U50a: the landing notice carries the warnings.
- **`operations-web.md`** OW58a: *Each* shows warnings.

## Errata (test author, 4 Dec 2026)

Readings the tests (PR for #324, tests first) take where the spec is ambiguous or does not match the public surface.
Each follows the spec's intent; the implementation follows the tests unless a ruling changes them.

1. **The fixture's public names** (section *Test data* names the module and the error class only). The tests use, in
   `NewDay.Kernel.Testing`: `WarningFixtureModule` (name `warnfx`); `WarningFixture.Series` (`"WR"`),
   `WarningFixture.DefineSeries()` (the command defining `WR` with prefix `R-`), `WarningFixture.Account(accountNo)`
   (stream `warn-account/{accountNo}`) and `WarningFixture.Warnings` (the fixture's own table); `WarningFixtureErrors`
   (`LargeDeposit`, `VeryLarge`, `AccountNotFound`, `AccountExists`); the commands `WarnOpenAccount(CommandId,
   AccountNo, Opening = 0)` and `WarnDeposit(CommandId, AccountNo, Amount, Receipt = false, FollowUp = null)`.
2. **The `ShippedWarnings` API** (section 8 names the class and its checks only): `WarningArgKind` (`Id`, `Number`,
   `Numbers`, `Code`, `Amount`, `Date`, `Dates`, `Enum`, `Principal`), `WarningArg(Name, Kind, Values = null)`,
   `WarningRule(Code, Args)`, `ShippedWarnings.All` and `ShippedWarnings.Violation(TypedError, IReadOnlyList<WarningRule>)`
   (null when the warning is listed with args of their kinds, else the problem naming the code and the arg);
   `KernelProperties.Check` gains an optional `warnings` table (default `ShippedWarnings.All`).
3. **"Produces each listed code through its module's existing scenario"** lives next to that scenario, in the
   module's own test project (Sales, Purchasing, Payments, Inventory, TaxReturns; `kernel.reason-required` in CW12),
   asserting `ShippedWarnings.Violation(...) == null`: the contract test project cannot reach those scenarios' givens.
   `ShippedWarningsTests` keeps the table, the texts and the source scan.
4. **The source scan** proves that every `src/` file calling `AndWarn(` names a listed code (as a literal or by the
   name of a constant holding one) and that every inline `AndWarn(new TypedError(code, …))` resolves to a listed code.
   It cannot tell a file's warning codes from its refusal codes when the code is built elsewhere; the runtime check
   (`KernelProperties.Check` in every module property run) is the main guard.
5. **CW31** needs commits made before migration 13, but a kernel only writes at the current schema: the test commits
   W1 and N at 13, then as the owner drops `audit_record.warnings` and the version row 13 (the database as it was at
   12), and migrates to 13 again.
6. **CW24** asserts the outcome (the loser is a duplicate carrying the winner's large-deposit warning, no refusal, one
   audit record), whichever path (`RefusedAsync` or the claim) the kernel takes to it.
7. **CW45's "cursor made by the kernel before this change"** is pinned as text, generated at `e009514` with
   `ActivityLog.Cursor(company, ActivityQuery.All, 00000000-0000-4000-8000-000000032445)` for the test companies
   (`…00c1` in the kernel tests, the dev tenant's demo company on the host), and the activity row with that command id
   is created by the test.
8. **CW48's rates** are quoted as the kernel quotes them, in account currency per unit of the foreign currency (FX14:
   937.80 EUR for 1116.43 USD is 0.84 against 0.95): with USD 1.0832 on 5 Nov, 100.00 USD credited as **125.00** EUR
   implies 1.25 (15 % off). `bankAmount` 80.00 would imply 0.80.
9. **CW47** on the host explains the invoice by its document (`{ kind: document }`); every entry's trace is the
   posting command's, so the receivable line's trace is among them.
10. **CW55** runs in `NewDay.Contracts.Tests` on an in-process host with `WarningFixtureModule`, an in-memory kernel and
    the development caller (the identity host's scope catalogue knows no `warnfx` command). The body carries a
    `planId`, so the second POST is the same plan.
11. **CW56's message**: the server's English `message` is asserted to start "A party (C-0006) reaches the INF-A
    threshold" and to hold no name; how it writes the amount is the catalogue's business (the web shows the
    localized text, CW58).
12. **Calculator-level annex tests** (`TaxReturnCalculator.AnnexWarnings` over lines, RG25, RG29, RG30) have no party
    record to read, so their warnings carry `partyKind` and `partyId` and no `partyNumber`.
13. **CW58's bold** is a `<strong>` (or `<b>`) element holding the name, before the warning's text.
14. **CW79's heading** is the result page's existing *Done* (`form.committed`); the spec's *Committed* means that page.
15. **CW80 and CW81** run on the result page (the form without `onLanding`): CW80's result double is not a landing
    commit, and CW81's first `execute` rejects (the lost answer) before the second answers the duplicate; the retry
    must reuse the command id.
16. **`WarningList`'s props** are not named by the spec; the widget test assumes `warnings: TypedError[]` and that an
    empty list renders nothing.
17. **`PdModule`** (a test module of `NewDay.Kernel.Postgres.Tests`) gains `pd-test.register-warned` (person P's name,
    phone and address sealed, a mode choosing what the warning repeats), so CW14–CW16 and the "no personal data in a
    warning" property run on both kernels.
18. **Vendors** get the equivalents of CW40–CW42 (*Tests that change*: "the vendor equivalents").
19. **Activity rows** carry `hasWarnings` as a JSON boolean, as `hasReason`.
20. **CW56's number.** The issued-numbers test data numbers F as the kernel draws it (C-0005 today, not the C-0006 the
    given names), so the test reads F's number from state and expects it in `partyNumber` and the message. The web
    doubles of CW58 keep C-0006; they don't depend on the server's data.
21. **CW31** recreates schema 12 by setting the single `kernel_schema_version` row to 12, not by deleting the rows
    from 13 up (that left no row at all).
22. **The parity property** builds the givens once and sends the same commands to both kernels, so the givens' ids
    and their activity rows match.
23. **CW44** compares the person's and the agent's rows on id, command, `hasWarnings` and `warnings`, not whole:
    reasons and source labels still go only to people (design rule 7), and decision 6 covers warnings only.
24. **CW46** reads the history at the customer record's `stream` (the key includes the company), not at
    `/history/customer/{id}`. The host tests read the customer's number from the record's `values`.
25. **Contract tests that change** also cover PV70 and PV79 (the `hasWarnings` filter, the `warnings` and
    `hasWarnings` columns, the view's `warnings` column) and IN64 (section 7's texts replace the `{party}` ones).
26. **CW95** reads the grid's cells as `gridcell`: activity rows open a record, so the grid renders them as an
    interactive grid. **CW77/CW100** in the mock e2e default the locale to English only when none is set, so switching
    to Estonian survives a navigation.
27. **`vat.before-first-period`** is a shipped warning: `vat.file-return` and `vat.amend-return` carry the preview's
    warnings (`vat-returns-history.md` decision 16, review ruling 3), so section 8's table gains its row (`returnCode`
    code, `documentNo` number, `taxDate` date, `firstPeriod` date, `reverses` number) and the exact code lists of the
    rule tests gain it. The section 8 source scan did not catch it (the warning is not built inline in an `AndWarn(new
    TypedError(` call), which is erratum 4's limit. Its test (`BeforeFirstPeriodShippedWarningTests`) files and amends a
    November with a reverse-charge purchase and a purchase credit memo reversal dated before the first period.
    `documentNo` is the posted document's own series number, not the vendor's invoice number, so the test gives the
    purchase series a vendor-style prefix (IE/2026-95). A purchase credit memo's reversal is named by the credit
    memo's number, so its warning has `documentNo` = `reverses`.
28. **A form simulates on leaving a field.** A form with the preview on (`previewEnabled`) whose current payload was never
    simulated simulates when a field loses focus and every required field is filled (CW70 needs it); not while it is
    submitting, and not again for a payload already simulated.
