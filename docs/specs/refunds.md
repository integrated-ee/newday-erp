# Refunds — money back from a vendor, money back to a customer, matched to bank entries

**Goal.** A company records the money a vendor pays back (a refund for a credit note, the return of an over-payment
or prepayment) and the money it pays back to a customer (a customer's over-payment, a sales credit memo), applies
each to the party's open items like any payment, matches it to the bank statement entry that moved the money, and
can undo it by compensation. Today `payment.record-received` takes only a customer and `payment.record-made` only a
vendor, so a money-in entry from a vendor (a US vendor's 28 card refunds on one bank statement of November 2026)
cannot be linked to any document, and a vendor's debit balance (an over-payment) can never be closed.

**Status.** Draft by the test author, 3 Dec 2026. The open questions were accepted by the orchestrator as proposed (#194,
item 113); Villem reviews afterwards.

**Issues.** #401. Amends `docs/specs/slice-2/payments.md` ("Not in this slice": refunds), `docs/specs/slice-3/bank.md`
(B32 and B35 apply to the new commands; B56) and `docs/specs/bank-web.md` (BW34: two more record actions). Uses
`docs/specs/fx-payments-write-off.md` (`bankAmount`, FX20–FX24) and `docs/specs/paged-read-models.md` (the open item
read model) unchanged.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
journal lines (debit positive) or a typed error (`code`, field). Amounts in EUR unless stated; a line's source amount
is in brackets when it has one. Rates are base currency per one unit. Every command scenario is also simulated: the
simulation returns exactly what execute writes, including the number preview, and writes nothing (design rule 3).

## Model

- **Two new commands of the payments module**, shaped exactly like the two payment commands (open question 1):
  - **`payment.record-vendor-refund`** (`RecordVendorRefund`): `vendorId`, `postingDate`, `bankAccount`, `amount`,
    `currency`, `reference`, `applications`, `bankEntryId`, `bankAmount`. Money **in** from a vendor.
  - **`payment.record-customer-refund`** (`RecordCustomerRefund`): `customerId` and the same members. Money **out** to
    a customer.
  Every rule of `payment.record-received` / `payment.record-made` holds for them unless this spec says otherwise:
  amount and currency precision (Y17), bank or cash account (Y18), period (Y20), number series (Y21), retries (Y22),
  applications and their refusals (Y35–Y46), realised exchange differences (§4), `bankAmount` (FX1–FX14),
  `writeOffRemainder` (WO20–WO25), suggestions by reference (Y65), blocked parties (parties P38, P42: blocking stops
  new invoices only).
- **Direction is the direction of the money.** A vendor refund is recorded as a payment with direction `received`,
  numbered from series **PR**; a customer refund as a payment with direction `made`, numbered from series **PM**
  (open question 2). `payments.payment-recorded` keeps its shape; `party` says whose money it is. So the bank G/L moves
  by + `amountAccounting` for every `received` payment and − for every `made` one, refunds included.
- **Journal entry** (one, document no. = the number, every line's text = the number, ADR 0024 consequence 1):
  - vendor refund: bank or cash account + amount (no party), the vendor's payables account − amount (naming the
    vendor; the payment currency amount as source amount when foreign);
  - customer refund: the customer's receivables account + amount (naming the customer), bank or cash account − amount.
  No tax line: a refund is a payment, not a tax document; the VAT of a returned purchase or sale is on the credit memo
  (or the bank posting, section 6), never on the refund. The VAT return does not change.
- **Open item.** The refund opens its own item (role **payment**, applied with `settlement.apply-payment` and
  reversed with `payment.reverse`), kind **`vendor-refund`** (−amount on payables: a credit on the vendor, like a
  vendor invoice) or **`customer-refund`** (+amount on receivables: a debit on the customer, like a sales invoice);
  due date = posting date; no payment reference of its own.
- **What it applies to.** The opposite-signed open items of the same party, control account and currency: for a
  vendor refund the vendor's **debit** items (a payment made that is still open: an over-payment or prepayment; a
  purchase credit memo still open: the vendor owes it back); for a customer refund the customer's **credit** items (a
  payment received still open, a sales credit memo still open). A refund left unapplied stays open on the party and
  is applied later with `settlement.apply-payment` (in either direction: the refund as the payment, or the
  over-payment as the payment and the refund as the item). Applying to an item of the same sign is
  `settlement.not-opposite`, to another party's `settlement.party-mismatch` (section 3).
