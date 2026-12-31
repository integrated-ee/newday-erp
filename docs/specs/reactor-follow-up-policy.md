# Policy rules on sync-reactor follow-ups (#562)

**Goal.** Make the company's policy rules apply to commands that a sync reactor adds to a plan, with the same effect
as on the submitted commands. This covers approval and refusal. One example is the purchase and production orders that
an accepted planning proposal set creates. Today `PlanPolicy.Apply` (`src/NewDay.Kernel/Policies/PlanPolicy.cs`)
matches rules only against the submitted `plan.Commands`. Follow-ups are added later, inside `PlanRunner.Decide`, so
no rule and no consequence class ever sees them. A person with only `planning.propose` and `planning.approve` can
therefore create draft purchase orders that a rule on `purchase.create-order` was meant to hold. The gap is not
planning-specific: it applies to every sync-reactor follow-up.

**Status.** Draft by the orchestrator's spec agent, 5 Dec 2026, for Villem's approval. The decision to apply rules to
follow-ups is Villem's (comment on #562, 5 Dec 2026). The rest are the orchestrator's decisions under Villem's
delegation (5 Nov), logged on #194 with this spec's PR. Revised the same day after the spec review: majors M1–M5 and
minors 1–12, with the orchestrator's rulings. Ids `FP`.

**Issue.** #562, found in the review of #560 (MRP P3). It changes policy-engine decisions 5, 6, 8, 10 and 12, and the
reason rules of provenance-and-activity-log (its open question 5). These are amended in *Changes to other specs*.

**Design doc.** *Policies, audit and explainability*: "the most restrictive outcome of all matching policies". This
spec extends "all matching policies" to every command that the plan runs. On approval, the design doc's *Policy model*
gets one sentence: "A plan's level counts every command it runs, sync-reactor follow-ups included; an approval runs
only the follow-ups the approver saw."

