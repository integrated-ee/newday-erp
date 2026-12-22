# Modules.Payments (`src/NewDay.Modules.Payments`)

> Open items per party (receivables and payables alike), payments received and made, refunds, settlements with
> realised exchange differences, write-offs of small remainders, and payment references. It does not keep bank
> accounts, statements or payment files (that is `Modules.Banking`) and does not post invoices (sales, purchasing).
> People use it through the web forms and the open item record; agents through the MCP tools of the same commands;
> the banking module calls the record commands with a `bankEntryId`. It depends on the kernel, `Modules.Finance`
> (company, currencies, rates, accounts, posting groups), `Modules.Sales` and `Modules.Purchasing`. The project holds
> two modules: `payments` (`PaymentsModule`) and `payments.purchasing` (`PurchasePaymentsModule`, the purchasing
> wiring, installed only with purchasing).

**Specs:** [payments (Slice 2, Y1–Y84)](../../specs/slice-2/payments.md),
[FX payments and write-offs (FX, WO)](../../specs/fx-payments-write-off.md), [refunds (RF)](../../specs/refunds.md),
[standalone credit memos (SCM30–SCM36)](../../specs/standalone-credit-memos.md),
[home key figures](../../specs/home-key-figures.md), [paged read models (L30–L40)](../../specs/paged-read-models.md),
[list usability 2](../../specs/list-usability-2.md), [filter pickers](../../specs/filter-pickers.md),
[UI polish (U30–U34)](../../specs/ui-polish.md), [explain palette](../../specs/explain-palette-et.md),
[bank (B30, B31)](../../specs/slice-3/bank.md).
**ADRs:** [0011 payments and settlements](../../adr/0011-payments-and-settlements.md),
[0015 list indexes](../../adr/0015-list-indexes.md), [0018 multi-key sync projections](../../adr/0018-multi-key-sync-projections.md),
[0023 kernel warnings](../../adr/0023-kernel-warnings.md), [0024 personal data](../../adr/0024-personal-data-crypto-shredding.md),
[0030 home key figures read models](../../adr/0030-home-key-figures-read-models.md).
**Reference:** [commands and events](../reference/payments.md) (generated).

## Concepts

Terms: the Estonian labels, hints and messages call the vendor *hankija* (never *tarnija*), as every module does
(docs/specs/operations-web.md decision 11, review of #512).

- **Open item** — one posted document on a party's control account (receivables or payables), keyed by its document
  number, unique per company across all modules. Amounts are signed as on the control account: a receivable or a
  payment made is positive; a payable, a sales credit memo or a payment received is negative.
- **Kind** — what the document is: `sales-invoice`, `sales-credit-memo`, `purchase-invoice`, `purchase-credit-memo`,
  `payment`, `vendor-refund`, `customer-refund` (`OpenItemKinds`). Other modules may open items with their own kinds.
- **Role** — how settlement commands treat an item: `Invoice`, `CreditMemo` or `Payment` (refunds have role `Payment`).
- **Remaining / RemainingAccounting** — what is still open, in the item currency and the base currency.
- **Settlement** — one application of a payment or credit memo (the *applied* item, first line) to one or more items
  of the same party, control account and currency. Its id is the id of the command that made it.
- **Realised exchange difference (D)** — the sum of a settlement's base-currency parts (minus write-offs). D ≠ 0
  posts one entry; `RealizedGainLoss` = −D (positive is a gain).
- **Write-off** — closing what is left of an item, within the company's write-off tolerance, to a write-off account.
  Always a settlement, so `settlement.unapply` undoes it.
- **Payment direction** — `Received` (money in: customer payment, vendor refund) or `Made` (money out: vendor payment,
  customer refund). The party's kind, not the direction, says whose money it is.
- **Bank amount** — for a foreign-currency payment on a base-currency bank account, the base amount the bank actually
  moved; it replaces the rate-table conversion (FX1, FX2).
- **Payment reference** — the structured reference issued on sales invoices, under the company's scheme (core: ISO
  11649 `RF`; a localization adds its own).
- **Payment setup** — the company's versioned settings: reference scheme, realised gains/losses accounts, write-off
  tolerance and write-off gains/losses accounts.

## Streams and state

Every key starts with the company id; document numbers are URI-escaped (`PaymentStreams`).

