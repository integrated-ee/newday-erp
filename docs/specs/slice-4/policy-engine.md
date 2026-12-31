# Policy engine, first increment (issue #32)

**Goal.** Policies decide which commands run by themselves and which wait for a person (design doc main tab,
"Policies, audit and explainability", "Trust and autonomy", "Untrusted input and prompt injection"). This increment
gives every company a versioned **policy record** that puts each actor kind (and optionally one agent) and command on
the **autonomy ladder** (suggest-only, approval required, auto-run with notice, auto-run silent), optionally under a
**CEL condition** over the payload; the kernel applies it to every command before its handler runs; a plan that needs
approval is stored as a **pending approval** a person approves or rejects; and **consequence classes** keep
document-sourced changes of bank accounts, payment terms, VAT numbers, prices and addresses from ever running by
themselves. Simulate shows what the policy would do. Without a policy record nothing changes.

**Status.** Draft by the test author for the orchestrator, 2 Dec 2026, on `integration/2026-12-01`. Ids `PE`.
Country-neutral: nothing here names a country. No kernel schema migration: the policy is a kernel **record**
category, approvals and notices are kernel **event streams**, the audit record's existing `policy_decisions` column
carries the decisions.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, records or a
typed error (`code`, field, rule). "Agent", "plugin", "person", "system" are `ActorKind`s of the command's context.
Every scenario is also simulated: the simulation returns the same decision and writes nothing (design rule 3).

Test data. Kernel tests use a small test module `pay-test`: `pay-test.pay` (account, amount, optional reference;
emits `pay-test.paid` into `pay-test.account/{account}` and draws a receipt number from series `pay-test-receipt`,
`R-1`, `R-2`, …; refuses a non-positive amount `pay-test.amount-not-positive` and a blocked account
`pay-test.account-blocked`), `pay-test.block` (blocks an account), `pay-test.note` (emits a note), `pay-test.change-address` (marked consequence class *address*), `pay-test.change-bank`
(marked consequence class *bank account*), `pay-test.sensitive` (marked `[RequiresRecentSignIn]`), and a second module
`memo-test` with `memo-test.write`. Actors: **Ann** and **Ben** (persons, signed in now), **Bot** (`agent-1`, an agent
acting for Ann), **Bot2** (`agent-2`), **Plug** (a plugin). The kernel's clock is fixed; "signed in now" means
`SignedInAt` = the clock.

## Decisions

1. **The policy record.** One versioned record per company, `policy/{company}` (`Policies.Record`), state
   `PolicyState(rules)`. `policy.update` replaces the whole rule list (an empty list is allowed) and saves a new
   version; earlier versions stay in the record history. A rule is `PolicyRule(code, actorKind, command, level,
   condition?, actorId?)`:
   - `code`: lowercase letters, digits and hyphens, at most 50, unique within the record;
   - `actorKind`: `person`, `agent` or `plugin` (never `system`);
   - `command`: an installed command's contract name, `<prefix>.*` (some installed command's name starts with
     `<prefix>.`), or `*`;
   - `level`: `suggest-only`, `approval-required`, `auto-run-with-notice`, `auto-run-silent`;
   - `condition`: optional CEL, only on a rule that names one command exactly;
   - `actorId`: optional, one principal (e.g. one agent).
