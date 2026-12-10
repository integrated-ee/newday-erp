# Foreign-currency items paid from a base-currency account; writing off small remainders

**Goal.** A company pays a foreign-currency invoice from its base-currency bank account (a USD SaaS invoice paid by
card from the EUR account) and records what the bank actually took: the invoice is settled in its own currency, the
bank G/L account moves by exactly the statement amount, and the difference against the invoice's booked base amount
is a realised exchange gain or loss. The same for money received. And a company can close a small remainder (a
0.02 rounding, bank charges the payer deducted) by writing it off to an account of its choice, within a tolerance it
sets, with a reason, and undo that write-off by compensation. Today the bank G/L drifts from the statement every
month and such remainders stay open forever.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry your choices. Amended 2 Dec 2026 after the code
review (orchestrator decisions: cumulative tolerance per item, weak-currency remainders, bank accounts in another
currency, rate-deviation warning; scenarios FX14, FX24, FX25, WO14-WO16, WO26, WO27).

**Issues:** #372 (gap review 2 Dec 2026, gaps 3 and 5). Extends `docs/specs/slice-2/payments.md` §4 (realised
exchange differences) and amends `docs/specs/slice-3/bank.md` B32 and B35 (matching). Reads
`docs/specs/slice-4/month-end.md` §4 (revaluation) unchanged.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, journal
lines or a typed error (`code`, field). Amounts in EUR unless stated; journal amounts are debit positive; a line's
source amount is shown in brackets when it has one. Rates are base currency per one unit (0.92 EUR per USD). Every
scenario is also simulated: the simulation returns exactly what execute writes and writes nothing (K3).

## Model

- **Amount in the account currency (`bankAmount`).** `payment.record-received` and `payment.record-made` get an
  optional `bankAmount`: when the payment's currency is not the base currency and the money moved on a base-currency
  bank or cash account, the amount the bank actually credited or debited, in the base currency. Then:
  - the payment's base amount (`AmountAccounting`) **is** `bankAmount`; no rate is looked up for the posting date;
  - the payment entry posts the bank or cash line at `bankAmount` **with no source amount** (the account is a
    base-currency account), and the control account line at −`bankAmount` / +`bankAmount` with the payment currency
    amount as its source amount, as today;
  - `payments.payment-recorded` carries `bankAmount`, and its `exchangeRate` is `bankAmount / amount` rounded half
    away from zero to 10 decimals (information only; nothing is computed from it);
  - the payment item is opened in the payment currency with `bankAmount` as its base amount, so every settlement
    computes the realised difference exactly as payments §4 does today: the item's booked base part against the
    payment's base part (the base-currency part rule unchanged).
  `bankAmount` is refused on a base-currency payment. Without it, nothing changes (a USD payment into a USD account
  converts at the rate table, payments Y50).
  - **A bank account in another currency refuses it** (orchestrator decision): when the bank module is installed and the
    payment's G/L account is the G/L account of a company bank account whose currency is not the base currency, the
    bank module refuses `bankAmount` with `bank-account.not-base-currency` (`bankAmount`): such an account posts in its
    own currency at the rate table. Without the bank module there is no bank account to ask, and nothing is refused.
  - **A rate far from the table warns** (orchestrator decision): when the rate table has a rate for the currency on the
    posting date and the implied rate `bankAmount / amount` differs from it by more than 10 % of the table's rate, the
    command commits with the warning `payment.bank-rate-deviates` (`bankAmount`, args `rate` the implied rate, `tableRate`).
    It is a warning, never a refusal (card fees and weekend rates are real); simulate shows it before posting. Without a
    usable rate on that date (none, or outdated) there is no warning and no refusal: `bankAmount` needs no rate.
- **Unrealised revaluation.** Month-end §4 revaluation reverses itself on the first day of the next period and never
  changes an open item's booked amounts (month-end decision 7). So a settlement always realises the full difference
  against the booked base amount, and over an item's life the realised plus the unrealised result equals the base
  difference between booking and payment. This change adds no revaluation logic; FX12 and the lifecycle property
  prove the two work together.