**Not a decision rule.** This spec adds no decision-rule slot (#549, ADR 0041). Which commands the policy judges, and
what an approval may run, are kernel security semantics, the same for every company. They are not a business decision
that a company or an outside app may replace. The company's own choices stay in its policy record.

Country-neutral: nothing here names a country.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, records or a
typed error (`code`, field, rule, args). Every scenario is also simulated: the simulation returns the same decision and
steps and writes nothing (design rule 3).

## Terms

- **Submitted command**: a command in `plan.Commands`, as the caller sent it.
- **Follow-up**: a command that a sync reactor returned while the plan was decided, at any depth: a follow-up of a
  follow-up is a follow-up too.
- **Root** of a follow-up: the submitted command whose chain of reactions added it.
- **Approval-run step**: a command that `approval.approve` runs from the approval it approves (policy-engine decision
  8), or a follow-up of such a command, at any depth.
- **Final plan**: the submitted commands and their follow-ups, in the order `PlanRunner.Decide` runs them. A follow-up
  runs right after the step that triggered it. The stored commands of an approval run right after the
  `approval.approve` step and its own reactions.
- **Reactor output**: a follow-up as its reactor returned it, before defaulters and `[ClockDate]`.
- **Decided command**: a step's command after its defaulters and `[ClockDate]`, which is what the step ran and what the
  result's steps show.

## Decisions

1. **Rules apply to every command of the final plan, except approval-run steps (Villem, 5 Dec 2026; M5).** Each
   command has its ladder level computed with the same rule matching as a submitted command (policy-engine decision 4):
   exact command, then prefix, then `*`, then actor id, and the most restrictive among equals. This covers submitted
   commands and follow-ups at any depth, including follow-ups of governance commands. Consequence classes
   (policy-engine decision 7) apply to follow-ups in the same way. This replaces policy-engine decision 6's exemption,
   "follow-up commands of sync reactors (they are part of their trigger's decision)". The exemptions that stay:
   - commands of `ActorKind.System`, which rules never match, while consequence classes apply only with a document
     source;
   - the governance commands themselves, as submitted commands (`policy.update`, `approval.approve`,
     `approval.reject`, `notice.dismiss`, and the kernel's `approval.request`). As follow-ups they are refused
     (decision 2);
   - **approval-run steps**. They are the plan a person approved, and they are not judged again (policy-engine
     decision 8). The other commands of a plan that also approves something are judged as usual (FP39);
   - retries of committed commands.
2. **A governance command is never a follow-up (M4).** *(Also `policy.set-second-person`, #1107.)* A follow-up whose contract name is a governance command is
   refused `kernel.governance-not-follow-up` (rule `governance-not-follow-up`, arg `command`), on a step for it. This
   check runs before any hook of the step, in simulate and execute alike, in the same way as
   `kernel.step-up-in-follow-up`. Nothing of the plan is written. A reactor could otherwise approve, reject or change
   the policy as part of an ordinary command, outside both the policy and the person check. No shipped reactor returns
   one.
3. **A follow-up is judged in the submitter's policy context.** Rule matching uses the plan's context as for a
   submitted command:
   - the actor kind and actor id;
   - `sources` and `claimedSources` from the plan's provenance, by the same vouched or unvouched split (claims may only
     tighten);
   - for consequence classes, the same `namesDocument`.

   **Conditions see the reactor output (M3)**, just as a submitted command is judged as submitted, before its
   defaulters. `actor.kind` and `actor.id` are the submitter's. The follow-up's origin context (decision 11) only
   decides which reason its audit record carries. It never changes the policy decision.
   `payload` stays the reactor output; `derived` (#566) comes from the decided follow-up, after its defaulters
   (policy-order-totals decision 9).
4. **When and on what rules are evaluated (M2, M5, minor 3).** Follow-ups exist only once the plan has been decided.
   `PlanPolicy.Apply` therefore judges the commands of the decided outcome:
   - the submitted commands and every follow-up that the decision reached, approval-run steps excluded. When a step is
     refused, the follow-ups up to and including that step count: the refused step itself is judged;
   - **condition failures come first.** The first command, in final-plan order, whose matching rule's condition cannot
     be evaluated refuses the plan with `policy.condition-failed` (decision 9). Only when no condition fails are levels
     compared (decision 6);
   - the evaluation is the same pure call as today.

   **Reads.**
   - With a policy record, or a consequence class on a submitted command, the plan is decided first, as with neither:
     follow-ups exist only once it has been decided. `Apply` then reads the policy record and runs the decision-10
     checks on the same state view the plan was decided on, so they are read after deciding, not before (FPE10). Those
     checks are the retry of a plan that has an approval and one pending approval per command.
   - `Apply` also looks the policy record up before deciding, on the same state view, to know the wanted commands
     (#566, policy-order-totals decision 3).
   - With neither, the plan is decided first. When the final plan then yields any level (only a follow-up's
     consequence class can, without a record), the same decision-10 checks run on the same state view the plan was
     decided on, and their reads (the approval stream and the `approval-command` rows of the submitted commands) are
     recorded on the plan's first step. A retry of a plan that already waits therefore returns the stored decision and
     approval id, and stores nothing (FP36b).
   - When nothing yields a level, nothing more is read and the outcome is byte for byte today's (`Policy` null, the
     same read set). This holds when no facts rule applies (POT-P2); with one, the wanted steps' read sets gain their
     facts reads (the company record and the rate row) (#566).

   **What `Decide` hands to `Apply`.** `PlanOutcome` gains an internal, init-only `Lineage`: one entry per step
   reached, in step order. Each entry holds the reactor output (or the submitted command), the step index of its root
   (itself for a submitted command), whether it is a follow-up, and the approval id when it is an approval-run step. It
   is not on `ExecutionResult` or the wire. `Apply` judges the reactor outputs and stores the decided commands (decision
   7).
5. **Follow-up ids are not indexed (minor 1).** Reactors derive follow-up ids from the event and what they read
   (`ISyncReactor`). Only the submitted commands of a pending approval get `approval-command` rows (policy-engine
   decision 10), so `approval.command-already-pending` is about submitted commands only. If a second approval stores a
   follow-up with the same id as one in another approval (the same trigger, decided twice), both are stored. Once one
   commits, approving the other is refused `kernel.command-id-reused` (field `commandId`) on that follow-up, unless its
   reactor no longer derives it, in which case `approval.follow-ups-changed` comes first (decision 8). The approval
   stays pending and nothing of it commits.
6. **The plan's level is the most restrictive of all its judged commands.** On a tie, a submitted command names the
   decision before any follow-up: first the submitted commands in plan order, then the follow-ups in step order. A plan
   whose submitted commands already set the strictest level therefore gets exactly today's decision. When a follow-up
   sets the level, the decision says so:
   - `PolicyDecision` gains an init-only member `FollowUp`, of type `PolicyFollowUp(string Command, Guid CommandId,
     string FollowUpOf)`. It holds the follow-up's contract name, its command id, and the contract name of its root. It
     is null when a submitted command set the level, so every existing result is unchanged.
   - The wire `policy` gains `followUp` (`command`, `commandId`, `followUpOf`), and the generated contracts carry it.
   - `FollowUp` is part of the decision's equality. On PostgreSQL, "a changed policy decision starts over"
     (policy-engine open question 10, PE55) therefore also starts over when only the follow-up that set the level
     changed between the phases.
   - A command that a rule let run gets the audit decision (`rule`, `Allow`) whether it was submitted or a follow-up.
7. **A follow-up that needs approval holds the whole root plan (M1, M3).** The plan is stored as one pending approval,
   as for a submitted command (policy-engine decision 5), and nothing of it commits:
   - `approval.requested` keeps `steps` as today: the submitted commands as submitted.
   - It gains **`followUps`**: every follow-up of the proposal in step order, each a `ProposedStep` holding its contract
     name and its **decided command** (after defaulters, with its derived id). That is what the proposal showed the
     approver.
   - **`followUps` is always present on an approval stored after this change**: `[]` when the proposal has no
     follow-up, whatever caused the approval. Only a missing member, on an approval stored before this change, means
     "not recorded" (decision 8).
   - Its `decision` names the rule and, under `followUp`, the follow-up that caused it.
   - `ApprovalState` gains `FollowUps` (null only for an approval stored before this change), and the approval's read
     shows them, so the approver sees the commands that will run.
   - The stored follow-ups are sealed and erased exactly like the stored steps (`PersonalDataInventory`, personal-data
     decisions 12 (v) and (z)). A follow-up whose contract name does not resolve to exactly its own type fails loudly
     before anything is stored, in simulate and execute alike.
   - The queue item and the notice are unchanged: `commands` lists the submitted commands.
   - It gains **`facts`** (#566): the derived policy facts of the wanted steps (policy-order-totals decision 8).
   - **Step cap (minor 9).** Running an approval adds the `approval.approve` step to the plan. A proposal whose steps
     plus one exceed `CommandPlan.DefaultMaxSteps` is refused `kernel.invalid-plan` when it is requested, and no
     approval is stored, so an approval never holds a plan that cannot run.
8. **An approval runs only the follow-ups the approver saw (M1, M3, minor 2).** `approval.approve` runs the stored
   submitted commands with their ids, on today's state, as today (policy-engine decision 8). Their defaulters run again,
   as they do today, and a changed default of a *submitted* command is not compared. Their reactors derive the
   follow-ups again (a plugin's are read by today's rules: [wasm-plugin-host](wasm-plugin-host.md) WPH42). For each
   approval in the plan (a plan may approve more than one) the kernel compares that
   approval's approval-run follow-ups with its stored `followUps`. The reactions of the `approval.approve` step itself
   are not part of the comparison.
   - **Before each derived follow-up runs**, its reactor output goes through its defaulters, and the resulting decided
     command is compared with the approval's next stored follow-up. The comparison covers the contract name and the
     canonical input, command id included (`KernelJson.Canonical`, as `SamePlan` compares stored steps). When no stored
     follow-up is left, the change is `added`. When the two differ, it is `changed`.
   - **After the last approval-run step**, a stored follow-up that was not derived is `removed`.
   - A stored input is read as the stored steps are read. One that no longer reads as its command counts as `changed`.
   - On any difference, the `approval.approve` step is refused **`approval.follow-ups-changed`** before the differing
     follow-up's hooks run, and nothing is committed. The approval stays pending, as with any other refusal of an
     approval's run (PE45). The approver rejects it, and the requester makes a new plan with a new id, which shows the
     new follow-ups.
   - `[]` is compared like any other list: a follow-up that appears later is `added` (FP34b).
   - Only an approval stored before this change (no `followUps` member) skips the comparison. Its follow-ups run as
     derived now, as today.
   - **Facts (#566).** After each run step whose command id has stored facts, the facts are derived again and compared;
     a difference refuses the approve step `approval.facts-changed` (policy-order-totals decision 8).
   - Approval-run steps are not judged against the policy again (decision 1). The approver's gateway check
     (policy-engine decision 13) stays on the stored submitted commands only. Follow-ups need no scope of their own
     (planning decision 22), except a command about access or a person's data (erratum, 22 Dec 2026:
     [identity](slice-2/identity.md) I61).
9. **A refusal on a follow-up refuses the root.** A plan commits together or not at all, so:
   - a follow-up at **suggest-only** refuses the whole plan with `policy.suggest-only`, on a step for that follow-up,
     with args `command` (the follow-up) and `followUpOf` (its root). `Policy.Proposal` carries the whole plan as
     simulated;
   - a follow-up rule whose condition cannot be evaluated refuses with `policy.condition-failed` (rule = the rule's
     code), with the same `followUpOf` arg. Nothing runs, and `Policy` is null, as today when a condition fails.

   As today, these policy refusals come before the plan's own refusal of a step. An approval-required plan whose
   proposal is refused by its own rules returns that refusal, with `Policy` = the approval-required decision without an
   approval id, as `Apply` does today. No approval is stored (PE29).
10. **Consequence classes count follow-ups too.** A follow-up whose command type is marked is raised to approval
    required exactly as a submitted one, judged with the plan's provenance (decisions 1 and 3):
    - for an agent or a plugin, rule (a) or (b);
    - for the system, only with a document source;
    - for a person, never.

    The decision says `ConsequenceClass` true and names the follow-up. None of today's shipped follow-ups carries a
    consequence class (decision 15).
11. **Reasons: a follow-up is never refused for a missing reason, and it is audited with the nearest reason (minor
    7).**
    - A `[RequiresReason]` follow-up keeps today's rule: it is not refused when no reason is given (PV48 stays). The
      root's own marking decides whether the root needs a reason. A module that wants a reason for a plan marks its
      submitted command.
    - Its audit record carries the first reason found, in this order:
      1. the plan's provenance reason (it wins, PV46);
      2. the follow-up's own reason member, when it has one and it is filled;
      3. the reason member of the nearest ancestor up its chain that has one filled.

      This extends YE50 and YEE26 from direct follow-ups to every depth. A marked follow-up of an unmarked follow-up of
      a command with a reason member now gets that member's reason, where today it gets none.
    - Approval-run steps keep the approval's origin, as today.
    - Simulate and execute behave the same, since neither refuses a follow-up for a missing reason.
    - The agent rule ("an agent always says why") is unchanged: it checks the plan's context before anything runs.
12. **Recursion: follow-ups of follow-ups are follow-ups.** Every depth is judged (decision 1) and stored (decision 7).
    `followUpOf` always names the root, the submitted command, never an intermediate follow-up. The step cap
    (`kernel.invalid-plan`) is unchanged, apart from decision 7's extra step. The step-up rule
    (`kernel.step-up-in-follow-up`) and the add-only rule are unchanged.
13. **Determinism and simulate parity (design rules 2 and 3).** The decision is a pure function of the plan, the
    context and the state. Reactors and defaulters are pure. Follow-up ids are derived from the event and what the
    reactor read. The same plan on the same state therefore gives the same follow-ups, the same `Policy` (with
    `followUp`), the same stored `followUps` and the same approval id. Simulate runs the same path and returns all of
    these without writing. The comparison in decision 8 runs in a simulated `approval.approve` too.
    - On PostgreSQL, phase 2 decides the plan again, and decision 6's equality applies.
    - Every read a reactor or a defaulter made is in its step's read set. A concurrent change to what a follow-up was
      derived from therefore makes the commit decide again, so a stale follow-up never commits under an approval.
14. **No new scope, no new command.** The change is in:
    - `PlanPolicy.Apply`;
    - `PlanRunner.Decide`: the governance refusal, the comparison, the chain's reason and `Lineage`;
    - `PlanOutcome`, `PolicyDecision`, `ApprovalRequested` and `ApprovalState`;
    - the wire `policy`.

    There is no migration: `followUps` and `followUp` are new members, absent on events already stored.
15. **Shipped sync reactors that rules can now reach (minor 8).** None of them changes behaviour without a policy
    record or a rule that matches their follow-ups. With a matching rule (exact, prefix or `*`), their follow-ups are
    now judged:

    | Module | Reactor | Submitted command (event) | Follow-ups | Notes |
    | --- | --- | --- | --- | --- |
    | Finance | `CompanyHandlers.PeriodReactor` | `company.open-fiscal-year` (`FiscalYearOpened`) | 12 × `period.open` | Depth 2 via TaxReturns below |
    | Finance | `SetupPackHandlers.StepReactor` | `countrypack.apply` (person), `countrypack.apply-additions` (system, add-only) | The pack's setup steps: `account.create`, `account.update`, dimensions, posting groups, tax categories and rates, `number-series.define`, general posting setup, tax treatment mappings; from `Localization.EU` a `schedule.create` | The system's additions plans: no rule applies |
    | Ledger | `LedgerPackSetup` | the same two | `ledger-setup.set` (`[RequiresReason]`, no member) | Not refused for a reason (decision 11) |
    | Payments | `PaymentPackSetup` | the same two | `payment-setup.set` | |
    | Ledger | `YearEndHandlers.CloseReactor` | `year-end.close` | `period.close` | |
    | Ledger | `YearEndHandlers.ReopenReactor` | `year-end.reopen` (reason member) | `period.reopen` (`[RequiresReason]`), `year-end.reverse-closing` | Audited with the reopen's reason, as today |
    | TaxReturns | `PendingReversalReactor` | `period.open`, `period.reopen`, `period.soft-close`, also as follow-ups | `vat.post-settlement-reversal` | Reached at depth 2 from `company.open-fiscal-year` and `year-end.reopen` |
    | Projects | `BillingHandlers.Reactor` | `project.invoice-time-and-expenses`, `project.invoice-billing-plan` (`ProjectBillingRequested`) | `sales.post-invoice` | Line texts come from the decision rule `projects.invoice-line-text` (sealed names, #508), so a renamed resource makes a pending approval stale |
    | Contracts | `BillingHandlers.Reactor` | `contract.run-billing`, `contract.bill-period` (`ContractBillingRequested`) | `sales.post-invoice` per period | |
    | Planning (after #560 merges) | `AcceptanceReactor` | `planning.accept-proposals` (person) | `production.create-order` per production proposal, `purchase.create-order` per vendor group; since #610 `production.change-order` per production change proposal and `purchase.change-order` per changed purchase order | The case of #562 |
    | Kernel.Testing | `WarningFixtureModule` | `warnfx` deposits | `warnfx` deposits | Test fixture only |

    None of these follow-up commands carries a consequence class today, so the change does not touch a company without
    rules. **Companies with catch-all rules** see two effects:
    - **Stricter.** A catch-all such as `(agent, *, suggest-only)`, `(person, *, approval-required)` or `(agent,
      finance.*, …)` now reaches these follow-ups. For example, `(agent, *, suggest-only)` with an exception `(agent,
      year-end.close, auto-run-silent)` now refuses the agent's year-end close, because its `period.close` follow-up
      matches only `*` (FP64). This is intended: the catch-all says that nothing else runs.
    - **More audit.** A catch-all auto-run rule such as `(agent, *, auto-run-silent)` now also records (`rule`,
      `Allow`) on every follow-up's audit record, where today follow-ups carry no decision (FP66).

    **Release note:** "Policy rules now also apply to the commands that other commands add, such as the periods of a
    new fiscal year, setup pack steps, invoices posted by billing and orders created from planning. If your rules
    have a catch-all (`*` or a prefix), add exceptions for these commands where they should still run by themselves.
    Their audit records now show the rule that let them run."
16. **The approval request's audit is unchanged.** `approval.request` carries the proposal's warnings, follow-ups'
    included, as today (command-warnings decision 15).

## Givens

- **G-PAY.** The policy-engine test module `pay-test` and its actors: Ann and Ben are persons signed in now, Bot is
  agent `agent-1` acting for Ann with provenance reason "pay rent", Plug is a plugin, and there is the system. The
  module is extended with:
  - `pay-test.batch(entries[{account, amount, reference?}], correct?, changeBankIban?)` emits
    `pay-test.batch-requested` into `pay-test.batch/{commandId}`. Its sync reactor adds, in order:
    - one `pay-test.pay` per entry whose account is not held, with id `DerivedIds.For(tenant, "pay-test-batch",
      batchId, i)`. The account is the entry's, or the target of the entry account's forward record when one is set.
      The reference is the entry's (null when absent);
    - when `correct` is true, `pay-test.correct` (marked `[RequiresReason]`, no member; emits a note);
    - when `changeBankIban` is set, `pay-test.change-bank(party = the first entry's account, iban = changeBankIban)`
      (consequence class bank account). The scenarios use the test IBAN `XX00 TEST 0000 0001`.
  - `pay-test.relay(account, amount, correct?, reason?)`, marked `[RequiresReason(Member = reason)]`, emits
    `pay-test.relayed`. Its reactor adds one `pay-test.batch` with that one entry and `correct`, with a derived id. The
    chain is relay → batch → pay, depth 2.
  - `pay-test.set-forward(account, to?)` saves record `pay-test.forward/{account}`, or clears it when `to` is null.
  - `pay-test.set-hold(account, held)` saves record `pay-test.hold/{account}`.
  - `pay-test.set-default-reference(account, reference?)` saves record `pay-test.default-reference/{account}`. A
    **defaulter** on `pay-test.pay` fills a null `reference` from it. This stands in for a purchase price that a
    defaulter fills on `purchase.create-order`.
  - `pay-test.escalate(approvalId)` emits `pay-test.escalated`. Its reactor returns `approval.approve(approvalId)`.

  The batch reactor reads the forward and hold records, and the defaulter reads the default-reference record, so
  all three are in the read set. No default reference, hold or forward exists unless a scenario sets one.
- **G-RULES.** Rules are written `code (kind, command, level, condition?)`.

## Scenarios

### 1. Rules on follow-ups

| Id | Given | When | Then |
| --- | --- | --- | --- |
| FP1 | G-PAY, no policy record | Bot `pay-test.batch` [A 10.00, B 20.00] | Commits as today: `pay-test.batch-requested`, two `pay-test.paid` with R-1 and R-2. `Policy` null. The read set has no policy record, approval stream or `approval-command` row |
| FP2 | `fu-silent (agent, pay-test.pay, auto-run-silent)` | the same | Commits. `Policy` is auto-run-silent with rule `fu-silent`, policy version 1, and `followUp` = (`pay-test.pay`, A's payment id, `pay-test.batch`). The audit of each payment has (`fu-silent`, `Allow`); the batch's audit has no decision |
| FP3 | `fu-notice (agent, pay-test.pay, auto-run-with-notice)` | the same | Commits with `notice.raised` (rule `fu-notice`, `commands` [`pay-test.batch`]). `Policy.NoticeId` is set and `followUp` names A's payment |
| FP4 | `fu-approve (agent, pay-test.pay, approval-required, payload.amount >= 1000.0)` | Bot `pay-test.batch` [A 10.00, B 1500.00] | Not committed. The steps show the batch, both payments and the previews R-1 and R-2. `approval.requested` has `steps` [`pay-test.batch` with its id], `followUps` [`pay-test.pay` A 10.00, `pay-test.pay` B 1500.00, as decided, with their derived ids], rule `fu-approve`, and `followUp` = (`pay-test.pay`, B's payment id, `pay-test.batch`). Pending; nothing drawn |
| FP5 | FP4's rule | Bot `pay-test.batch` [A 10.00, B 20.00] | Commits. `Policy` null: the condition is false for both, and no other rule matches |
| FP6 | `fu-suggest (agent, pay-test.pay, suggest-only)` | Bot `pay-test.batch` [A 10.00] | Refused `policy.suggest-only` (rule `fu-suggest`, args `command` `pay-test.pay`, `followUpOf` `pay-test.batch`) on a step for A's payment id. Nothing written, R-1 not drawn. `Policy.Proposal` shows the whole plan |
| FP7 | `p-approve (person, pay-test.pay, approval-required)` | Ann `pay-test.batch` [A 10.00]; Ben approves | Ann's batch waits for approval. Ben's approval commits it as Ann (on behalf of nobody), and the audit of the batch and the payment has (`p-approve`, `RequireApproval`, approver Ben) |
| FP8 | `fu-ref (agent, pay-test.pay, approval-required, payload.reference.startsWith('INV'))` | Bot `pay-test.batch` [A 10.00, no reference] | Refused `policy.condition-failed` (rule `fu-ref`, arg `followUpOf` `pay-test.batch`). `Policy` null. Nothing written |
| FP8b | `fu-ref` (FP8), and A has default reference `INV-1` | the same | Refused `policy.condition-failed`: the condition sees the reactor output, whose reference is null, not the defaulted `INV-1` (decision 3) |
| FP9 | `b-notice (agent, pay-test.batch, auto-run-with-notice)` and `p-approve (agent, pay-test.pay, approval-required)` | Bot `pay-test.batch` [A 10.00] | Approval required, rule `p-approve`, `followUp` names A's payment |
| FP10 | `b-approve (agent, pay-test.batch, approval-required)` and `p-approve (agent, pay-test.pay, approval-required)` | the same | Approval required, rule `b-approve`, `followUp` null: on a tie a submitted command names the decision |
| FP11 | `all (agent, *, suggest-only)` and `b-ok (agent, pay-test.batch, auto-run-silent)` | the same | Refused `policy.suggest-only` (rule `all`) naming `pay-test.pay`, `followUpOf` `pay-test.batch`: the payment matches only `*` |
| FP12 | `(agent, pay-test.pay, suggest-only)` | the system runs `pay-test.batch` [A 10.00] | Commits, `Policy` null: rules never match the system |
| FP13 | No policy record | Bot `pay-test.batch` [A 10.00] with `changeBankIban` `XX00 TEST 0000 0001` and a source of kind `email`; then Ann the same with a new plan id | Bot: approval required, `ConsequenceClass` true, `followUp` names `pay-test.change-bank`, and nothing is committed. Ann: commits, `Policy` null (a person is not raised) |
| FP14 | No policy record | Bot the same with no provenance source (an MCP agent) | Approval required, `ConsequenceClass` true (rule a fails closed, as PE35) |
| FP15 | `fu-approve` (FP4) | Bot `pay-test.batch` [A 1500.00, B −5.00] | Refused `pay-test.amount-not-positive` on B's payment. `Policy` = approval-required, rule `fu-approve`, approval id null, `followUp` names A's payment, as `Apply` does today. No approval stored (PE29) |
| FP16 | `fu-suggest` (FP6) | Bot `pay-test.batch` [A 10.00, B −5.00] | Refused `policy.suggest-only` naming A's payment: the policy refusal comes first, as for submitted commands |
| FP17 | `fu-suggest (agent, pay-test.pay, suggest-only)` and `fu-ref2 (agent, pay-test.pay, approval-required, payload.reference.startsWith('INV'))` | Bot `pay-test.batch` [A 10.00 reference `INV-1`, B −5.00 no reference] | Refused `policy.condition-failed` (rule `fu-ref2`) on B's payment, B's step being the refused one: condition failures in final-plan order come before levels (decision 4) |
| FP18 | G-PAY | Ben `pay-test.escalate` of any approval id | Refused `kernel.governance-not-follow-up` (rule `governance-not-follow-up`, arg `command` `approval.approve`) on a step for the follow-up. Nothing written; the approval, if any, is unchanged |
| FP19b | `note-suggest (agent, pay-test.note, suggest-only)`; second case `note-approve (agent, pay-test.note, approval-required)` | Bot submits [`pay-test.pay` A −5.00, `pay-test.note`] | Refused `policy.suggest-only` (rule `note-suggest`, arg `command` `pay-test.note`, no `followUpOf`) on the note's step, though the plan stops at the payment. Nothing written. Second case: refused `pay-test.amount-not-positive` on the payment; `Policy` = approval-required, rule `note-approve`, approval id null, `followUp` null, as PE29. No approval stored (FPE8) |

### 2. Recursion

| Id | Given | When | Then |
| --- | --- | --- | --- |
| FP20 | `p-approve (agent, pay-test.pay, approval-required)` | Bot `pay-test.relay` A 10.00 | Approval required. `followUps` [`pay-test.batch`, `pay-test.pay`] in step order. `followUp` = (`pay-test.pay`, its id, `followUpOf` `pay-test.relay`): the root, not the batch |
| FP21 | `b-suggest (agent, pay-test.batch, suggest-only)` | Bot `pay-test.relay` A 10.00 | Refused `policy.suggest-only` naming `pay-test.batch`, `followUpOf` `pay-test.relay`. Nothing written |
| FP22 | `po (person, period.open, approval-required)`; the shipped catalog. Fiscal year 2026 (calendar months) with every period closed, and one pending settlement reversal of a return for December 2026 (filing 1) settled on 2026-12-31 | Ann `company.open-fiscal-year` starting 2027-01-01 | Approval required, rule `po`, `followUp` names the first `period.open`. `followUps` in this order: `period.open` 2027-01-01–2027-01-31, `vat.post-settlement-reversal` of that return (its derived id; it would post on 2027-01-01), then `period.open` for February to December 2027, month by month. That is 13 follow-ups. Nothing committed |

### 3. Approving and re-running

| Id | Given | When | Then |
| --- | --- | --- | --- |
| FP30 | FP4 | Ben `approval.approve` | `approval.approved`, then `pay-test.batch` with its original id, `pay-test.batch-requested`, and the two payments with the stored derived ids, drawing R-1 and R-2. The audit of all three: actor Bot, on behalf of Ann, (`fu-approve`, `RequireApproval`, approver Ben) |
| FP31 | FP4, then Ann `pay-test.set-forward` B → C | Ben approves | Refused `approval.follow-ups-changed` (field `approvalId`, rule `approved-follow-ups-unchanged`, args `command` `pay-test.pay`, `change` `changed`). Still pending, nothing drawn. Ben rejects it (`not-needed`). Bot makes a new plan with a new id, which goes to a new approval whose `followUps` pay C |
| FP31b | FP4, then Ann `pay-test.set-default-reference` B `INV-9` | Ben approves | Refused `approval.follow-ups-changed` (`changed`, `command` `pay-test.pay`): the reactor output is the same, but the decided payment now carries reference `INV-9`, which the approver did not see. In the same way, a purchase price that a defaulter fills on a planning order and that changes before approval makes the approval stale |
| FP31c | `b-approve (agent, pay-test.batch, approval-required)`; Bot submits `pay-test.batch` [A 10.00 reference `R`]: approval with `steps` [the batch]; then Ann sets A's default reference | Ben approves | Commits, paying A with reference `R`: the payment's reference was given, so the default does not apply. A changed default of a *submitted* command is not compared (decision 8, policy-engine decision 8) |
| FP32 | FP4, then Ann sets forward B → C and clears it again | Ben approves | Commits as FP30: the follow-ups are compared by content, not by the versions read |
| FP33 | `b-approve`, Bot `pay-test.batch` [A 10.00]: approval with `followUps` [A's payment]; then Ann sets forward A → C | Ben approves | Refused `approval.follow-ups-changed`: the comparison applies whatever caused the approval |
| FP34 | An `approval.requested` stored before this change (no `followUps` member) for Bot's batch [A 10.00] | Ben approves | Commits, and the follow-up derived now runs with no comparison |
| FP34b | `b-approve`; Ann `pay-test.set-hold` A true; Bot `pay-test.batch` [A 10.00] | the approval is stored; then Ann sets the hold on A to false; Ben approves | The approval stores `followUps` `[]`. Ben's approval is refused `approval.follow-ups-changed` (`added`, `command` `pay-test.pay`). Still pending, nothing drawn |
| FP34c | `b-approve`; Bot `pay-test.batch` [A 10.00, B 20.00]: approval with two follow-ups; then Ann holds B | Ben approves | Refused `approval.follow-ups-changed` (`removed`, `command` `pay-test.pay`), found after the last approval-run step |
| FP35 | FP4; then Ann `policy.update` to `(agent, pay-test.pay, suggest-only)` | Ben approves | Commits as FP30: approval-run steps are not judged again |
| FP36 | FP4 | Bot retries the same plan | The same approval id, still pending, with `ResultSteps` shown again. One `approval.requested` |
| FP36b | FP13 (Bot's approval, no policy record) | Bot retries the same plan | The same approval id, still waiting, and one `approval.requested` in the log. The retry's read set has the approval stream (decision 4) |
| FP37 | FP4 | Ann `approval.approve` | `approval.self-approval`: the follow-up changes nothing in four-eyes |
| FP38 | `fu-approve`, Bot (for Ann) `pay-test.relay` B 1500.00, approval stored | Ben approves | `approval.approved`, then the relay, the batch and the payment with the stored ids: three audit records with approver Ben |
| FP39 | FP4; `ben-pay (person, pay-test.pay, suggest-only)` and `ben-note (person, pay-test.note, auto-run-with-notice)` | Ben submits [`approval.approve` of FP4's approval, `pay-test.note`] | Commits: `approval.approved`, the batch and both payments (not judged, so `ben-pay` does not refuse them), then the note. `notice.raised` rule `ben-note`, `Policy.followUp` null |
| FP39b | FP4 and another pending approval P2 (Bot's batch [D 1500.00], `fu-approve`); then Ann sets forward D → E | Ben submits [`approval.approve` FP4, `approval.approve` P2] | Refused `approval.follow-ups-changed` on the second approve step (the comparison is per approval). Both stay pending; nothing drawn |
| FP39c | Two pending approvals whose stored follow-ups share one derived id (the same trigger requested twice under two plan ids) | Ben approves the first, then the second | The first commits. The second is refused `kernel.command-id-reused` (field `commandId`) on that follow-up and stays pending (decision 5) |
| FP39d | `fu-approve`, the step cap at 10, Bot `pay-test.batch` with 9 entries, one of 1500.00 | — | 10 steps decided. Refused `kernel.invalid-plan` at request time, because running the approval would take 11 steps. No approval stored (decision 7) |

### 4. Reasons

| Id | Given | When | Then |
| --- | --- | --- | --- |
| FP40 | No policy record | Ann, no reason, `pay-test.batch` [A 10.00] with `correct` | Commits. `pay-test.correct` is not refused, and its audit has no reason (PV48 unchanged) |
| FP41 | the same | Ann, provenance reason "month end", the same | `pay-test.correct`'s audit reason is "month end" |
| FP42 | the same | Ann, no context reason, `pay-test.relay` A 10.00 with `correct` and reason member "duplicate" | `pay-test.correct` (depth 2, under the unmarked batch) is audited with "duplicate". Today it would have no reason |
| FP43 | the same | Ann, provenance reason "month end", the same relay with reason member "duplicate" | `pay-test.correct`'s audit reason is "month end" (the context's reason wins, PV46) |
| FP44 | the shipped catalog, a person, no reason | `countrypack.apply` of a pack that sets the ledger setup | Commits as today: `ledger-setup.set` is not refused |
| FP45 | the same | simulate FP40 | The same steps. No `kernel.reason-required` warning for the follow-up |

### 5. Simulate, concurrency, replay, personal data

| Id | Given | When | Then |
| --- | --- | --- | --- |
| FP50 | each of FP2, FP3, FP4, FP6, FP13, FP18, FP20 | simulate | The same `Policy` (level, rule, version, approval id, notice id, `followUp`) and the same steps, or the same refusal. Nothing written |
| FP51 | FP31 before Ben acts | simulate Ben's approval | Refused `approval.follow-ups-changed`. Nothing written |
| FP52 | `fu-approve`, PostgreSQL | Ann sets forward B → C between phase 1 and phase 2 of Bot's batch [A 10.00, B 1500.00] | The plan is decided again, because the batch reactor read the forward record and it changed (decision 13, read sets; FPE1). `followUp` names B's payment by its derived id, which does not depend on the account. The stored `followUps` pay C |
| FP53 | FP4, PostgreSQL, two kernels | Ben approves while Ann sets forward B → C | Either the approval commits paying B (the forward is set after it), or it is refused `approval.follow-ups-changed`. It never commits a payment to C under the approval |
| FP54 | FP4, FP30 | Replay the log | Identical approval state, `followUps` included, on both kernels |
| FP55 | `inv-approve (person, sales.post-invoice, approval-required)`; a project whose billing setting names persons on invoice lines (#508); resource R (a person) with time entries | Ann `project.invoice-time-and-expenses`; then R is erased while the approval waits; then Ben approves | The approval's stored follow-up seals R's name for R (decision 7). After the erasure, the approval's read shows the erased placeholder and the erasure covers the approval stream. Ben's approval is refused `approval.follow-ups-changed` (`changed`, `command` `sales.post-invoice`), and nothing naming R is committed |

### 6. Shipped modules

FP60–FP62 land after #560 (planning P3) merges.

| Id | Given | When | Then |
| --- | --- | --- | --- |
| FP60 | `po-approve (person, purchase.create-order, approval-required)`; a saved set with one production and one purchase proposal | Ann `planning.accept-proposals` | Approval required, rule `po-approve`, `followUp` = (`purchase.create-order`, its derived id, `planning.accept-proposals`). `followUps` holds [`production.create-order`, `purchase.create-order`]. The set stays saved; no order exists |
| FP61 | FP60 | Ben approves | The set is accepted, and both orders are created as drafts with the stored ids. The audit has approver Ben |
| FP62 | FP60, then another set at the same location accepted | Ben approves | Refused `planning.proposals-superseded` (the plan's own rule, decided on today's state). Still pending |
| FP63 | `inv-approve (person, sales.post-invoice, approval-required)`, a billable contract | Ann `contract.run-billing` | Approval required, `followUp` names `sales.post-invoice`, `followUpOf` `contract.run-billing`. No invoice number drawn |
| FP64 | `yc (agent, *, suggest-only)`, `yc-ok (agent, year-end.close, auto-run-silent)` | Bot `year-end.close` | Refused `policy.suggest-only` naming `period.close`, `followUpOf` `year-end.close` (decision 15) |
| FP65 | The shipped catalog, no policy record | Every existing scenario suite with sync reactors (year-end, setup packs, billing, durable filing answer, planning) | Unchanged |
| FP66 | `any (agent, *, auto-run-silent)` | Bot `year-end.close` | Commits. The audit of `year-end.close` and of its `period.close` both carry (`any`, `Allow`). Today only the first does |

## Error codes

| Code | Field | Rule | Args | Suggests | New? |
| --- | --- | --- | --- | --- | --- |
| `approval.follow-ups-changed` | `approvalId` | `approved-follow-ups-unchanged` | `command`: for `changed` and `added` the derived follow-up's contract name, for `removed` the stored one. `change`: `added`, `removed` or `changed` | `approval.reject` | New |
| `kernel.governance-not-follow-up` | — | `governance-not-follow-up` | `command` (the governance command) | — | New |
| `policy.suggest-only` | — | the rule's code | `command`; **new** `followUpOf` when the command is a follow-up | — | Arg added |
| `policy.condition-failed` | — | the rule's code | **new** `followUpOf` when the command is a follow-up | — | Arg added |
| `kernel.command-id-reused` | `commandId` | `idempotency-key-unique` | — | — | Unchanged; now also for a follow-up an earlier approval committed (decision 5) |
| `kernel.step-up-in-follow-up` | — | `step-up-not-follow-up` | — | — | Unchanged |
| `kernel.invalid-plan` | — | — | — | — | Unchanged; now also when an approval's run would exceed the cap (decision 7) |

Messages in plain words:
- `approval.follow-ups-changed`: "The commands this approval would run are no longer the ones you saw: pay-test.pay
  changed. Reject this approval and ask for a new one."
- `policy.suggest-only` on a follow-up: "For this actor, purchase.create-order is a suggestion only (rule
  po-suggest). planning.accept-proposals adds it, so planning.accept-proposals cannot run either. Someone whom the
  rules allow has to run these commands, or an admin changes the rule."
- `kernel.governance-not-follow-up`: "approval.approve runs only when a person asks for it, never as a command that
  another command adds."

## What simulate shows

- The same `Policy` as execute: level, rule, policy version, consequence class, approval or notice id, and `followUp`
  naming the follow-up that set the level and its root.
- The whole final plan as steps (the proposal), follow-ups included as decided, with previewed numbers. For
  suggest-only, the same in `Policy.Proposal`.
- For an approval-required plan, the approval it would store, with `followUps` (`[]` when none). Nothing is stored.
- For `approval.approve`, the stored commands and their follow-ups as derived now, or `approval.follow-ups-changed`
  when they differ from the stored ones.
- The same refusals as execute: `kernel.governance-not-follow-up`, `policy.condition-failed`, and `kernel.invalid-plan`
  for an approval that could not run.
- No warning about a follow-up's missing reason, because execute refuses none (decision 11).

## Invariants (property tests)

| Id | Property |
| --- | --- |
| FP-P1 | **No command commits above its ladder level, follow-ups included.** This extends PE-P1 to random reactor trees (depth 0–3). Every committed step that is not an approval-run step, submitted or follow-up, has a level that the test computes on its own from the reactor output: an auto-run level when an agent ran it directly. Every approval-run step committed through a person's approval. No step at suggest-only ever commits |
| FP-P2 | **An approval commits exactly what was stored.** For random approve, reject, retry and state changes, an approval stored after this change commits its stored submitted commands and exactly its stored `followUps` (name, id, canonical decided input, in order; `[]` means none), or nothing. Only an approval without the `followUps` member runs follow-ups without comparison |
| FP-P3 | **Simulate equals commit.** The same `Policy` (with `followUp`) and the same steps |
| FP-P4 | **No level, no change.** When no command of the final plan yields a level, the outcome (steps, events, read sets, `Policy` null) equals the outcome with follow-ups not judged |
| FP-P5 | **Deterministic.** Deciding the same plan on the same state twice gives the same `Policy`, the same stored `followUps` and the same approval id |
| FP-P6 | **Replay.** Replaying the log rebuilds identical approval state, `followUps` included |
| FP-P7 | **No governance follow-up commits.** For random reactor trees whose reactors may return governance commands, no governance command ever commits as a follow-up |

FP-P1 to FP-P3 run on both kernels, PostgreSQL with fewer iterations.

## Changes to other specs

- **slice-4/policy-engine.md.**
  - Decision 5 gains that a follow-up's level counts, and the step-cap check of decision 7 here.
  - Decision 6 loses "follow-up commands of sync reactors (they are part of their trigger's decision)". It says
    instead that follow-ups are judged, except approval-run steps, and that a governance command is never a follow-up.
  - Decision 8 gains the follow-up comparison (decision 8 here). "The stored commands are not checked against the
    policy again" now covers their follow-ups.
  - Decision 10 gains that its checks also run when only a follow-up yields a level, and that follow-up ids are not
    indexed.
  - Decision 12 gains `followUp` on `PolicyDecision` and on the wire `policy`.
  - Open question 10 ("a changed policy decision starts over") compares `followUp` too.
- **provenance-and-activity-log.md.** Open question 5 and PV48: follow-ups are still not refused for a missing reason.
  Their audit reason follows decision 11 at any depth.
- **year-end-close.md** YE50 and YEE26: unchanged in effect. The rule now also covers deeper follow-ups.
- **invoice-line-person-names.md** IL35 and its decision on "a plan held for approval": an approval whose stored
  `sales.post-invoice` follow-up now gets other texts, because the person-name setting changed, is refused
  `approval.follow-ups-changed` and stays pending (erratum ILE21; the orchestrator's ruling, 5 Dec 2026).
- **planning.md** decision 22: follow-ups still need no scope, but company rules on `production.create-order` and
  `purchase.create-order` now hold or refuse an acceptance. This closes #560's note "until that is decided".
- **docs/system/components/Kernel.md**: *Policies and approvals* and *A follow-up audited with its command's reason*.
  **docs/system/reference**: regenerated for `PolicyDecision.followUp`, `approval.requested.followUps` and the new
  errors.

## Not covered

- ~~**A condition over an order's total.**~~ Done by #566 ([policy-order-totals](policy-order-totals.md)):
  conditions read `derived.netTotal` and `derived.netTotalBase`.
- **Scopes for follow-ups.** The gateway still checks only the submitted commands for the caller, and the stored
  submitted commands for the approver (planning decision 22, policy-engine decision 13), and there also what decision 8
  names. Rules are the company's tool to hold follow-ups.
- **Partial approval.** An approval holds or runs the whole plan. Approving only some of an acceptance's orders means
  accepting fewer proposals in a new plan.
- **Marking an approval stale.** A refused `approval.approve` writes nothing, so the approval stays pending until a
  person rejects it. An automatic "stale" status, and showing it in the queue, are not in this spec.
- **Inputs that change by themselves.** Follow-ups are compared as decided (decision 8). A follow-up whose defaulters
  read changing master data therefore makes a waiting approval stale when that data changes: for example a due date
  from payment terms, a purchase price, or a `[ClockDate]` member approved on another day. This is intended, because the
  approver saw the old values, but such approvals must be requested again. No shipped follow-up has a `[ClockDate]`
  member today.
- **The rule editor, the queue and the approval UI** showing follow-ups. The data is there: `followUps` and `followUp`.
- **Async reactors.** The commands they issue after commit are plans of their own. The policy judges those as
  submitted commands of whichever actor runs them, as today.

## Errata found by the tests (test author, 5 Dec 2026)

The orchestrator ruled on these questions from the tests (#562, PR #565). Scenario ids are unchanged.

- **FPE1 (FP52).** A follow-up's derived id comes from the trigger and the entry's index (G-PAY), not from the account.
  Forwarding B to C therefore leaves `followUp` unchanged. The plan is decided again because of its read set: the batch
  reactor read `pay-test.forward/B`, which changed between the phases (decision 13). It is not decided again because the
  decision changed (decision 6). In FP52 the forward record does not exist yet when the reactor first reads it, so
  that read of a missing record must be in the read set too. FP52's wording is changed to match.
- **FPE2 (FP39d, decision 7).** The step cap is the kernel's configured plan limit (`MaxSteps`, by default
  `CommandPlan.DefaultMaxSteps`). A proposal whose steps plus one exceed it is refused `kernel.invalid-plan` when it is
  requested. FP39d's "step cap at 10" is a kernel configured with `MaxSteps` 10.
- **FPE3 (FP39c, decision 5).** Two pending approvals cannot hold the same submitted command
  (`approval.command-already-pending`, PE61). So "the same trigger requested twice" means two different submitted
  commands whose reactors derive the same follow-up id. The tests use two `pay-test.relay` commands with the same
  `batchKey`, a test-only member: the relay's batch id is then derived from the key, not from the relay's id. The
  result is as stated: the first approval commits, and the second is refused `kernel.command-id-reused` (field
  `commandId`) on the shared follow-up and stays pending.
- **FPE4 (decision 2).** A governance command that is also a step-up command (`policy.update`) is refused
  `kernel.governance-not-follow-up` as a follow-up, not `kernel.step-up-in-follow-up`. The governance check comes
  first.
- **FPE5 (decision 6, ties).** Only a matching rule or a consequence class sets a command's level. A submitted command
  that matched nothing does not set the plan's level, so it does not name the decision on a tie. When only follow-ups
  set the level, `followUp` names the first of them in step order, even if an unmatched submitted command counts as
  auto-run silent.
- **FPE6 (G-PAY).** A held entry means the entry's own account. The batch reactor adds no payment for an entry whose
  account is held, whatever that account forwards to.
- **FPE7 (G-PAY, test-only members).** For the property tests, `pay-test.relay` also has `hops` (a relay of a relay,
  for depth 3), and `pay-test.escalate` has `kind` (`approve`, `reject`, `policy`, `dismiss`, `request`), which names
  the governance command its reactor returns (FP-P7). Neither member changes a scenario.
- **FPE8 (FP19b, decisions 6 and 9).** The submitted commands are always judged, including those the plan never
  reaches because an earlier step is refused. A suggest-only rule on such a command refuses the plan with
  `policy.suggest-only` on that command's step, before the plan's own refusal; an approval-required rule on it is the
  plan's decision, without an approval id and with no approval stored (PE29). FP19b is added to pin this.
- **FPE9 (decision 7, assumption).** The step cap is checked when the approval is requested, and the approve step then
  counts only itself. That is safe only while no shipped module sync-reacts to `ApprovalApproved`, since such a
  reactor would add follow-ups to the approve plan that the cap never counted. An architecture test enforces it
  (`ReactorFollowUpPolicyArchitectureTests`); a module that needs such a reactor must first make the cap count them.
- **FPE10 (decision 4, reads).** Decision 4 said that with a policy record, or a consequence class on a submitted
  command, the policy record is read and the decision-10 checks run before deciding. Follow-ups exist only once the
  plan is decided, so both are read after deciding, on the same state view. Decision 4 is reworded to match; the
  outcome of every scenario is unchanged.

**Note (#566).** [policy-order-totals](policy-order-totals.md) amends decisions 3, 4, 7 and 8 and *Not covered*
(derived policy facts); see its *Changes to other specs*.
