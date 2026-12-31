# An agent prepares a general journal, its person approves it (#1105)

**Goal.** An agent sends a general journal. Nothing is posted: the journal waits in the queue. The person the agent acts
for opens it, sees the lines and the effect, and approves it. Only then is it posted.

**Status.** The direction is Villem's (31 Dec 2026): the agent prepares, the person approves. Villem approved this spec in
advance the same day. It changes two rules that hold today:

| Today | Changes to |
| --- | --- |
| [month-end](slice-4/month-end.md) decision 16, G52: an agent is refused `journal.post` and `journal.reverse` | They wait for a person's approval (decision 1) |
| [policy-engine](slice-4/policy-engine.md) decision 8, [approval-review-card](approval-review-card.md) decision 11: nobody approves their own agent's request | For a request of general journals only, the person the agent acts for may (decision 3) |

**Why both.** With the first change alone, a company with one person has journals waiting that nobody may approve.

Notation as in `docs/specs/slice-1.md`. Ids start with **AJ**. Ann and Ben are people with `ledger.post` and
`approval.decide`; Bot is an agent acting for Ann. J is a balanced journal of 500.00 on 30 Nov, an open period.

## Decisions

1. **A new consequence class, `manual-journal`,** on `journal.post` and `journal.reverse`. A command of this class that runs
   as an **agent** is always at most *approval required*, with or without a policy record, and whatever its sources (the
   other classes of policy-engine decision 7 look at the sources; this one does not). A policy rule cannot loosen it;
   *suggest-only* stays stricter. The check in the two handlers goes, since the kernel now gives the same guarantee for
   the agent's own command, its follow-ups and its schedules. **Nothing changes for others:** a person, a plugin or integration, the
   system, and a follow-up in a person's plan post as today.
2. **What waits is what the engine already stores.** The plan is decided in full first, so an unbalanced journal is
   refused to the agent and never waits. One plan may hold several journals: one request, approved or rejected as a whole.
   Approving decides it again on that day's state, and the number is drawn then.
3. **The person an agent acts for may approve the agent's request when nothing but the class `manual-journal` holds it.** All
   of these must be true. They are worked out over every command of the plan when the request is made, and the answer is
   stored with it:
   - the asker is an agent acting for a person;
   - every submitted command is `journal.post` or `journal.reverse`, and no follow-up was added;
   - for none of them is the rule that applies to the agent (policy-engine decision 4; with and without claimed sources,
     the stricter holding) at *approval required*;
   - the company's rules would let that person run each of them alone: matched as for a person with the id of
     `onBehalfOf` and the same sources, none is at *approval required* or *suggest-only*. A condition that cannot be evaluated
     means no.

