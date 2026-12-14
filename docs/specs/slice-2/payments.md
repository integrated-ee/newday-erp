# Slice 2 — payments, settlements and payment references

**Goal.** A company gets paid and pays: it records money received from customers and paid to vendors
against a bank or cash account, applies it to open invoices (in full, in part, or with money left over),
undoes an application by compensation, applies credit memos, and books the realised exchange difference
when a foreign-currency item is settled at another rate. Every sales invoice carries a payment reference
(ISO 11649 RF in the core, Estonian 7-3-1 from `Localization.EE`), and a payment that quotes one proposes
the invoice it pays.

**Status.** Draft by the payments test author, 6 Nov 2026, completed 10 Nov 2026 (Slice 2 brief). Agents build
from it; Villem reviews afterwards.

**Issues:** #67 (payments and settlements), #163 (payment references: RF in the core, a provider slot for
national schemes), #86 (Estonian 7-3-1 reference numbers as a provider, in `Localization.EE`). Bank
statements (camt.053) and payment files (pain.001) are #68, the next slice.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events,
journal lines or a typed error (`code`, field). Amounts in EUR unless stated; journal amounts are debit
positive. Every scenario is also simulated: the simulation returns exactly what execute writes and writes
nothing (K3).

## Model

- **Module.** `NewDay.Modules.Payments` (module `payments`, core, country-neutral). It reads sales and
  finance through their public types; sales and finance do not know it. Without it installed, Slice 1
  behaves exactly as before.
- **Open item.** One per posted receivable or payable document and per payment, stream
  `payments.open-item/{company}:{document no}`. It keeps the party, the control account, dates, currency
  and rate, the original amount (signed as on the control account: invoice +, credit memo −, payment
  received −; vendor invoice −, payment made +) in the item currency and in the base currency, the
  remaining amounts, the payment reference and its settlements. Items are opened in the transaction that
  posts the document: the payments module contributes `payments.item-opened` to `sales.post-invoice`,
  `sales.post-credit-memo` and its own payment commands. Any module can open items for its documents
  through `OpenItems.Open` (a contributor on its posting command).