2. **Who may change it.** `policy.update` is person-only (`policy.person-required`, rule `person-required`) and is
   marked `[RequiresRecentSignIn]` (the kernel's step-up: `kernel.recent-sign-in-required`). The kernel's generic
   `record.restore-version` may not set the policy record back (`policy.restore-through-update`): restoring would skip
   both checks; a person runs `policy.update` with the old rules instead.
3. **Conditions are CEL** (Cel.NET behind the kernel's own interface, spike Q7). Variables: `payload` (the command's
   members by their JSON names, without `commandId`; decimals as `double`, integers as `int`, dates and ids as
   strings, enums as their JSON strings, nullable members as nullable, lists and nested objects as `dyn`), `actor.kind`
   and `actor.id` (strings), and `sources` (the provenance's source kinds, `list(string)`). A condition is parsed and
   type-checked against the named command when the policy is saved: a syntax error, an unknown member, a type mismatch
   or a non-boolean result is refused `policy.condition-invalid` on `rules[i].condition`. Literals are read in the
   invariant culture (the spike found Cel.NET reads `2000.5` in the machine's culture). Money is compared as a double,
   so the editor writes `2000.0`. Evaluation is pure (no clock, no I/O). A condition that fails while being evaluated
   (e.g. a string function on a null member) **denies**: the plan is refused `policy.condition-failed` (rule = the
   rule's code) and nothing runs.
   **Cost is bounded (review, 2 Dec):** `policy.update` refuses a condition that uses a comprehension (`all`, `exists`,
   `exists_one`, `map`, `filter`; rule `no-comprehensions`), `matches()` (rule `no-regex`) or more than 1,000
   characters (rule `max-length`) with `policy.condition-not-allowed` on `rules[i].condition`, checked on the parsed
   expression; evaluation also runs under a cost limit (exceeding it is `policy.condition-failed`); the cache of
   compiled conditions is bounded and not one lock shared by every tenant.
   **Derived facts (#566, [policy-order-totals](../policy-order-totals.md) decisions 1–3):** for a command whose module
   declares policy facts, conditions also see `derived.<fact>`, typed and checked at save like payload members.
4. **Which rule applies to a command** (open question 1). The candidate rules are those whose actor kind is the
   actor's kind, whose `actorId` is empty or the actor's id, whose command pattern matches, and whose condition (if
   any) is true. Of those, the **most specific** win: an exact command beats `<prefix>.*`, which beats `*`; at the same
   command specificity a rule with an `actorId` beats one without. Among the winners the **most restrictive** level
   applies (the design doc's "most restrictive of all matching policies" within one specificity). A rule whose
   condition is false is not a candidate, so a less specific rule applies instead. No candidate: the command runs as
   today (auto-run silent, no policy decision).
5. **The ladder.** For a plan, each submitted command gets its level; the plan's level is the most restrictive of
   them, and the plan is decided as a whole (it commits together or not at all):
   - *auto-run silent*: runs as today.
   - *auto-run with notice*: runs, and in the same transaction a notice `notice.raised` is appended to
     `notice/{company}:{noticeId}` (`Notices.Id(tenant, company, planId)`), an open queue item.
   - *approval required*: the plan is decided as a simulation; if it would succeed it is **not committed** but stored
     as a pending approval `approval.requested` in `approval/{company}:{approvalId}` (`Approvals.Id(tenant, company,
     planId)`), committed as the kernel's internal command `approval.request` by the requesting actor (so it has its
     own audit record). The result has `Committed = false`, the plan's steps as decided (the proposal: events,
     entries, previewed numbers) and `Policy.ApprovalId`. Numbers are previewed, not drawn. If the proposal would be
     refused by its own rules, the result is that refusal and no approval is stored.
   - *suggest-only*: refused `policy.suggest-only` (rule = the rule's code, argument `command`) on a step for the
     first suggest-only command; nothing is written; `Policy.Proposal` carries the whole plan as simulated, so the
     agent can show it as a suggestion.
6. **What is never checked.** *(Also `policy.set-second-person`, #1107.)* Commands of `ActorKind.System`; the governance commands `policy.update`,
   `approval.approve`, `approval.reject` and `notice.dismiss` (so a bad rule can always be fixed); follow-up commands of
   sync reactors (they are part of their trigger's decision); and retries of committed commands (they return the stored
   result). A rule naming a governance command exactly is refused `policy.command-exempt`.
7. **Consequence classes** (design doc: "never auto-run when they come from documents, whatever the amount"). A
   command type is marked `[ConsequenceClass(...)]` with one or more of `bank-account`, `payment-terms`, `vat-number`,
   `price`, `address`. A marked command submitted by an **agent or a plugin** is at most *approval required* when
   (orchestrator, 2 Dec, after review):
   - **(a) it carries bank account data** — it is marked `bank-account` and, if it has a top-level `bankAccounts`
     member, that member is not empty in this payload (`bank-account.create`, `bank-account.update`, `documents.set-company-profile` with IBANs, `vendor.create` with bank accounts) — **unless**
     its provenance is **vouched** (`Provenance.Vouched`, set only by the kernel or a trusted in-process worker, never by
     a surface or the scheduler) **and** names no document source. Fail closed: an absent or unvouched provenance counts
     as a document, so an MCP or REST agent's bank account change always waits for a person;
   - **(b) otherwise** (address, payment terms, VAT number, price; `vendor.create` without bank accounts) only when its
     provenance names a **document source** (kinds `email`, `e-invoice`, `file`; `ConsequenceClasses.DocumentSourceKinds`).
     Agents creating and updating customers, contacts and vendors over MCP keep working.

   A **system** actor is raised only when its provenance names a document source. **(c) Proposal-only commands** change nothing in effect,
   since a person accepts them, and are not marked: `customer.propose-vat-treatment`, `vendor.propose-vat-treatment` and
   `vendor.request-bank-account-change` (its change stays pending until a person confirms it with four-eyes, slice-3
   bank; orchestrator, 2 Dec). In every case the level is at most *approval required*, with or without a policy record
   (*suggest-only* stays *suggest-only*); the decision says `ConsequenceClass = true`. A person's own command is a
   person's decision and is not raised (the vendor bank account four-eyes rules of `slice-3/bank.md` stay as they are).
   *[agent-journals](../agent-journals.md) decision 1 (#1105) adds the class `manual-journal`, which holds an agent's general
   journals whatever their sources.*
   Marked in this increment:
   `vendor.create` (bank account, payment terms, VAT number, address), `vendor.update` and `vendor.restore-version`
   (payment terms, VAT number, address), `customer.create`,
   `customer.update`, `customer.restore-version` (payment terms, VAT number, address), `contact.create`,
   `contact.update`, `contact.restore-version` (address), `bank-account.create`, `bank-account.update` (bank account),
   `resource.create`, `resource.set-price` (price), and `documents.set-company-profile` (bank account, VAT number,
   address: the company's own details printed on its invoices, where a changed IBAN redirects customers' payments). A
   structural rule keeps future commands marked: a command with a top-level member named `iban` or `bankAccounts` is
   marked bank account, `paymentTermsDays` payment terms, `vatNumber` VAT number, `address` address, `unitPrice` price.
   The exceptions are `bank-statement.import`, whose `iban` names the statement's account and changes nothing, and the
   proposal-only `vendor.request-bank-account-change`.
8. **Approving** — `approval.approve(approvalId)`. Only a person (`approval.person-required`), never the request's
   `RequestedBy` **nor its `OnBehalfOf`** (`approval.self-approval`, rule `four-eyes`: nobody approves their own work
   through their own agent; review, 2 Dec; *amended by [agent-journals](../agent-journals.md) decision 3, #1105, for a
<<<<<<< HEAD
   request of general journals only*), only while
=======
   request of general journals only, and by [second-person-setting](../second-person-setting.md), #1107, for a company that
   says no second person is needed*), only while
>>>>>>> origin/main
   pending (`approval.not-found`, `approval.not-pending` with argument `status`). If any stored command is marked
   `[RequiresRecentSignIn]`, the approver needs a recent sign-in (`kernel.recent-sign-in-required`). The approval runs
   **exactly the stored commands, with their original command ids**, as one plan after the `approval.approved` event:
   their context is the **original actor and the original on-behalf-of** (review, 2 Dec), with the original provenance
   and correlation id, and as scopes the **intersection of the requester's scopes (stored in `approval.requested`) and
   the approver's** (null on one side means no ceiling from that side), so a `schedule.create` in an approved plan stores
   that intersection as its ceiling; each of their audit records carries the policy decision `PolicyDecisionRecord(rule, RequireApproval, Approver =
   approver)` (rule = the rule's code, or `consequence-class`), so the audit and explain show the requester, the person
   it acted for and the approver separately. They are decided on today's state: numbers are drawn
   now; if the stored plan is now refused (e.g. the account was blocked), `approval.approve` is refused with those
   errors and the approval stays pending. The stored commands are not checked against the policy again.
   **Facts (#566, [policy-order-totals](../policy-order-totals.md) decision 8):** an approval that stored derived facts
   derives them again for each run step and refuses the approve step `approval.facts-changed` when they differ.
9. **Rejecting** — `approval.reject(approvalId, reason, note?)` with a typed reason (`incorrect`, `duplicate`,
   `not-needed`, `suspicious`, `other`); `other` needs a note (`approval.note-required`), a note is at most 500
   characters (`approval.note-too-long`). Only a person (`approval.person-required`); the requester may withdraw its
   own. Nothing of the plan is committed, ever.
10. **Retries.** A retry of a plan that is pending returns the same decision and approval id and stores nothing new.
    After approval, a retry of the original plan returns its committed steps as a duplicate. After rejection, a retry
    is refused `approval.rejected` (argument `reason`); the agent must make a new plan (a new plan id). **Review, 2 Dec:**
    the pending plan's id with other commands or by another actor is `kernel.command-id-reused`; a command id that
    already waits in another pending approval is refused when the second plan is submitted,
    `approval.command-already-pending` (field `commandId`, argument `approvalId`).
11. **Notices** — `notice.dismiss(noticeId)`: person-only (`notice.person-required`), `notice.not-found`,
    `notice.not-open`.
12. **Every decision is visible.** `ExecutionResult.Policy` (`PolicyDecision`: level, rule, policy record version,
    consequence class, approval id, notice id, proposal) is null when no rule matched and no consequence class applied,
    so existing callers see no change. Simulate returns the same decision, including the approval or notice id it would
    create, and writes nothing. The audit record of every command that ran under a matching rule lists the decision
    (`Allow` for auto-run, `RequireApproval` with the approver after approval). The wire `CommandResult` carries
    `policy` (`level`, `rule`, `policyVersion`, `consequenceClass`, `approvalId`, `noticeId`).
13. **Surfaces.** The kernel installs the commands, records and streams in every catalog (like schedules); the new
    `PolicyModule` (in `NewDay.Kernel`) offers `policy.update`, `approval.approve`, `approval.reject` and
    `notice.dismiss` on REST, MCP and the UI and lists the queue. **A person approves only what they may run
    themselves:** the gateway checks the approver against each stored command (and what a stored approval runs, decision 16; but
    not the scheduler's own record of a run, decision 19) with the same access policy it uses for
    a command call (scope and role) and refuses with that policy's error (HTTP 403) before the kernel runs anything.
    In-process callers (tests, seeds) have no such ceiling. `GET /queue` reads an index of **open** items only
    (review, 2 Dec: it stays fast after thousands of decided ones): **one entry per open approval or notice** in a list
    index partitioned by company (the list-index mechanism of `paged-read-models.md`), never one row per company, so
    recording one item never rewrites another and concurrent notices do not conflict (re-review, 2 Dec). It pages like
    the lists: `?limit=` (default 100, at most 500) and `?after=` from the `X-Next-After` header, which the last page
    leaves out and lists the caller's company's pending approvals
    (`status` `waiting`) and open notices (`status` `notice`), newest first: `id`, `title` (the first proposed
    command's label, "+ n more"), `command` (its contract name), `actor` (kind and id), `createdAt`. Since #116 each item
    also has `kind` (`approval`, `notice`, or `problem` for something that did not run) and `labels` (the title in each
    language, null for a problem), and `GET /approvals/{approvalId}` reads one approval
    ([approval-review-card](../approval-review-card.md)). Scopes:
    `policy.update` needs `setup.admin`; `approval.approve`, `approval.reject` and `notice.dismiss` need the new scope
    `approval.decide`, which every person role gets.
14. **Scheduled plans that need approval** (review, 2 Dec). An occurrence whose plan the policy sends to approval is
    recorded once as `awaiting-approval` (`ScheduleRunOutcome.AwaitingApproval`, with the plan id, no errors), not as a
    success, and is not decided again on later polls; the next occurrence is a new plan and a new approval.
    When that approval is approved, the occurrence is recorded `succeeded` (with its plan id); when it is rejected, it is
    recorded `refused` with one error `approval.rejected` (argument `reason`), also while the schedule is paused (decision 19).
    Re-review, 2 Dec.
15. **Who vouches.** Nothing in the contract surfaces (`NewDay.Contracts`: REST, MCP, the gateway) or the scheduler sets
    `Provenance.Vouched`; an architecture test checks the source.
16. **An approval inside an approval (erratum, #921; orchestrator, 22 Dec 2026).** A person's plan may hold
    `approval.approve` next to a command that waits for approval, so the plan waits and approving it approves another
    approval too. Decision 13 checked the approver against the stored commands only, and `approval.approve` is one of
    them; what the inner approval runs was not looked at. The rules, for the person who approves now, at that moment, and
    to any depth:
    - **Every command that will run.** The gateway follows each stored `approval.approve` into the approval it names,
      whatever its status, and checks the approver, scope and role, against every command it finds, with the access policy of a command
      call. An internal command is refused there as in the approval itself, unless it declares an approver operation
      ([invoice-logo-and-address](../invoice-logo-and-address.md) erratum E2 of part B): then the approver, and everyone in between, needs that
      operation. The same holds for whoever sends a plan with an `approval.approve`, so nobody wraps
      what they could not approve. Follow-ups stay part of their trigger's decision (decision 6), except a command about
      access or a person's data: it counts wherever the plan carries it, also as a follow-up or in a schedule the plan saves
      (erratum, [identity](../slice-2/identity.md) I61).
    - **And everyone in between** (orchestrator, 22 Dec 2026). The plan approves the inner approval in the name of whoever
      asked for the plan (the wrapper), so the wrapper too must be allowed each command the inner approval runs, with the
      role they have when the outer approval is approved. A wrapper who has lost it by then is a refusal of the same kind,
      whatever the approver may do. With several levels this holds for every wrapper around the command. An inner command
      runs within the scopes of its asker, of every wrapper and of the approver (decision 8, for all of them). What a person
      asked for themselves is judged as before: by those who approve it, not by the asker's rights at that time.
<<<<<<< HEAD
    - **Four eyes at every level** (also for an agent's general journals: agent-journals decision 5, #1105)**.** The approver is neither the `RequestedBy` nor the `OnBehalfOf` of any approval the plan
=======
    - **Four eyes at every level** (also for an agent's general journals: agent-journals decision 5, #1105; not when the company says no
      second person is needed: [second-person-setting](../second-person-setting.md), #1107)**.** The approver is neither the `RequestedBy` nor the `OnBehalfOf` of any approval the plan
>>>>>>> origin/main
      approves: `approval.self-approval` (rule `four-eyes`, field `approvalId`), decided by the kernel, so it holds for
      in-process callers too. A recent sign-in (decision 8) and a person signed in now (#813) are asked of the same person,
      for a command at any depth.
    - **The refusal** for what the approver lacks is the access policy's own error; for what someone who asked for a plan
      around it lacks, it is `approval.asker-not-permitted` (rule `asker-may-run-the-commands`, argument `command`): one code
      for a missing role, a missing scope and a person who has left (decided by the orchestrator, 22 Dec 2026). A person reads
      that they can reject the approval and ask for a new one. One error per command, in the order they would run; when both
      lack the right to the same command, only the approver's own error is given (403, before the kernel runs anything). It names the command and the right, and nothing of what
      the command holds, who asked for it or which approval it is in. A plan stored without its asker's scopes counts as
      lacking them where scopes are checked, and an installation that cannot check the askers refuses a nested approval
      (`auth.askers-not-checkable`).
    - **An approval that cannot be approved** refuses the whole plan: `approval.not-found`, or `approval.not-pending` with its
      `status`. Nothing is written and the outer approval stays pending. The gateway answers `approval.not-found` itself
      (422), so the kernel never runs an approval that was not checked. It checks the caller's own rights whatever the
      status of an approval, because a command sent again answers with the stored result: a caller who lacks a right gets 403
      also for an answered approval. The people who asked are checked only while their plan waits. The plan is decided when it
      is asked for, so a missing approval and a cycle cannot be stored through the kernel. If the log holds a cycle all the
      same, the gateway follows each approval once and the kernel answers `approval.not-pending`. An approval does not
      expire today.
    - **Simulate** answers with the same errors as execute, on the command's route and as a plan.
    - **Agents.** Only a person approves, so an agent's, a plugin's or the system's plan with an `approval.approve` is refused
      `approval.person-required` when it is asked for, and stores nothing (PE88). The commands only a person signed in now
      may run (ADR 0063) can therefore not be reached by an agent through a nested approval: each level must have been
      asked for by a person signed in, and the approver must be one.
    - **The record.** `approval.approved` of the inner approval names the person whose plan approved it; the audit of every
      command that ran names the person who approved now.
17. **A schedule never decides on an approval (erratum, #921; decided by the orchestrator, 22 Dec 2026).** Approving and
    rejecting are a person's decision at that moment, so `approval.approve` and `approval.reject` cannot be a step of a
    schedule, whoever saves it. `schedule.create`, `schedule.update` and `schedule.resume` refuse such a step with
    `schedule.command-not-schedulable` (field `steps[i].command`, rule `approval-by-person`), simulated and executed. A
    schedule saved before this rule is refused when it runs, with the same error, before its principal is authorised: the
    occurrence is recorded refused and, as after any refused step, none of its steps run; the schedule stays as it is until
    somebody changes it. The refusal is in the work queue and on the schedule, as every refused occurrence; a person saves
    the schedule without the step or pauses it, and decides on the approval themselves. Neither is a follow-up of another command, which
    [reactor-follow-up-policy](../reactor-follow-up-policy.md) decision 2 already refuses.
    An occurrence that already waits for approval with such a step in its plan is refused with the same error, field
    `approvalId`, when somebody approves it.
18. **A governance command runs as it was sent (erratum, #921; decided by the orchestrator, 22 Dec 2026).** No defaulter may
    be registered for `policy.update`, `approval.approve`, `approval.reject` or `notice.dismiss`: the catalog reports it as a
    problem and is not built, by type and by name alike. What was checked is then what runs.
19. **Whoever may run the steps approves a run of a schedule (erratum, #940; decided by the orchestrator, 23 Dec 2026).** The
    plan of a run ends with the scheduler's own record of it, `schedule.record-run`, which no surface offers. The gateway
    asked the approver for the right to that too, so a run that waited could only be rejected, over REST and MCP alike.
    - **Its steps decide.** The approver, and everyone whose waiting plan approves the run (decision 16), needs the right to
      every command of its plan but that last record.
    - **Only for a run that waits.** The record is left out only as the last step, and only when the schedule says that the
      occurrence it records waits for this plan. Only a plan with the scheduler's actor writes that, once the plan is stored: in
      any other the kernel refuses an `awaiting-approval` record (`kernel.invalid-plan`, rule `kernel-internal-command`). A plan
      id is stored once, so no other plan can take the place of the one that waits. In every other plan, also one under a
      guessed id, the record is refused as before (`contract.unknown-command`).
    - **A stop in between.** When the server stops after the plan is stored and before the schedule says that the run waits, the
      next poll mends that only if it builds the same plan for the same occurrence. If another occurrence came due, the schedule
      was paused or changed, or the plan comes out different, the run is recorded as missed, refused or skipped, or not at all,
      and its approval can be rejected, not approved.
    - **Once.** However late or often it is answered, a run is recorded once more: `succeeded` or `refused`.
    - **A paused schedule.** Approving is refused `schedule.paused` (currencies X25) and the run goes on waiting. A rejection
      is recorded at the next poll all the same; it used to wait until the schedule was resumed. In an archived company nothing
      is recorded (company-archive CA33).

## Scenarios

### The policy record

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE1 | — | Ann (signed in now) `policy.update` with rule `bot-pay` (agent, `pay-test.pay`, auto-run-with-notice, `payload.amount < 2000.0`) | record `policy/{company}` version 1 with that rule; no events |
| PE2 | PE1 | Ann `policy.update` with rules `[]` | version 2 with no rules; history has versions 1 and 2, each with the command that saved it |
| PE3 | — | Bot, Plug or the system `policy.update` | `policy.person-required` (rule `person-required`); nothing saved |
| PE4 | — | Ann signed in 20 minutes ago, or with no sign-in time, `policy.update` | `kernel.recent-sign-in-required`; nothing saved |
| PE5 | — | a rule code `Bad Code`, or two rules with code `a` | `policy.rule-code-invalid` / `policy.rule-duplicate` on `rules[i].code` |
| PE6 | — | a rule for actor kind `system` | `policy.actor-kind-invalid` on `rules[0].actorKind` |
| PE7 | — | command `pay-test.nope` or `nope.*` | `policy.command-unknown` on `rules[0].command`; `*`, `pay-test.*` and `memo-test.write` are accepted |
| PE8 | — | a rule naming `policy.update`, `approval.approve`, `approval.reject` or `notice.dismiss` | `policy.command-exempt` on `rules[0].command` |
| PE9 | — | a condition on `*` or `pay-test.*` | `policy.condition-needs-command` on `rules[0].condition` |
| PE10 | — | conditions `payload.amont < 2000.0`, `payload.amount + 1.0`, `payload.amount <`, `payload.account < 2000.0` | each `policy.condition-invalid` on `rules[0].condition`; nothing saved |
| PE11 | — | conditions `payload.amount < 2000.0 && actor.id == 'agent-1'`, `payload.reference == null`, `'email' in sources` | saved |
| PE12 | PE1, PE2 | Ann or Bot `record.restore-version` of the policy record to version 1 | `policy.restore-through-update`; still version 2 |
| PE13 | — | simulate PE1 | the same record preview; nothing saved |

### Applying the ladder

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE14 | no policy record | Bot `pay-test.pay` A 5000.00 | commits as today: `pay-test.paid`, R-1; `Policy` null; no approval, no notice |
| PE15 | a record whose only rule is for `memo-test.write` | Bot `pay-test.pay` | commits; `Policy` null |
| PE16 | rule `silent` (agent, `pay-test.pay`, auto-run-silent) | Bot `pay-test.pay` A 10.00 | commits; `Policy` = auto-run-silent, rule `silent`, policy version 1, no notice; audit decision (`silent`, `Allow`) |
| PE17 | rule `notice` (agent, `pay-test.pay`, auto-run-with-notice) | Bot `pay-test.pay` A 10.00 | commits; `notice.raised` in `notice/{company}:{Notices.Id}` (plan id, command names, actor Bot, on behalf of Ann, rule `notice`); `Policy.NoticeId` = that id; notice open |
| PE18 | rule `suggest` (agent, `pay-test.pay`, suggest-only) | Bot `pay-test.pay` A 10.00 | refused `policy.suggest-only` (rule `suggest`); nothing written, R-1 not drawn; `Policy.Proposal` shows `pay-test.paid` and the preview `R-1` |
| PE19 | rule `approve` (agent, `pay-test.pay`, approval-required) | Bot (for Ann, provenance reason "pay rent", source `event`) `pay-test.pay` A 10.00 | not committed; steps show `pay-test.paid` and preview `R-1`; `approval.requested` in `approval/{company}:{Approvals.Id}` with the stored step (`pay-test.pay` and its input with the original command id), requested by Bot, on behalf of Ann, the provenance, rule `approve`; the approval is pending; R-1 not drawn; one audit record, `approval.request` by Bot |
| PE20 | rules `small` (agent, `pay-test.pay`, auto-run-with-notice, `payload.amount < 2000.0`) and `all` (agent, `*`, suggest-only) | Bot pays 1999.99, then 2000.00 | the first commits with a notice (rule `small`); the second is refused `policy.suggest-only` (rule `all`) |
| PE21 | rules (agent, `*`, suggest-only), (agent, `pay-test.*`, approval-required), (agent, `pay-test.pay`, auto-run-silent) | Bot `pay-test.pay`, `pay-test.note`, `memo-test.write` | auto-run-silent, approval-required, suggest-only respectively (exact beats prefix beats `*`) |
| PE22 | rules (agent, `pay-test.pay`, auto-run-silent) and (agent `agent-1`, `*`, approval-required) | Bot and Bot2 `pay-test.pay` | both auto-run-silent (command specificity first); Bot `pay-test.note`: approval-required (only the `agent-1` rule matches) |
| PE23 | rules `x` (agent, `pay-test.pay`, auto-run-with-notice) and `y` (agent, `pay-test.pay`, approval-required) | Bot `pay-test.pay` | approval-required, rule `y` (most restrictive among equally specific) |
| PE24 | rule (agent, `pay-test.pay`, suggest-only) | Ann, Plug, the system `pay-test.pay` | all commit, `Policy` null; with (plugin, `pay-test.pay`, suggest-only) Plug is refused; with (person, `pay-test.pay`, approval-required) Ann's goes to approval |
| PE25 | rules (agent, `pay-test.pay`, auto-run-silent), (agent, `pay-test.note`, suggest-only), (agent, `memo-test.write`, approval-required) | Bot plan [pay, note]; plan [pay, memo] | first: refused `policy.suggest-only` naming `pay-test.note`, nothing written; second: one approval holding both steps in order |
| PE26 | rule (agent, `pay-test.pay`, approval-required, `payload.reference.startsWith('INV')`) | Bot pays with no reference | refused `policy.condition-failed` (rule = the rule's code); nothing written |
| PE27 | company 1 has (agent, `*`, suggest-only) | Bot pays in company 2 | commits; `Policy` null |
| PE28 | rule (person, `*`, suggest-only) | Ann `policy.update` with `[]` | saved: governance commands are never checked; then Ann pays and it commits |
| PE29 | rule (agent, `pay-test.pay`, approval-required) | Bot pays −5.00 | refused `pay-test.amount-not-positive`; no approval stored |
| PE30 | PE19 | Bot retries the same plan | same approval id, still pending; one `approval.requested` in the log |
| PE31 | each of PE16–PE19, PE25 | simulate | the same `Policy` (level, rule, version, approval id, notice id) and steps; nothing written |
| PE32 | rule (agent, `pay-test.pay`, auto-run-with-notice, `payload.amount < 2000.5`), the thread culture Estonian | Bot pays 2000.25 | commits with a notice (the literal is read with a decimal point) |

### Consequence classes

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE33 | rule (agent, `pay-test.change-bank`, auto-run-silent) | Bot `pay-test.change-bank` with a source of kind `email`, `e-invoice` or `file` | approval required, `ConsequenceClass` true; nothing committed |
| PE34 | no policy record | Bot or the system `pay-test.change-bank` with an `email` source | approval required, `ConsequenceClass` true |
| PE35 | rule as PE33 | Bot `pay-test.change-bank` with no provenance, or an unvouched source of kind `event`; then with a **vouched** `event` or `schedule` source | approval required, `ConsequenceClass` true (fail closed); vouched: commits (auto-run-silent). The system with no provenance: commits |
| PE35b | no policy record | Bot `pay-test.change-address` (marked address only) with no provenance or an `event` source; then with an `email` source | commits, `Policy` null (rule b: only a document raises it); with the email: approval required, `ConsequenceClass` true |
| PE36 | no policy record | Ann `pay-test.change-bank` with an `email` source | commits; `Policy` null |
| PE37 | rule (agent, `pay-test.change-bank`, suggest-only) | Bot with an `email` source | refused `policy.suggest-only` (suggest-only is more restrictive) |
| PE38 | the shipped modules | — | the commands listed in decision 7 carry exactly those classes; every command with a top-level `iban`, `bankAccounts`, `paymentTermsDays`, `vatNumber`, `address` or `unitPrice` member carries the matching class |
| PE39 | company with the pack and vendor V | an agent `vendor.update` V's address with a source of kind `email` | not committed: pending approval; V stays at version 1; Ben approves (Ann may not: the agent works for her): V version 2 with the new address, saved by the agent on behalf of Ann |

### Approvals and notices

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE40 | PE19 | Ben `approval.approve` | `approval.approved` (approver Ben), then the stored `pay-test.pay` with its original command id: `pay-test.paid`, R-1; approval approved; audit of the payment: actor Bot, on behalf of Ann (the original), provenance "pay rent", decision (`approve`, `RequireApproval`, approver Ben) |
| PE41 | PE19 | Bot or Bot2 `approval.approve` | `approval.person-required`; still pending |
| PE42 | rule (person, `pay-test.pay`, approval-required); Ann pays | Ann approves her own | `approval.self-approval` (rule `four-eyes`); Ben approves: commits as Ann (on behalf of nobody), approver Ben |
| PE43 | — | approve an unknown id | `approval.not-found` on `approvalId` |
| PE44 | PE40 | Ben approves again | `approval.not-pending` (status `approved`); R-1 drawn once, `pay-test.paid` once |
| PE45 | PE19, then Ann `pay-test.block` A | Ben approves | refused `pay-test.account-blocked`; still pending, nothing drawn |
| PE46 | rule (agent, `pay-test.sensitive`, approval-required); Bot proposes | Ann signed in 20 minutes ago approves | `kernel.recent-sign-in-required`; signed in now: commits |
| PE47 | PE19 | Ann `approval.reject` reason `incorrect` | `approval.rejected` (Ann, `incorrect`); nothing of the plan committed; Ben approves: `approval.not-pending` (status `rejected`) |
| PE48 | PE19 | reject by Bot; reason `other` without a note; a note of 501 characters | `approval.person-required`; `approval.note-required` on `note`; `approval.note-too-long` on `note` |
| PE49 | PE40 / PE47 | Bot retries the original plan | after approval: the committed steps, as a duplicate; after rejection: `approval.rejected` (argument `reason` `incorrect`) |
| PE50 | PE19; then Ann pays B (R-1) directly | Ben approves | the stored payment draws R-2; R-1 and R-2 each once, no gap |
| PE51 | PE19 | simulate Ann's approval | the stored step's `pay-test.paid` and preview R-1; nothing written |
| PE52 | PE17 | Ann `notice.dismiss`; again; Bot; unknown id | `notice.dismissed`; `notice.not-open`; `notice.person-required`; `notice.not-found` |

### Concurrency (PostgreSQL)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE53 | PE19 | Ben and Cy approve at the same moment (two kernels on one database) | exactly one commits; the other is refused `approval.not-pending`; `pay-test.paid` once, R-1 once |
| PE54 | PE19 | Cy approves while Ben rejects | exactly one wins; approved with the payment, or rejected without it |
| PE55 | rule (agent, `pay-test.pay`, auto-run-silent) | Ann demotes it to approval-required between the phases of Bot's payment | the rerun decides under the new policy: pending approval, nothing paid |

### Surfaces

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE56 | an approval of an agent's `toy.deposit` | a person whose access allows `approval.approve` but not `toy.deposit` calls `/commands/approval.approve` | 403 with the access policy's error naming `toy.deposit`; still pending. Allowed both: 200, committed |
| PE57 | an agent's plan under approval-required, through REST | — | the `CommandResult` has `committed` false and `policy` with `level` `approval-required` and the `approvalId` |
| PE58 | one pending approval and one open notice | `GET /queue` | two items, newest first: the notice (`status` `notice`) and the approval (`status` `waiting`, `command` `toy.deposit`, actor kind `agent`); after approval and dismissal: empty |

### Review findings (2 Dec)

Cy is a third person, signed in now.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE59 | PE19 (Bot for Ann) | Ann approves | `approval.self-approval` (rule `four-eyes`): the approver is the request's on-behalf-of; still pending |
| PE60 | PE19 | Bot resubmits plan id P with another amount; Bot2 resubmits P unchanged | both `kernel.command-id-reused`; one approval, still pending |
| PE61 | PE19 (pay X pending) | Bot submits a new plan [X, memo] (same command id X) | `approval.command-already-pending` (field `commandId`, argument the first approval); no second approval |
| PE62 | rule (agent, `schedule.create`, approval-required); Bot's token scopes `pay.write schedule.write extra.a` | Bot proposes `schedule.create`; Ben (scopes `pay.write schedule.write extra.b`) approves | the schedule's stored scopes are `pay.write schedule.write`; it runs as Bot on behalf of Ann |
| PE63 | — | conditions with `.all(`, `.exists(`, `.exists_one(`, `.map(`, `.filter(`, `matches(`, or 1,001 characters | `policy.condition-not-allowed` on `rules[0].condition` (rules `no-comprehensions`, `no-regex`, `max-length`) |
| PE64 | rule (agent, `toy.issue-invoice`, approval-required); Bot (for Ann) proposes an invoice; Ben approves | explain the invoice SI-1 | its command: actor Bot, on behalf of Ann, policy decision with approver Ben |
| PE65 | no policy record; vendor V | an agent with no provenance (as MCP and REST give): `vendor.create` with a bank account; `vendor.update` of V's address; `vendor.create` without bank accounts; and `vendor.request-bank-account-change` even from an email | the first: approval required, `ConsequenceClass` true, nothing saved (rule a). The others commit as today (rules b and c; the request stays pending). `vendor.create` with an IBAN under a vouched non-document provenance: runs |
| PE66 | no policy record | an agent over REST calls a marked command | `committed` false, `policy.level` `approval-required`, `consequenceClass` true |
| PE67 | 5,000+ decided approvals and notices, one pending approval and one open notice | `GET /queue` | the two open items, reading a few dozen states, not the decided ones |
| PE68 | rule (agent, `toy.deposit`, approval-required); a weekday schedule saved by an agent | the 17:00 occurrence is polled three times; then the next day's occurrence | one `awaiting-approval` record with its plan id and one pending approval for the first; a second record and approval for the next day; nothing deposited |
| PE69 | PE68's Monday occurrence awaiting approval | Ben approves; the scheduler polls | Monday is recorded `succeeded` with its plan id; 10 deposited, once |
| PE70 | PE68's Monday occurrence awaiting approval | Ben rejects (`suspicious`); the scheduler polls | Monday is recorded `refused` with `approval.rejected` (reason `suspicious`); nothing deposited |
| PE71 | rule (agent, `pay-test.note`, auto-run-with-notice), two app servers | 40 notes with their own keys commit at once | every one commits with its notice on the first attempt (no rerun); no stream or row is written by more than a few of them (no company hot spot) |
| PE72 | 5 open notices | `GET /queue?limit=2`, then `after` = `X-Next-After` | 2 + 2 + 1 items, newest first, each once; the last page has no `X-Next-After` |
| PE73 | the source | — | nothing under `src/NewDay.Contracts` or the scheduler (`src/NewDay.Kernel/Scheduling`) sets `Vouched` |


### An approval inside an approval (#921)

Dora is a fourth person, signed in now. "Wraps A" = sends a plan that approves A and holds one more command that waits for
approval; the plan waits as approval B.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE74 | a deposit waits (A). X, who may deposit, wraps A over REST and then loses the right | Y, who may approve and open accounts but not deposit, approves B | 403, the access policy's error naming `toy.deposit`; A and B pending, nothing deposited. With the right given to Y only: the same, since X lacks it. With both having it, Y approves B: both run. X, without the right, cannot wrap an approval that wraps A |
| PE75 | A wrapped 2, 3 and 12 times by different people | Y as in PE74 approves the outermost | as PE74 |
| PE75a | A wrapped 3 times; one of the wrappers, at any level, may not deposit now | Y, with every right, approves the outermost | 403 naming `toy.deposit`; the same for a command another wrapper put in a level inside theirs; once they have the right: it runs |
| PE76 | a plan approves two approvals (an account, a deposit) and issues an invoice, in either order | a person who may do only one or two of the three approves | 403 naming every missing command, in the order they would run |
| PE77 | an agent's deposit with its own amount, note and reason, wrapped | Y as in PE74 approves | the answer holds the command's name and the right, and none of the amount, the account, the note, the reason, who asked, or A's id |
| PE78 | an internal command waits (A), wrapped (B) | a person approves A; approves B | the same refusal for both |
| PE79 | the log holds a cycle of 1, 2 or 3 approvals; or A is missing, rejected or approved meanwhile | a person with every right approves B | 422 `approval.not-pending` (cycle, answered) or `approval.not-found` on `approvalId`; in a cycle a missing right is 403 as in PE74 |
| PE80 | Bot (for Ann) asks to pay (A); Ben wraps A with a memo | Cy approves B, simulated and executed | `approval.approved` (B, Cy), `approval.approved` (A, Ben), `pay-test.paid` R-1, the memo; audit of the payment: Bot for Ann, approver Cy; neither approval can be approved again |
| PE81 | Ann, or Bot for Ann, asks to pay; others wrap it once or three times | Ann approves the outermost | `approval.self-approval` (rule `four-eyes`), nothing written; Dora approves: it runs |
| PE82 | Bot asks; Ben wraps; Cy wraps Ben's | Ben approves Cy's; Ben asks for a plan that approves Cy's | `approval.self-approval` twice; no approval is stored for Ben's plan |
| PE83 | Cy's plan approves Bot2's request and then Ann's | Ann approves | `approval.self-approval` |
| PE84 | a step-up command waits; Ben wraps it | Cy, signed in 20 minutes ago, approves | `kernel.recent-sign-in-required`; signed in now: runs |
| PE85 | A is rejected, or approved, after Ben wrapped it | Dora approves B | `approval.not-pending` (`status`); B pending, no memo |
| PE86 | — | Ben asks for a plan that approves an unknown id, its own approval's id, or A twice | `approval.not-found`, `approval.not-found`, `approval.not-pending`; no approval stored |
| PE87 | Bot asks for a `schedule.create`; Ben wraps it; Dora wraps that | Cy approves | the schedule keeps only the scopes that all four tokens have |
| PE88 | Ann asks for a person-only command | Bot2 (also with a sign-in time), a plugin or the system wraps it | `approval.person-required`; nothing stored or run |
| PE89 | the same | Ben without a known sign-in time wraps it; Ben signed in wraps it and Cy without one approves; Cy signed in approves | the command's own code twice; then it runs |
| PE90 | on the kernel alone: a seeded cycle; a seeded missing A | Cy approves | `approval.not-pending`; `approval.not-found` |
| PE91 | A holds a person-only command and was not asked for by a person signed in (flag false or null); a signed-in person's plan wraps it | Cy, signed in, approves | the command's own code; nothing runs |
| PE92 | with real roles: `account.create` waits; the administrator's plan approves it and changes a customer | the accountant approves: without `setup.admin`; with it in the token but the role taken away; with both, but the administrator's role taken away; everyone with the role | 403 `auth.missing-scope` (rule `setup.admin`); 403 `auth.not-permitted`; 403 `approval.asker-not-permitted` (`account.create`); both run |
| PE96 | A waits, wrapped (B); on PostgreSQL | at the same moment one person approves B and another approves or rejects A | one of them commits, the other is refused `approval.not-pending`; B's plan ran whole or not at all, and the payment once at most |
| PE97 | X's plan around A was stored with scopes that lack A's, or without scopes | Y, with every right, approves it | 403 `approval.asker-not-permitted` (`command`); with the scope: runs. A approved on its own runs |
| PE98 | X, whose plan approves A, has left, or has no role for it | Y approves it | the same error |
| PE99 | an installation without a service that answers for people who are not calling | Y approves B, or a plan around B; then A | 403 `auth.askers-not-checkable` once each; A runs |
| PE100 | A was approved, or B around it, and somebody without A's right sends the same command again; then the approver does | — | 403 naming the right, nothing of the stored result; the approver gets the stored result (duplicate), also when X has lost the right since |
| PE101 | an approval is asked for after the gateway looked for it and found none | a person without its right approves that id | 422 `approval.not-found`; the approval waits, nothing runs |
| PE102 | a module registers a defaulter for a governance command, by type or by name | the catalog is built | refused, naming the module and the command |
| PE103 | an internal command with an approver operation waits (A), wrapped once or twice | a person without the operation approves; one with it, when an asker lacks its role or scope; when nobody lacks it | 403 naming the operation; 403 `approval.asker-not-permitted` (`command`, the stored command); runs |

### A schedule and an approval (decision 17, #921)

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE93 | an approval waits, plain or around another one | a person, an agent or the system creates or updates a schedule to have an `approval.approve` or `approval.reject` step, or resumes one that has it | `schedule.command-not-schedulable` (`steps[i].command`, `approval-by-person`), simulated and executed; nothing saved |
| PE94 | a schedule saved before the rule with such a step, alone or after a deposit | two occurrences are due, one after the other | each recorded refused with that error; the principal is not asked about the step; nothing deposited; every approval pending |
| PE94a | an occurrence with such a step waits for approval already | a person approves it | `schedule.command-not-schedulable` (`approvalId`, `approval-by-person`); every approval pending |
| PE95 | a synchronous reactor answers a command with such a decision | a person runs the command | `kernel.governance-not-follow-up`; nothing written |

### A run of a schedule that waits for a person (decision 19, #940)

The owner's schedule deposits and issues an invoice every day, and the policy sends a person's `toy.*` to approval. "Every way"
is REST and MCP, as a command and in a plan.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| PE104 | the scheduler ran a day; the run waits | Y, who may run its two steps and nothing of the scheduler's, approves it every way, simulated and executed | simulated: accepted, nothing written; executed: both steps ran, the run is recorded `succeeded`; the next poll adds nothing |
| PE105 | PE104 | Y may not run one of the steps, or neither, and approves | 403 with the access policy's error for each missing step, in order, and nothing of the record; the run waits |
| PE106 | the runs of three days wait | Y approves the third, then the first | each recorded `succeeded` once; the second waits |
| PE107 | the run was approved, or rejected, or somebody else answers it while the gateway checks Y | Y sends the same command again; Y approves with a new one | the stored result, for whoever may run the steps; `approval.not-pending` (`status`), before and after the poll that records a rejection. Recorded once |
| PE108 | X's plan approves the run and opens an account, so it waits too | X asks without the right to a step; Y approves when X has lost it, when Y lacks it, when both have it | 403 as in PE105; `approval.asker-not-permitted` (`command`); 403 as in PE105; everything ran, the run is recorded `succeeded` |
| PE109 | in process, plans by hand that hold `schedule.record-run`: at the end, with an id of their own, the id of another company's run, or the guessed id of tomorrow's; elsewhere, twice or for another day, with the guessed id and the scheduler's own waiting record; and a stored record that no longer reads | Y, with every right, approves them; the guessed one also once that run was due | 403 `contract.unknown-command` for the record, nothing written; the run finds its id taken and is recorded `refused`. A second plan under the id of a run that waits is not stored (`kernel.command-id-reused`) |
| PE110 | PE104 | Y, with every right, sends `schedule.record-run` every way, simulated and executed | `contract.unknown-command`, nothing written |
| PE111 | — | in process, a plan with any actor but the scheduler's records `awaiting-approval` | `kernel.invalid-plan` (rule `kernel-internal-command`), nothing written |
| PE112 | a run waits; its schedule is paused; the run is rejected | two polls, the next occurrence due | the run is recorded `refused` once, nothing else; in an archived company only once it is unarchived |
| PE113 | a run waits; its schedule is paused | Y approves; the schedule is resumed; Y approves | `schedule.paused`, the run waits; it ran, recorded once |
| PE114 | the real server with tokens: its own scheduler ran the administrator's schedule, which sets a rate; persons' rates need approval | the accountant approves without the scope of the step; as an agent over MCP with every right; with both scopes, simulated, executed and sent again | 403 `auth.missing-scope` (`setup.admin`) and nothing else; `approval.person-required`; the rate is set and the run recorded, once |
| PE115 | the server stopped after the plan of a run was stored and before the schedule said that it waits | Y approves; the next poll comes on the same day, or after the next run was due; Y approves, or rejects | 403 as in PE109; the run waits and is approved as in PE104, or it is recorded `missed` and its approval can only be rejected |
| PE116 | the owner saved the schedule; an agent of Ann's saved another; a run of each waits | the owner approves the first, Ann the second, every way | `approval.self-approval` (rule `four-eyes`); the runs wait, and each of the two approves the other's |
| PE117 | the policy guards a step of the run (a command about access or a person's data, identity I61); on the real server, the administrator's schedule invites a person | Y approves without the right to that step, then with it; the invitation is due | 403 as in PE105, then as in PE104; the run is recorded `refused` (`auth.not-permitted`) and no approval is asked for: a schedule runs no command that acts on the whole tenant |

## Invariants (property tests)

- **PE-P1 No command ever commits above its ladder level.** For random rule sets and random plans of agents, plugins and the system, with consequence-class commands and vouched, unvouched, document and absent provenance, every step
  an agent committed directly has an auto-run level (per decision 4, computed independently by the test), every step
  that committed under an agent through an approval had level approval-required and was approved by a person, and no
  suggest-only command ever commits.
- **PE-P2 An approval runs exactly the stored plan, once.** For random sequences of approve, reject and retry by
  random persons and agents, the stored commands commit at most once, only after `approval.approved`, with exactly the
  stored payloads and ids, and never after `approval.rejected`.
- **PE-P3 Simulate equals commit.** For random rule sets and plans, simulate and execute return the same `Policy`
  (level, rule, version, approval id, notice id) and the same steps.
- **PE-P4 Replay.** Replaying the log rebuilds identical approval and notice state, on both kernels.
- PE-P1 to PE-P3 run on both kernels (PostgreSQL with fewer iterations).
- **PE-P5 Nobody approves what they may not run (#921).** For random trees of approvals and random rights, approving is
  refused exactly when the tree holds a command that the approver, or a wrapper around it, may not run, naming those
  commands; otherwise exactly the tree's commands run, each once and in order. Simulate gives the same answer.
- **PE-P6 A run that waited is recorded once (#940).** For random orders of days, polls, answers, repeated answers, pauses and
  resumes of a schedule, every approved run is recorded `succeeded` and every rejected one `refused`, once each; the steps of
  exactly the approved ones ran; and each answer is the one that the state of the run and of its schedule asks for.

## Not in this increment

- The ladder editor UI, promotion evidence ("197 of 200 approved unchanged"), demotion suggestions, the activity feed.
- Audit sampling (3% of auto-run work back to the queue), approver metrics.
- `require-approval(role)` routing to a named role and approver counts (Finance × 2); ask the agent; delegate; snooze.
- Bulk approve of routine items and edit-then-approve: increments F, G and H of
  [approval-review-card](../approval-review-card.md) (#116).
- A conservative default for new agents (a company opts in with `(agent, *, suggest-only)`); agent registration,
  per-agent amount caps, rate limits and the kill switch.
- `policy.update` by a second admin where one exists (threat model); the cel-spec conformance suite in CI.
- Moving the bank-account four-eyes and the person-only rules (VAT treatment, journals, email, payment files) into
  default policies: they stay module rules.
- Conditions inside list elements (`list(dyn)` is not type-checked) and over the plan as a whole. A figure over the
  lines, such as an order's total, is a derived policy fact instead (#566, policy-order-totals decision 11).
- Explain showing the policy and approver (the audit record already carries them).

## Open questions (decided, with why)

1. **Most specific rule first, then most restrictive.** The design doc says "the most restrictive outcome of all
   matching policies". Read literally, a catch-all `(agent, *, suggest-only)` would override every exception
   ("auto-run payments under 2,000"), so the ladder's "suggest-only until the owner relaxes it" could not be written.
   Within one specificity the doc's rule holds. Command specificity counts before actor specificity. **Design doc
   update proposed**: Policy model, second bullet.
2. **No record means today's behaviour, but consequence classes always apply.** The brief keeps existing behaviour
   without a record; the design doc says document-sourced changes never auto-run "whatever the policy says". The
   safety rule wins, for non-persons only; no existing test runs a marked command as a non-person with a document
   source.
3. **A person's own command is not raised by a consequence class.** Auto-run is about automation; a person who typed
   a change read from a document decided it (as in `vat-treatment-person-only.md` decision 1). Persons can still be put
   on the ladder by rules.
4. **Approval stores the plan, not a reservation.** The proposal previews numbers; the approval draws them when it
   runs, so numbers stay gapless and a rejected approval burns nothing.
5. **Approval re-runs the handlers on today's state** and refuses if the plan no longer holds, instead of committing
   the proposal's events as they were: events must come from a decision on current state (two-phase read sets).
6. **The approver's scope is checked by the gateway**, with the same access policy as a command call, because the
   kernel does not know the scope catalog (as for schedule steps, currencies X7).
7. **Suggest-only returns a refusal plus `Policy.Proposal`** rather than a refused step with events, so a refused
   step keeps meaning "no events".
8. **Approvals and notices are event streams, the policy is a record** — no kernel migration; the audit's existing
   `policy_decisions` column carries decisions.
9. **Rule codes are strings chosen by the person**, so explain and the audit show a readable name ("bot-pay"), not an
   index that changes when rules are reordered.
10. **Implementation choices (implementer, 2 Dec).**
    - *No record, no read.* Without a policy record (and without a consequence class) the kernel reads nothing more and
      records no read, so existing plans are unchanged; a record saved concurrently with such a plan applies from the
      next plan on. With a record, every checked plan records a read of it, so a change before the commit decides again.
    - *A changed policy decision starts over (PE55).* When phase 2 decides a plan again and the policy now decides it
      differently (level, rule, version, or an approval appeared), the PostgreSQL kernel starts again from phase 1
      instead of committing the in-lock decision: what commits, and under which plan id, changed with it.
    - *The notice is an event of the plan's last step*, not a command of its own: `notice.raise` would be audited as the
      agent's command and could itself match a rule.
    - *Audit.* The approval request (`approval.request`) carries no policy decision; the commands an approval runs carry
      (`rule`, `RequireApproval`, approver); commands a rule let run carry (`rule`, `Allow`). A condition that fails leaves
      `Policy` null on the result (no level was reached).
    - *Gateway.* An approval whose stored command no surface offers is refused at the gateway (403, `contract.unknown-command`):
      the approver could not run it themselves. The scheduler's own record of a run is the one exception (decision 19).
    - *Every person role gets `approval.decide`*: the dev seed's Bookkeeping permission set ends with `approval.approve`,
      `approval.reject` and `notice.dismiss`; the Admin role has them through `*`.
11. **Review decisions (orchestrator, 2 Dec, logged on #194).** **Answered (orchestrator, 2 Dec): fail closed only
    for bank account data (decision 7 a); the other classes need a document source (b); proposal-only commands are not
    marked (c).** Consequence classes fail closed for agents and plugins
    (an absent or unvouched provenance counts as a document, so open question 2's "document source" became "anything
    not vouched"); no approval by the request's on-behalf-of; the queue reads open items only; a pending plan id is
    fingerprinted with its actor; a command id waits in one approval at most; approved commands run with the
    intersection of both people's scopes and keep the original on-behalf-of; scheduled occurrences wait as
    `awaiting-approval`; conditions without comprehensions or regular expressions, under a cost limit.
    **Approved-test change:** `PurchaseKernelParityTests` created vendor V with an IBAN as an agent; that now waits for
    approval (rule a), so the create runs as a person (`vendor-clerk`, not the default user, who sets the callback phone
    afterwards, #194 item 79). The bank account stays pending (P11), so the four-eyes steps and the parity check are
    unchanged. `vendor.request-bank-account-change` is proposal-only (c), so the agent requests in the Purchasing and
    Banking tests stay valid.
12. **Not black-box tested:** the evaluation cost limit (with comprehensions and regular expressions refused at save,
    no condition a person can save reaches it) and the bounded, per-tenant compiled-condition cache. Code review only.
13. **Review implementation choices (implementer, 2 Dec).**
    - *Cost limit.* Cel.NET 2.3.1 has no runtime cost limit, so the bound is static: a condition whose checked
      expression has more than 1,000 nodes is not evaluated (`policy.condition-failed`). Without comprehensions and
      `matches()` every node is evaluated at most once, so the work is linear in the condition and the payload.
    - *Queue index.* One synchronous projection row per approval or notice (`queue-item/{company}:{id}`, the same key as
      its stream), in the list index `approval.queue` partitioned by company and sorted by when it was raised. The time
      comes from the kernel's `queue.item-opened` event, which the kernel appends to the approval's or notice's own stream
      with its clock (bookkeeping, not shown as an event of the plan's steps), so simulate and execute show the same steps.
      It also carries the plan's policy decision, so a retried notice plan returns the first result on PostgreSQL too (a
      stored result there is rebuilt from the log). Not yet: a retried auto-run-silent plan on PostgreSQL returns `Policy`
      null (nothing in the log records its decision but the audit's `Allow`).
    - *One pending approval per command id.* A row per stored command id (`approval-command/{company}:{id}`) names the
      approval it was last stored in; a new plan is refused only while that approval is still pending.
    - *Scheduled occurrences.* The awaiting occurrence's stored plan keeps its `schedule.record-run` (Succeeded), which
      records the occurrence `succeeded` when the approval runs it, though later occurrences were recorded since. A
      rejected one is recorded `refused` by the scheduler's next poll. A run stream remembers its last 100 awaiting
      occurrences; an older one is no longer resolved (its records are refused).
14. **Residual risk (logged for Villem, #194).** Under decision 7 (b), an MCP or REST agent whose command carries no
    provenance can still change a party's address, VAT number or payment terms, or a resource's price, without
    approval: only a document source raises those. Bank account data fails closed (a). A company that wants more
    writes rules, e.g. `(agent, vendor.update, approval-required)`.
