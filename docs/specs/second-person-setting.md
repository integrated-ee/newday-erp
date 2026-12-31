# A company can say that no second person is needed (#1107)

**Goal.** In a company with one person, that person can finish everything that today waits for a second one. Other
companies keep today's rules without doing anything.

**Status.** The direction is Villem's (31 Dec 2026): a setting only a person can change, and the callback to the vendor stays.
Villem approved this spec, with its change to the design doc, in advance the same day.
Built after [agent-journals](agent-journals.md) (#1105).

Notation as in `docs/specs/slice-1.md`. Ids start with **SP**. Ann and Ben are people with every right the scenarios need,
signed in a minute ago; Bot is an agent acting for Ann. *Off* means the setting says no second person is needed.

## Which rules it turns off

| Rule today | Code | When off |
| --- | --- | --- |
| Nobody approves their own request, nor their agent's (policy-engine decisions 8 and 16) | `approval.self-approval` | A person signed in now may |
| The requester of a vendor's bank account change does not confirm it | `vendor.four-eyes-same-person`, rule `four-eyes-requester` | May |
| The person who called the vendor back does not confirm it | rule `four-eyes-callback` | May |
| The person who put the callback phone on file does not confirm it | rule `four-eyes-callback-phone` | May |
| The requester does not put the callback phone on file while the change waits | rule `four-eyes-requester-phone` | May |

**What it never turns off:** the callback itself, to the number on file, with the outcome *confirmed*; the lock on that number
while a change waits; the sign-in within 15 minutes for the commands that need it today (a vendor's bank account and phone, a
payment file); that only a person approves, calls, confirms and sets the phone; the policy's own levels, so what had to wait
still waits; and every right a role gives. **What gets weaker:** the number on file may now have been put there by the
same person, also after the change was requested (decision 10).

## Decisions

1. **One setting for the company, on or off,** not one per rule. A company either has a second person or not.
2. **Its own command, `policy.set-second-person`** (`required`: boolean), in a kernel record of its own,
   `second-person/{company}`, with a history. No record means required. It is not a member of `policy.update`, which replaces
   the whole rule list: a client that does not know the member would turn the rule on or off without meaning to. Setting
   the value it already has (also `true` with no record) saves nothing and does not warn.
3. **Only a person signed in within the last 15 minutes changes it,** with a reason, both ways. The command is marked
   `[RequiresSignedInPerson]` (code `policy.person-required`, rule `person-required`; ADR 0063) and `[RequiresRecentSignIn]`, and is a
   governance command. Scope and role as `policy.update`. So:
   - no policy rule names or holds it, and no follow-up or schedule runs it;
   - **it runs alone:** a plan that holds anything else is refused `kernel.invalid-plan`, so it never waits inside another plan's
     approval and never lets a later step of its own plan through;
   - **`record.restore-version` does not set it back:** refused as for the policy record (`policy.restore-through-update`),
     suggesting `policy.set-second-person`, with a text that fits both records. Only the kernel writes the category.
4. **It is not switched by the system.** The number of people is not counted: whether a second person exists is known to the
   company, and a rule that changed by itself when somebody leaves would open the control at the wrong moment.
5. **It is read when the person acts,** not when the request was made. Turning it off frees what already waits; turning it
   on again holds it at once. It is a recorded read of every decision that relied on it, at every level of a request
   inside a request, so a change committed meanwhile makes the kernel decide again.
6. **Off, whoever approves their own or their agent's request must be a person signed in now** (agent-journals decision 4),
   also at every level of a request inside another one, and in a plan of that person which itself has to wait. For anybody
   else's request nothing changes. A person's own request may be approved by them too: a policy rule that makes people's
   commands wait is then a second look, not a second person.
7. **The record tells the truth.** The audit and the approval name the asker, the person it acted for and the approver; the
   history of the vendor's control record names the requester and the caller; the audit of the confirmation names the confirmer. This
   holds also when all are one person. Nothing is marked as checked by two people.
8. **Turning it off warns** (`policy.second-person-off`, the command is still accepted): *One person can now approve their
   own requests and confirm a vendor's new bank account alone. Keep calling the vendor on the number you have on file.* / *Nüüd
   saab üks inimene oma taotlusi ise kinnitada ja hankija uue pangakonto üksi kinnitada. Helista hankijale alati numbril, mis sul juba on.*
9. **Reads and web.**
   - `GET /approvals/{approvalId}` gives `ownMayApprove` true also when the setting is off, for a pending request the caller
     asked for or that was made for them, when the caller is a person. The card then shows the effect, *Approve* and *Withdraw*, with *This is your own request,
     or your agent's. Check it: nobody else has to approve it.* / *See on sinu enda või sinu agendi taotlus. Kontrolli see üle: teine
     inimene seda kinnitama ei pea.* A request of only `journal.post` and `journal.reverse` by an agent keeps the text of
     agent-journals decision 8. T55 is shown only while a second person is required.
   - The read behind *Setup → System and modules* (`get_system_modules`) gains `secondPersonRequired`. The page gains a row
     *Second person* / *Teine inimene* with *Required* / *Nõutav* or *Not needed* / *Pole vaja* and, for whoever may run the command,
     *Change* / *Muuda*, which opens its form as for a decision rule: the opposite value, the reason, the preview with
     its warning, then the commit.
   - A sign-in that is too old says there: *Sign out and sign in again, then try once more.* / *Logi välja ja uuesti sisse, siis
     proovi uuesti.*
10. **`vendor.set-callback-phone` warns** (`vendor.callback-phone-same-person`) when the setting is off and a change waits: *Use a
    number from your own records, not from the request or the invoice.* / *Kasuta numbrit oma andmetest, mitte taotlusest ega arvelt.*
11. **An archived company** keeps the setting it had: the command is refused like every other change. The warning
    `company.unarchive-depends-on-policy` is not given for a rule that only asks for approval while the setting is off, since
    the same person may then approve the unarchiving. While it is on, that warning stands, and a person alone turns the
    setting off before archiving.

## Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| SP1 | No record | Ann sets `required` false with a reason | Record version 1, false; the warning of decision 8. Simulated: the same, nothing written |
| SP2 | SP1 | Ann sets it false again; then true; then true again | Nothing saved, no warning; version 2; nothing saved. The same for true with no record |
| SP3 | — | Bot, a plugin and the system set it; a sync reactor's follow-up; Ann, signed in 20 minutes ago; Ann without a reason | `policy.person-required`; `kernel.governance-not-follow-up`; `kernel.recent-sign-in-required`; `kernel.reason-required` (simulated: the same as a warning). Nothing is saved |
| SP4 | — | `policy.update` with a rule naming `policy.set-second-person`; `schedule.create` with it as a step | `policy.command-exempt`; `schedule.command-not-schedulable` (`steps[0].command`, rule `signed-in-person`) |
| SP5 | Rule (person and agent, `*`, *suggest-only*) | Ann sets it | Saved: no rule holds it |
| SP6 | No record; Bot's request for a vendor with a bank account waits | Ann approves; sets it off; approves again | `approval.self-approval`; saved; the vendor is created, audit Bot for Ann, approver Ann |
| SP7 | Off; that request waits; Ann turns it on | Ann approves | `approval.self-approval` |
| SP8 | Off | Bot approves its own request | `approval.person-required` |
| SP9 | Off; rule (person, `sales.post-invoice`, *approval-required*) | Ann posts an invoice, then approves | It waits; then posted, approver Ann |
| SP10 | Off | Ann approves with no known sign-in time | `kernel.signed-in-person-required`; it waits |
| SP11 | Off; Ben's waiting plan approves Bot's request | Ann approves Ben's plan | Both run (with the setting on: `approval.self-approval`) |
| SP12 | Off; vendor V with callback phone set by Ann; Bot requested account B | Ann records a *confirmed* callback to that number and confirms | B is in effect, nothing is pending. The control record's previous version names Bot as requester and Ann as caller; the audit of the confirmation names Ann |
| SP13 | Off; Ann requested B herself; V has no callback phone | Ann puts the phone on file, calls, confirms | Each is accepted, the first with the warning of decision 10; B is in effect |
| SP14 | Off; B waits | Ann confirms with no callback; after *no-answer*; after *denied*; signed in 20 minutes ago | `vendor.callback-required`; `vendor.callback-not-confirmed` twice; `kernel.recent-sign-in-required` |
| SP15 | Off; B waits, the phone is on file | Ann changes the phone; records a callback to another number | `vendor.callback-phone-locked-while-pending`; `vendor.callback-number-not-on-file` |
| SP16 | On, and no record | B84 to B95 of [bank](slice-3/bank.md) | As they are |
| SP17 | Off; on in a second company | The same steps in each | Each company follows its own setting |
| SP18 | Off; a journal of Bot waits, with rule (person, `journal.post`, *approval-required*) | Ann approves | Posted (agent-journals AJ20 holds only while a second person is required) |
| SP19 | Off; Bot's request of SP6 | Ann, Ben and Bot read it | `ownMayApprove` true, false, false |
| SP20 | SP19; then the setting is turned on while the card is open | Ann opens the card, at 320 px too, in both languages; presses *Approve* | The text of decision 9, the effect, *Approve*, *Withdraw*. *Approve* works; with the setting on again the refusal is shown and the request waits |
| SP21 | No record; then SP1 | Ann opens *System and modules* and presses *Change*, in both languages; with a sign-in that is too old; Bot reads `get_system_modules` | *Required*, then *Not needed*; the reason, the warning in the preview, the commit; the sentence about signing in again; the present value |
| SP22 | SP2 (off, then on) | Bot, Ann and a schedule run `record.restore-version` of the record to version 1 | `policy.restore-through-update`; still on. A new schedule with that step: `schedule.command-not-schedulable` |
| SP23 | — | Ann sends the command with `customer.create`, before or after it; with `approval.approve` of Bot's request | `kernel.invalid-plan`; nothing saved, nothing waits |
| SP24 | Off; rule (person, `customer.create`, *approval-required*) | Ann sends `approval.approve` of Bot's request with `customer.create`, then approves her own plan | It waits; then both run |
| SP25 | Off, on PostgreSQL; the setting is turned on between decision and commit | Ann approves as SP6 and as SP11; confirms as SP12 | Decided again: `approval.self-approval` twice; `vendor.four-eyes-same-person`; nothing is approved or confirmed |
| SP26 | Off; Ben, with no known sign-in time | Ben approves Bot's request | As today: approved |
| SP27 | Off; rule (person, `company.unarchive`, *approval-required*) | Ann archives the company, asks to unarchive it and approves | No `company.unarchive-depends-on-policy`; unarchived. With the setting on: the warning, and `approval.self-approval` |

**Properties.** (1) With no record, over any sequence of commands, no request is approved by its requester or the person it was
made for, except as agent-journals allows, and every confirmed bank account has two people. (2) On or off, every approver
and confirmer is a person, and every bank account in effect that was confirmed has a *confirmed* callback to the number on file.

## Documents that change

With this spec: `docs/design/architecture.md` (*Bank account changes*), `docs/design/platform.md` (the threat table),
[policy-engine](slice-4/policy-engine.md) decisions 6, 8 and 16, [bank](slice-3/bank.md) (the rule and its property),
[approval-review-card](approval-review-card.md) decision 11, [agent-journals](agent-journals.md) decision 3,
[company-archive](company-archive.md) erratum #994, and [reactor-follow-up-policy](reactor-follow-up-policy.md) decision 2.
[wasm-plugin-host](wasm-plugin-host.md) reserves the whole family `policy.` already.

With the code: ADR 0063 (fourteen commands). Approved tests that change: `PersonOnlyCommandTests` (its declared list),
`PluginCommandsTests` (its refused list) and the generated contracts. No other approved scenario changes: they have no record.

## Risk

With the setting off, one stolen session of that person is enough to approve a request or to put a false bank account in
effect. What still stands in the way is the callback, the sign-in within 15 minutes for the bank account and the phone (an approval of
other commands needs only a known sign-in), and the record of who did it. The callback is only as good as the number: one person can put a number from a forged
invoice on file, or reject a change, replace the number and request it again. Decision 10 warns; nothing prevents it. A
person's own token used by automation counts as that person (ADR 0063). In a company with several people one person
with the right to change the policy can turn the setting off alone; the history shows who did and why. The bank's own confirmation of a
payment is outside New Day and is not touched.