| Stream / record | Key | State (fold) | Fed by |
|---|---|---|---|
| `payments.open-item` | `{company}:{documentNo}` | `OpenItemState`: the `OpenItemOpened`, `Remaining`, `RemainingAccounting`, `Settlements` (each `ItemSettlement` with `UnappliedOn`), `ReversedOn` (`PaymentFolds.Item`) | `payments.item-opened`, `-settled`, `-unsettled`, `-reversed` |
| `payments.settlement` | `{company}:{settlementId}` | `SettlementState`: the `SettlementApplied`, `UnappliedOn` | `payments.settlement-applied`, `-unapplied` |
| `payments.payment` | `{company}:{paymentNo}` | `PaymentState`: the `PaymentRecorded`, `ReversedOn` | `payments.payment-recorded`, `-reversed` |
| `payments.setup` (versioned record) | `{company}` | `PaymentSetupState` | `payment-setup.set` |

Synchronous projections (same commit as the event):

| Projection | Key | What it holds |
|---|---|---|
| `payments.reference` (`PaymentReferenceIndex`) | `{company}:{normalised reference}` | Document numbers of items opened with that reference, in opening order. Company is taken from the item's stream key (ADR 0011 §1). Items without a reference, or whose normalised reference is not ASCII letters and digits, are not indexed. |
| `payments.open-amounts` (`OpenAmountsState`) | `{company}` | Per side (receivables = customer items, payables = every other party kind) and due date: `OwedCount`, `Owed`, `Credits` (base, owed positive). Folded from the item state before and after each item event; days with nothing open are dropped. Read by the home key figures (`Modules.Reporting/KeyFigures.cs`). |

List indexes (ADR 0015), all over `payments.open-item` unless noted:

| Index | Partitions / keys |
|---|---|
| `payments.open-item-list` (version 3) | Under `{company}|status:{open,closed,reversed}`: by due date then number; the same per `party`, `kind` and `partyKind`; sort partitions `number`, `partyName` (first characters only, personal data), `postingDate`. An item moves partition when its status changes. |
| `payments.open-item-lookup` | Open items only, in number order, personal-lookup word starts of number and detail. |
| `payments.open-item-party-lookup` | Same, under `{company}|party:{id}`. |
| `payments.bank-account-lookup` | Over finance's `AccountState`: asset accounts that allow direct posting and are not blocked. |

Item status (`OpenItemStatus`): `reversed` when `ReversedOn` is set, `closed` when `Remaining` is 0, else `open`.

## Commands

All handlers are pure (`PaymentHandlers`, `WriteOffs`, `Settlements`). Every command first refuses
`company.not-found` when the company has no base currency. Period checks: entries posted by the kernel are checked by
the kernel; `settlement.apply-*`, `settlement.unapply` and `settlement.write-off` also call `PaymentRules.CheckPeriod`
on their date because a settlement can change balances without journal lines.

### Recording payments and refunds

| Command | Direction / series | Party | Item kind |
|---|---|---|---|
| `payment.record-received` (`RecordReceivedPayment`) | Received / `PR` | customer | `payment` |
| `payment.record-made` (`RecordMadePayment`) | Made / `PM` | vendor | `payment` |
| `payment.record-vendor-refund` (`RecordVendorRefund`) | Received / `PR` | vendor | `vendor-refund` |
| `payment.record-customer-refund` (`RecordCustomerRefund`) | Made / `PM` | customer | `customer-refund` |

All four share `PaymentHandlers.Record`:

