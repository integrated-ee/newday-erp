# Modules.Purchasing (`src/NewDay.Modules.Purchasing`)

> Vendors (versioned master data with bank account change control) and posted purchase documents: invoices, credit
> memos of an invoice, standalone credit memos (for an invoice that is not in New Day) and their reversals. Every
> document posts one journal entry through the kernel; accounts come from the finance posting setup, tax from the
> finance tax engine (purchase direction, with reverse charge), numbers from the series a country pack defines. It is
> not where vendors are paid (Payments, Banking) or where received e-invoices are handled (EInvoicing): those modules
> read its states and hook its commands. People use it through the web, agents through MCP. Depends on Kernel and
> Modules.Finance.

**Specs:** [slice-2/purchases](../../specs/slice-2/purchases.md), [slice-3/bank](../../specs/slice-3/bank.md) (B28,
B80–B95: callback and four-eyes), [second-person-setting](../../specs/second-person-setting.md) (#1107), [slice-4/parties](../../specs/slice-4/parties.md),
[slice-4/custom-fields](../../specs/slice-4/custom-fields.md), [slice-4/personal-data](../../specs/slice-4/personal-data.md),
[vat-from-item](../../specs/vat-from-item.md), [vat-treatment-person-only](../../specs/vat-treatment-person-only.md),
[registration-normalisation](../../specs/registration-normalisation.md), [party-snapshot](../../specs/party-snapshot.md),
[standalone-credit-memos](../../specs/standalone-credit-memos.md), [annex-internal-pairs](../../specs/annex-internal-pairs.md).
**ADRs:** [0010](../../adr/0010-vendors-and-purchase-invoices.md), [0015](../../adr/0015-list-indexes.md),
[0018](../../adr/0018-multi-key-sync-projections.md), [0023](../../adr/0023-kernel-warnings.md),
[0024](../../adr/0024-personal-data-crypto-shredding.md), [0063](../../adr/0063-person-only-commands.md).
**Reference:** [commands and events](../reference/purchasing.md) (generated).

## Concepts

Terms: the Estonian labels, hints and messages call the vendor *hankija* (never *tarnija*), as every module does
(docs/specs/operations-web.md decision 11, review of #512).

- **Vendor**: a versioned record per company; number from series `V` at creation, never changes. VAT treatment,
  blocked flag, contact details, custom fields and natural-person rules work as for customers (see
  [Modules.Sales](Modules.Sales.md)), with `vendor.*` codes.
- **Bank accounts in effect** vs **pending bank account change**: a vendor's IBAN list changes only when a person
  confirms a pending change. Bank accounts given at creation are only a pending change.
- **Callback phone**: the number on file a bank account change is called back on. Only a person signed in now
  sets it.
- **Four-eyes**: the confirmer is neither the requester, nor the person who recorded the latest callback, nor the
  person who last set the callback phone. In a company that needs no second person (#1107) one person may do all of it; the
  callback to the number on file and its confirmed outcome are still required.
- **Vendor's document number**: the vendor's own invoice or credit memo number. Unique per vendor while it holds.
- Invoice (series `PI`), credit memo (series `PC`); a credit memo credits one posted invoice in full, or is
  **standalone** (own lines, the vendor's credit memo number required).
- **Internal correction mark**: as in Sales, for a purchase invoice and its credit memo.

## Streams and state

| Stream / row | Id pattern | State | Notes |
|---|---|---|---|
| Vendor record | `purchasing.vendor/{company}:{vendorId}` | `VendorState` | Versioned; holds `BankAccounts`, `PendingBankAccounts`, `VatTreatment`, `PendingVatTreatment`. |
| Vendor number index | `purchasing.vendor-number-index/…` | party-number rows | Record projection by registration and VAT number; duplicate warnings. |
| Bank control | `purchasing.vendor-bank-control/{company}:{vendorId}` | `VendorBankAccountControlState(CallbackPhone, Pending)` | Versioned record beside the vendor so vendor versions do not move; `Pending` holds the requester, the version requested at and the callbacks. |
| Callback phone setter | `purchasing.vendor-callback-phone-setter/{company}:{vendorId}` | `VendorCallbackPhoneSetterState(SetBy)` | Who last set the callback phone. |
| IBAN index | `purchasing.vendor-iban/{company}:{escaped iban}` | `VendorIbanIndexState(Iban, Vendors)` | Vendors with the IBAN **in effect**; written by the confirm handler. Banking reads it through `VendorBankAccountLookups.VendorsWithIbanInEffect`. |
| Invoice | `purchasing.invoice/{company}:{escaped no}` | `PurchaseInvoiceState(Invoice, CreditMemoNo)` | From `PurchaseInvoicePosted`, `PurchaseInvoiceCredited`. |
| Credit memo | `purchasing.credit-memo/{company}:{escaped no}` | `PurchaseCreditMemoState(CreditMemo, ReversedOn, InternalCorrection, InternalCorrectionVersion)` | From posted, reversed, marked, unmarked. |
| Vendor invoice number row | `purchasing.vendor-invoice-no/{vendorId}:{sha256(upper(trim(no)))}` | `VendorDocumentNumbers` | Sync projection of `PurchaseInvoicePosted`. |
| Vendor credit memo number row | `purchasing.vendor-credit-memo-no/{vendorId}:{sha256(…)}` | `VendorDocumentNumbers` | Sync projection of `PurchaseCreditMemoPosted` with a vendor number. |

List indexes: `purchasing.vendor-list`, `purchasing.vendor-lookup`, `purchasing.invoice-list` (partitions per vendor
and status), `purchasing.invoice-lookup`, `purchasing.credit-memo-list` (per vendor and invoice),
`purchasing.credit-memo-lookup` (standalone credit memos not reversed).

## Commands

### Vendors

`vendor.create`, `vendor.update`, `vendor.restore-version`, `vendor.propose-vat-treatment`,
`vendor.accept-vat-treatment`, `vendor.reject-vat-treatment` follow the customer rules (person-only VAT treatment,
person-only unblock, duplicate-number warnings, `vendor.restore-through-vendor-command` guard on the generic
restore), with these differences:

- Create normalizes `bankAccounts` (IBAN ISO 13616 mod-97, optional BIC 8 or 11; stored compact, upper case:
  `vendor.iban-invalid`, `vendor.bic-invalid`, `vendor.bank-account-duplicate`) and stores them as
  `PendingBankAccounts`; the creator is recorded as the change's requester in the bank control record.
- Update never changes bank accounts (P19). Restore keeps the bank accounts, the pending change, the pending
  treatment, the number and the blocked flag.
- The phone is checked by `Phones.Normalize`: an optional `+` and 7–15 digits after removing spaces, dashes and
  brackets (`vendor.phone-invalid`).
- The generic restore guard also refuses restoring the bank control, callback phone setter and IBAN index records.

### Bank account change control

| Command | What it does | Refusals |
|---|---|---|
| `vendor.request-bank-account-change` | The whole new list becomes `PendingBankAccounts` (empty removes all); starts the four-eyes data afresh with the requester. The list in effect with nothing pending: no-op. Requires a reason. | `vendor.bank-accounts-required`, IBAN/BIC codes, `vendor.bank-account-change-pending`, `vendor.version-conflict` |
| `vendor.set-callback-phone` | Saves the callback phone on the bank control record and the setter record. Same number: no-op. Step-up sign-in; only a person signed in now. | `vendor.callback-phone-needs-person` (`phone`), `vendor.phone-invalid`, `vendor.version-conflict` (of the control record), `vendor.callback-phone-locked-while-pending` (a number is on file and a change is pending), `vendor.four-eyes-same-person` (the requester putting the first number on file) |
| `vendor.record-bank-account-callback` | Appends a callback (who, number, `calledAt` as UTC, outcome `confirmed`/`denied`/`no-answer`, contact name) to the pending change. Only a person signed in now. | `vendor.callback-needs-person`, `vendor.no-pending-bank-account-change` (also when the pending change has no recorded requester), `vendor.callback-number-not-on-file` |
| `vendor.confirm-bank-account-change` | Pending list becomes the accounts in effect; clears the pending change; updates the IBAN index rows of every IBAN added or removed. Requires a reason and step-up sign-in; only a person signed in now. | `vendor.bank-account-change-needs-person`, `vendor.no-pending-bank-account-change`, `vendor.callback-required`, `vendor.callback-not-confirmed` (latest callback), `vendor.callback-number-not-on-file` (latest callback went to another number than the one on file now), `vendor.four-eyes-same-person` (requester, callback recorder or phone setter) |
| `vendor.reject-bank-account-change` | Drops the pending change and its four-eyes data (anyone). | `vendor.no-pending-bank-account-change` |

**A company that needs no second person** (#1107, [second-person-setting](../../specs/second-person-setting.md) decisions 7 and 10). While
`SecondPerson.IsRequired` is false, `vendor.confirm-bank-account-change` and `vendor.set-callback-phone` skip only the rules that
compare persons (`vendor.four-eyes-same-person`). A phone put on file while a change waits gets the warning
`vendor.callback-phone-same-person`. The setting is read when the command runs, so a change requested while it was off
needs a second person again once it is on.

These four-eyes rules are module rules until the policy engine (#32) takes them over (comment on
`ConfirmVendorBankAccountChange`).

**Only a person signed in now** (#859, [ADR 0063](../../adr/0063-person-only-commands.md)).
`vendor.set-callback-phone`, `vendor.record-bank-account-callback` and `vendor.confirm-bank-account-change` are declared
`[RequiresSignedInPerson]` with the `…-needs-person` codes above, and their handlers no longer check it. The kernel
refuses, in simulate and execute and before anything is read:

- an agent, a plugin, the system, and an approval that no person signed in asked for, with the command's own code. It is
  the only error: an agent that names an unknown vendor gets it too, not `vendor.not-found`;
- a person whose sign-in time is not known, an approver too: `vendor.callback-needs-person` for the callback, and
  `kernel.recent-sign-in-required` for the other two, because step-up answers first;
- a sync reactor's follow-up: `kernel.person-only-in-follow-up` for the callback, `kernel.step-up-in-follow-up` for the
  other two.

A schedule cannot hold any of the three (`schedule.command-not-schedulable`, rule `signed-in-person`). Anyone may still
request or reject a change. `vendor.update`, `vendor.accept-vat-treatment` and `vendor.restore-version` keep the module's
own person checks.

### Invoices and credit memos

| Command | Compensated by | What it does |
|---|---|---|
| `purchase.post-invoice` | `purchase.post-credit-memo` | Lines name a **direct posting account** (not a product group), quantity, unit price, optional tax category, dimensions and product group (the product group's default category is used when no category is given). Requires `vendorInvoiceNo` (≤ 50), unique per vendor among invoices not credited (trimmed, case-insensitive). Due date = given, else the company's `finance.due-date` rule (#549; built-in: the vendor's invoice date + vendor's payment terms), asked after the validations and before the number is drawn; `purchase.invoice-posted` gains `dueDateRule` (the bound provider, null for the built-in rule or a given date). Optional `inboundEInvoiceId` (carried; EInvoicing checks it). |
| `purchase.post-credit-memo` | none (credited once) | Credits a posted invoice in full at its rates, amounts, treatments, accounts and exchange rate; tax date its own. Optional `vendorCreditMemoNo` (≤ 50, unique per vendor among credit memos not reversed). Requires a reason. Crediting frees the vendor's invoice number. |
| `purchase.post-standalone-credit-memo` | `purchase.reverse-credit-memo` | Own lines like an invoice, posted negated. Requires `vendorCreditMemoNo`; optional `originalInvoiceNo` (≤ 50) and `originalInvoiceDate` (the tax engine's rate date; not after the document date). Allowed for a blocked vendor. |
| `purchase.reverse-credit-memo` | none | Only a standalone credit memo, once, not before it; negated entry under the same number, tax date = the reversal date. Frees the vendor's credit memo number. Requires a reason. |

**Line account in the forms (#468).** `PurchaseLine.Account` is optional in the contract since orders O1 (a matched line
takes its accounts from the setup) and carries `[RequiredUnless]` naming the line's receipt, return and charge members
(`receiptNo`, `receiptLineNo`, `returnShipmentNo`, `returnLineNo`, `chargeReceiptNo`, `chargeReceiptLineNo`), as the
handlers decide (`CheckLineAccount`), so the generated forms of both documents mark Account required on the other lines
and say "Required." on submit; `purchase-invoice.account-required` stays the server's refusal. The standalone credit
memo's `Lines` carry `[HiddenItemMembers(ReceiptNo, ReceiptLineNo)]`: it always refuses receipt matching
(`purchase.receipt-matching-unavailable`), so its form has no receipt cells, while the invoice keeps them and both
contracts keep the members.

Main refusals: the `purchase-invoice.*` and `purchase-credit-memo.*` line codes (as Sales), `vendor.not-found`,
`vendor.blocked`, `purchase-invoice.due-date-before-document-date`, `purchase-invoice.vendor-invoice-no-required`,
`-too-long`, `purchase-invoice.duplicate-vendor-invoice` (names the holder, suggests crediting it),
`purchase-invoice.not-found`, `purchase-invoice.already-credited`, `purchase-credit-memo.before-invoice` (checked
against each invoice line's tax point, so a late invoice reported on its posting date can still be credited),
`purchase-credit-memo.duplicate-vendor-credit-memo`, `purchase-credit-memo.vendor-credit-memo-no-required`,
`purchase-credit-memo.original-invoice-after-credit-memo`, `purchase-credit-memo.credits-an-invoice`,
`purchase-credit-memo.already-reversed`, `purchase-credit-memo.reverse-before-credit-memo`. Reversing the credit
memo of a matched invoice (orders OR75) is also refused `credit-memo.marked-internal-correction` (suggesting
`purchase.unmark-internal-correction`) while the memo is marked, and `purchase-invoice.duplicate-vendor-invoice` on
`creditMemoNo` when the vendor's invoice number of the credited invoice is held by another live invoice of the vendor
(#194, O2 review M1, M2).

**Ledger posting** (`PurchaseInvoiceHandlers.Build`). Line 0 is the payables line; expense lines are grouped by
(account, dimensions); tax lines by (category, rate, tax date).

| Document | Payables (vendor group) | Expense (line account) | Deductible input tax | Reverse-charge payable |
|---|---|---|---|---|
| Invoice | credit net + charged tax, party `vendor/{id}` | debit | debit (normal and reverse charge) | credit the self-assessed tax |
| Credit memo, standalone credit memo | debit, party | credit | credit | debit |
| Reversal of a standalone credit memo | credit, party | debit | debit | credit |

The payables line never includes self-assessed (reverse-charge) tax: it nets to zero between the deductible and the
reverse-charge payable account. `PostedPurchaseTaxLine` records both entry line indexes. Foreign currency works as in
Sales. The payables line names the vendor by party reference only (ADR 0024).

### Internal correction marks

`purchase.mark-internal-correction` / `purchase.unmark-internal-correction`: as in Sales (`PurchaseInternalCorrectionMarked`,
`-Unmarked` with a version). Refused for a standalone credit memo (`purchase-credit-memo.internal-correction-standalone`)
and for a credit memo that carries the vendor's credit memo number (`purchase-credit-memo.internal-correction-vendor-credit-memo`:
the vendor issued a credit note, so the pair is real), and for a reversed credit memo
(`internal-correction.memo-reversed`, #194, O2 review M2). Both require a reason.

### Landed-cost charges (manufacturing M3, #516)

A purchase line with `chargeReceiptNo` and `chargeReceiptLineNo` is a landed-cost charge on that receipt line
(spec [manufacturing](../../specs/manufacturing.md) MF123, MF135, MF137, erratum E23). It names no account: it is
matched through `PurchasingSlots.ReceiptMatch` (`ReceiptMatchLine.Charge`; `ReceiptMatchRequest.Credit` on a credit
memo), which answers the account the whole amount posts to (the price-difference account, or a standard item's PPV).
The posted line's `receipt` has `isCharge` true, `cleared` 0 and the whole amount as `difference`, posted with the
vendor as party. The charging vendor may differ from the receipt's. A standalone credit memo line naming a charge
credits it (`purchase.charge-over-credited` on `lines[n].unitPrice` above what is not yet credited); its reversal
charges again. A line naming more than one of a receipt match, a return and a charge is
`purchase.line-references-conflict` on `lines[n]`; an invoice charge line must be above 0
(`purchase.charge-not-positive` on `lines[n].unitPrice`) — credits go through credit memos (E41).

## Events

| Event | Consumers |
|---|---|
| `purchase.invoice-posted` | Payments (`PurchaseItems`: open payables), TaxReturns, EInvoicing (`PurchaseInvoiceContributor` marks the inbound e-invoice converted in the same commit); vendor-invoice-number projection |
| `purchase.credit-memo-posted` | Payments, TaxReturns; vendor-credit-memo-number projection |
| `purchase.credit-memo-reversed` | Payments, TaxReturns |
| `purchase.invoice-credited` | this module's invoice state |
| `purchase.internal-correction-marked` / `-unmarked` | TaxReturns |

`VendorState` itself is read by Banking (statement matching by IBAN, payment files), Payments, EInvoicing (vendor
matching) and `Localization.EE` (party VAT numbers).

## Read side

| Name | Kind | Shows |
|---|---|---|
| `vendor` | record | Vendor with history, attachments, related invoices and credit memos; actions: new invoice, new standalone credit memo, edit, request / confirm / reject bank account change, accept / reject VAT treatment, restore version. |
| `purchase-invoice` | record | Invoice with history and journal; action to credit it while `posted`. |
| `purchase-credit-memo` | record | Credit memo; "Reverse" for a standalone one that is `posted`. |
| `vendor.list`, `purchase.invoice-list`, `purchase.credit-memo-list` | queries | As in Sales (filters vendor, status, invoice, posting-date range; on vendors `unknownCountry`, #903; search). A vendor's country is picked from Finance's lookup `country` (#1014). |
| lookups | `vendor`, `purchase-invoice`, `purchase-credit-memo`, `vendor-posting-group` | Pickers. |

**Record existence probe (#745).** `vendor` says `GuidIds`: its read parses the id as a GUID and keys it in "D" format,
so the kernel's key-form probe (provenance sources, the activity log's record filter) finds the record by any spelling
of the GUID, from one state row, never running the full read.

## Extension points

- Fills `PersonalDataSlots.Subjects` (`VendorPersonalData`), same rule as customers, added to what a module before it said.
- Line explainers `PurchaseTaxLineExplainer`, `PurchasePartyLineExplainer`, `PurchasePostingLineExplainer` (the
  payables line shows `document.due-date-rule` with the provider's title when a bound rule gave the due date, #549).
- Asks Finance's decision rule `finance.due-date` (`DueDates.Decide`) for an invoice posted without a due date
  ([reservation-due-date-numbering-rules](../../specs/reservation-due-date-numbering-rules.md), #549). `skill.md` (shipped with the module) tells an agent to leave `dueDate` out unless the
  person or the document states it, and that changing the binding is a person's job.
- The `purchase-invoice` record (`PurchaseInvoiceView`) carries `dueDateRule` (`[Hidden]`, last member), the posted
  event's `dueDateRule`, for the web's *Due date rule: {title}* marker under the due date
  ([spec](../../specs/reservation-due-date-numbering-rules.md) Model §4, RDN58b, #626).
- Public helper `VendorBankAccountLookups.VendorsWithIbanInEffect` for other modules (Banking).
- Hooked by EInvoicing: `PurchaseInvoiceValidator` and `PurchaseInvoiceContributor` on `purchase.post-invoice`.
- Declares `PurchasingSlots.ReceiptMatch` (`purchase.receipt-match`, chained from null; spec orders, ADR 0033 item 3),
  filled by Orders. A line may name `receiptNo` and `receiptLineNo` instead of an account: the slot checks it and
  answers the GRNI account, the price-difference account and C (the receipt line's value for the quantity); the line
  then posts GRNI +C and price difference A − C, and Orders' contributors move the on-hand share to stock. A later
  provider keeps every error of the answer (#909). Without a
  provider such a line is refused `purchase.receipt-matching-unavailable`; a matched line that names an account is
  refused `purchase.receipt-line-account`; an unmatched line without an account `purchase-invoice.account-required`
  (the account is optional in the contract, `OptionalInContract`). A credit memo of a matched invoice gives the quantities
  back; `purchase.reverse-credit-memo` is now also allowed for such a credit memo (OR75, amending SCM22) and finds its
  tax line by category and rate. Orders O3 (#139, spec orders S3): a line may name `returnShipmentNo` and
  `returnLineNo` (lookups `purchase-return-to-credit`, filter `vendorId`, and `purchase-return-line-to-credit`, filter
  `returnShipmentNo`, provided by Orders) on `purchase.post-standalone-credit-memo`: the vendor's credit memo for goods
  returned to them. The slot (`ReceiptMatchLine.ReturnShipmentNo`, `ReturnLineNo`) answers Cleared, the take of the
  return line's not-credited value; the line posts GRNI −Cleared and the price difference, and
  `PostedReceiptMatch.IsReturn` marks it. Without a provider such a line is refused
  `purchase.receipt-matching-unavailable` on `lines[i].returnShipmentNo`; a line naming both a return and a receipt,
  and an invoice line naming a return (`purchase.return-line-not-allowed`), are refused. Purchasing never references Orders. Lookups `purchase-receipt-to-invoice`
  (filter `vendorId`) and `purchase-receipt-line-to-invoice` (filter `receiptNo`) are provided by Orders.
- Country rules come through finance's slots (`PartyDetails`, `TaxCategoryDefaults`, `TaxEngine`, `BankIdentifiers`).

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `purchase.post-invoice` (kind `purchase.invoice`, default PI; the vendor's document date, the posting date, the vendor, the currency), `purchase.post-credit-memo` and `purchase.post-standalone-credit-memo` (`purchase.credit-memo`, PC) and `vendor.create` (`vendor`, V). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

None.

## Invariants

| Invariant | Proved by |
|---|---|
| Every entry balances, replay rebuilds state, payables and VAT invariants over random invoices and credit memos | `PurchasePropertyTests.Random_purchase_invoices_and_credit_memos_keep_the_payables_and_VAT_invariants` |
| Retrying any committed purchase document returns its stored result and changes nothing | `PurchasePropertyTests.Retrying_any_committed_purchase_document_returns_its_stored_result_and_changes_nothing` |
| A vendor's bank accounts in effect change only through a person's confirmation | `PurchasePropertyTests.A_vendors_bank_accounts_in_effect_change_only_through_a_confirmation_by_a_person` |
| Callback and four-eyes rules | `VendorFourEyesTests` (B80–B95), the second-person tests of #1107, `VendorBankAccountTests`, `VendorCallbackPhoneReviewTests` |
| Only a person signed in now sets the callback phone, records a callback or confirms a change, on every route (#859); `vendor.update` keeps its own check | `SetVendorCallbackPhonePersonOnlyTests`, `RecordVendorBankAccountCallbackPersonOnlyTests`, `ConfirmVendorBankAccountChangePersonOnlyTests`, `VendorUpdateNotPersonOnlyTests` |
| Standalone credit memos keep payables, numbers, reverse charge and reversals consistent | `StandaloneCreditMemoPropertyTests`, `StandaloneCreditMemoTests`, `StandaloneCreditMemoReversalTests`, `StandaloneCreditMemoPostgresTests` |
| Simulate equals commit | `PurchaseKernelParityTests` |
| Person-only VAT treatment | `VendorVatTreatmentPersonOnlyTests` |

## Known limits and follow-ups

- Four-eyes and callback rules are module code until the policy engine (#32) holds them as policies.
- Late purchase invoice VAT, partial or non-deductible input VAT, import VAT, and a VAT difference to match the
  vendor's printed VAT are not built (slice-2/purchases "Not in this slice").
- Purchase lines cannot be negative, so a received e-invoice with document-level allowances cannot be linked.
- A credit memo of a New Day invoice credits it in full only; a received credit note is not converted.
- The refund side of a standalone credit memo is #401.

## Language-aware lists (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md). `purchasing.vendor-list` (v2) keys the name's prefix in the company's collation; `purchasing.vendor-lookup`
(v3) displays in that order and folds its word keys; the `vendorName` sorts of `purchasing.invoice-list` (v3) and
`purchasing.credit-memo-list` (v3) are collated; `purchasing.invoice-lookup` and `purchasing.credit-memo-lookup` (v2)
fold their word keys.

## Global search (#122)

Spec [global-search](../../specs/global-search.md). The module declares the search source `vendor` (`PurchaseReads.VendorCard`, list index
`search.vendor`, see [Kernel](Kernel.md#search-indexes-122)). A hit's title is the name and its detail the number and the
registration number (`V-0001 · 10000001`). It is found by its number (whole, from its start or from a later word start) and, as
personal terms, by name, registration number, VAT number and e-mail. A registration or VAT number typed whole, in any
spelling `PartyDetails.Key` treats as the same, is also read from the party number index (`purchasing.vendor-number-index`), which
holds no natural person's numbers; a natural person is found by theirs through the three-character group of the text; the source declares
`PersonalTerms` for it. An erased vendor
is found by nothing. Raise `VendorSearchVersion` when the card changes.
Proved with the customers in `NewDay.Modules.Sales.Tests` (`PartySearchTests`, `PartySearchPropertyTests`).