- **Bank matching.** The bank module checks `bankEntryId` on the two new commands exactly as on the payment commands
  (bank.md B32, B33; FX20–FX22): a vendor refund needs a money-**in** entry, a customer refund a money-**out** entry;
  amount, currency (or `bankAmount` in the base currency), booking date and G/L account as B32. It marks the entry
  matched in the same transaction (`bank.entry-matched`, kind `recorded`). `bank-entry.match-payment` links a recorded
  refund like any payment (B35); `payment.reverse` of a matched refund unmatches the entry (B37).
- **Payment files** take payments to vendors only: a customer refund (a payment made to a customer) in a payment file
  is refused `payment-file.not-a-vendor-payment` (`lines[i].paymentNo`); a vendor refund is money in and is refused
  `payment-file.not-a-payment-made` as every received payment (B56).
- **Scope.** `payment.post` (`payment.*`), like the other payment commands; persons and agents.
- **Web.** Two designed forms, `payment.vendor-refund` and `payment.customer-refund`, as `payment.pay` and
  `payment.receive` (FX31: `bankAmount` right after `currency`), the open-item picker of *Applies to* filtered to the
  chosen party. The bank entry record (bank-web BW48) offers *Record refund from vendor* on an open money-in entry and
  *Record refund to customer* on an open money-out entry, prefilled from the entry (section 5).

Givens: those of `docs/specs/slice-2/payments.md` (company "Demo OÜ", base EUR, the Estonian pack: bank 1020, cash
1000, receivables 1200, payables 2100, realised gains 3510 and losses 4510; customer C "Acme OÜ", customer D, vendor V
"Tarnija AS"), plus vendor **W** "Teine Tarnija OÜ" (another vendor on 2100). USD at 0.92 from 1 Nov 2026 and 0.95 from
20 Nov. Unless a scenario says otherwise: PI-1 is V's purchase invoice of 1000.00 posted 5 Nov; **PM-1** is a payment
made to V of 1200.00 on 10 Nov applying PI-1, which leaves **PM-1 open +200.00** (an over-payment); SI-1 is C's
invoice of 434.00 posted 5 Nov; **PR-1** is a payment received from C of 500.00 on 10 Nov applying SI-1, which leaves
**PR-1 open −66.00** (payments Y13).

## 1. Refund received from a vendor