- Checks: currency exists and has a rate on the posting date (finance's `currency.*`); `bankAmount` only for a
  non-base currency (`payment.bank-amount-same-currency`), above 0 at base precision (`payment.bank-amount-invalid`);
  amount above 0, below 10^12, at currency precision (`payment.amount-invalid`); bank account exists, allows direct
  posting, not blocked (`account.not-found`, `payment.account-not-direct`, `account.blocked`), and, after those, is an
  asset account (`payment.bank-account-not-asset`, field `bankAccount`; Y23, RF15, #451): the category is read when the
  command is decided, so a control asset account stays `payment.account-not-direct`. Reversals
  (`payment.reverse`, which also reverses refunds) do not check the category, so a correction works even when the account
  was recategorised later. The party is known to
  slot `payments.party` (`customer.not-found` for customers, `payment.party-not-found` otherwise, or the provider's
  own error, e.g. a missing receivables account). All errors are collected together.
- Base amount: `bankAmount` when given (rate stored as bankAmount / amount, 10 decimals), otherwise amount × rate,
  rounded half away from zero. With a bank amount the handler adds the warning `payment.bank-rate-deviates` when the
  implied rate is more than 10 % from the rate table's (ADR 0023); it does not refuse.
- Draws the next number of the series (`kernel.unknown-number-series` when the pack has not defined it).
- Events: `payments.payment-recorded` on the payment stream (with `Suggestions`: open items of the same party with the
  quoted reference, on the other side, that the command does not apply — proposals only, design rule 7);
  `payments.item-opened` for the payment's own item (role `Payment`, due on the posting date, no reference;
  `open-item.exists` if the number is taken).
- Ledger (`PaymentEntry`, document = payment number, line text = the number, ADR 0024):

  | Direction | Debit | Credit |
  |---|---|---|
  | Received | bank/cash account | party's control account (party named) |
  | Made | party's control account (party named) | bank/cash account |

  In a foreign currency both lines carry the payment amount as source amount, except the bank line when a bank
  amount was given (that account is a base-currency account).
- With `applications`: settles in the same decision (see below) with settlement id = command id. A refused
  settlement refuses the whole command; no number is drawn.
- `bankEntryId` is not read here; `Modules.Banking` (`BankMatching`) checks and matches the entry in the same commit.
- Compensating command: `payment.reverse`.

### `payment.reverse` (`ReversePayment`, requires a reason)

Refuses `payment.not-found`, `payment.already-reversed`, `payment.applied` (a settlement on the item still holds;
suggests `settlement.unapply`) and `payment.reverse-before-payment`. Emits `payments.payment-reversed` and
`payments.item-reversed`, and posts the payment's entry reversed on the given date.

### Applying and unapplying

`settlement.apply-payment` (`ApplyPayment`, field `paymentNo`, role must be `Payment`) and
`settlement.apply-credit-memo` (`ApplyCreditMemo`, field `creditMemoNo`, role must be `CreditMemo`). Before settling:
`settlement.document-not-found`, `settlement.wrong-document-kind`, `settlement.item-closed`, period check.

The settlement rule (`Settlements.Settle`), shared with the record commands and the credit memo contributors:

- Per application, in order: `settlement.document-not-found`, `settlement.duplicate-document`,
  `settlement.party-mismatch`, `settlement.currency-mismatch`, `settlement.account-mismatch`, `settlement.item-closed`,
  `settlement.not-opposite` (same sign as the applied item); an explicit `amount` must be above 0 at the item
  currency's precision (`settlement.amount-invalid`) and not above what is open (`settlement.amount-exceeds-open`);
  a null amount takes min(open, still available). Nothing taken or more than available:
  `settlement.amount-exceeds-available`. No applications: `settlement.no-applications`. Dated before any item:
  `settlement.before-item`.
- Base part of each line: all of `RemainingAccounting` when the whole remaining is taken, otherwise
  round(RemainingAccounting × part / Remaining) at base precision, half away from zero.
- `writeOffRemainder` on an application makes that item's line its whole remaining amount; the rest is a write-off
  (checked as in `settlement.write-off`, error field `applications[i].writeOffRemainder`). Reason stays null (WO27).
- D = sum of the lines' base amounts − written-off base amounts. D ≠ 0 needs the realised gains (D < 0) or losses
  (D > 0) account in the setup (`setup.missing-account`, suggests `payment-setup.set`) and it must not be blocked.
- Events: `payments.settlement-applied` on the settlement stream; one `payments.item-settled` per line (the applied
  item lists every other item as counter documents; each other item lists the applied one).
- Ledger, in order (`Settlements.Entries`), document = the applied item's number:

  | Entry | Lines |
  |---|---|
  | Exchange (D ≠ 0) | control account −D (party named; source amount 0 in a foreign item currency so the party's currency balance is untouched); gain/loss account +D. Text: the document numbers. |
  | Write-off (any write-offs) | per write-off: control account −written-off base (party named, item-currency source amount when foreign); write-off account +written-off base, left out when it is 0.00. Text: the reason, else `{applied} {item}`. |

`settlement.unapply` (`UnapplySettlement`) is the compensating command of every application and write-off. Refuses
`settlement.not-found`, `settlement.already-unapplied`, `settlement.unapply-before-apply`, period. Emits
`payments.settlement-unapplied` and one `payments.item-unsettled` per line giving back exactly what was taken (item and
base currency), and posts the settlement's entries reversed.

### Write-off

`settlement.write-off` (`WriteOffOpenItem`, reason required) closes an item's whole remaining amount as a settlement
of one line (id = command id, `RealizedGainLoss` 0). Refuses `settlement.document-not-found`, `settlement.item-closed`,
`settlement.reason-required`, `settlement.before-item`, period, currency missing, and the tolerance and account checks
of `WriteOffs.Check`:

- base remainder + what live settlements already wrote off of the item ≤ `WriteOffTolerance`, else
  `settlement.write-off-over-tolerance` (no tolerance set means nothing can be written off; 0 allows only 0.00 base);
- account by direction: a debit remainder (owed to the company) to the write-off losses account, a credit remainder to
  the gains account; the sign is the base amount's, or the item amount's when the base is 0.00;
- the account is only required, and checked for being blocked, when the base remainder is not 0.00
  (`setup.missing-account`, `account.blocked`).

Any role can be written off (invoices, payments, credit memos). Posts the write-off entry above. The open item record
offers it as the action *Write off remainder* while the item is open (WO13).

### Setup

`payment-setup.set` (`SetPaymentSetup`, requires a reason) saves the versioned record. Null keeps a value; empty text
clears an account. Checks: scheme supplied by slot `payments.reference-schemes` (`payment-setup.unknown-scheme`); each
given account exists, allows direct posting, is not blocked; tolerance ≥ 0 at base precision
(`payment-setup.tolerance-invalid`; once set it can only be set to 0, not removed). A save that changes nothing
saves nothing. Without a record the module works with the default: scheme `RF`, no accounts, no tolerance.

### Internal: reactor and contributors

- `PaymentPackSetup` — sync reactor on finance's `CountryPackApplied`: when the company has no payment setup and slot
  `payments.pack-setup` returns defaults, it issues `SetPaymentSetup` with a deterministic step command id
  (`SetupPacks.StepCommandId`, step `payment-setup`). A pack never overrules an existing setup (Y60). Write-off
  settings are not part of pack defaults. It reacts to `CountryPackAdditionsApplied` too (the automatic pack update,
  #505), then with `SetupPacks.AutoStepCommandId`; it is one of `SetupPacks.AdditiveFollowUps`.
- Contributors (open items in the posting transaction of another module's command; sales and purchasing do not know
  payments):

  | Command (module) | Contributor | Effect |
  |---|---|---|
  | `PostSalesInvoice` | `SalesItems.InvoiceItem` | Opens a `sales-invoice` item for the total on the receivables account, with a reference from the company's scheme (`RF` default). |
  | `PostSalesCreditMemo` | `SalesItems.CreditMemoItem` | Opens a `sales-credit-memo` item (−total, due on its document date) and applies it to its invoice as far as the invoice is open (settlement id = the posting command id; Y2, Y3). Skips the apply if the invoice has no open item or differs in party, account or currency. |
  | `PostStandaloneSalesCreditMemo` | `SalesItems.StandaloneCreditMemoItem` | Opens the credit item, applied to nothing (SCM36). |
  | `ReverseSalesCreditMemo` | `SalesItems.CreditMemoReversal` | For the credit memo of a matched invoice (OR126), first undoes the settlement its posting made, as on the purchase side below. Emits `payments.item-reversed`, or refuses `open-item.applied` (field `creditMemoNo`) while a settlement holds (SCM34, SCM35). |
  | `PostPurchaseInvoice` | `PurchasePaymentsModule.InvoiceItem` | Opens a `purchase-invoice` item for −total on the payables account, no reference. |
  | `PostPurchaseCreditMemo`, `PostStandalonePurchaseCreditMemo`, `ReversePurchaseCreditMemo` | `PurchasePaymentsModule.*` | As the sales ones, with payables signs. |
  | `ReversePurchaseCreditMemo` of an invoice's credit memo (orders OR75, #139) | `PurchasePaymentsModule.CreditMemoReversal` | The settlement its posting made with its invoice is undone in the same commit. That settlement is recognised by what was recorded, not by its shape: `payments.settlement-applied` carries `onPosting` (default false), which only `PurchasePaymentsModule.CreditMemoItem` sets, through `DocumentItems.OpenAndApply`. `SalesItems.CreditMemoItem` sets it only for a credit memo with lines that invoice shipments (orders O2, OR126), the only sales credit memo of an invoice that can be reversed; every other sales credit memo leaves the flag off and its events are unchanged. The undo emits `payments.settlement-unapplied` on the reversal date, both items unsettled, any exchange entries reversed; then the item is reversed. Any other holding settlement, even one applied by hand that looks the same, still refuses `open-item.applied` suggesting `settlement.unapply` (review B2 on PR #464). Events written before the flag existed replay unchanged with `onPosting` false. |

  Because the credit memo contributors call `Settlements.Settle`, a credit memo whose application realises an
  exchange difference is refused when the setup lacks the gains/losses account.

## Events

The reference lists their members. Consumers outside this module:

- `payments.item-opened`, `payments.item-settled`, `payments.item-unsettled`, `payments.item-reversed` —
  `Modules.Ledger` (`LedgerItemRows`: the open-item and item-activity rows the revaluation reads, month-end §6, #301).
  `payments.item-opened` also `Modules.Banking` (`BankIndexes` vendor-invoice index for the `vendor-iban` proposal).
- `OpenItemState` (read, not subscribed) — `Modules.Ledger/Revaluations.cs` (the candidates the item rows list, read as values),
  `Modules.Reporting/ReportService.cs` (aged receivables/payables), `Modules.Documents/DocumentRenderWorker.cs` and
  `Modules.EInvoicing/EInvoicingHandlers.cs` (the item's payment reference on the invoice).
- `PaymentState` / `payments.payment-recorded` — `Modules.Banking/PaymentFileHandlers.cs` (payment files for vendor
  payments).
- All settlement and payment events are read by the line explainers below.

## Read side

| Read | Name | Source and content |
|---|---|---|
| Record | `open-item` (`/records/open-item/{documentNo}`) | `OpenItemView` from the item stream: number, kind, role, party, account, dates, currency, original and remaining amounts (item and base), reference, status, settlements (id, date, counter documents, amounts, unapplied on). History and journal on. Action *Write off remainder*. |
| Query | `open-item.list` | `OpenItemListRow` from `payments.open-item-list`. Status filter (default `open`), `partyId`, `kind`, `partyKind`, `currency`, ranges `postingDate`, `dueDate`, search on number, party name and reference; default order due date then number; sort by number, party name, posting date. |
| Lookup | `open-item` | Open items of the company (filters `partyId`, `partyOf`; with a filter it reads only the party partition and leaves the `partyOf` document out). Detail: party name, open amount, currency. |
| Lookup | `bank-account` | Unblocked direct-posting asset accounts. |
| Lookup | `party` | Customers and vendors together (sales' and purchasing's lookups merged). |
| Record extension | sales `customer` | Related list *Open items* and action *Record payment* (`payment.record-received`, prefilled `$self`, `$today`). |
| Record extension | purchasing `vendor` (by `payments.purchasing`) | Related list *Open items* and action *Record payment* (`payment.record-made`). |
| Views | `payment.receive`, `payment.pay`, `payment.vendor-refund`, `payment.customer-refund`, `settlement.apply-payment`, `settlement.apply-credit-memo`, `open-item.list` | Form and grid definitions (`PaymentViews`); forms preview journal lines; every form with an *Applies to* picker filters it by the party: `partyId` from the party field on the payment and refund forms, `partyOf` the applied document on `settlement.apply-payment` (`$paymentNo`) and `settlement.apply-credit-memo` (`$creditMemoNo`; [ui-polish U39a](../../specs/ui-polish.md), #267). The picker filters by party only, not by sign (open question 14): the party's other credits it offers are refused by the command with `settlement.not-opposite`. |
| Helper | `OpenAmounts.PostedAfterAsync` | Open items posted after a day, read from the `postingDate` partition, so the home page can read an earlier day. |

Explain: `PaymentLineExplainer` (payment entry: `payment.no`, `payment.direction`, `payment.amount`, party name,
`payment.applied-to`, currency facts; reversals point to the payment or settlement) and `SettlementLineExplainer`
(exchange entry: `settlement.id`, one `settlement.item` per line, `settlement.realized`; write-off entry:
`settlement.id`, `settlement.item`, `settlement.written-off`, `settlement.reason`).

**Entry kinds (#277, [§6 "The entry says what kind it is"](../../specs/slice-2/payments.md),
[ADR 0044](../../adr/0044-journal-entry-kind.md)).** Payments marks every entry it posts with a `JournalEntry.Kind`
(`PaymentEntryKinds`), also inside sales' and purchases' credit memo commands; a reversal keeps the kind:

| Entry | Kind | Built by |
| --- | --- | --- |
| The payment's own entry (received, made, both refunds) | `payments.payment` | `PaymentHandlers.PaymentEntry` |
| A settlement's realised exchange difference | `payments.exchange-difference` | `Settlements.ExchangeEntry` |
| A settlement's write-off | `payments.write-off` | `WriteOffs.Entry` |

When an entry has a kind, the kind alone decides which facts its lines get, and the line shape is not checked. The
event is the one in the same command with the entry's document number: `payments.payment` with `PaymentRecorded`
gets the payment's facts (E9, E10) and with `PaymentReversed` `reversal.of` the payment (E11);
`payments.exchange-difference` with `SettlementApplied` gets Y71's facts and `payments.write-off` WO12's on every line
(control line included, mapped to the write-offs by `WriteOffs.Entry`'s layout); either of them with
`SettlementUnapplied` gets `reversal.of` the settlement (E12), the one whose `payments.item-unsettled` events in the
command include the entry's document. Any other kind gets no payments facts. A command applies or unapplies at most
one settlement; should two match an entry, it gets no settlement facts rather than the wrong ones. So a settlement
entry whose lines equal a payment's (the bank account is also the realised gain, loss or write-off account) gets only
the settlement's facts, and its party line no longer shows the party name (ADR 0024).

An entry without a kind (committed before #277, or another module's) keeps the shape rules: `IsPaymentEntry`,
`IsExchangeEntry`, `WriteOffOfLines`; a payment's reversal by its document number; every line of `settlement.unapply`
(the audit record's command name); and in any other command with `SettlementUnapplied` (a credit memo reversal) only an
entry of the reversed exchange shape: two lines, the first with a party and the amount the sum of that settlement's
`payments.item-unsettled` base amounts in the command, the second without a party and minus that sum. So a credit
memo's own reversing entry no longer gets `reversal.of` (Y84).

## Extension points

| Slot / point | Declared by | Default | Filled by |
|---|---|---|---|
| `payments.party` (`PaymentSlots.Parties`, chained) | payments | null (unknown party) | `SalesItems.CustomerParties` (customer name, receivables account of its posting group); `PurchasePaymentsModule.VendorParties` (vendor, payables account). A module with a new party kind adds its own. |
| `payments.reference-schemes` (`PaymentReferences.Schemes`, chained) | payments | `RF` (ISO 11649, `RfCreditorReference`) | `Localization.EE` (`EE-731`). Also read by `Modules.Banking/BankProposals.cs`. |
| `payments.pack-setup` (`PaymentSlots.PackSetup`, chained) | payments | null | `Localization.EE` (`PaymentSetupProvider`). |
| `account.uses` (`FinanceSlots.AccountUses`) | finance | none | Payments fills it (`PaymentAccountUses`): the payment setup's write-off gains/losses and realised exchange gains/losses accounts, owner `payments`, without `NoDirectPosting`, so Finance's setups and Inventory refuse them as their own accounts (`account.in-use`), #140. |
| Extension point `payments.reference` | payments | — | Declared for the system modules page. |
| `OpenItems.Open` / `Find` / `FindByReference` | payments (public helpers) | — | Any module that posts a receivable or payable can open an item from a contributor. |

The core knows no national scheme; references are matched normalised (white space removed, upper case).

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `payment.record-received` and `payment.record-made` (kinds `payment.received`/`payment.made`, defaults PR/PM by direction; the deciding command's name is passed down to the shared record step). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

None. No background worker and no external channel. The only asynchronous-looking step, the pack setup, is a sync
reactor in the same plan as the pack.

## Invariants

| Invariant | Proven by |
|---|---|
| Per party and control account, open base amounts equal the ledger balance and open currency amounts equal its source amounts; replay, simulate = execute, refusals change nothing | `PaymentsPropertyTests.Random_payments_and_settlements_keep_open_items_reconciled_to_the_ledger` |
| Unapplying every settlement gives every item back exactly its original amounts | `PaymentsPropertyTests.Unapplying_every_settlement_gives_every_item_back_exactly_its_original_amounts` |
| Retrying a committed command with its id changes nothing | `PaymentsPropertyTests`, `FxWriteOffPropertyTests`, `RefundPropertyTests` (`Retrying_every_committed_*`) |
| Control accounts equal open items and every settlement balances with its write-offs; pay, unapply, reverse is a no-op | `FxWriteOffPropertyTests` |
| Same with refunds in the mix | `RefundPropertyTests` |
| Same with standalone credit memos | `StandaloneCreditMemoOpenItemPropertyTests` |
| The open item list is the open items in order and reconciles to the ledger (L38) | `OpenItemReadModelPropertyTests` |
| Every posted line is explained with sourced facts (E14) | `ExplainCoveragePropertyTests` |
| Gapless payment numbers and racing settlements on PostgreSQL | `PaymentsPostgresTests`, `RefundPostgresTests` (write-offs on PostgreSQL: `FxWriteOffPostgresTests`) |
| RF check digits catch substitutions and swaps | `ReferenceSchemeTests`, `PaymentReferenceTests` |

Scenarios: Y1–Y84 (`OpenItemTests`, `RecordPaymentTests`, `SettlementTests`, `ExchangeDifferenceTests`,
`PaymentReferenceTests`, `ReferenceSchemeTests`, `PaymentsSurfaceTests`), FX1–FX31 (`ForeignCurrencyPaymentTests`,
`FxWriteOffSurfaceTests`), WO1–WO27 (`WriteOffTests`, `PaymentToleranceTests`, `WriteOffReviewTests`), RF1–RF55 (`VendorRefundTests`,
`CustomerRefundTests`, `RefundDirectionTests`, `RefundSurfaceTests`), SCM30–SCM36 (`StandaloneCreditMemoItemTests`);
entry kinds Y73–Y79 (`PaymentEntryKindTests`, `PaymentEntryKindPropertyTests`, `PaymentEntryKindPostgresTests`, the
host's `PaymentEntryKindExplainSurfaceTests`) and Y84 (`Modules.Orders.Tests/O3/PaymentEntryKindCreditMemoReversalTests`).
The open-amounts row is guarded by `Modules.Reporting.Tests/KeyFiguresProjectionGuardTests`.

## Known limits and follow-ups

From the specs' "not in this change" sections:

- No payment discounts; no tolerance in percent, per party or per currency; no automatic write-off without the flag.
- No settlement across currencies; `bankAmount` is the base currency only (no third-currency accounts).
- Bank charges cannot be split onto an expense line in the same command (write off or record separately).
- No Estonian pack defaults for write-off accounts and tolerance (`PaymentSetupDefaults` has no such fields).
- No open items for documents posted before the module was installed (no backfill command); contributors skip them.
- Purchase invoices carry no payment reference; partial purchase credit memos and purchase credit memos without an
  invoice in New Day are not supported (refunds open question 5).
- Write-off reasons are stored in plaintext as `[UnattributedPersonalData]` (ADR 0024 known limits).
- No `settlement.apply-credit-memo` form view; the generated form is used.
- Agents that apply payments automatically: release 8.
- Entries without a kind (#277): when the bank account is also a realised gain, loss or write-off account, an old
  settlement entry still gets the payment's facts too; a credit memo's own two-line reversing entry whose amount equals
  the unsettled sum still gets `reversal.of`; a reversed write-off inside an old credit memo reversal gets none.

## Language-aware party names and accent-insensitive lookups (#327)

`payments.open-item-list` (v4) keys its `partyName` sort by the party name's prefix in the company's collation
([list-usability-2 section 7](../../specs/list-usability-2.md)).


Spec [list-usability-2 section 7](../../specs/list-usability-2.md): lookup word keys are folded (`ListKeys.SearchFold`, marks off), so the open item, open item per party and bank account lookups raised their definition version to 2
and are rebuilt on the next start; a search without accents (`pohja`) finds accented options. Their sort keys are
unchanged (names in this module's lists keep the invariant order; a collated order can follow with the same overload).

**Reads ahead (#786, [ADR 0047](../../adr/0047-prefetch-hint.md)).** Recording a payment or a refund names the company, the bank account, the party's personal data subject, the quoted reference's index row and the open items it applies before it reads them, so they are loaded together. A hint only: the reads recorded and every outcome are the same.