- **Purchases (#66).** Purchases merges to main before payments and does not know payments, just as sales
  does not. Payments wires it the way it wires sales: it contributes `payments.item-opened` to
  `purchase.post-invoice` (kind `purchase-invoice`, minus the total on the vendor's payables account, no
  payment reference: open question 17) and to `purchase.post-credit-memo` (applied to its invoice as in Y2; a standalone credit memo, whose invoice is not in
  New Day, opens its item unapplied and its reversal closes it, `docs/specs/standalone-credit-memos.md` §3, #405), and
  answers `payments.party` for `vendor:{id}` from the vendor record and its posting group. Until #66 is on
  main, the tests get vendors and purchase invoices from one test helper (`PurchasesGiven`) backed by a
  test module that opens its items through `OpenItems.Open`; switching that helper to the purchases
  commands is part of building payments.
- **Parties.** A party is a `PartyRef` (`customer:{id}`, `vendor:{id}`). The chained slot
  `payments.party` answers name and control account; the payments module answers for customers
  (receivables account of the customer's posting group) and, once #66 is on main, for vendors.
- **Settlement.** An append-only record that applies opposite-signed open items of one party, control
  account and currency to each other. Its id is the id of the command that applied it. Each item's part
  is recorded in the item currency and the base currency; the item-currency parts sum to zero. When the
  base-currency parts do not, the difference D is the realised exchange difference: the settlement posts
  one entry (dated the settlement date, document no. of the payment or credit memo applied) with the
  control account line −D for the party and D on the realised loss account (D > 0) or the realised gain
  account (D < 0). Settlement never edits a posted entry.
- **Base-currency part of an item.** Applying x of an item with remaining (F, L): if x is all of F, the
  part is all of L; otherwise round(L × x / F) at the base precision, half away from zero. So an item
  closed in several steps always releases exactly its booked base amount.
- **Payment setup** (versioned record `payments.setup`, one per company): reference scheme (default
  `RF`), realised gains account, realised losses account. Applying a country pack fills it when the
  company has none, from the chained slot `payments.pack-setup` (Estonia: `EE-731`, 3510, 4510).
- **Payment reference schemes** (chained slot `payments.reference-schemes`, by code): `RF` in the core;
  `EE-731` from `Localization.EE`. A scheme creates the reference of a sales invoice from its number and
  validates references (check digits).

Accounts from the Estonian pack: cash 1000, bank 1020, receivables 1200, payables 2100, purchases 4000,
realised exchange gains 3510, realised exchange losses 4510. Customer C (DOMESTIC, 14 days) as in
Slice 1; vendor V on 2100 (purchases, #66); PI-1 is V's first purchase invoice. SI-1 is Slice 1's V1 invoice: 434.00 posted 5 Nov 2026, due 19 Nov. SI-2 is
1 × 100.00 at 24 % = 124.00. The pack defines number series PR (received payments, `PR-`) and PM
(payments made, `PM-`).

## 1. Open items from posted documents

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y1 | Customer C, Estonian pack | `sales.post-invoice` V1 | Besides V1's events: `payments.item-opened` SI-1, kind `sales-invoice`, role invoice, party customer C, account 1200, posted 5 Nov, dated 5 Nov, due 19 Nov, EUR at 1, amount 434.00 / 434.00, payment reference `13`; SI-1 open 434.00 |
| Y2 | SI-1 open | `sales.post-credit-memo` for SI-1 on 20 Nov | Item SC-1 (kind `sales-credit-memo`, role credit memo, −434.00, due = its date, no reference) and a settlement (id = the credit memo's command id, dated 20 Nov) applying SC-1 to SI-1 434.00; both closed; no extra journal entry |
| Y3 | SI-1 paid 200.00 by PR-1 | Credit memo SC-1 for SI-1 | The settlement applies 234.00; SI-1 closed; SC-1 open −200.00 (credit on the customer) |
| Y4 | Invoice item SI-1 already exists | Another module opens a second item with number SI-1 through `OpenItems.Open` | Refused `open-item.exists` (`documentNo`); that module's whole posting is refused |

## 2. Recording payments

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y10 | SI-1 open | `payment.record-received` C, 10 Nov, bank 1020, 434.00, no applications | PR-1; entry PR-1: 1020 +434.00, 1200 −434.00 (party C), both lines `PR-1` (the number only, ADR 0024 consequence 1); `payments.payment-recorded` and item PR-1 (kind `payment`, role payment, −434.00); SI-1 still open 434.00; C's balance on 1200 is 0 |
| Y11 | SI-1 open | Same, applying SI-1 (amount left out) | One plan: payment as Y10, then settlement (id = the command's id, 10 Nov) with lines PR-1 −434.00, SI-1 434.00; both items closed; no exchange entry |
| Y12 | SI-1 open | Received 200.00 applying SI-1 | SI-1 open 234.00; PR-1 closed |
| Y13 | SI-1 open | Received 500.00 applying SI-1 | SI-1 closed; PR-1 open −66.00: an over-payment left on the customer; C's balance −66.00 |
| Y14 | SI-1 and SI-2 open | Received 558.00 applying SI-1, SI-2 | One settlement, lines PR-1 −558.00, SI-1 434.00, SI-2 124.00; all closed |
| Y15 | SI-1 and SI-2 open | Received 500.00 applying SI-1, SI-2 (amounts left out) | Applied in the given order: SI-1 434.00, SI-2 66.00; SI-2 open 58.00 |
| Y16 | Vendor V, purchase invoice PI-1 with 1000.00 on 2100 (item PI-1 −1000.00) | `payment.record-made` V, 1020, 1000.00 applying PI-1 | PM-1; entry PM-1: 2100 +1000.00 (party V), 1020 −1000.00; item PM-1 +1000.00; settlement closes PI-1 and PM-1; 400.00 instead leaves PI-1 open −600.00 |
| Y17 | — | Received with amount 0, −5 or 10.001; 1000.50 JPY (0 decimals) | Refused `payment.amount-invalid` (`amount`): the payment currency's precision; an unknown currency → `currency.not-found` (`currency`) |
| Y18 | — | Received to account 1200 (no direct posting) | Refused `payment.account-not-direct` (`bankAccount`); unknown account 1999 → `account.not-found` (`bankAccount`) |
| Y19 | — | Received from an unknown customer | Refused `customer.not-found` (`customerId`); made to a vendor no module knows → `payment.party-not-found` (`vendorId`) |
| Y20 | Period November closed | Received dated 10 Nov | Refused `period.closed` |
| Y21 | No series PR | Received | Refused `kernel.unknown-number-series` |
| Y22 | Y11 committed | The same command again (same command id) | A duplicate: one PR-1, one entry, one settlement; series PR not advanced |
| Y23 | Accounts X-ASSET (asset), X-EXPENSE (expense), X-LIAB (liability), X-EQUITY (equity), X-INCOME (income), all allowing direct posting (#451) | `payment.record-received`, `payment.record-made`, `payment.record-vendor-refund` or `payment.record-customer-refund` with `bankAccount` X-EXPENSE, X-LIAB, X-EQUITY or X-INCOME; then with X-ASSET | Refused `payment.bank-account-not-asset` (`bankAccount`), simulated and executed alike: nothing posted, no number drawn. The bank line holds money, so its account must be an asset account (the same accounts the *Bank or cash account* picker offers). With X-ASSET each commits, the bank line on X-ASSET, and draws the first number of its series (PR-1 or PM-1). The check reads the account's category when the command is decided: an asset account changed to expense is refused, an expense account changed to asset is accepted. Unknown or non-direct accounts keep Y18's errors |

## 3. Applying and unapplying

Received payments in this section are on 10 Nov unless stated; applications on 12 Nov.

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y30 | PR-1 434.00 unapplied, SI-1 open | `settlement.apply-payment` PR-1 → SI-1 300.00 | Settlement lines PR-1 −300.00, SI-1 300.00; SI-1 open 134.00, PR-1 open −134.00 |
| Y31 | Y30 | `settlement.unapply` that settlement on 13 Nov | `payments.settlement-unapplied`, then each item `payments.item-unsettled`; SI-1 open 434.00 and PR-1 −434.00 again, exactly as before Y30; no entry |
| Y32 | Y31 | Unapply it again | Refused `settlement.already-unapplied` (`settlementId`); an unknown id → `settlement.not-found` |
| Y33 | Y30 | Unapply dated 11 Nov (before the settlement) | Refused `settlement.unapply-before-apply` (`postingDate`) |
| Y34 | SC-1 open −200.00 (Y3), SI-2 open | `settlement.apply-credit-memo` SC-1 → SI-2 | SI-2 closed; SC-1 open −76.00 |
| Y35 | PR-1 unapplied | Apply-payment naming SI-1 as the payment | Refused `settlement.wrong-document-kind` (`paymentNo`); apply-credit-memo naming PR-1 → same (`creditMemoNo`) |
| Y36 | PR-1 | Application to SI-9 (no such item) | Refused `settlement.document-not-found` (`applications[0].documentNo`) |
| Y37 | PR-1 from C, SI-3 of customer D | Application to SI-3 | Refused `settlement.party-mismatch` (`applications[0].documentNo`) |
| Y38 | PR-1 434.00, SI-1 434.00 | Application of 500.00 | Refused `settlement.amount-exceeds-open` (`applications[0].amount`) |
| Y39 | PR-1 200.00, SI-1 and SI-2 | SI-1 150.00, SI-2 100.00 | Refused `settlement.amount-exceeds-available` (`applications[1].amount`) |
| Y40 | PR-1 | SI-1 twice | Refused `settlement.duplicate-document` (`applications[1].documentNo`) |
| Y41 | PR-1 and PR-2 unapplied | Apply PR-1 to PR-2 | Refused `settlement.not-opposite` (`applications[0].documentNo`) |
| Y42 | SI-1 closed | Application to SI-1 | Refused `settlement.item-closed` (`applications[0].documentNo`); a closed payment → `settlement.item-closed` (`paymentNo`) |
| Y43 | PR-1 | Application amount 0 or 1.001 | Refused `settlement.amount-invalid` (`applications[0].amount`); an empty list → `settlement.no-applications` (`applications`) |
| Y44 | PR-1 dated 3 Nov (prepayment), SI-1 posted 5 Nov | Received on 3 Nov applying SI-1 | Refused `settlement.before-item` (`postingDate`); applying PR-1 on 5 Nov works |
| Y45 | October closed | Apply or unapply dated in October | Refused `period.closed` (a settlement date must be open even when it posts no lines) |
| Y46 | EUR payment, USD invoice | Application | Refused `settlement.currency-mismatch` (`applications[0].documentNo`); SI-1 on 1200 and PR-1 on 1250 (C moved to a posting group with receivables 1250 in between) → `settlement.account-mismatch` (same field) |
| Y47 | PR-1 unapplied | `payment.reverse` PR-1 on 11 Nov | Entry PR-1 reversed (1020 −434.00, 1200 +434.00 party C); `payments.payment-reversed`, `payments.item-reversed`; PR-1 closed (reversed) |
| Y48 | PR-1 applied | `payment.reverse` | Refused `payment.applied` (`paymentNo`) suggesting `settlement.unapply`; reversed twice → `payment.already-reversed`; unknown → `payment.not-found`; dated before the payment → `payment.reverse-before-payment` (`postingDate`); dated in a closed period → `period.closed`. Once every settlement is unapplied it reverses; PM-1 reverses the same way (2100 −, bank +) |
| Y49 | Y30, Y31 or Y50 committed | The same command again (same command id) | A duplicate: SI-1 settled (or given back) once; Y50's 3.72 posted once |

## 4. Realised exchange differences

USD with rate 0.92 from 1 Nov. SI-1 in USD: 1 × 100.00 + 24 % = 124.00 USD, 114.08 EUR (V7).

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y50 | Rate 0.95 from 20 Nov | Received 124.00 USD on 20 Nov applying SI-1 | Payment 1020 +117.80 / 1200 −117.80 (source ∓124.00 USD); settlement PR-1 −124.00 / −117.80, SI-1 124.00 / 114.08, realised gain 3.72 on 3510; entry PR-1 on 20 Nov: 1200 +3.72 (party C, source 0.00 USD), 3510 −3.72, lines `PR-1 SI-1`; C's balance on 1200 is 0 |
| Y51 | Rate 0.90 from 20 Nov | Same | Payment 111.60; realised loss 2.48: 1200 −2.48 (party C), 4510 +2.48 |
| Y52 | Rate 0.95 from 20 Nov | 62.00 USD on 20 Nov, then 62.00 USD on 21 Nov, each applying SI-1 | Each settles 62.00 USD of SI-1: first 57.04 EUR (114.08 × 62 / 124), then the remaining 57.04; gain 1.86 each, 3.72 in total |
| Y53 | Purchase invoice PI-1 of V with 1000.00 USD on 2100 at 0.92 (920.00), rate 0.95 from 20 Nov | Made 1000.00 USD on 20 Nov applying PI-1 | Realised loss 30.00: 2100 −30.00 (party V), 4510 +30.00; V's balance on 2100 is 0 |
| Y54 | Y50 | Unapply on 21 Nov | The exchange entry reversed on 21 Nov (1200 −3.72, 3510 +3.72); SI-1 124.00 USD / 114.08 and PR-1 −124.00 USD / −117.80 open again |
| Y55 | Payment setup without a gains account | Y50 | Refused `setup.missing-account` suggesting `payment-setup.set`; an exchange difference is never dropped or posted elsewhere |

## 5. Payment references and suggestions

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y60 | Estonian pack applied | — | Payment setup: scheme `EE-731`, gains 3510, losses 4510; applying the pack again keeps an existing setup |
| Y61 | Scheme EE-731 | SI-1, SI-2, SI-10 | References `13`, `26`, `107` (the number's digits, 7-3-1 check digit from the right) |
| Y62 | `payment-setup.set` scheme RF | SI-1, SI-2 | References `RF82SI1`, `RF55SI2` (ISO 11649: RF, two MOD 97-10 check digits, the number's letters and digits) |
| Y63 | A pack without payment defaults, no setup | SI-1 | Reference `RF82SI1` (RF is the core's default) |
| Y64 | — | `payment-setup.set` scheme `XX` | Refused `payment-setup.unknown-scheme` (`referenceScheme`); an unknown account → `account.not-found` (`realizedGainsAccount`) |
| Y65 | SI-1 open, reference `13` | Received 434.00 with reference `13`, no applications | `payment-recorded` suggests SI-1 (open 434.00); nothing is applied; SI-1 stays open |
| Y66 | Same | Reference ` 1 3 ` / RF company: `rf82 si1` | Suggested: references are compared without spaces, in upper case |
| Y67 | SI-1 closed, or SI-1 of another customer, or reference `14` | Received with reference `13`/`14` | No suggestion |
| Y68 | RF | `RF18539007547034`, `RF712348231` valid; `RF19539007547034`, `RF18 5390…` (spaces), `RF1`, 26 characters invalid | Validation (property: every created reference is valid; every single-character substitution and every swap of two different adjacent digits is caught) |
| Y69 | EE-731 | `13`, `1232`, `1234561` valid; `14`, `1`, `12 32`, `123A`, 21 digits invalid | Validation (property: every created reference is valid; every single-digit substitution is caught) |

## 6. Explain

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y70 | SI-1; PR-1 200.00 applied by an agent for the user; PR-2 234.00 applied later by the user | Read SI-1's open item and its history | Original 434.00, open 0.00, settlements PR-1 200.00 and PR-2 234.00 with their dates; the history lists `sales.post-invoice`, `payment.record-received` (agent for the user) and `settlement.apply-payment` (the user), each with time and amounts |
| Y71 | Y50 | `explain` the 3510 line | Facts: `settlement.id` (source: the settlement), one `settlement.item` per item (`PR-1: -124.00 USD, -117.80 EUR`, `SI-1: 124.00 USD, 114.08 EUR`; source: the item), `settlement.realized` `3.72` |
| Y72 | Y11 | `explain` C's balance on 1200 | 0.00 from the entries SI-1 and PR-1, each with its command and actor |

### The entry says what kind it is (#277)

*Amendment, 14 Dec 2026 (#277, from the review of #272; [ADR 0044](../../adr/0044-journal-entry-kind.md)).* A payment
command can post up to three entries with the payment's number: the payment's own, a settlement's realised exchange
difference and a settlement's write-off. Explain tells them apart by their lines. `PaymentLineExplainer.IsPaymentEntry`
takes any two-line entry with the bank account (no party) and the control account (the party) as the payment's. When
the bank account is also the realised gain or loss account (`payment-setup.set` allows that: those accounts need
direct posting only) or a write-off account, a settlement entry has the same lines, and its lines get the payment's
facts as well as the settlement's. The reversal facts have a related gap. Every line of every entry in a command with
`payments.settlement-unapplied` gets `reversal.of` the settlement. That includes the credit memo's own reversing
entry in `sales.reverse-credit-memo` or `purchase.reverse-credit-memo` when the memo settled on posting. Now the
entries say what kind they are.

**Decisions.**

1. **The marker is on the journal entry: a new kernel member `JournalEntry.Kind`.** The issue asked for the marker on
   the event. ADR 0044 records why it is on the entry instead.
   - **What it is.** An optional code that the posting module owns, lowercase and dotted (`payments.payment`). The
     kernel stores it in a new column `journal_entry.kind` and gives it no meaning.
   - **Model.** It follows the one kernel concept that already marks an entry, `JournalEntry.Closing` (ADR 0040).
     Like `Closing`, it is the constructor's last optional parameter (after `closing`), and `Reverse` keeps it.
     `ExplainedEntry` and the wire's `JournalEntryOutcome` and `ExplainedEntryOutcome` carry it.
     `JournalEntryBuilder` gets `Kind(code)`.
   - **Not "role".** The name is not *role*, which already means identity roles and `OpenItemRole`.
   - **Why not an event member.** A member on `PaymentRecorded` cannot name an entry. An entry gets its sequence only
     at commit, and an explainer sees one entry and the command's events, not the entry's place among the command's
     entries. The member would have to be a position that the kernel exposes first, and it would move when a
     contributor adds an entry or a handler reorders its postings.
   - **Why not copy the posting into the event.** That duplicates the ledger in the event store, and explain would
     still match by content. Content can be identical: a payment made of 100.00 and a write-off of 100.00 on a vendor
     item, both on the same two accounts, have the same lines.
   - **Simulate.** The kind is on the entry while it is decided, so simulate and the party texts of uncommitted steps
     (`PartyLineNames`, ADR 0024) see the kind that commit stores.
2. **Form.** Only null means "no kind". Anything else must match `^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$` and be at
   most 64 characters: two or more dot-separated segments, each starting with a lowercase letter. An empty or
   whitespace value is malformed like any other.
   - **Code.** The `JournalEntry` constructor throws `ArgumentException` for a malformed kind, because it is a bug in
     the posting rule.
   - **Database.** A `CHECK` added with the column refuses it too:
     `kind IS NULL OR (kind ~ '^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$' AND length(kind) <= 64)`. Every existing row is
     NULL and passes.
   - **Prefix (known limit).** The kernel does not check that the first segment names the module that built the
     entry. Payments posts entries inside other modules' commands (a credit memo's settlement), so the command's
     module does not tell who built the entry. The damage is bounded, because explain also needs the matching event
     in the same command (decision 4). Revisit this when plugins post entries.
3. **Payments marks every kind of entry it posts.** This holds wherever they are posted, also inside sales' and
   purchases' credit memo commands.

   | Entry | Kind | Built by |
   | --- | --- | --- |
   | The payment's own entry (received, made and both refunds) | `payments.payment` | `PaymentHandlers.PaymentEntry` |
   | A settlement's realised exchange difference | `payments.exchange-difference` | `Settlements.ExchangeEntry` |
   | A settlement's write-off | `payments.write-off` | `WriteOffs.Entry` |

   Reversals keep the kind, because a reversal is still that kind of entry. The reversing command's events say that
   it is a reversal. No other module's entries get a kind in this change.
4. **When an entry has a kind, the kind decides.**
   - **Which explainer.** The kind alone decides which facts an entry can get, and the line shape is not checked.
   - **Which event.** The event that supplies the facts is the one in the same command with the entry's document
     number:

     | Kind | Event | Facts |
     | --- | --- | --- |
     | `payments.payment` | `PaymentRecorded` | E9, E10 |
     | `payments.payment` | `PaymentReversed` | E11 `reversal.of` the payment |
     | `payments.exchange-difference` | `SettlementApplied` | Y71 |
     | `payments.write-off` | `SettlementApplied` | WO12 |
     | `payments.exchange-difference` or `payments.write-off` | `SettlementUnapplied` | E12 `reversal.of` the settlement |

     A command applies or unapplies at most one settlement, so there is at most one matching settlement.
   - **Write-off lines.** They map to the settlement's write-offs by the layout of `WriteOffs.Entry`: for each
     write-off, its control line, then its write-off account line unless its base amount is 0.
   - **Other kinds.** An entry with a kind not in this table gets no payments facts.
5. **An entry without a kind is an old payments entry, or any other module's entry.** Entries committed before this
   change have no kind and never get one. The kernel migration (schema 20) adds the nullable column and writes no row:
   the table is append-only, and filling the column would rewrite posted history (design rule 4). No event changes,
   so nothing is upcast. For an entry without a kind:
   - **`PaymentRecorded`, `SettlementApplied`.** Today's shape rules: `IsPaymentEntry`, `IsExchangeEntry` and the
     write-off line match `WriteOffOfLines`.
   - **`PaymentReversed`.** Today's rule: the entry has the payment's document number. Only `payment.reverse` emits
     the event, and that command posts nothing else.
   - **`SettlementUnapplied` in `settlement.unapply`.** `reversal.of` on every line, as today. That command, which
     the audit record's `CommandName` names, posts only the settlement's reversed entries.
   - **`SettlementUnapplied` in any other command** (credit memo reversals). The reviewer asked for `IsExchangeEntry`
     or `WriteOffOfLines` on the negated lines. Those need the applied settlement's accounts, party and write-offs,
     and the reversing command's events do not carry them; explainers are pure and read nothing else. So the rule is
     the reversed exchange shape that the events do give. The entry has two lines, the first with a party and the
     second without. The first line's amount is the sum of the `AmountAccounting` of that settlement's
     `payments.item-unsettled` events in the command, and the second line's amount is minus that sum. Otherwise the
     entry gets no `reversal.of`.

   **Known limits, on entries without a kind only.** The coinciding-accounts case stays ambiguous. A credit memo's own
   two-line reversing entry whose amount happens to equal that sum still gets `reversal.of`. A reversed write-off
   inside an old credit memo reversal gets none.
6. **Contracts.**
   - **Events.** No event gains a member. The schemas of `payments.payment-recorded`, `payments.settlement-applied`
     and every other event stay the same, with no new schema version and no upcaster.
   - **Records that gain an optional, nullable `kind`:**
     - `JournalEntry` (kernel, no schema of its own);
     - `ExplainedEntry` (kernel explain);
     - `JournalEntryOutcome`, in simulate and execute results over REST and MCP;
     - `ExplainedEntryOutcome` (`ExplainWire.cs`), in `POST /explain` and the MCP `explain` tool.
   - **What does not carry the kind:** `JournalLine`, `JournalLineRow`, `AccountLine`, `GlDetailPage`,
     `ExplainedLine`, `ExplainedLineOutcome`, `PeriodBalance`, and anything exported from them.
   - **Generated files.** They are regenerated in the same PR, never edited by hand. `contracts/openapi.json` gains the
     optional `kind` on both records. `contracts/mcp-tools.json`, `web/src/api/generated/openapi.ts` and
     `docs/system/reference/` are regenerated and checked; they do not change because neither record appears in them.
     The content of `contracts/ui-metadata.json` does not change; its `version` fingerprint moves with the contract set.
   - **Web app.** It does not show the kind in this change.
7. **System documentation, in the same PR:**
   - `docs/system/components/Kernel.Abstractions.md`: `JournalEntry.Kind`, beside *Closing entries*;
   - `Kernel.md`: schema 20, the column and its `CHECK`;
   - `Contracts.md`: the two outcome records;
   - `Modules.Payments.md`: the three kinds and the explain rules;
   - `Kernel.Testing.md`: the in-memory kernel keeps the kind.
8. **Deployment.** Run `NewDay.Server migrate` to bring the kernel schema to 19 before the new binary serves: its
   journal insert names the new column, so it cannot post on schema 18.

**Test notes.**
- **Explainer unit tests.** The explainers are internal. Tests reach them through `kernel.Catalog.LineExplainers` and
  build a `LineExplainContext` from a committed entry, as `tests/NewDay.Modules.Sales.Tests/PartySnapshotExplainTests.cs`
  does. For an entry without a kind, they rebuild the committed entry with `kind: null`.
- **Kernel migration test.** It seeds rows with schema 18's insert, then migrates to 19.
- **Company per fixture.** Each fixture of Y73 is in its own company.

**Clarifications (14 Dec 2026, orchestrator, from the test author's questions on #277).**
- *Y84's given.* The difference on posting comes from rounding after a partial settlement (a small USD payment on SI-1 or PI-1 first, then the memo at the invoice's rate), so Y84 lives in the orders tests: only a memo of a shipment- or receipt-built invoice can be reversed (OR126/B2).
- *Y84's other entries.* Every entry of the reversal command other than the reversed exchange entry has no kind, no `reversal.of` and no payments facts; on the sales side that is the memo's reversing entry and the orders entry that undoes SH-1's invoicing.
- *Write-off facts.* Every line of a `payments.write-off` entry gets the `settlement.*` facts, the control-account line included.
- *"Gets only `reversal.of`".* A reversal line gets no `payment.*`, `settlement.*` or party facts; the posting module's `document.*` facts are allowed.
- *Y79's oracle.* The model derives the expected payments entries from each command's events with the posting rules of this spec, never from the kind or the shape.

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y73 | In separate companies: Y50 committed; WO2 committed (write-off setup of fx-payments-write-off); Y10's PR-1 reversed (Y47); SI-1 posted | Read the entries back (Postgres and the in-memory kernel). Build a `JournalEntry` with kind `payments.payment`, a kind of exactly 64 characters, `Payments`, `payments`, `payments.`, `payments..payment`, `payments.1payment`, `payments.-payment`, `""`, `" "` or 65 characters. Insert a `journal_entry` row with kind `Payments` directly in SQL | Kind `payments.payment` on Y50's payment entry PR-1 and `payments.exchange-difference` on its exchange entry. `payments.write-off` on WO2's write-off entry. `payments.payment` on Y47's reversing entry. SI-1's entry has no kind (null). The kinds read back exactly as posted. The first two kinds are accepted; each other one throws `ArgumentException` when the entry is built. The SQL insert fails the `CHECK` constraint |
| Y74 | Y50's givens, but `payment-setup.set` with realised gains account 1020 (the bank account) | Received 124.00 USD on 20 Nov to bank 1020, applying SI-1; explain every line of both PR-1 entries | **Payment entry** (kind `payments.payment`): 1020 +117.80, 1200 −117.80 (party C). Its lines get the payment's facts only: E9's `payment.no` PR-1, `payment.direction` received and `payment.amount` 124.00, plus E6's USD currency and rate. The 1200 line also gets `party.name` and `payment.applied-to` SI-1. No `settlement.*` fact. **Exchange entry** (kind `payments.exchange-difference`): 1200 +3.72 (party C, source 0.00 USD), 1020 −3.72. Its lines get Y71's facts only (`settlement.id`, `settlement.item` PR-1 and SI-1, `settlement.realized` 3.72), and no `payment.*` or `party.*` fact. **Visible change:** before this change the exchange entry's 1200 line also got `party.name`, so its text in results and explain named C (ADR 0024). Now it shows the stored text only. The same with `payment.record-made` V, PI-1 in USD at a loss, and realised losses account 1020 |
| Y75 | Entries without a kind, as committed before this change: Y11's payment entry PR-1; Y50's payment and exchange entries; Y54's reversing exchange entry; Y84's two reversing entries | Explain their lines | Y11 and Y50 get what E9 and Y71 say today, found by the shape rules. In the Y74 layout without kinds, the exchange entry's lines still get both sets of facts (known limit, decision 5). Y54's reversing entry (`settlement.unapply`) gets `reversal.of` the settlement on every line. In Y84, the reversed exchange entry gets `reversal.of` through the reversed exchange shape from the events. The credit memo's own reversing entry gets none (its lines are not that shape). The kernel's migration test reads seeded rows back with kind null and finds no row changed |
| Y76 | Y74 committed | `settlement.unapply` the settlement on 21 Nov; then `payment.reverse` PR-1 on 21 Nov | The reversing exchange entry has kind `payments.exchange-difference`, and each line gets only `reversal.of` = the settlement id (E12). The reversing payment entry has kind `payments.payment`, and each line gets only `reversal.of` PR-1 (E11), with no `payment.no` and no `settlement.*` facts. Unit: for any `PaymentRecorded` p, `PaymentEntry(p, …).Reverse(d).Kind == "payments.payment"`. `payment.reverse` builds its entry from the event and reads no stored entry, so a payment whose entry has no kind (Y75) is reversed with kind `payments.payment` |
| Y77 | Y74's givens | Simulate Y74, then execute it | The simulation shows the two entries with `kind` `payments.payment` and `payments.exchange-difference`, and the same lines and line texts (ADR 0024) as the execution returns and the kernel stores. The simulation writes nothing. A retry with the same command id is a duplicate and posts no third entry |
| Y78 | The host with Y74's company (its own company on the host); Y74 committed | The MCP `explain` tool (`kind: line`) and `POST /explain` (REST), as the same accountant, on the payment entry's 1020 line and on the exchange entry's 1020 line | Both surfaces return Y74's facts in the same order, with equal code, label, value and source on every fact. Each `ExplainedEntryOutcome` carries its `kind`. The payment line has no `settlement.*` fact and the exchange line has no `payment.*` fact (API/MCP parity as E35) |
| Y79 | E14's random sequences, plus credit memo reversals, write-offs, and companies whose realised gains, realised losses or write-off accounts equal the bank account | Explain every line of every entry | The oracle is the generator's own model of each step, never the kind. **Expected entries:** a payment entry for each payment recorded; an exchange entry when the settlement's base parts do not net to zero; a write-off entry when the step writes off; the reversal of each of these that unapply, `payment.reverse` or a credit memo reversal undoes. **Expected facts:** `payment.*` facts only on the model's payment entries, `settlement.*` facts only on its exchange and write-off entries, and `reversal.of` only on its reversed payments entries (the payment number on a reversed payment, the settlement id on a reversed exchange or write-off entry). No line gets more than one family. **Expected kinds:** each such entry's kind is the model's kind for it, and every entry the model says another module posted has no kind and no payments facts |
| Y84 | A USD credit memo SC-1 of C for SI-1 whose on-posting settlement realised an exchange difference: SI-1 invoices shipment SH-1 (only such a memo can be reversed, OR126/B2) and was first paid a small USD amount, so the memo, posted at SI-1's rate, settles the rest with a rounding difference in the base currency; the same on the purchase side with PC-1 for PI-1 (invoicing receipt GR-1). In the orders tests | `sales.reverse-credit-memo` SC-1; `purchase.reverse-credit-memo` PC-1 | The reversed exchange entry has kind `payments.exchange-difference`, and each line gets `reversal.of` = the on-posting settlement's id (E12). The memo's own reversing entry has no kind and gets no `reversal.of`: only its own module's facts. Before this change both entries got `reversal.of`. (Y84 belongs with this section; Y80–Y83 were already §7's) |

## 7. Screens and MCP

| # | Given | When | Then |
| --- | --- | --- | --- |
| Y80 | — | Build | Commands `payment.record-received`, `payment.record-made`, `payment.reverse`, `settlement.apply-payment`, `settlement.apply-credit-memo`, `settlement.unapply`, `payment-setup.set`, labelled en and et, appear in REST, MCP tools and UI metadata; the shipped distribution installs the payments module |
| Y81 | Customer C with SI-1 | Open C | Related list *Open items* (`open-item.list`, filter `partyId`) and action *Record payment* |
| Y82 | — | *Record payment* | Form `payment.receive`: customer, date, bank or cash account (lookup `bank-account`), amount in the payment currency, payment reference, *Applies to* lines (lookup `open-item`); live simulation shows the journal lines and suggestions; Post executes |
| Y83 | SI-1 paid | Open SI-1's open item | Original, open amount, settlements, History |

## Invariants (property-tested)

Over random sequences of sales invoices and credit memos, purchase invoices, payments received and made (EUR and
USD at three rates), applications, unapplications and reversals:

- every entry balances and the trial balance is zero; simulate equals execute and writes nothing; a refused
  command changes nothing; replaying the events rebuilds identical state (the kernel's property harness);
- per party and control account, the open base amounts of the items equal the ledger balance, and their open
  USD amounts the ledger's USD source amounts;
- an item's open amount is its original minus the settlements that hold: never past zero, never above the
  original, and 0 in the base currency when 0 in its own (settlements never exceed open amounts);
- every settlement nets to zero in its currency, and its difference is what the gain and loss accounts show;
- unapplying every settlement gives every item back exactly its original amounts and leaves 0 on the exchange
  accounts;
- every sales invoice carries a valid reference of the company's scheme; payment numbers are gapless per series
  (also under concurrency on PostgreSQL); two settlements racing for the same open amount cannot both take it;
- retrying every committed command with its id is a duplicate and changes nothing;
- RF and 7-3-1: every created reference is valid; every single-character substitution (and, for RF, every swap
  of two different adjacent digits) is caught.

## Not in this slice

Bank statements (camt.053) and payment files (pain.001), bank account master data and bank matching
beyond the reference suggestion (#68); payment discounts, payment tolerance and small rounding
write-offs (#67 continues); unrealised revaluation and "realised minus unrealised already booked";
applying items of different currencies; refunds (paying a customer, receiving from a vendor; **since #401 in
`docs/specs/refunds.md`**);
prepayments with tax (KMS §11); open items for documents posted before the payments module was
installed (a backfill command); vendors and purchase invoices themselves (#66); agents that apply
payments (release 8).

## Open questions (decided)

1. **A module of its own, beside sales and purchases.** Payments references sales, purchases (once #66 is on
   main) and finance; nothing in Slice 1 or #66 changes when it is not installed. Items are opened by
   contributors, so `sales.invoice-posted`, `purchase.invoice-posted` and the other published events keep
   their shape. Because #66 merges first and knows nothing of payments, payments adds the purchases wiring
   (contributors and the vendor answer of `payments.party`) when it is built; until then one test helper,
   `PurchasesGiven`, stands in for purchases, so the switch touches one file. Other modules can still open
   items through `OpenItems.Open`.
2. **The payment reference lives on the open item**, assigned in the posting transaction. The invoice
   PDF (#90) reads it from there (`OpenItems.Find`). Changing `sales.invoice-posted` would have changed a
   published event and Slice 1's approved tests.
3. **An open item is identified by its document number**, unique per company across all sources
   (series have distinct prefixes; purchase invoices use our internal number). A second item with the
   same number is refused, never merged.
4. **A credit memo applies itself to its invoice** as far as the invoice is open (Slice 1 credit memos
   always credit one invoice in full); what is left stays open on the customer and is applied with
   `settlement.apply-credit-memo`.
5. **Settlements need one party, one control account and one currency.** Cross-currency application and
   control-account changes between invoice and payment are refused, not converted.
6. **The base-currency part rule** (above) makes repeated partial settlements release exactly the booked
   amount; rounding of a partial part is an exchange difference like any other.
7. **Settlement dates must be open periods**, on or after every item's posting date, even with no lines,
   because aged balances as of a closed date must not change.
8. **The bank or cash account is a G/L account** that allows direct posting (not a control account).
   Bank accounts as master data (IBAN, currency, statement import) come with #68.
9. **Suggestions are part of `payment-recorded`**: open, opposite-signed items of the same party whose
   reference equals the payment's reference after removing whitespace and upper-casing. Shown in the
   simulation, so the form can offer them; never applied automatically (design rule 7: the reference is
   a structured field, and it only proposes). Items of other parties are not proposed.
10. **References from the document number.** RF body: the number's letters and digits, upper case
    (`SI-1` → `SI1`); EE-731 base: its digits without leading zeros (`SI-1` → `1`). When the body would be
    empty or too long (RF more than 21, EE-731 more than 19), the item has no reference. Validation takes
    the electronic form only (no spaces); matching normalises first. EE-731 refuses non-digits and more
    than 20 digits (bc4est defect 8 not copied).
11. **Scheme without setup is RF.** The Estonian pack sets EE-731 through `payments.pack-setup`, because a
    pack step cannot name a command of a module that may not be installed. A company can switch with
    `payment-setup.set`; issued references never change.
12. **Number series PR and PM** and the payment setup come with the next version of the Estonian pack:
    version 5 when purchases' version 4 (series PI and PC) is on main first, as planned. Payments without
    a series are refused like invoices.
13. **Scopes.** A new scope `payment.post` (`payment.*`, `settlement.*`) for the accountant role;
    `payment-setup.*` is `setup.admin`. The web app asking for `payment.post` by default: **Superseded by `docs/specs/ui-permissions.md` U86–U90 (#346): the web app asks for exactly the scopes discovery advertises**.
14. **A payment is reversed only when nothing is applied**; unapply first. The reversal posts in the given
    (open) period.
15. **Control account mismatch.** A customer's posting group can change between invoice and payment
    (`customer.update`); a payment then posts to the new receivables account. Applying it to an item on the
    old account is refused (`settlement.account-mismatch`) rather than moving the balance between accounts;
    moving balances between control accounts is a later command, not part of settlement.
16. **Purchases is wired from the payments side** (see Model). The tests reach purchases through one helper,
    `PurchasesGiven` (tests/NewDay.Modules.Payments.Tests): today a test module, after #66 the purchases
    commands. Purchase invoices in the tests are numbered PI-1, PI-2, … in posting order, as series PI gives.
17. **No payment reference on purchase invoice items in this slice.** #66's `purchase.post-invoice` has no
    field for the reference the vendor printed, so its items carry none and a payment made proposes nothing
    for them. Matching on the payables side works for any item opened with a reference (tested through a test
    module). Adding the vendor's reference to purchase invoices belongs with payment files (#68), which need it.
18. **Process note.** A new core project must be listed in the architecture test's `CoreAssemblies`, which
    changes a test file on `main` (the approved-tests gate); purchases (#66) has the same need.