| # | Given | When | Then |
| --- | --- | --- | --- |
| RF1 | PI-1, PM-1 open +200.00 | `payment.record-vendor-refund` V, 20 Nov, 1020, 200.00, applying PM-1 | PR-1 (series PR). `payments.payment-recorded` (PR-1, direction received, party V, "Tarnija AS", bank 1020, control 2100, 20 Nov, EUR, rate 1, 200.00 / 200.00, no reference, no suggestions); `payments.item-opened` PR-1 kind `vendor-refund`, role payment, party V, 2100, posted, dated and due 20 Nov, EUR at 1, −200.00 / −200.00, no reference; settlement (id = the command's id, document PR-1, party V, 2100, EUR, 20 Nov) lines PR-1 −200.00, PM-1 200.00, realised 0; `payments.item-settled` PR-1 (counter PM-1) and PM-1 (counter PR-1). Entry PR-1 20 Nov: 1020 +200.00, 2100 −200.00 (party V), both lines `PR-1`; no other entry, no tax line. PM-1 and PR-1 closed; V's balance on 2100 is 0 |
| RF2 | PI-1 paid in full by PM-1 (1000.00 on 10 Nov); `purchase.post-credit-memo` for PI-1 on 12 Nov (PC-1 open +1000.00: the vendor owes it back) | Vendor refund V, 20 Nov, 1000.00, applying PC-1 | Settlement lines PR-1 −1000.00, PC-1 1000.00; PC-1 and PR-1 closed; V's balance 0 |
| RF3 | PI-1, PM-1 open +200.00 | Vendor refund 50.00, no applications; then `settlement.apply-payment` PR-1 → PM-1 on 21 Nov | First: PR-1 open −50.00 (a credit on V), V's balance +150.00 (= PM-1 +200.00 − 50.00), PM-1 still +200.00. Then: settlement lines PR-1 −50.00, PM-1 50.00; PM-1 open +150.00; PR-1 closed |
| RF4 | PI-1, PM-1 open +200.00, PR-1 a vendor refund of 50.00 unapplied | `settlement.apply-payment` PM-1 → PR-1 on 21 Nov | The over-payment applied to the refund: lines PM-1 50.00, PR-1 −50.00; PR-1 closed; PM-1 open +150.00 |
| RF5 | PI-1, PM-1 open +200.00 | Vendor refund 150.00 applying PM-1; 250.00 applying PM-1 | 150.00: PM-1 open +50.00, PR-1 closed. 250.00: PM-1 closed, PR-1 open −50.00 (more came back than was open: a credit on V) |
| RF6 | PI-1 = 1116.43 USD posted 5 Nov at 0.92 (−1116.43 / −1027.12); PM-1 = 1200.00 USD, `bankAmount` 1080.00, 20 Nov, applying PI-1 (FX6: PI-1 closed, gain 22.33, PM-1 open +83.57 USD / +75.21) | Vendor refund V, 25 Nov, 1020, 83.57 USD, `bankAmount` 76.00, applying PM-1 | PR-1. Entry PR-1 25 Nov: 1020 +76.00 (no source), 2100 −76.00 (party V, source −83.57 USD). `payment-recorded`: USD, 83.57, amount accounting 76.00, `bankAmount` 76.00, rate 0.9094172550 (= 76.00 / 83.57). Item PR-1 −83.57 USD / −76.00. Settlement lines PR-1 −83.57 / −76.00, PM-1 83.57 / 75.21; realised gain 0.79 on 3510: entry PR-1 25 Nov 2100 +0.79 (party V, source 0.00 USD), 3510 −0.79, lines `PR-1 PM-1`. PM-1 and PR-1 closed in USD and EUR; V's balance on 2100 is 0 and V's USD source amounts on 2100 net 0; 1020 moved by exactly +76.00 |
| RF7 | RF6's givens | Two refunds applying PM-1: 40.00 USD with `bankAmount` 36.40 on 25 Nov; 43.57 USD with `bankAmount` 39.60 on 26 Nov (the vendor refunded card charge by card charge) | First: PM-1's part round(75.21 × 40.00 / 83.57) = 36.00, gain 0.40, PM-1 open +43.57 USD / +39.21. Second: the remaining 39.21, gain 0.39; PM-1 closed. 0.79 in total, as RF6 (the base-currency part rule, payments §1) |
| RF8 | RF6's givens | Simulate RF6 | The simulation shows the payment entry and the exchange entry (3510 −0.79) and the number preview PR-1; it writes nothing |
| RF9 | RF3's PR-1 unapplied | `payment.reverse` PR-1 on 21 Nov | Entry PR-1 21 Nov: 1020 −50.00, 2100 +50.00 (party V); `payments.payment-reversed`, `payments.item-reversed`; PR-1 reversed (on `open-item.list?status=reversed`); V's balance +200.00 again |
| RF10 | RF1 committed | `payment.reverse` PR-1; `settlement.unapply` RF1's settlement on 21 Nov, then `payment.reverse` PR-1 on 21 Nov | Refused `payment.applied` (`paymentNo`) suggesting `settlement.unapply` (Y48). After the unapply: PM-1 open +200.00 and PR-1 open −200.00 again; then reversed: 1020 −200.00, 2100 +200.00 (V); 1020 and V's 2100 as before RF1 |
| RF11 | PI-1, PM-1 | Vendor refund with amount 0, −5 or 10.001; currency XYZ; to account 1200; to account 1999; dated 20 Nov with November closed; `bankAmount` 200.00 on a EUR refund; `bankAmount` 0 on a USD refund | `payment.amount-invalid` (`amount`); `currency.not-found` (`currency`); `payment.account-not-direct` (`bankAccount`); `account.not-found` (`bankAccount`); `period.closed`; `payment.bank-amount-same-currency` (`bankAmount`); `payment.bank-amount-invalid` (`bankAmount`). Nothing posted, no number drawn |
| RF12 | — | Vendor refund from a vendor no module knows; with customer C's id as `vendorId` | `payment.party-not-found` (`vendorId`), both: a customer is not a vendor |
| RF13 | RF1 committed | The same command again (same command id) | A duplicate: one PR-1, one entry, one settlement; series PR not advanced |
| RF14 | V blocked (`vendor.update` blocked) after PM-1 | RF1 | Recorded and applied as RF1: blocking stops new invoices only (parties P42) |
| RF15 | PM-1 (vendor refund); PR-1 open −66.00 (customer refund); expense account X-EXPENSE allowing direct posting (#451) | Vendor refund or customer refund with `bankAccount` X-EXPENSE | `payment.bank-account-not-asset` (`bankAccount`), as payments Y23; nothing posted, no number drawn. With an asset account it commits |

## 2. Refund paid to a customer

| # | Given | When | Then |
| --- | --- | --- | --- |
| RF20 | SI-1, PR-1 open −66.00 | `payment.record-customer-refund` C, 20 Nov, 1020, 66.00, applying PR-1 | PM-1 (series PM). `payment-recorded` (PM-1, direction made, party C, "Acme OÜ", bank 1020, control 1200, 20 Nov, EUR, 1, 66.00 / 66.00); item PM-1 kind `customer-refund`, role payment, party C, 1200, +66.00 / +66.00, due 20 Nov; settlement lines PM-1 66.00, PR-1 −66.00; item-settled PM-1 (counter PR-1), PR-1 (counter PM-1). Entry PM-1 20 Nov: 1200 +66.00 (party C), 1020 −66.00, lines `PM-1`. Both closed; C's balance on 1200 is 0 |
| RF21 | SI-1 paid in full by a payment received of 434.00 on 10 Nov; `sales.post-credit-memo` for SI-1 on 12 Nov (SC-1 open −434.00) | Customer refund C, 20 Nov, 434.00, applying SC-1 | Settlement lines PM-1 434.00, SC-1 −434.00; SC-1 and PM-1 closed; C's balance 0 |
| RF22 | C, no open items | Customer refund 100.00, no applications | PM-1 open +100.00 (a debit on C: money C owes back); C's balance +100.00 |
| RF23 | SI-1 = 124.00 USD posted 5 Nov at 0.92 (114.08); PR-1 = 150.00 USD, `bankAmount` 141.00, 20 Nov, applying SI-1 (PR-1's part 116.56, gain 2.48; PR-1 open −26.00 USD / −24.44) | Customer refund C, 21 Nov, 1020, 26.00 USD, `bankAmount` 25.00, applying PR-1 | PM-1: 1200 +25.00 (party C, source +26.00 USD), 1020 −25.00 (no source); rate 0.9615384615. Settlement lines PM-1 26.00 / 25.00, PR-1 −26.00 / −24.44; realised loss 0.56: entry PM-1 21 Nov 1200 −0.56 (party C, source 0.00 USD), 4510 +0.56, lines `PM-1 PR-1`. C's balance 0, C's USD source amounts on 1200 net 0 |
| RF24 | — | Customer refund to an unknown customer; with vendor V's id as `customerId`; amount 0 | `customer.not-found` (`customerId`), both; `payment.amount-invalid` (`amount`). Nothing posted, no number drawn |
| RF25 | RF22 | `payment.reverse` PM-1 on 21 Nov | Entry PM-1: 1200 −100.00 (party C), 1020 +100.00; PM-1 reversed; C's balance 0 |
| RF26 | RF20 committed | The same command again | A duplicate: one PM-1; series PM not advanced |

## 3. Wrong direction, wrong party

| # | Given | When | Then |
| --- | --- | --- | --- |
| RF30 | PI-1 open −1000.00 (no PM) | Vendor refund 100.00 applying PI-1 | `settlement.not-opposite` (`applications[0].documentNo`): a vendor invoice is a credit item, as the refund; nothing posted, no number drawn |
| RF31 | PM-1 of V open +200.00; W with an over-payment PM-2 open +50.00; SI-1; PR-1 of C open −66.00 | Vendor refund from V applying PM-2; applying SI-1; applying PR-1 | `settlement.party-mismatch` (`applications[0].documentNo`), each |
| RF32 | SI-1 open 434.00; PR-1 of D open −20.00; PM-1 of V open +200.00 | Customer refund to C applying SI-1; applying D's PR-1; applying PM-1 | `settlement.not-opposite`; `settlement.party-mismatch`; `settlement.party-mismatch` (all on `applications[0].documentNo`) |
| RF33 | PM-1 (EUR) open +200.00 | Vendor refund 200.00 USD applying PM-1 | `settlement.currency-mismatch` (`applications[0].documentNo`) |
| RF34 | PM-1 open +200.00 | Vendor refund 300.00 applying PM-1 300.00 | `settlement.amount-exceeds-open` (`applications[0].amount`) |
| RF35 | A vendor refund PR-1 unapplied (−50.00); PI-2 of V open −80.00 | `settlement.apply-payment` PR-1 → PI-2; `settlement.apply-credit-memo` naming PR-1 | `settlement.not-opposite` (`applications[0].documentNo`); `settlement.wrong-document-kind` (`creditMemoNo`) |

## 4. Bank matching

LHV statement S7 (EUR, `LHV-2026-11-007`): **R1** 20 Nov +200.00 (bank ref `R1`, counterparty "Tarnija AS", money in),
**R2** 20 Nov −66.00 (bank ref `R2`, counterparty "Acme OÜ", money out). PR-1 above is C's payment, so a vendor refund
is PR-2 and a customer refund PM-2 here.

| # | Given | When | Then |
| --- | --- | --- | --- |
| RF40 | PM-1 open +200.00, S7 | `payment.record-vendor-refund` V, 20 Nov, 1020, 200.00, applying PM-1, `bankEntryId` R1 | RF1 (as PR-2) and `bank.entry-matched` (R1, PR-2, recorded) after the payment's events; R1 matched to PR-2; 1020 moved by +200.00 |
| RF41 | PM-1, S7 | Vendor refund with R1 and: amount 199.00; dated 21 Nov; to 1000; 200.00 USD without `bankAmount`. With R2 (money out) | `bank-entry.amount-mismatch` (`amount`); `bank-entry.date-mismatch` (`postingDate`); `bank-entry.account-mismatch` (`bankAccount`); `bank-entry.currency-mismatch` (`currency`). `bank-entry.direction-mismatch` (`bankEntryId`). Nothing posted, no number drawn, the entry stays open |
| RF42 | PR-1 open −66.00, S7 | `payment.record-customer-refund` C, 20 Nov, 1020, 66.00, applying PR-1, `bankEntryId` R2; the same with R1 | PM-2 and `bank.entry-matched` (R2, PM-2, recorded); with R1: `bank-entry.direction-mismatch` (`bankEntryId`) |
| RF43 | RF40 committed | Another vendor refund with R1; a refund with an unknown entry id | `bank-entry.not-open` (`bankEntryId`); `bank-entry.not-found` (`bankEntryId`) |
| RF44 | A vendor refund PR-2 of 200.00 on 20 Nov recorded without an entry; S7 | `bank-entry.match-payment` R1 ↔ PR-2; R2 ↔ PR-2 | `bank.entry-matched` (R1, PR-2, linked), no entry posted; R2: `bank-entry.direction-mismatch` (`paymentNo`) |
| RF45 | RF6's givens; LHV statement with a credit of 76.00 on 25 Nov (R3) | RF6 with `bankEntryId` R3; the same with `bankAmount` 75.99 | Matched (R3, PR-1, recorded); 75.99: `bank-entry.amount-mismatch` (`bankAmount`), nothing posted (FX21) |
| RF46 | RF40 committed | `settlement.unapply` its settlement, then `payment.reverse` PR-2 | The reversal also emits `bank.entry-unmatched` (R1, PR-2, reason `payment-reversed`); R1 open again (B37) |
| RF47 | V has account A in effect; a customer refund PM-2 of 66.00 on 20 Nov from 1020; a vendor refund PR-2 | `payment-file.create` (LHV, 20 Nov) with PM-2; with PR-2 | `payment-file.not-a-vendor-payment` (`lines[0].paymentNo`); `payment-file.not-a-payment-made` (`lines[0].paymentNo`); no file |
| RF48 | S7 | `bank-entry.post-to-account` of an entry to a control account: R1 (money in) to 2100; R2 (money out) to 1200; R1 to 1200; R2 to 2100 | `bank-entry.control-account` (`lines[0].account`) whose suggestion follows the entry's sign: `payment.record-vendor-refund`; `payment.record-customer-refund`; `payment.record-received`; `payment.record-made` (amends bank-web BW10) |

## 5. Lists, records and forms

| # | Given | When | Then |
| --- | --- | --- | --- |
| RF50 | PM-1 of V open +200.00; a vendor refund PR-2 of 50.00 unapplied; PR-1 of C open −66.00; a customer refund PM-2 of 10.00 unapplied | `open-item.list?partyId=V`; `?kind=vendor-refund`; `?kind=customer-refund` | V: PM-1 (kind `payment`, +200.00) and PR-2 (kind `vendor-refund`, party kind `vendor`, amount −50.00, open −50.00, status `open`), in due-date order; `vendor-refund`: PR-2 only; `customer-refund`: PM-2 only (party kind `customer`, +10.00) |
| RF51 | — | The open item list's `kind` options; the open item record of PR-2 | `vendor-refund` *Refund from vendor* / *Hankija tagasimakse*, `customer-refund` *Refund to customer* / *Tagasimakse kliendile*, beside the existing kinds. The record: kind `vendor-refund`, role `payment`, open −50.00 |
| RF52 | RF40's S7 imported, nothing matched | Read the records of R1 and R2; of R1 after RF40 | R1 (open, money in): `refundKind` `vendor-refund` and the action *Record refund from vendor* / *Registreeri hankija tagasimakse* = `payment.record-vendor-refund` prefilled `postingDate` = booking date, `bankAccount` = the bank account's G/L, `amount` = the entry's amount (positive), `currency`, `reference`, `bankEntryId` = the entry. R2 (open, money out): `refundKind` `customer-refund` and *Record refund to customer* / *Registreeri tagasimakse kliendile* = `payment.record-customer-refund`, prefilled the same. Matched, posted, duplicate and void entries: no `refundKind`, no refund action. A proposed entry offers it too (the proposal may be wrong). The entry record has 10 actions (bank-web BW34's 8 and these 2) |
| RF53 | — | Views `payment.vendor-refund`, `payment.customer-refund` | Forms on `payment.record-vendor-refund` / `payment.record-customer-refund`, preview `journal-lines`, titles *Record refund from vendor* / *Registreeri hankija tagasimakse* and *Record refund to customer* / *Registreeri tagasimakse kliendile*; header fields `vendorId` (or `customerId`), `postingDate`, `bankAccount`, `amount`, `currency`, `bankAmount`, `reference`, then the *Applies to* section with `applications`; the open-item picker of `applications[].documentNo` filtered `partyId` = `$vendorId` (or `$customerId`) |
| RF54 | The web form *Record refund from vendor* on the real contracts | Pick vendor Antares Cloud Inc, 83.57 USD, *Amount in account currency* 76.00, post | One `payment.record-vendor-refund` with `vendorId`, `amount` 83.57, `currency` USD, `bankAmount` 76.00 (numbers, not text); an empty bank amount is sent as null |

## 6. A vendor's credit note whose invoice is not in New Day

| # | Given | When | Then |
| --- | --- | --- | --- |
| RF60 | V; the credited invoice was booked and paid before New Day (migration: only opening balances); LHV statement line R4 20 Nov +25.00 (money in, "Antares Cloud Inc"), the refund of credit note `ABCD1234-0012-CN-01` for a reverse-charged service | `bank-entry.post-to-account` R4, `vendorId` V, `vendorDocumentNo` `ABCD1234-0012-CN-01`, lines [{ 4100, RC-PURCHASE }] | Posted (bank-web BW79a, a refund of a purchase): BP-1 20 Nov: 1020 +25.00; 4100 −25.00; 1310 −6.00; 2411 +6.00 (the self-assessed VAT reversed). The event names party V and the vendor's document number; R4 `posted` (cleared, linked to its document BP-1). V's balance on 2100 does not change (no party on any line) |
| RF61 | RF60 | A `payment.record-vendor-refund` of 25.00 left unapplied instead | Accepted, but V keeps a credit of −25.00 on 2100 that nothing in New Day can close: this is why RF60 is the way for credit notes of invoices that are not in New Day (open question 5) |

## Invariants (property-tested)

Over random sequences of EUR and USD sales and purchase invoices and credit memos, payments received and made, vendor
refunds and customer refunds (USD ones with and without `bankAmount`), applications (in both directions between
payments, refunds and credit memos), unapplications and reversals:

- the kernel's harness: every entry balances, simulate equals execute and writes nothing, a refused command changes
  nothing, replay rebuilds identical state;
- **payables and receivables equal the open items, at all times**: per party and control account, the open base
  amounts of the items (refunds included) equal the ledger balance, and their open USD amounts the ledger's USD source
  amounts;
- an item's open amount is its original minus the settlements that hold, never past zero;
- **the bank G/L follows the money**: 1020 equals the sum of the payments not reversed, + amount accounting for
  direction `received` (refunds from vendors included) and − for `made` (refunds to customers included);
- **refund then undo is a no-op**: unapplying every settlement and reversing every payment and refund leaves every
  invoice and credit memo item at its original amounts and 1020, 3510 and 4510 at 0;
- retrying any committed command with its id is a duplicate and changes nothing; on PostgreSQL two refunds racing for
  the same open over-payment cannot both take it: when the winner closes it, the loser is refused
  `settlement.item-closed` (payments Y42) and draws no number.

## Not in this change

- **A purchase credit memo without an invoice in New Day** (a credit memo with its own lines that names the vendor's
  original invoice number as text): see open question 5; RF60 covers the bank side.
- Proposals for refunds on import (a money-in entry from a vendor's IBAN proposing *Record refund from vendor*): the
  bank §3 rules stay as they are; a person chooses the action on the entry.
- Payment files for customer refunds (customers have no confirmed bank accounts; refused, RF47).
- Partial purchase credit memos (`purchase.post-credit-memo` still credits an invoice in full).
- Refunds in a third currency (`bankAmount` stays the base currency, FX open question 2).

## Open questions (with the test author's choices)

1. **Two new commands, not a vendor on `payment.record-received`.** Making `customerId` optional beside a new
   `vendorId` would change a published contract (`customerId` from required to optional), need an "exactly one of"
   rule that JSON Schema and the MCP tool cannot state, and give the customer picker and the payments spec's approved
   scenarios a second meaning. Two commands keep one meaning per contract, a required party of the right kind with its
   own picker, an MCP tool an agent can choose by name ("record refund from vendor"), and leave every approved payments
   and bank test untouched except the lists of commands. *Choice: `payment.record-vendor-refund` and
   `payment.record-customer-refund`, members exactly as the payment commands.*
2. **Series by the money's direction.** A vendor refund draws from PR, a customer refund from PM, so the received and
   made series stay "money in" and "money out" (what the bank statement shows) and no country pack version changes.
   Alternative: own series (e.g. RV, RC), which needs Estonian pack version 12. *Choice: PR and PM.*
3. **Kinds `vendor-refund` and `customer-refund`, role payment.** The open item list shows a refund as a payment of
   its own kind, so a bookkeeper can filter them and tell a vendor's refund from a payment received from a customer.
   `payments.payment-recorded` keeps its shape (direction + party tell a refund); its `direction` documentation
   becomes "money in / money out".
4. **Applications in both directions.** `settlement.apply-payment` accepts a refund as the payment (refund → the
   over-payment) and an over-payment as the payment (PM-1 → the refund): both are payment items of opposite sign, and
   the payments rules (one party, account, currency; opposite signs) already decide. No new settlement command.
5. **A purchase credit memo without its invoice in New Day: not in this change; use a bank posting.** The credit memo
   today copies its invoice's lines and tax (it credits the invoice in full); without the invoice it needs its own
   lines, tax categories, VAT dates and KMD treatment (a negative purchase in box 5/6 and in INF B), which is a
   purchasing feature with its own scenarios and changes approved purchases and tax-return tests. For the case at hand
   (the credited invoice was settled before migration, so nothing is open in New Day) the money-in entry is posted with
   `bank-entry.post-to-account` naming the vendor and `vendorDocumentNo` = the credit note's number: it reduces the
   expense and the deductible or self-assessed VAT and clears the entry (RF60). A refund recorded against nothing
   would leave a credit on the vendor forever (RF61). *Recommendation: a follow-up issue "purchase credit memo
   without invoice" (lines and tax like a purchase invoice, `vendorInvoiceNo` of the original as text), if Villem
   wants the credit note as a purchase document rather than a bank posting.*
6. **Payment files refuse customer refunds** with a code of their own (`payment-file.not-a-vendor-payment`), since
   "not a payment made" would be untrue.
7. **The bank entry record's refund actions** need a field that combines "open" and "money in/out", because a record
   action has one condition: `BankEntryView` gains `refundKind` (hidden; `vendor-refund`, `customer-refund` or null).
   They are offered on proposed entries too.
8. **Process.** `PaymentsSurfaceTests.Y80_the_payments_module_handles_exactly_the_commands_of_the_spec` (two more
   commands) and `BankReadTests.BW32_BW34_…` (8 → 10 actions) are approved tests that change with this spec; the
   PR needs `villem-approved` (it is under `docs/specs/` anyway).

## Labels

| Member | en | et |
| --- | --- | --- |
| `payment.record-vendor-refund` | Record refund from vendor | Registreeri hankija tagasimakse |
| `payment.record-customer-refund` | Record refund to customer | Registreeri tagasimakse kliendile |
| `vendorId` | Vendor | Hankija |
| `customerId` | Customer | Klient |
| other members | as `payment.record-received` | as `payment.record-received` |
| kind `vendor-refund` | Refund from vendor | Hankija tagasimakse |
| kind `customer-refund` | Refund to customer | Tagasimakse kliendile |
| `payment-file.not-a-vendor-payment` | Only payments made to vendors can go in a payment file. | Maksefaili saab panna ainult hankijatele tehtud makseid. |