<<<<<<< HEAD
=======
   *(While the company requires a second person; otherwise [second-person-setting](second-person-setting.md), #1107, decides.)*
>>>>>>> origin/main
   So a company that wants a second person writes a rule, for agents or for people, and four eyes hold as today. A rule
   that applies to the agent at *approval required* names the decision for this class: `rule` is its code and
   `consequenceClass` is false. (For the other classes the class still names it.) With several commands the decision names
   the first, as today; the flag does not depend on which one is named.
4. **The person the agent acts for, approving such a request,** must be signed in now (`IsSignedInPerson`, ADR 0063), as well
   as hold the rights approving needs today; for anybody else approving nothing changes. Without a known sign-in time that person is refused
   `kernel.signed-in-person-required` (rule `signed-in-person`): signing in again is what helps, not another person.
5. **Everything else about four eyes stays.** A person's own request, an agent's request for anything else (a vendor, a
   bank account, a payment) and a request that mixes a journal with anything else still need another person. No agent
   approves anything. **The flag counts only when the person's `approval.approve` runs at once:** the kernel's check in a
   request inside another request (policy-engine decision 16) ignores it, and a plan of that person that holds the
   `approval.approve` and would itself have to wait is refused `approval.self-approval` when it is asked for.
6. **Stored as one flag.** `approval.requested` gains a trailing optional `ownPersonMayApprove`; absent means no, so requests
   stored before keep today's rule. `GET /approvals/{approvalId}` and `get_approval` gain `ownMayApprove`: true when the
   request is pending, the caller is its `onBehalfOf`, and the flag is set.
7. **The audit names both.** The journal's record says: actor Bot, on behalf of Ann, approver Ann.
8. **The card.** With `ownMayApprove` the card shows the effect and *Approve*, and *Withdraw* as for any own request. Above the
   actions it says: *Your agent prepared this. Check the lines: it is posted when you approve.* / *Selle koostas sinu
   agent. Kontrolli ridu: kanne postitatakse, kui sa selle kinnitad.* A request that holds a command of this class is never
   routine (approval-review-card decision 20), whatever names its decision.
9. **Still refused to an agent** (`journal.person-only`, as today): `journal.post-recurring`, `journal.create-recurring` and
   `journal.update-recurring`, since a template is posted later by a person's schedule with nobody looking; and, when built,
   the dimension correction and its reversal (dimensions-daily-use decision 15). The refusal's text becomes *Only a person
   can post a recurring journal or change its template.* / *Püsikannet saab postitada ja selle malli muuta ainult inimene.*
10. **An agent's schedule** with a step `journal.post` or `journal.reverse` waits when it runs, and needs another person: the
    run's own record is part of the request, so decision 3 does not hold.

## Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| AJ1 | No policy record | Bot sends J with a reason | Not committed; one request waits, rule `consequence-class`, `ownPersonMayApprove` true. No entry, no number drawn. The answer has the approval id and J's lines |
| AJ2 | — | Bot simulates J | The same decision and lines; nothing is written, no request |
| AJ3 | AJ1 | Ann, signed in, approves | `approval.approved` (Ann), `journal.posted` GJ-1, 30 Nov, J's lines. Audit: Bot, on behalf of Ann, approver Ann |
| AJ4 | AJ1 | Ben approves | As AJ3 with approver Ben |
| AJ5 | AJ1 | Bot approves | `approval.person-required`; J waits |
| AJ6 | AJ1 | Ann approves with no known sign-in time | `kernel.signed-in-person-required`; J waits |
| AJ7 | AJ1 | Ann rejects | Nothing is posted; Bot's retry of the plan: `approval.rejected` |
| AJ8 | AJ1 | Bot sends the same plan again; and after AJ3 | The same approval id, nothing new; then the posted GJ-1 as a duplicate |
| AJ9 | — | Bot sends J unbalanced; on a control account; in a closed period | `journal.unbalanced`; `journal.control-account`; `period.closed`. No request |
| AJ10 | AJ1, then November is closed | Ann approves | `period.closed`; nothing is posted; the request still waits |
| AJ11 | — | Bot sends seven journals in one plan; Ann approves | One request; seven journals, GJ-1 to GJ-7, in one commit |
| AJ12 | GJ-1 is posted | Bot sends `journal.reverse` GJ-1; Ann approves | It waits; then `journal.reversed`, and every account of GJ-1 nets to zero |
| AJ13 | — | Bot sends J and `customer.create` in one plan | It waits, the flag false; Ann: `approval.self-approval`; Ben may approve |
| AJ14 | Rule (agent, `journal.post`, *approval-required*); then the same with `journal.*`, and with `*` | Bot sends J | It waits, `rule` the rule's code, `consequenceClass` false, the flag false; Ann: `approval.self-approval`; Ben may approve |
| AJ15 | Rule (agent, `journal.post`, *approval-required*) with the condition `payload.description == "Second"` | Bot sends a journal "First" and a journal "Second" in one plan | The decision names `consequence-class` (the first), the flag is false; Ann: `approval.self-approval` |
| AJ16 | Rule (agent, `journal.post`, *auto-run-silent*); then *auto-run-with-notice*; then the first together with (agent, `journal.*`, *approval-required*) | Bot sends J | It waits as AJ1 each time, the flag true: the exact rule applies, not the wider one |
| AJ17 | Rule (agent, `journal.post`, *suggest-only*) | Bot sends J | `policy.suggest-only`; no request |
| AJ18 | An agent acting for nobody | It sends J | It waits, the flag false; Ann may approve, as anybody's request |
| AJ19 | — | Ann posts J herself; under a rule (person, `journal.post`, *approval-required*) | Posted at once; under the rule it waits and Ann is refused `approval.self-approval` |
| AJ20 | No agent rule. Rule (person, `journal.post`, *approval-required*); then *suggest-only*; then the first with Ann's `actorId`; then with Ben's | Bot sends J | It waits, the flag false for the first three: Ann `approval.self-approval`, Ben may approve. True for the last |
| AJ21 | Bot's waiting request for a vendor with a bank account | Ann approves | `approval.self-approval`, as today |
| AJ22 | AJ1; Ben sends a plan that approves it, which a rule holds | Ann approves Ben's request | `approval.self-approval` (policy-engine decision 16) |
| AJ23 | AJ1; a rule holds `customer.create` for people | Ann sends a plan with `approval.approve` of AJ1 and `customer.create` | `approval.self-approval`; no new request; J waits |
| AJ24 | A request of an agent's journal stored without the flag | Ann approves | `approval.self-approval` |
| AJ25 | — | Bot sends the three recurring commands of decision 9 | `journal.person-only`; nothing waits |
| AJ26 | Bot's schedule with a step `journal.post` | It runs; Ann approves; Ben approves | It waits, the flag false; `approval.self-approval`; posted |
| AJ27 | A sync reactor that adds `journal.post` to a test command | Bot sends the test command; Ann does; a plugin sends J | It waits, the flag false; posted at once; posted at once: the last two as today |
| AJ28 | AJ1; then a rule (person, `journal.post`, *approval-required*) is saved | Ann approves | Posted: what waits is not judged again (policy-engine decision 8) |
| AJ29 | AJ1 | Ann, Ben and Bot read the request; Ann again after AJ3 | `ownMayApprove` true, false, false; then false. `own` true, false, true |
| AJ30 | AJ1 | Ann opens the card, at 320 px too, in both languages | The text of decision 8, the lines, the effect, *Approve* and *Withdraw*. *Approve* posts J and she is back in the queue |
| AJ31 | AJ21's request | Ann opens the card | As RV30: no effect, no *Approve*, *Withdraw* |

**Property.** For any sequence of plans, policy records, approvals and rejections: every audit record of `journal.post` or
`journal.reverse` whose actor is an agent has an approver who is a person, and every journal sums to zero.

## Approved tests that change

- `MonthEndReviewTests` G52: `journal.post` and `journal.reverse` leave the list of commands refused to an agent; the three
  recurring ones stay. `G52_a_person_can` keeps all five. G53, G54 and G55 do not change.
- `ConsequenceClassTests` lists the two commands. `PersonOnlyCommandTests` moves them out of *keep their own check*.
- Tests that pin the contracts of `approval.requested` and `GET /approvals/{approvalId}` gain the new members.

## Risk

Today a second person sees every request an agent makes. After this change the check on an agent's journal can be the one
person who asked for it, as when that person types it. Nothing is posted for an agent before a person has approved it, an
agent's token cannot approve, the record names both, and a company with more people can require a second one with a rule
(AJ14, AJ20). Known limits:

- A person's own token used by automation counts as that person (ADR 0063), so whoever holds both tokens can do both halves.
- A rule saved while a journal waits does not hold it back (AJ28).
- A person who resumes or saves a schedule an agent made runs it as themselves, as today, so its journals are posted unattended.