- **Write-off.** `settlement.write-off` closes what is still open of one open item (any role: invoice, credit memo,
  payment; receivables or payables). It is a **settlement of its own** (id = the command's id, stream
  `payments.settlement/{company}:{id}`) with one line, the item's remainder, and one `writeOffs` entry for the same
  amounts. It posts one entry, dated the write-off date, document no. = the item's number, every line's text = the
  reason: the control account line −remainder (base, naming the party, with the item-currency remainder as source
  amount when the item is in a foreign currency) and the write-off account +remainder. A debit remainder (the company
  is owed it: an invoice's rest, an over-payment to a vendor) goes to the **write-off losses account**; a credit
  remainder (the company owes it: a vendor invoice's rest, a customer's over-payment) to the **write-off gains
  account**. `settlement.unapply` is its compensating command, exactly as for every other settlement.
- **Tolerance, cumulative per item** (orchestrator decision after review). The payment setup gets a **write-off
  tolerance** in the base currency. The base amounts written off on one item by the write-offs still in force (their
  settlements not unapplied), plus the new one, must not exceed it (absolute); otherwise the write-off is refused with
  `settlement.write-off-over-tolerance` (args `remaining` the new write-off's base amount, `tolerance`, `writtenOff` the
  base amount already written off on the item). This holds for `settlement.write-off` and for the payment-time flag, so
  "pay short, write off, unapply, reverse, repeat" cannot forgive more than the tolerance (WO14). Unapplying a
  write-off gives its amount back to the allowance. Without a tolerance nothing can be written off. The tolerance counts
  **base amounts only**: for a foreign-currency item (also one paid with `bankAmount`) it is the base remainder, never
  the item-currency remainder.
- **A remainder of 0.00 in the base currency** (a weak currency such as IDR with 0 decimals: 1 IDR left is 0.00 EUR)
  can be written off: its direction comes from the sign of the item-currency remainder (debit: losses account; credit:
  gains account), it needs only that direction's account, and the control line carries the item-currency remainder as
  its source amount, so the item's currency balance closes (WO15).
- **Payment-time tolerance.** `PaymentApplication` gets `writeOffRemainder` (default false). When true, what is still
  open of that item after the application is written off **in the same settlement**: the settlement's lines are as
  today (the item's line is its whole part, paid plus written off) and `writeOffs` names the written-off part. The
  same tolerance and accounts apply; `reason` is null. Usable on `payment.record-received`, `payment.record-made`,
  `settlement.apply-payment` and `settlement.apply-credit-memo`. Unapplying that settlement gives everything back,
  the write-off included.
- **Settlement arithmetic with write-offs.** Item-currency: Σ lines.amount = Σ writeOffs.amount. Base: D = Σ
  lines.amountAccounting − Σ writeOffs.amountAccounting; the realised exchange difference is −D (payments §4
  unchanged when there are no write-offs). Entries of one command, in order: the payment entry (when the command
  records a payment), the exchange entry (when D ≠ 0), the write-off entry (when there are write-offs). The
  payment-time write-off entry has document no. = the settlement's document (the payment or credit memo applied) and
  line texts `{settlement's document} {item}` like the exchange entry (e.g. `PR-1 SI-1`).
- **Payment setup** (`payment-setup.set`, versioned record `payments.setup`) gains `writeOffTolerance` (null keeps),
  `writeOffGainsAccount` and `writeOffLossesAccount` (null keeps, empty clears; checked like the exchange accounts:
  existing, not blocked, direct posting allowed). `PaymentSetupState` gains the three, null by default. The Estonian
  pack does not fill them (open question 6).
- **Scope.** `settlement.write-off` is `payment.post` (`settlement.*`). Agents may run it; the tolerance is the guard
  (open question 8).

Givens: company "Demo OÜ", base EUR, the Estonian pack applied (receivables 1200, payables 2100, bank 1020, realised
exchange gains 3510 and losses 4510, unrealised 3520 and 4520, other operating income 3100, rounding 4900); customer C,
vendor V; USD created with rate 0.92 from 1 Nov 2026 and 0.95 from 20 Nov. Company bank account LHV (EUR, G/L 1020).
In sections 1 and 2, PI-1 is V's purchase invoice of **1116.43 USD** posted 5 Nov at 0.92 = **1027.12** (item
−1116.43 / −1027.12) and SI-1 is C's sales invoice of 124.00 USD posted 5 Nov at 0.92 = 114.08. In sections 3 and 4,
SI-1 is C's EUR invoice of 434.00 posted 5 Nov (payments Y1) and PI-1 V's EUR purchase invoice of 1000.00, unless a
scenario says USD (WO5: SI-1 124.00 USD; WO21: PI-1 1116.43 USD as above).
"Write-off setup": `payment-setup.set` with `writeOffTolerance` 1.00, `writeOffGainsAccount` 3100,
`writeOffLossesAccount` 4900.

## 1. Paying a foreign-currency item from a base-currency account

| # | Given | When | Then |
| --- | --- | --- | --- |
| FX1 | PI-1 | `payment.record-made` V, 20 Nov, 1020, 1116.43 USD, `bankAmount` 1003.91, applying PI-1 | PM-1. Entry PM-1 20 Nov: 2100 +1003.91 (party V, source +1116.43 USD), 1020 −1003.91 (no source amount). `payment-recorded`: currency USD, amount 1116.43, amount accounting 1003.91, `bankAmount` 1003.91, rate 0.8992144604 (not the table's 0.95). Item PM-1 +1116.43 / +1003.91. Settlement (id = command id): PM-1 1116.43 / 1003.91, PI-1 −1116.43 / −1027.12, realised gain 23.21 on 3510; entry PM-1 20 Nov: 2100 +23.21 (party V, source 0.00 USD), 3510 −23.21, lines `PM-1 PI-1`. PI-1 and PM-1 closed; V's balance on 2100 is 0; 1020 moved by exactly −1003.91 |
| FX2 | SI-1 | `payment.record-received` C, 20 Nov, 1020, 124.00 USD, `bankAmount` 116.50, applying SI-1 | PR-1: 1020 +116.50 (no source), 1200 −116.50 (party C, source −124.00 USD); rate 0.9395161290; settlement PR-1 −124.00 / −116.50, SI-1 124.00 / 114.08, gain 2.42: 1200 +2.42 (C), 3510 −2.42; C's balance 0 |
| FX3 | SI-1 | Same with `bankAmount` 110.00 | Loss 4.08: 1200 −4.08 (C), 4510 +4.08; C's balance 0 |
| FX4 | PI-1 | Made 500.00 USD with `bankAmount` 450.00 applying PI-1 on 20 Nov; then 616.43 USD with `bankAmount` 555.00 on 21 Nov | First: PI-1's part round(1027.12 × 500 / 1116.43) = 460.00, gain 10.00, PI-1 open −616.43 / −567.12. Second: the remaining 567.12, gain 12.12; PI-1 closed; 22.12 in total = 1027.12 − 1005.00 |
| FX5 | PI-1 | Made 1116.43 USD, `bankAmount` 1003.91, no applications, on 20 Nov; then `settlement.apply-payment` PM-1 → PI-1 on 21 Nov | PM-1 open +1116.43 / +1003.91 (no exchange entry yet); the application realises 23.21 on 21 Nov |
| FX6 | PI-1 | Made 1200.00 USD, `bankAmount` 1080.00, applying PI-1 | PI-1 closed; PM-1's part round(1080.00 × 1116.43 / 1200.00) = 1004.79, gain 22.33; PM-1 open +83.57 USD / +75.21 |
| FX7 | PI-1 | `bankAmount` 0, −1.00 or 1003.915; `bankAmount` 434.00 on a EUR payment (currency left out or EUR) | `payment.bank-amount-invalid` (`bankAmount`); `payment.bank-amount-same-currency` (`bankAmount`); nothing posted, no number drawn |
| FX8 | PI-1 | Simulate FX1 | The simulation shows both entries, the 3510 line −23.21 included, and the number preview PM-1; it writes nothing |
| FX9 | FX1 | `settlement.unapply` FX1's settlement on 21 Nov, then `payment.reverse` PM-1 on 21 Nov | Exchange entry reversed (2100 −23.21 party V, 3510 +23.21); PI-1 −1116.43 / −1027.12 open again; then PM-1 reversed: 2100 −1003.91 (V, source −1116.43 USD), 1020 +1003.91 (no source). 1020, 3510 and V's 2100 are as before FX1. `payment.reverse` before the unapply stays refused `payment.applied` (payments Y48) |
| FX10 | FX1 committed | The same command again (same id) | A duplicate: one PM-1, one exchange entry; series PM not advanced |
| FX11 | November closed | FX1 | `period.closed`; nothing posted |
| FX12 | PI-1; `revaluation.post` 30 Nov at 0.95 (RV-1: PI-1 revalued to −1060.61, 4520 +33.49, reversed 1 Dec) | Made 1116.43 USD on 10 Dec, `bankAmount` 1003.91, applying PI-1 | Realised gain 23.21 against the booked 1027.12 (not the revalued 1060.61); 4520 nets 0 after 1 Dec; over PI-1's life realised + unrealised = 23.21 = 1027.12 − 1003.91 |
| FX13 | Payment setup without a gains account | FX1 | `setup.missing-account` suggesting `payment-setup.set` (payments Y55 holds for bank amounts) |
| FX14 | PI-1; USD 0.95 on 20 Nov | Made 1116.43 USD with `bankAmount` 937.80 (implied 0.84, 11.6 % below the table); with 960.13 (0.86, 9.5 %); FX1 (0.8992, 5.3 %); an unapplied payment of 99999 IDR (IDR created, no rate at all) with `bankAmount` 5.80 | The first commits with the warning `payment.bank-rate-deviates` (`bankAmount`, args `rate`, `tableRate` 0.95); the others commit without a warning |

## 2. Bank matching (amends `docs/specs/slice-3/bank.md` B32 and B35)

The bank module's check of a payment against a statement entry compares, when the payment has `bankAmount`, the
entry's currency with the **base currency** and the entry's amount with **`bankAmount`**; otherwise as B32 (the
payment's currency and amount). Linking (`bank-entry.match-payment`) does the same with the recorded payment's
`bankAmount`. LHV statement S5 (EUR): L5 20 Nov −1003.91 (card, `ANTARES`), L6 20 Nov +116.50.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FX20 | PI-1, S5 imported | `payment.record-made` V, 20 Nov, 1020, 1116.43 USD, `bankAmount` 1003.91, applying PI-1, `bankEntryId` L5 | FX1 and `bank.entry-matched` (L5, PM-1, recorded); L5 matched |
| FX21 | PI-1, S5 | `bankAmount` 1003.90 with L5; 1116.43 USD without `bankAmount` with L5 | `bank-entry.amount-mismatch` (`bankAmount`); `bank-entry.currency-mismatch` (`currency`) as B32; nothing posted, no number drawn |
| FX22 | SI-1, S5 | `payment.record-received` C, 20 Nov, 124.00 USD, `bankAmount` 116.50, applying SI-1, `bankEntryId` L6 | FX2 and `bank.entry-matched` (L6, PR-1, recorded) |
| FX23 | PM-1 recorded as FX1 without an entry; S5 | `bank-entry.match-payment` L5 ↔ PM-1; a PM recorded with `bankAmount` 1003.90 ↔ L5 | `bank.entry-matched` (L5, PM-1, linked), no entry posted; the other → `bank-entry.amount-mismatch` (`paymentNo`) |
| FX24 | PM-1 recorded as FX1, unlinked | Import a EUR debit −1003.91 with end-to-end id `PM-1`; a debit −1003.90 with `PM-1` | Rule `end-to-end-id` (B27) compares the entry with the payment's `bankAmount`: −1003.91 proposes linking PM-1; −1003.90 proposes nothing |
| FX25 | Bank account LHV-USD (USD, G/L 1021) | Made 1116.43 USD from 1021 with `bankAmount` 1003.91; without `bankAmount` | `bank-account.not-base-currency` (`bankAmount`), nothing posted, no number drawn; without it the payment posts in USD at the table rate as today |

## 3. Writing off a remainder

| # | Given | When | Then |
| --- | --- | --- | --- |
| WO1 | — | Write-off setup; then `payment-setup.set` with tolerance −1.00 or 0.001; gains 9999; losses 1200 | Record: `writeOffTolerance` 1.00, gains 3100, losses 4900, the other fields kept. Refused: `payment-setup.tolerance-invalid` (`writeOffTolerance`); `account.not-found` (`writeOffGainsAccount`); `payment.account-not-direct` (`writeOffLossesAccount`) |
| WO2 | Write-off setup; SI-1 434.00; PR-1 433.98 on 10 Nov applying SI-1 (SI-1 open 0.02) | `settlement.write-off` SI-1, 12 Nov, reason "Rounding by the payer" | Settlement (id = command id): document SI-1, party C, 1200, EUR, 12 Nov, line SI-1 0.02 / 0.02, realised 0, write-off SI-1 0.02 / 0.02 to 4900, reason as given; `payments.item-settled` SI-1 0.02 / 0.02, no counter documents. Entry 12 Nov, document SI-1: 1200 −0.02 (party C), 4900 +0.02, both lines "Rounding by the payer". SI-1 closed; C's balance 0 |
| WO3 | Write-off setup; PI-1 1000.00 EUR; PM-1 999.99 applying it (PI-1 open −0.01) | Write off PI-1 | 2100 +0.01 (party V), 3100 −0.01 (a credit remainder: gains) |
| WO4 | Write-off setup; SI-1; PR-1 434.50 applying SI-1 (PR-1 open −0.50); PM-1 1000.30 applying PI-1 (PM-1 open +0.30) | Write off PR-1; write off PM-1 | 1200 +0.50 (C), 3100 −0.50; 2100 −0.30 (V), 4900 +0.30 |
| WO5 | Write-off setup; SI-1; PR-1 123.99 USD, `bankAmount` 117.00, applying SI-1 on 20 Nov (SI-1's part 114.07, gain 2.93; SI-1 open 0.01 USD / 0.01) | Write off SI-1 on 21 Nov | 1200 −0.01 (C, source −0.01 USD), 4900 +0.01; SI-1 closed in USD and EUR; C's USD source amounts on 1200 net 0 |
| WO6 | Write-off setup; SI-1 with 400.00 paid (open 34.00) | Write off SI-1 | `settlement.write-off-over-tolerance` (`documentNo`, args `remaining` 34.00, `tolerance` 1.00); with exactly 1.00 open it is written off; with 1.01 refused |
| WO7 | No write-off setup (tolerance null); SI-1 open 0.02 | Write off SI-1 | `settlement.write-off-over-tolerance` (`documentNo`, args `tolerance` 0.00) suggesting `payment-setup.set`. Tolerance 1.00 without a losses account → `setup.missing-account` suggesting `payment-setup.set` |
| WO8 | Write-off setup; SI-1 closed; PR-2 reversed | Write off SI-1; SI-9; PR-2 | `settlement.item-closed` (`documentNo`); `settlement.document-not-found` (`documentNo`); `settlement.item-closed` (`documentNo`) |
| WO9 | WO2's givens | Dated 12 Nov after November is closed; dated 4 Nov (before SI-1); reason blank or spaces | `period.closed`; `settlement.before-item` (`postingDate`); `settlement.reason-required` (`reason`); nothing posted |
| WO10 | WO2 | `settlement.unapply` the write-off on 13 Nov; again | `payments.settlement-unapplied`, `payments.item-unsettled` SI-1 0.02 / 0.02; entry 13 Nov, document SI-1: 1200 +0.02 (C), 4900 −0.02; SI-1 open 0.02 again. Again: `settlement.already-unapplied` |
| WO11 | WO2 committed | The same command again (same id) | A duplicate: one write-off entry |
| WO12 | WO2 | `explain` the 4900 line | Facts `settlement.id` (source: the settlement), `settlement.item` `SI-1: 0.02 EUR, 0.02 EUR` (source: the item), `settlement.written-off` `0.02`, `settlement.reason` "Rounding by the payer" |
| WO13 | SI-1 open | Open SI-1's open item record | Action *Write off remainder* (`settlement.write-off`, prefill `documentNo` = the item, `postingDate` = today) |
| WO14 | Write-off setup (1.00); SI-1 434.00. Round 1: PR-1 433.00 applying SI-1, write off SI-1 (1.00), unapply PR-1's settlement, reverse PR-1 (SI-1 open 433.00, 4900 at 1.00) | Round 2: PR-2 432.00 applying SI-1 (open 1.00), write off SI-1; or PR-2 432.00 applying SI-1 with `writeOffRemainder` | Refused `settlement.write-off-over-tolerance` (`documentNo`; with the flag `applications[0].writeOffRemainder`), args `remaining` 1.00, `tolerance` 1.00, `writtenOff` 1.00; 4900 stays at 1.00. After `settlement.unapply` of round 1's write-off, a write-off of 1.00 is allowed again |
| WO15 | Write-off setup with only the gains account (losses cleared); IDR (0 decimals) at 0.000058; PI-1 100000 IDR (5.80); PM-1 99999 IDR with `bankAmount` 5.80 applying PI-1 (PI-1 open −1 IDR / 0.00) | Write off PI-1 | Commits: write-off PI-1 −1 IDR / 0.00 to 3100 (credit, by the IDR sign); PI-1 closed in IDR and EUR; V's IDR source amounts on 2100 net 0; the losses account is not needed |
| WO16 | Write-off setup; 4900 blocked afterwards; SI-1 open 0.02 | Write off SI-1 | `account.blocked`: the account is checked again when posting |

## 4. Payment-time tolerance

| # | Given | When | Then |
| --- | --- | --- | --- |
| WO20 | Write-off setup; SI-1 | `payment.record-received` C, 10 Nov, 1020, 433.98, applying SI-1 with `writeOffRemainder` | PR-1; one settlement: lines PR-1 −433.98, SI-1 434.00; write-off SI-1 0.02 / 0.02 to 4900; reason null. Entries: PR-1 (1020 +433.98, 1200 −433.98 C), then PR-1 1200 −0.02 (C), 4900 +0.02, lines `PR-1 SI-1`. SI-1 and PR-1 closed |
| WO21 | Write-off setup; PI-1 | Made 1116.40 USD, `bankAmount` 1003.88, applying PI-1 with `writeOffRemainder` | Lines PM-1 1116.40 / 1003.88, PI-1 −1116.43 / −1027.12; write-off PI-1 −0.03 / −0.03 to 3100; realised gain 23.21 (= 1027.09 paid part − 1003.88). Entries: payment; exchange 2100 +23.21 (V), 3510 −23.21; write-off 2100 +0.03 (V, source +0.03 USD), 3100 −0.03. PI-1 closed; V's balance 0 |
| WO22 | Write-off setup; SI-1 | Received 430.00 applying SI-1 with `writeOffRemainder` (4.00 left) | `settlement.write-off-over-tolerance` (`applications[0].writeOffRemainder`); nothing posted, no number drawn |
| WO23 | Write-off setup; SI-1 | Received 434.00 applying SI-1 with `writeOffRemainder` | Nothing remains: as payments Y11, no write-off entry, `writeOffs` null |
| WO24 | WO20 | `settlement.unapply` it on 11 Nov | SI-1 434.00 and PR-1 −433.98 open again; the write-off entry reversed (1200 +0.02, 4900 −0.02) |
| WO25 | Write-off setup; SI-1; PR-1 433.98 unapplied | `settlement.apply-payment` PR-1 → SI-1 with `writeOffRemainder` on 12 Nov | As WO20, dated 12 Nov, without the payment entry |
| WO26 | Write-off setup; SI-1 434.00 paid 123.50 by PR-1; SI-2 124.00; SC-1 for SI-1 on 20 Nov (SC-1 open −123.50) | `settlement.apply-credit-memo` SC-1 → SI-2 with `writeOffRemainder` on 21 Nov | SI-2 takes 123.50 and the 0.50 left is written off: entry SC-1 1200 −0.50 (C), 4900 +0.50; SI-2 and SC-1 closed |
| WO27 | WO20 | `explain` the 4900 line | Command `payment.record-received`; facts `settlement.id` (the payment's command id), `settlement.written-off` `0.02`, a `settlement.item` for SI-1 (source: the item); no `settlement.reason` (a payment-time write-off has none) |

## 5. Contracts and screens

| # | Given | When | Then |
| --- | --- | --- | --- |
| FX30 | — | Build | `payment.record-received` and `payment.record-made` have optional `bankAmount`, money in the base currency (no currency field), labelled en "Amount in account currency", et "Summa konto valuutas"; `PaymentApplication` has optional `writeOffRemainder` (en "Write off the rest", et "Kanna jääk maha"); `payment-setup.set` has `writeOffTolerance`, `writeOffGainsAccount`, `writeOffLossesAccount`; `settlement.write-off` (`documentNo`, `postingDate`, `reason` required; en "Write off remainder", et "Kanna jääk maha"; scope `payment.post`) is in REST, MCP tools and UI metadata; every new error code has en and et texts |
| FX31 | — | Views `payment.receive` and `payment.pay` | Place `bankAmount` right after `currency`. The form posts it as a number when filled and null when empty |

## Invariants (property-tested)

Over random sequences of EUR and USD sales and purchase invoices, payments received and made with and without
`bankAmount` (USD), applications with and without `writeOffRemainder`, write-offs, unapplications and reversals:

- the kernel's harness: every entry balances, simulate equals execute and writes nothing, a refused command changes
  nothing, replay rebuilds identical state, every committed step is audited;
- **control accounts equal open items, at all times**: per party and control account, the open base amounts of the
  items equal the ledger balance, and their open USD amounts the ledger's USD source amounts;
- every settlement: Σ lines.amount = Σ writeOffs.amount; −(Σ lines.amountAccounting − Σ writeOffs.amountAccounting)
  = the realised difference; the exchange accounts show the realised differences of the settlements that hold, the
  write-off accounts their written-off base amounts; **per item, the base amounts of the write-offs in force sum to at
  most the tolerance** (sequences include the repeat of WO14);
- every payment with `bankAmount`: amount accounting = `bankAmount`, its bank line is `bankAmount` with no source;
- **pay then reverse is a no-op**: unapplying every settlement and reversing every payment leaves every invoice item
  at its original amounts and the bank, exchange and write-off accounts at 0;
- **realised + unrealised = booking minus payment**: for a USD item revalued or not at a month end and paid in up to
  three parts with any bank amounts, the exchange accounts (realised and unrealised) end at the item's booked base
  amount minus the base amounts paid (receivables; the mirror for payables);
- **the bank G/L follows the statement**: for USD payments matched to EUR statement entries, the 1020 lines of those
  payments sum to the entries' amounts;
- retrying any committed command with its id is a duplicate and changes nothing; on PostgreSQL the same script gives
  the same results, and a write-off racing a payment for the same remainder commits once.

## Not in this change

- Paying an item from a bank account in a third currency (a GBP item from a USD account): `bankAmount` is the base
  currency only.
- Payment files (pain.001) for foreign-currency payments, and proposals that match a EUR statement line to a USD
  invoice (bank §3 rules stay in the entry's currency): the person records the card payment with `bankEntryId`.
- Splitting a payment's bank charges onto a separate expense line in the same command; until then they are written
  off within the tolerance or recorded as a payment of their own (bank B31).
- A tolerance in percent, tolerances per party or per currency, automatic write-off without the flag.
- Showing `bankAmount` on the form only when the payment currency differs from the company's (the form renderer has no
  conditional fields yet; open question 11).
- Estonian pack defaults for the write-off accounts and tolerance (open question 6).
- Refunds, payment discounts.
- Sealing write-off reasons: a reason is free text and may name a person, so `reason` (on `settlement.write-off` and
  `payments.settlement-applied`) is `[UnattributedPersonalData]`: stored in plaintext, listed in the inventory, out of
  reach of erasure and export (ADR 0024, known limits). The same text is the write-off entry's line description.

## Open questions (with the test author's choices)

1. **One field, not a second payment currency.** The payment stays in the item's currency (so it settles the item in
   its currency) and carries the bank's base amount. A payment "in EUR applied to a USD item" would need cross-currency
   settlement, which payments decision 5 refuses. *Choice: `bankAmount` on the payment commands.* The name says what it
   is for an agent (the amount on the bank statement); the label says "Amount in account currency".
2. **Base currency only.** The payments module knows G/L accounts, not bank accounts, and a G/L account is in the base
   currency; a USD bank account (G/L 1021) keeps posting USD source amounts as today. *Choice: `bankAmount` is the
   base currency; refused on a base-currency payment (`payment.bank-amount-same-currency`) rather than accepted when
   equal, so it has one meaning.*
3. **No source amount on the bank line** when `bankAmount` is given: the bank account is a base-currency account, and a
   USD source amount there would make a future bank revaluation revalue EUR money. The control line keeps the USD
   source amount (the item reconciliation needs it).
4. **The recorded rate is information.** `exchangeRate` = `bankAmount / amount` at 10 decimals (the precision of
   converted ECB rates); nothing is computed from it.
5. **`payment.reverse` keeps payments Y48**: an applied payment is unapplied first. Making reverse unapply by itself
   would change an approved scenario. *Choice: keep Y48; FX9 shows the two-step undo.*
6. **No pack defaults** for the write-off accounts and tolerance: how much a company forgives is its own decision, and
   a pack change would bump the Estonian pack version. *Choice: the company sets them with `payment-setup.set`; without
   a tolerance nothing can be written off.* Example values: tolerance 1.00, gains 3100, losses
   4900 (or 4500 for bank charges).
7. **"Per direction" means debit or credit remainder**, not receivables or payables: a receivable's rest and an
   over-payment to a vendor are losses; a payable's rest and a customer's over-payment are gains. Two accounts cover
   both sides of both ledgers.
8. **Agents may write off** within the tolerance (scope `payment.post`); the tolerance is the guard. When the policy
   engine (#32) lands, "write-offs by agents" can get its own policy.
9. **A write-off is a settlement**, so the item's settlement list, `settlement.unapply`, revaluation's "open on the
   date" and the payment reversal rule (`payment.applied` while a write-off on it holds) all work unchanged. The cost:
   `payments.settlement-applied` gains two optional members (`writeOffs`, `reason`; null when not used, so existing
   events and tests are unchanged).
10. **Payment-time tolerance is in scope** (the brief asked; it is small): one boolean per application. It writes off
    only that item's rest; a payment's own over-payment rest is written off with `settlement.write-off` on the payment.
11. **The form shows `bankAmount` always** (after the currency), empty by default; the server refuses it on a EUR
    payment with a clear message. Hiding it unless the currency differs needs conditional fields in the renderer, a
    separate UI change.
12. **A foreign-currency remainder whose base amount is 0.00** (possible for small amounts of a weak currency, e.g.
    1 IDR). **Decided by the orchestrator:** its direction comes from the sign of the item-currency remainder, it needs
    only that direction's account, and the control line carries the item-currency remainder as its source amount, so
    the item's currency balance reconciles (WO15).
13. **Process.** `PaymentsSurfaceTests.Y80` lists the payments module's commands exactly; adding `settlement.write-off`
    changes that approved test (one line), so the PR needs `villem-approved`. The bank module's matching check
    changes (section 2) and is a bank.md amendment the implementer coordinates with #370.

14. **Decided by the orchestrator after review:** the tolerance is cumulative per item (WO14); `bankAmount` is refused
    for a bank account in another currency (FX25); a rate more than 10 % from the table warns (FX14); the tolerance
    counts base amounts only; write-off reasons are `[UnattributedPersonalData]`.

## Labels

| Member | en | et |
| --- | --- | --- |
| `bankAmount` | Amount in account currency | Summa konto valuutas |
| `writeOffRemainder` | Write off the rest | Kanna jääk maha |
| `settlement.write-off` | Write off remainder | Kanna jääk maha |
| `reason` | Reason | Põhjus |
| `writeOffTolerance` | Write-off tolerance | Mahakandmise lubatud piir |
| `writeOffGainsAccount` | Write-off gains account | Mahakandmise tulu konto |
| `writeOffLossesAccount` | Write-off losses account | Mahakandmise kulu konto |
| fact `settlement.written-off` | Written off | Maha kantud |
| fact `settlement.reason` | Reason | Põhjus |
