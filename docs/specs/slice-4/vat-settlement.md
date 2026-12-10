# Slice 4 — VAT settlement: post a filed return's result to the tax authority account

**Goal.** When a VAT return is filed, its result is posted: the tax its lines booked on the tax accounts moves to the
tax authority's account, which receives exactly what the return declares payable (or refundable), to the cent. One
entry per filing that counts (an amendment posts only the difference); a filing the authority rejects is reversed.
Deterministic and simulatable: the simulation of `vat.file-return` shows the entry with the return and the file.

**Status.** Draft by the VAT settlement test author, 1 Dec 2026 (night of 1–2 Dec, #194 item 84). Agents build from it;
Villem reviews afterwards. Sources: `docs/specs/slice-3/tax-returns.md` (the return framework this builds on, its test
data and ids K…), design doc *Ledger → Decisions* (Correcting a closed period: "the G/L reversal posts in the first
open period"), *Estonian compliance* (KMD return), design rule 4 (corrections by reversal); month-end decision 4 /
#194 item 85 (general journals refuse VAT accounts, so the settlement needs its own posting).

**Issue.** #299.

Notation as in `docs/specs/slice-1.md`: **Given** · **When** · **Then** events, journal lines (account amount, debit
positive) or a typed error (`code`, field, rule). Amounts in EUR. Every command scenario is also simulated: the
simulation returns the same events and journal entries and writes nothing.

## Test data

The test data of `slice-3/tax-returns.md` (Demo OÜ, EE, EUR, the parties C, D, N, X, V, W, Z, E, the November 2026
documents SI-1…SI-6, SC-1, PI-1…PI-5), with the Estonian pack **version 9**. Booked tax of November (tax date in
November): **2410** credit 585.00 (SI-1 84.00, SI-2 369.00, SI-3 216.00, SC-1 −84.00), **2411** credit 312.00
(self-assessed: PI-3 48.00, PI-4 240.00, PI-5 24.00), **1310** debit 609.60 (PI-1 81.60, PI-2 216.00 and the 312.00
self-assessed). KMD November: box 4 897.00, box 5 609.60, box 12 287.40, box 13 0.00 (K46).

## How it fits together

- **Settlement setup** (`TaxSettlementSetup`: authority account, rounding account, payable terms = boxes × factor),
  offered per return code by the chained slot **`tax-returns.settlement`** (asked with the company, its country and
  the return code; starts with none). No setup: the return is filed and nothing is posted (every slice-3 scenario of
  the test definition TEST stays as it is). The core names no country and no account.
- **Estonia** (`Localization.EE`, pack version 9): new account **1350** "Maksu- ja Tolliameti ettemaksukonto" (asset,
  direct posting: the bank payment to the authority posts to it too); for `KMD` the setup is authority 1350, rounding
  4900, payable = box 12 − box 13.
- **What is posted.** For the filing's tax lines (the lines the return was computed from: tax date in the period), the
  booked tax of each line is taken off the account it was booked on (sales tax off the payable account, deductible
  tax off the deductible account, self-assessed tax off the reverse-charge account). The authority account gets
  minus the declared payable (credit when payable, debit when refundable). The remainder is the rounding difference
  between the declared boxes (a formula box like KMD box 4 rounds once over the period) and the tax booked per
  document; it goes to the rounding account. Lines with 0.00 are left out; lines are ordered: the tax accounts by
  account number (ordinal), then the rounding account, then the authority account. No lines at all: nothing posted,
  no event.
- **Reverse charge nets out on the authority account.** Self-assessed tax is in the declared output (KMD box 4,
  through box 1's base) *and* in the declared deduction (box 5); its two booked sides (2411 credit, its share of 1310
  debit) are both cleared, and they cancel in the authority amount. Only the charged sales tax minus the charged
  purchase tax reaches 1350 (plus rounding).
- **Guard.** Tax is rounded per **document line** and the rounded amounts are summed into a document's tax line, so
  each taxed document line can put up to half a unit between the booked tax and a box computed from the bases. If the
  remainder is more than 0.01 (one unit of the accounting currency) × the number of taxed document lines behind the
  return (document lines whose tax is not zero, of the documents in its sources), the return does not declare what was
  booked (a category that books tax but is in no payable box): `vat.settlement-difference` (rule
  `declared-equals-booked`), nothing filed. V4b is the case the first guard (per posted tax line) got wrong. A
  document line belongs to a posted tax line by category, rate and tax date; for a **credit memo** by category and
  rate only (its document lines carry the credited invoice's tax date, its tax lines its own, V4c).
- **When.** In the same command as the filing that counts: `vat.file-return` and `vat.amend-return`, whatever the
  channel (a pending electronic filing counts, slice-3 K35). `vat.return-settled` follows `vat.return-filed` /
  `vat.return-amended` in the period's stream, with the journal entry. A filing that becomes void
  (`vat.record-filing-result` rejected or failed) reverses its own settlement entry in that command
  (`vat.settlement-reversed`, `JournalEntry.Reverse`: same lines negated, same order and document number).
- **Amendments post only the difference**: the whole new return's lines give the target per account (and the
  target payable); the entry is target minus what the period's earlier settlements posted and did not reverse.
- **Posting date**: the period's last day when the command may post there (open, or soft-closed listing the command);
  otherwise the first open date after it (`PeriodCalendar.FirstOpenOnOrAfter`). A reversal: the settlement's posting
  date under the same rule. When no open date follows, the command is refused with **`vat.settlement-no-open-period`**
  (`periodStart`, rule `settlement-open-period`, next step: open the next accounting period), never a generic kernel
  refusal. For `vat.record-filing-result` this means the authority's answer cannot be recorded yet: the filing worker
  leaves the filing pending and the delivery is retried later (it never drops the result). **Amended by
  `docs/specs/durable-filing-answer.md` (#312):** `vat.record-filing-result` is never refused for it; the answer
  commits with `vat.settlement-reversal-pending` and the reversal posts when a period opens. Document number
  `{return code}-{yyyy-MM}-{filing no}`, e.g. `KMD-2026-11-1`.
- **Tax date**: the tax-account lines of a settlement entry (and of its reversal) carry the period's last day as tax
  date, so clearing November's tax on 1 December never shows as December tax.
- **Existing data**: the month rows the filing reads keep the booked tax only from this slice on; a database with
  documents posted before it must rebuild the tax returns projections on deployment (no deployed data exists yet).
- **Accounts checked** when the entry uses them: the authority and rounding accounts must exist and not be blocked
  (`account.not-found`, `account.blocked`), else the filing is refused.

## 1. Filing posts the result (Estonia, KMD)

| # | Given | When | Then |
| --- | --- | --- | --- |
| V1 | November test data | `vat.file-return` KMD 2026-11-01, `manual` | `vat.return-filed`, then `vat.return-settled` (KMD, 2026-11-01, filing 1, posting date 2026-11-30, `KMD-2026-11-1`, payable 287.40, lines 1310 −609.60, 2410 585.00, 2411 312.00, 1350 −287.40) in the period's stream; one journal entry of exactly these lines on 30 Nov |
| V2 | V1 | Ledger | 1310, 2410 and 2411 are 0.00; 1350 is −287.40 = −(box 12 − box 13); the self-assessed 312.00 was cleared from 2411 and 1310 and is not in 1350 |
| V3 | December only: SI to D 1 × 100.00 (tax 24.00), PI from V A-2001 dated 3 Dec 1 × 1000.00 STANDARD (tax 240.00) | File KMD December | Box 13 216.00; settled payable −216.00: 1310 −240.00, 2410 24.00, 1350 216.00 (a claim on the authority) |
| V4 | November only: three sales to D of 1 × 0.10 (tax 0.02 each) | File KMD November | Box 4 0.07 (24 % of 0.30, rounded once), booked 0.06: 2410 0.06, 4900 0.01, 1350 −0.07 |
| V4a | Same with 1 × 0.15 each (tax 0.04 each) | Same | Box 4 0.11, booked 0.12: 2410 0.12, 4900 −0.01, 1350 −0.11 |
| V4b | November only: **one** invoice to D with 4 lines × 1.02 STANDARD (0.24 tax per line, one posted tax line of 0.96) | File KMD November | Box 4 0.98 (24 % of 4.08): filed and settled, 2410 0.96, 4900 0.02, 1350 −0.98 (four taxed document lines allow 0.04) |
| V4c | SI to D on 5 Oct with 4 lines × 1.02 STANDARD (tax 0.96), fully credited by SC posted 5 Dec; nothing else taxed in December | File KMD December | Box 4 −0.98, box 13 0.98: filed and settled, payable −0.98: 2410 −0.96, 4900 −0.02, 1350 0.98 (the credit memo's four document lines allow 0.04) |
| V4d | PI from W dated 3 Oct, 4 lines × 1.02 RC-PURCHASE (self-assessed 0.96), fully credited by a purchase credit memo dated and posted 5 Dec; nothing else taxed in December | File KMD December | Box 4 −0.98, box 5 −0.96, box 13 0.02: payable −0.02: 1310 0.96, 2411 −0.96, 4900 −0.02, 1350 0.02 |
| V5 | No postings in December; or only an exempt sale of 200.00 | File KMD December | Filed; no `vat.return-settled`, no journal entry |
| V6 | November test data, accounting period November closed; soft-closed listing `vat.file-return`; soft-closed listing nothing | File KMD November | Posting date 2026-12-01; 2026-11-30; 2026-12-01. The filing is not refused for it |
| V6a | V6 with November closed | Same | The tax-account lines (1310, 2410, 2411) carry tax date 2026-11-30 although the entry posts on 1 Dec |
| V6b | November test data; November and December closed (no open period after 30 Nov in the fiscal year) | File KMD November | `vat.settlement-no-open-period` (`periodStart`, rule `settlement-open-period`); nothing filed, nothing posted |
| V7 | November test data | Simulate V1, then execute | The simulation returns the same events and the same journal entry and writes nothing |
| V8 | Account 1350 blocked | File KMD November | `account.blocked`; nothing filed, nothing posted |
| V9 | — | The settlement slot for a company in EE: `KMD`; `TEST`; for a company in LV: `KMD` | authority 1350, rounding 4900, payable 12 × 1 + 13 × −1; none; none |
| V9a | The pack | Apply version 9 | `EstonianSetup.Version` 9; account 1350 "Maksu- ja Tolliameti ettemaksukonto", asset, direct posting, not blocked |

## 2. Amendments post the difference

| # | Given | When | Then |
| --- | --- | --- | --- |
| V10 | V1; SI-9 to C posted 10 Dec, dated 28 Nov, 1 × 500.00 (tax 120.00) | `vat.amend-return` KMD November | `vat.return-amended` filing 2, then `vat.return-settled` filing 2, `KMD-2026-11-2`, 30 Nov, payable 120.00 (the change of box 12), lines 2410 120.00, 1350 −120.00; 2410 is 0.00 again, 1350 −407.40 |
| V11 | V1; a late exempt sale dated 27 Nov | Amend | Amended (box 8 changed); no settlement, no entry: nothing booked on a tax account changed |
| V12 | KMD October filed with SI to C 15 Oct 1 × 1000.00 (settled 2410 240.00, 1350 −240.00 on 31 Oct); KMD November filed (nil); V's A-1007 dated 25 Oct posted 10 Nov 1 × 1200.00 STANDARD (stays in October, K28) | Amend October | Settled filing 2: payable −288.00, 1310 −288.00, 1350 288.00, posting date 31 Oct |
| V13 | V10's givens, accounting period November closed before amending | Amend | Posting date 2026-12-01 (first open date) |
| V14 | V10 | Amend again (new command id) | Nothing emitted, nothing posted (K24) |

## 3. Electronic filings and void filings

| # | Given | When | Then |
| --- | --- | --- | --- |
| V20 | November test data | File KMD via `emta`; then `vat.record-filing-result` accepted (system) | The pending filing posts V1's settlement; the acceptance posts nothing |
| V21 | V20's pending filing | Rejected; failed | `vat.filing-result-recorded`, then `vat.settlement-reversed` (filing 1, 30 Nov, `KMD-2026-11-1`, lines 1310 609.60, 2410 −585.00, 2411 −312.00, 1350 287.40) and its journal entry; the tax accounts are back to the booked tax, 1350 is 0.00; filing again (filing 2) settles again in full |
| V22 | V1 (manual), SI-9 late, amendment via `emta` pending (settled +120.00) | Rejected | Filing 2's settlement reversed (2410 −120.00, 1350 120.00); filing 1's stays (1350 −287.40); a new amendment (filing 3) settles +120.00 again |
| V23 | V20's pending filing, then accounting period November closed | Rejected | The reversal posts on 2026-12-01 |
| V24 | A nil return filed via `emta` | Rejected | No `vat.settlement-reversed`, no entry |
| V23a | V23 | — | The reversal's tax-account lines keep tax date 2026-11-30 |
| V25 | A pending electronic filing (settled on 30 Nov); then November and December closed | `vat.record-filing-result` rejected | **Replaced by `docs/specs/durable-filing-answer.md` DF1 (#312):** the answer commits with `vat.settlement-reversal-pending`; the reversal posts once a period opens (DF2–DF5) |
| V26 | V25's givens, the channel rejects | The filing worker handles the filing event; then December is reopened | **Replaced by DF10 (#312):** the worker records the rejection at once; reopening December posts the reversal on 2026-12-01 |

## 4. Core (test definitions, no country)

| # | Given | When | Then |
| --- | --- | --- | --- |
| V30 | November test data; test definition **TSET** (boxes OUT = sales tax normal + purchase tax reverse charge, IN = purchase tax normal and reverse charge, PAY / REF = positive / negative part of OUT − IN) with setup authority 1300, rounding 4900, payable PAY − REF | File TSET November | Settled payable 287.40: 1310 −609.60, 2410 585.00, 2411 312.00, 1300 −287.40 (authority last although 1300 sorts first) |
| V31 | November test data, TEST without a setup | File TEST November | No settlement (slice-3 unchanged) |
| V32 | TEST with a setup payable PAYABLE − REFUND (TEST's PAYABLE leaves out self-assessed output tax: declared −24.60, booked 287.40) | File TEST November | `vat.settlement-difference` (rule `declared-equals-booked`); nothing filed |
| V33 | TSET with authority account 1999 (none) | File TSET November | `account.not-found`; nothing filed |

## 5. Contracts, replay, concurrency

| # | Given | When | Then |
| --- | --- | --- | --- |
| V40 | The catalog | — | Events `vat.return-settled` and `vat.settlement-reversed` with English and Estonian labels; no new command; `vat.settlement-difference` has en/et text and next step (amended by durable-filing-answer DF30: event `vat.settlement-reversal-pending`, internal command `vat.post-settlement-reversal` and error `vat.reversal-not-pending` with en/et text and next step) |
| V41 | Filing, late posting, amendment, electronic filing rejected | Replay | Identical state; every entry balances |
| V42 | PostgreSQL: 6 writers post November documents while two people file KMD November at once | All commit or are refused | Exactly one filing and one settlement entry (`KMD-2026-11-1`); the other filing `vat.return-already-filed`; the tax accounts hold exactly the tax of the late documents; 1350 = −(box 12 − box 13) of the filing |

## Invariants (property-tested)

- **Every settlement entry balances** and equals its event's lines; a period has at most one settlement per filing.
- **What was not declared stays on the tax accounts**: for random postings, filings and amendments (KMD,
  October–December), each tax account's balance equals the booked tax of the lines not covered by their period's
  counting filing (periods not filed, late documents); per period, the unreversed settlement lines on each tax account
  are minus the booked tax of the covered lines, and on the authority account minus the counting filing's box 12 − 13.
- **Amendments post only the difference** (the per-period check above holds after any number of amendments).
- **Filings settle**: every refused `vat.file-return`, `vat.amend-return` or `vat.record-filing-result` is refused for
  an expected reason (already filed, not filed, filing pending, filing not found / not pending), never for the
  settlement (`vat.settlement-difference`, account errors), and most filings commit.
- **Void filings and amendments after a reversal** (electronic filings with random accepted / rejected / failed
  results) keep every invariant above; foreign-currency documents and credit memos of reverse-charged purchases are in
  the mix.
- **Replay and simulate equal commit** for every command.

## Not in this slice

- Paying the authority (a bank payment to 1350) and reading EMTA's prepayment account balance.
- A way to record that a *manual* filing was rejected (the module has no such state; the person amends instead).
- Changing the settlement accounts per company (a versioned setting); the setup comes from the localization.
- Settlement of filings made before this slice (a period filed without a settlement is settled in full by its next
  amendment, since nothing was posted for it).

## Open questions (decided here for building; Villem may change them)

1. **Post with the filing, not after acceptance.** A pending electronic filing already counts (period filed, late
   postings raise amendments, K35), so its result is posted with it; a rejection or failure reverses it in
   `vat.record-filing-result`. Posting only on acceptance would compute the entry from lines read later than the
   filed return, and the manual channel has no acceptance at all.
2. **Clear the booked tax, declare the boxes, rounding to 4900.** The authority account gets exactly box 12 − 13;
   the tax accounts are cleared by exactly the booked tax of the filed lines; the cents in between are rounding
   (KMD box 4 rounds once over the period, documents round per line). Alternative: clear the tax accounts by the
   declared amounts, leaving cents on 2410 forever.
3. **Refuse a return that does not declare its booked tax** (V32) rather than file it and park the difference: the
   guard is 0.01 per taxed document line (question 9). Alternative: file and leave the difference on the tax accounts.
4. **Account 1350** for the prepayment account (between 1310 input VAT and 1400 prepayments to suppliers); one account
   for payable and refundable, as EMTA keeps one prepayment account.
5. **Posting date = period end** (first open date after it when closed), like the design doc's rule for corrections of
   a closed period; the filing is never refused for a closed accounting period.
6. **Compensation**: the compensating step of a settlement is the reversal on a void filing and the amendment's
   difference; no separate user command (a filed KMD cannot be withdrawn in Estonia, only amended).
7. **Where the booked tax comes from** (implementer, 1 Dec): the tax-line month rows the filing already reads also keep,
   per posted tax line, the amount it booked on each tax account (from the posted event's tax lines). The settlement
   is computed from exactly the rows the return was computed from, so a posting that commits meanwhile conflicts with
   the filing (V42) and nothing is read from ledger balances.
8. **The reversal checks no accounts** (implementer, 1 Dec): `vat.record-filing-result` records the authority's answer
   and must not be refused because 1350 or 4900 was blocked meanwhile; the reversal posts the settlement's lines back
   as they were. The filing and the amendment do check the authority and rounding accounts (V8, V33).
9. **Precision** (implementer, 1 Dec; changed by the orchestrator after review, 1 Dec): the declared payable is
   rounded to the accounting currency's precision; the guard allows one unit of that precision (0.01 for EUR) per
   taxed **document line** behind the return, because tax is rounded per document line before it is summed into a
   posted tax line (V4b). Counting posted tax lines refused correct returns. A document line of a document in a
   foreign currency allows **two** units (0.02 for EUR): its tax is rounded once in the document's currency and again
   when converted, while the box is computed from the converted base. The number of taxed document lines (lines
   with the tax line's category, rate and tax date and non-zero tax) and whether the document is foreign are kept
   with the booked tax in the month rows. For a credit memo the document lines are matched on category and rate
   only (orchestrator after re-review, 1 Dec): its document lines carry the credited invoice's tax date while its tax
   lines carry its own, so matching by tax date counted none (V4c, V4d).
10. **Replaced by `docs/specs/durable-filing-answer.md` decision 1 (#312)**: the answer is recorded at once and the
   reversal waits as `vat.settlement-reversal-pending`. The text below is the earlier decision. **No open period**
   (orchestrator, 1 Dec): a settlement that has no open date to post on refuses the filing, or the
   recording of a void filing's result, with `vat.settlement-no-open-period` (V6b, V25); the filing worker keeps the
   result pending and retries (V26). The worker keeps the channel's answer in memory and throws
   `TaxFilingResultDeferredException`, so the subscriber redelivers the event after its back-off and the answer is
   recorded without submitting again (after a restart the filing is submitted again: the channel's answer to the same
   file).
11. **Tax date on the settlement** (orchestrator, 1 Dec): the tax-account lines carry the period's last day (V6a, V23a).
   Every line of the entry carries it (the authority and rounding lines too), so the entry, its reversal and the
   settlement's own lines agree; it is left empty when the entry posts on that day.
