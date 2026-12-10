# Credit memos whose invoice is not in New Day — own lines, own VAT, an open credit item

**Goal.** A company records a vendor's credit note for an invoice that is not in New Day (it was booked and settled
before the company moved to New Day), and issues a credit memo to a customer for an invoice of its old system. The
credit memo has its own lines and VAT like an invoice, posts the negative of what such an invoice would post, counts
in the VAT return of its own period (reverse charge included: the self-assessed output VAT and the input VAT both go
down), and opens a credit item on the party that settles against the party's open invoices, payments and refunds.
Today `purchase.post-credit-memo` and `sales.post-credit-memo` must name a posted invoice and copy it, and purchase
invoices refuse negative lines, so such a credit note cannot be entered as a document at all.

**The case.** November 2026: a US vendor (USD, reverse-charged services,
tax category RC-PURCHASE) issued 28 credit notes `ABCD1234-0005-CN-01` … `ABCD1234-0034-CN-01` on 21 Nov 2026, each
crediting an API invoice of an earlier month that was settled before the migration. The November VAT return must show
them: the reverse-charge base and the self-assessed VAT go down, and the input VAT goes down by the same amount. The
money came back to the card; the refund (#401) closes the credit item.

**Status.** Draft by the test author, 3 Dec 2026; open questions carry the test author's choices (the orchestrator
decides and logs them on #194).

**Issues.** #405. Amends `docs/specs/slice-2/purchases.md` ("Not in this slice": free-standing credit memos),
`docs/specs/slice-1.md` (V4: credit memos only of posted invoices), `docs/specs/slice-2/payments.md` (open items of
credit memos, Y2), `docs/specs/slice-3/tax-returns.md` (tax lines of credit memos and their reversals) and
`docs/specs/provenance-and-activity-log.md` PV40 (two more compensating commands). Uses
`docs/specs/vat-from-item.md` (defaulted categories), `docs/specs/paged-read-models.md` (open items per party) and
`docs/specs/fx-payments-write-off.md` (realised differences) unchanged. Keeps the open item kinds of
`docs/specs/refunds.md` (#401): a standalone credit memo is an item of the existing kinds `purchase-credit-memo` and
`sales-credit-memo`, role credit memo, which a refund applies to (refunds RF2, RF21).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
journal lines (debit positive) or a typed error (`code`, field). Amounts in EUR unless stated; a line's source amount
is in brackets when it has one. Rates are base currency per one unit. Every command scenario is also simulated: the
simulation returns exactly what execute writes, including the number preview, and writes nothing (design rule 3).

## Model

- **Two new posting commands, one per side** (open question 1), each the twin of its module's invoice command with
  the signs turned:
  - **`purchase.post-standalone-credit-memo`** (`PostStandalonePurchaseCreditMemo`): `vendorId`, `vendorCreditMemoNo`
    (required), `documentDate` (the vendor's credit memo date, required), `postingDate`, `lines` (the purchase invoice's
    `PurchaseLine`: description, quantity, unit price, G/L account, tax category, dimensions, product group),
    `originalInvoiceNo` (text, optional), `originalInvoiceDate` (optional), `currency` (optional, base currency when
    left out).
  - **`sales.post-standalone-credit-memo`** (`PostStandaloneSalesCreditMemo`): `customerId`, `postingDate`,
    `originalInvoiceNo` (text, **required**: a credit memo the company issues must name the invoice it corrects,
    open question 6), `lines` (the sales invoice's `SalesLine`), `documentDate` (optional, the posting date when left
    out), `originalInvoiceDate` (optional), `currency` (optional), `reason` (optional, as `sales.post-credit-memo`).
  `purchase.post-credit-memo` and `sales.post-credit-memo` keep their contract exactly: they still credit a posted
  invoice in full.
- **Lines are positive**, as printed on the credit memo; the credit memo negates them. Line rules are the invoice's
  (quantity > 0 with at most 6 decimals, unit price ≥ 0, description required, account exists, is not blocked and
  allows direct posting, the tax category exists; a line without a category is defaulted from its product group and
  the party's VAT treatment as on an invoice, vat-from-item), under the credit memo's error codes (section 2).
- **Number and stream.** The credit memo draws from the existing series **PC** / **SC** and lives in the existing
  credit memo stream (`purchasing.credit-memo/{company}:{no}`, `sales.credit-memo/{company}:{no}`). It is the same
  document kind as a credit memo of an invoice: the same list, record, explain, VAT return and open item kind.
- **Event.** The existing `purchase.credit-memo-posted` / `sales.credit-memo-posted` (open question 2) with
  `invoiceNo` **null**, and the new optional members `originalInvoiceNo` and `originalInvoiceDate` (null on every
  credit memo of an invoice). No `purchase.invoice-credited` / `sales.invoice-credited`. The other members as for a
  credit memo of an invoice: amounts positive, `vatDate` its earliest tax date, `lines` its own (with its own tax
  dates), `taxLines` positive, the party snapshot of the party's **current** version (not an invoice's), the party's
  posting group, the currency and the exchange rate of its own posting date.
- **Tax.** Per line by the finance tax engine, exactly as an invoice of the same lines (direction purchase or sales),
  then negated in the entry. The **tax date** follows the category's tax point rule on the credit memo's own dates
  (a credit note falls in its own period, as P42 and V4). The **rate** is the rate valid on `originalInvoiceDate`
  when given (the rate that was charged), otherwise the rate an invoice with the credit memo's dates would use
  (open question 3).
- **Journal entry** (one, document no. = the number, dated the posting date):
  - purchase: payables of the vendor's posting group **debited** with the total (index 0, the only line with a party,
    `vendor:{id}`); each expense account and dimension set **credited**; per tax category, rate and tax date the
    deductible VAT line **credited** and, for reverse charge, the self-assessed VAT line **debited**; each group in
    order of first appearance, zero lines left out;
  - sales: receivables of the customer's posting group **credited** with the total (index 0, party `customer:{id}`);
    revenue (from the product group and the customer's posting group) **debited**; VAT payable **debited**.
  Texts as for invoices (`{no}`, `{no} {account name}`, `{no} {tax category name} {rate}%`); the vendor's credit memo
  number and the original invoice number are never copied into the ledger (ADR 0002 item 9). In a foreign currency
  every line keeps its source amount.
- **Open item.** The payments module, when installed, contributes `payments.item-opened` to both commands: kind
  `purchase-credit-memo` (+total on the vendor's payables) or `sales-credit-memo` (−total on the customer's
  receivables), role **credit memo**, due on its document date, no payment reference. It is **not** applied to
  anything by itself (there is no invoice to apply it to). It is applied with `settlement.apply-credit-memo` to open
  invoices of the same party, control account and currency (realised exchange differences as payments §4), and a
  refund (#401) applies to it like to any open credit memo (RF2, RF21).
- **Compensating commands** (design rule 4, open question 4): **`purchase.reverse-credit-memo`**
  (`ReversePurchaseCreditMemo`: `creditMemoNo`, `postingDate`) and **`sales.reverse-credit-memo`**
  (`ReverseSalesCreditMemo`: the same). Only a standalone credit memo (one with `invoiceNo` null) can be reversed;
  a credit memo of an invoice is corrected by posting the invoice again. The reversal emits
  `purchase.credit-memo-reversed` / `sales.credit-memo-reversed` in the credit memo's stream (the credit memo's
  number, vendor or customer, party document number, document date, posting date, VAT date, currency, rate, net, tax,
  total, total accounting, its tax lines with the reversal's tax dates, the party snapshot as on the credit memo) and
  posts the credit memo's entry negated line by line under the **same number**, dated the reversal's posting date, at
  the credit memo's rates and exchange rate; no number is drawn. Its tax date is the reversal's posting date, also
  when that date lies in a VAT period that is already filed: the reversal then raises `vat.amendment-due` for that
  period (late postings, tax-returns) instead of moving to the next open period, as a bank posting reversal does. It frees
  the vendor's credit memo number. The payments module contributes `payments.item-reversed` when the item has no
  settlement that holds, and refuses the reversal with `open-item.applied` (`creditMemoNo`, suggesting
  `settlement.unapply`) otherwise. The reversal requires a reason (`[RequiresReason]`, like `payment.reverse`).
- **VAT return.** A standalone credit memo's tax lines are return lines of the existing kinds `purchase-credit-memo` /
  `sales-credit-memo`, negative (tax-returns "Tax lines"), with `partyDocumentNo` = the vendor's credit memo number
  (purchases). A reversal is a tax document of its own, kind **`purchase-credit-memo-reversal`** /
  **`sales-credit-memo-reversal`**, under the credit memo's number, positive, in the period of its own tax date (as a
  bank posting reversal, bank-web BW76). The late-posting contributor (`vat.amendment-due`) covers the four new
  commands. A credit memo's line keeps its own tax date when its period is filed (`creditMemo` true, K29).
- **KMD (Localization.EE).** Nothing new in the definition: a standalone purchase credit memo counts negative in
  boxes 1 and 6/7 (reverse charge) and 5 (input VAT), a sales one in box 1/2/3; INF B lists a domestic vendor's
  standalone credit memo under the vendor's credit memo number and date with negative total and VAT (when the
  vendor is listed at all); INF A lists ours under our number. The original invoice number is not a KMD field
  (open question 5): it is kept on the document.
- **Scopes.** `purchase.*` → `purchase.post`, `sales.*` → `sales.post`, by the existing patterns; persons and agents.
- **Web.** Two designed forms, `purchase.standalone-credit-memo` and `sales.standalone-credit-memo`, the twins of the
  invoice forms (section 7); the credit memo lists' *New* opens them; the vendor and customer records offer them; a
  standalone credit memo's record offers *Reverse*.

**Givens.** Those of `docs/specs/slice-2/purchases.md` (company "Demo OÜ", EUR, the Estonian pack: payables 2100,
purchases 4000, other operating expenses 4100, input VAT 1310, self-assessed VAT 2411, receivables 1200, revenue
3000, VAT payable 2410; vendor **V** "Kontoritarbed OÜ" DOMESTIC 14 days, reg. 10000002; vendor **W** "Cloudware
Ltd" EU, IE6388047V) and customer **C** "Acme OÜ" (DOMESTIC, 10000001). Vendor **A** "Antares Cloud Inc" (posting group
FOREIGN, payables 2100, VAT treatment non-eu, no registration and no VAT number). USD at **0.8650** from 1 Nov 2026
unless a scenario says otherwise. STANDARD 24 % (row valid from 1 Jul 2025).

## 1. Purchase credit memo with lines

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM1 | V | `purchase.post-standalone-credit-memo` V, `vendorCreditMemoNo` KR-77, document date 20 Nov, posting date 20 Nov, `originalInvoiceNo` A-0999, `originalInvoiceDate` 15 Oct; lines 2 × 100.00 to 4000 and 1 × 40.00 "Courier" to 4100, both STANDARD | PC-1. `purchase.credit-memo-posted` in PC-1's stream: invoice null, original A-0999 / 15 Oct, V, "Kontoritarbed OÜ", KR-77, posted / dated / VAT date 20 Nov, EUR at 1, net 240.00, tax 57.60, total 297.60, total accounting 297.60, payables 2100, lines 1 and 2 positive with tax date 20 Nov, one tax line (deductible line 3, STANDARD, normal, 24, valid from 1 Jul 2025, 20 Nov, 240.00 / 57.60, 1310), V's snapshot version 1, posting group DOMESTIC. No `purchase.invoice-credited`. Entry PC-1: 2100 +297.60 (party V), 4000 −200.00, 4100 −40.00, 1310 −57.60. V's balance on 2100 +297.60 (V owes it) |
| SCM2 | SCM1 | Line texts | `PC-1` (party V), `PC-1 Kaubad, materjal ja teenused`, `PC-1 Mitmesugused tegevuskulud`, `PC-1 Standardmäär 24%`; neither "KR-77" nor "A-0999" in any line text |
| SCM3 | V | Simulate SCM1 | The same events and lines and the number preview PC-1; nothing written; the next real credit memo is PC-1 |
| SCM4 | W | Standalone credit memo IE-77-CN dated 20 Nov: 1 × 200.00 to 4100 at RC-PURCHASE | 2100 +200.00 (W), 4100 −200.00, 1310 −48.00, 2411 +48.00; tax 0.00, total 200.00; one tax line, reverse charge, 48.00, pointing at both VAT lines (deductible 2, self-assessed 3). The deductible and the self-assessed amounts are equal |
| SCM5 | A; USD 0.8650 from 1 Nov | `ABCD1234-0005-CN-01` dated 21 Nov, posted 21 Nov, original `ABCD1234-0005`; 1 × 216.20 USD "Cloud API" to 4100 at RC-PURCHASE | Lines in EUR: 2100 +187.01 (party A, source +216.20 USD), 4100 −187.01 (−216.20 USD), 1310 −44.88 (−51.89 USD), 2411 +44.88 (+51.89 USD). The event: USD, rate 0.8650, net 216.20, tax 0.00, total 216.20, total accounting 187.01; tax line base 216.20 / 51.89 USD, 187.01 / 44.88 EUR. A's balance on 2100 +187.01 |
| SCM6 | A, USD | The same line with no tax category and product group SERVICES | Defaulted to RC-PURCHASE (vat-from-item T19); `taxDefault` records the group's default category and the party treatment, (SERVICES, STANDARD, non-eu), as on an invoice line (vat-from-item T21); the same entry as SCM5 |
| SCM7 | V; STANDARD 25 % from 15 Nov | Standalone credit memo dated and posted 20 Nov, 1 × 100.00 STANDARD, `originalInvoiceDate` 3 Nov; the same without `originalInvoiceDate` | With: rate 24, valid from 1 Jul 2025, tax 24.00 (the rate that was charged). Without: rate 25, valid from 15 Nov, tax 25.00. The tax date is 20 Nov either way |
| SCM8 | V | Document date 21 Nov, posting date 30 Nov | VAT date 21 Nov; the VAT line carries tax date 21 Nov (the credit memo's own date decides its period) |
| SCM9 | — | Errors, all at once where they are on the same command: no lines; blank `vendorCreditMemoNo`; one longer than 50 characters after trimming; `originalInvoiceNo` longer than 50; `originalInvoiceDate` after the document date; a line with a blank description, quantity ≤ 0 or more than 6 decimals, a negative unit price; every line zero | `purchase-credit-memo.no-lines` (`lines`); `purchase-credit-memo.vendor-credit-memo-no-required` (`vendorCreditMemoNo`); `purchase-credit-memo.vendor-credit-memo-no-too-long` (`vendorCreditMemoNo`); `purchase-credit-memo.original-invoice-no-too-long` (`originalInvoiceNo`); `purchase-credit-memo.original-invoice-after-credit-memo` (`originalInvoiceDate`); `purchase-credit-memo.description-required`, `.quantity-invalid`, `.unit-price-invalid` on `lines[i].description` / `.quantity` / `.unitPrice`; `purchase-credit-memo.nothing-to-post` (`lines`). Nothing posted, no number drawn |
| SCM10 | — | Unknown vendor; a line to an account that does not exist, is blocked or allows no direct posting (2100); an unknown tax category; currency XYZ; November closed | `vendor.not-found` (`vendorId`) suggesting `vendor.create`; `account.not-found` / `account.blocked` / `account.no-direct-posting` (`lines[i].account`); `tax.category-not-found` (`lines[i].taxCategory`); `currency.not-found` (`currency`); `period.closed`. No number drawn |
| SCM11 | V has KR-5 on the credit memo of PI-1 (P42) | Standalone credit memo of V with ` kr-5`; then a standalone KR-77 and a credit memo of PI-2 with KR-77; W with KR-77 | `purchase-credit-memo.duplicate-vendor-credit-memo` (`vendorCreditMemoNo`) both ways: a vendor's credit memo numbers are unique per vendor across both kinds (trimmed, case-insensitive). W's KR-77 is accepted |
| SCM12 | SCM1 committed | The same command again (same command id) | A duplicate: one PC-1, one entry, series PC not advanced; the duplicate number check never refuses the retry. A new command id with the same content is refused `purchase-credit-memo.duplicate-vendor-credit-memo` |
| SCM13 | SCM1 by an agent for the user | `explain` V's balance on 2100; the 1310 line | +297.60 from PC-1 with command `purchase.post-standalone-credit-memo`, the agent and on-behalf-of. The 1310 line: `tax.category` STANDARD, `tax.treatment` normal, `tax.rate` 24, `tax.date` 2026-11-20, `tax.base` 240.00 |
| SCM14 | SCM1 | Record `purchase-credit-memo` PC-1; `purchase.credit-memo-list?vendorId=V`; `?invoiceNo=` any | Record: `invoice` null, `originalInvoiceNo` A-0999, `originalInvoiceDate` 2026-10-15, `vendorCreditMemoNo` KR-77, totals as SCM1, `reversedOn` null. The list row of PC-1 has an empty `invoiceNo`; it is not under any `invoiceNo` filter |
| SCM15 | An original invoice number that is the vendor's number of a posted invoice in New Day (V's A-1001 = PI-1) | Standalone credit memo with `originalInvoiceNo` A-1001 | Accepted (a partial credit note of an invoice in New Day); PI-1 is not marked credited and its item is not applied (open question 7) |

## 2. Reversing a standalone purchase credit memo

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM20 | SCM1 | `purchase.reverse-credit-memo` PC-1 on 25 Nov | `purchase.credit-memo-reversed` in PC-1's stream (PC-1, V, KR-77, posted 25 Nov, VAT date 25 Nov, net 240.00, tax 57.60, total 297.60, tax line with tax date 25 Nov). Entry PC-1 dated 25 Nov: 2100 −297.60 (party V), 4000 +200.00, 4100 +40.00, 1310 +57.60; no number drawn; V's balance on 2100 0. The record shows `reversedOn` 25 Nov |
| SCM21 | SCM5 (USD 0.8650); USD 0.90 from 25 Nov | Reverse on 30 Nov | At the credit memo's rate: 2100 −187.01 (A, source −216.20 USD), 4100 +187.01, 1310 +44.88, 2411 −44.88; A's balance 0 and A's USD source amounts on 2100 net 0 |
| SCM22 | SCM20 | Reverse PC-1 again; an unknown number; a credit memo of an invoice (PC-2 of PI-1); dated 19 Nov (before PC-1's posting date); November closed | `purchase-credit-memo.already-reversed` (`creditMemoNo`); `purchase-credit-memo.not-found` (`creditMemoNo`); `purchase-credit-memo.credits-an-invoice` (`creditMemoNo`) suggesting `purchase.post-invoice`; `purchase-credit-memo.reverse-before-credit-memo` (`postingDate`); `period.closed`. Nothing posted |
| SCM23 | SCM20 | A standalone credit memo of V with KR-77 again | PC-2: reversing frees the vendor's credit memo number |
| SCM24 | SCM20 committed | The same reversal again (same command id) | A duplicate; one reversal entry |

## 3. The open credit item (payments installed)

Vendor V and customer C as in `docs/specs/slice-2/payments.md`: lines at EXEMPT, so totals equal nets.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM30 | V | Standalone credit memo of V, KR-1, 20 Nov, 1 × 297.60 EXEMPT | Besides the posting: `payments.item-opened` PC-1, kind `purchase-credit-memo`, role credit memo, party V, 2100, posted, dated and due 20 Nov, EUR at 1, +297.60 / +297.60, no reference; no settlement; PC-1 on `open-item.list?partyId=V` with open +297.60; V's balance on 2100 equals the open items' base amounts |
| SCM31 | SCM30; PI-1 of V open −1000.00 | `settlement.apply-credit-memo` PC-1 → PI-1 on 22 Nov | Settlement lines PC-1 297.60, PI-1 −297.60; PC-1 closed; PI-1 open −702.40; no exchange entry |
| SCM32 | PI-1 of V 1000.00 USD posted 5 Nov at 0.92 (−920.00); USD 0.8650 from 21 Nov; standalone PC-1 1 × 216.20 USD on 21 Nov (+216.20 USD / +187.01) | Apply PC-1 → PI-1 on 21 Nov | PI-1's part round(920.00 × 216.20 / 1000.00) = 198.90; realised gain 11.89: entry PC-1 21 Nov: 2100 +11.89 (party V, source 0.00 USD), 3510 −11.89. PC-1 closed; PI-1 open −783.80 USD / −721.10; V's balance on 2100 −721.10 |
| SCM33 | SCM30; W's PI-2 open; V's USD PI-3 open; C's SI-1 open | Apply PC-1 → PI-2; → PI-3; → SI-1 | `settlement.party-mismatch`; `settlement.currency-mismatch`; `settlement.party-mismatch` (all `applications[0].documentNo`) |
| SCM34 | SCM30, nothing applied | `purchase.reverse-credit-memo` PC-1 on 25 Nov | Also `payments.item-reversed` PC-1 (25 Nov) in the same commit; PC-1 on `open-item.list?status=reversed`; V's balance 0 |
| SCM35 | SCM31 | Reverse PC-1; then `settlement.unapply` SCM31's settlement on 23 Nov and reverse PC-1 on 25 Nov | Refused `open-item.applied` (`creditMemoNo`) suggesting `settlement.unapply`, nothing posted. After the unapply it reverses; PI-1 open −1000.00 |
| SCM36 | C | `sales.post-standalone-credit-memo` C, 20 Nov, original `2025-0142`, 1 × 124.00 SERVICES EXEMPT; then apply SC-1 → SI-1 (434.00) | Item SC-1, kind `sales-credit-memo`, role credit memo, party C, 1200, −124.00, due 20 Nov, no reference, not applied. The application: SI-1 open 310.00, SC-1 closed |
| SCM37 | SCM30 and refunds (#401) on main | `payment.record-vendor-refund` V, 297.60 applying PC-1 | PC-1 and the refund closed (refunds RF2). *Added when #401 is on main.* |

## 4. Sales credit memo with lines

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM40 | C | `sales.post-standalone-credit-memo` C, posting 20 Nov, original `2025-0142` dated 15 Oct 2025, 1 × 100.00 SERVICES (STANDARD by default for a domestic customer) | SC-1. `sales.credit-memo-posted`: invoice null, original `2025-0142` / 2025-10-15, C, posted, dated and VAT date 20 Nov, EUR at 1, net 100.00, tax 24.00, total 124.00, receivables 1200, one line positive (account 3000), one tax line (entry line 2, STANDARD 24, 100.00 / 24.00, 2410), C's snapshot, posting group DOMESTIC. No `sales.invoice-credited`. Entry SC-1: 1200 −124.00 (party C), 3000 +100.00, 2410 +24.00. C's balance on 1200 −124.00 |
| SCM41 | C; USD 0.92 from 1 Nov | The same in USD on 20 Nov | 1200 −114.08 (C, source −124.00 USD), 3000 +92.00 (+100.00), 2410 +22.08 (+24.00); rate 0.92 |
| SCM42 | — | No lines; blank `originalInvoiceNo`; longer than 50; `originalInvoiceDate` after the document date; a reason of 251 characters; a line with a blank description, quantity 0, a negative unit price; every line zero; unknown customer; unknown product group | `credit-memo.no-lines` (`lines`); `credit-memo.original-invoice-no-required` (`originalInvoiceNo`); `credit-memo.original-invoice-no-too-long` (`originalInvoiceNo`); `credit-memo.original-invoice-after-credit-memo` (`originalInvoiceDate`); `credit-memo.reason-too-long` (`reason`); `credit-memo.description-required` / `.quantity-invalid` / `.unit-price-invalid` on the line's field; `credit-memo.nothing-to-post` (`lines`); `customer.not-found` (`customerId`); the sales invoice's product group error on `lines[i].productGroup`. No number drawn |
| SCM43 | — | Simulate SCM40; retry it with its id | Same events, preview SC-1, nothing written; the retry is a duplicate |
| SCM44 | SCM40 | `sales.reverse-credit-memo` SC-1 on 25 Nov | `sales.credit-memo-reversed`; entry SC-1 25 Nov: 1200 +124.00 (C), 3000 −100.00, 2410 −24.00; C's balance 0. Again → `credit-memo.already-reversed`; unknown → `credit-memo.not-found`; SC-2 of SI-1 → `credit-memo.credits-an-invoice` suggesting `sales.post-invoice`; dated before SC-1 → `credit-memo.reverse-before-credit-memo` (`postingDate`) |
| SCM45 | Documents and e-invoicing installed, e-invoicing set up with auto-send | SCM40 | Posted; **not issued**: no `documents.document-issued`, no `e-invoice.auto-send-requested` (open question 8) |

## 5. VAT return

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM50 | SCM1 | `TaxReturnLines.From` of its event | One line: kind `purchase-credit-memo`, PC-1, document date 20 Nov, party document no. KR-77, purchase, tax date 20 Nov, STANDARD, normal, 24, base −240.00, tax −57.60, document net −240.00, total −297.60, party V |
| SCM51 | November: only SCM5 (vendor A, 216.20 USD at 0.8650) | `vat.file-return` KMD November (simulated) | Box 1 −187.01, box 4 −44.88, box 5 −44.88, box 7 −187.01 (A is not eu), box 6 0.00, box 12 0.00, box 13 0.00; box 1's and 5's sources: purchase-credit-memo PC-1. INF B has no row (reverse charge is not listed; A has no Estonian registry code); `noPurchases` true. The self-assessed VAT (2411) and the input VAT (1310) booked for November net to zero |
| SCM52 | November: W's standalone RC credit memo of 200.00 (SCM4) | File KMD November | Box 1 −200.00, 4 −48.00, 5 −48.00, 6 −200.00, 7 0.00 |
| SCM53 | November: V's PI-1 A-4100 dated 3 Nov, 1 × 1500.00 STANDARD; V's standalone credit memo KR-77 dated 20 Nov, 1 × 200.00 STANDARD, original A-0999 | File KMD November | Box 5 312.00 (360.00 − 48.00); INF B rows A-4100 (3 Nov, total 1860.00, VAT 360.00) and KR-77 (20 Nov, total −248.00, VAT −48.00), V's net 1300.00 ≥ 1000.00. The KMD6 file: a `purchaseLine` with `invoiceNumber` KR-77 and `invoiceDate` 2026-11-20; "A-0999" appears nowhere in the file |
| SCM54 | November: C's SI-1 1 × 1500.00 SERVICES; C's standalone SC-1 1 × 200.00 SERVICES, original `2025-0142` | File KMD November | Box 1 1300.00; INF A rows SI-1 24 % 1500.00 and SC-1 24 % −200.00 (our number) |
| SCM55 | KMD October filed | V's standalone credit memo dated 28 Oct, posted 5 Nov | Tax date 28 Oct (a credit memo keeps its own date, K29); `vat.amendment-due` (KMD, 2026-10-01, purchase-credit-memo PC-1); October lists PC-1 |
| SCM56 | SCM1 in November; reversed 2 Dec (SCM20 on 2 Dec) | `TaxReturnLines.From` of the reversal; TEST November and December | The reversal's line: kind `purchase-credit-memo-reversal`, PC-1, tax date 2 Dec, base +240.00, tax +57.60, party document no. KR-77. November `P-TAX` −57.60 (PC-1); December `P-TAX` +57.60 (the reversal) |

## 6. Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM60 | The shipped distribution | Generate contracts | `purchase.post-standalone-credit-memo`, `purchase.reverse-credit-memo`, `sales.post-standalone-credit-memo`, `sales.reverse-credit-memo` in REST, MCP tools (`purchase_post_standalone_credit_memo`, …) and UI metadata, labelled en and et on the command and every field (nested line fields included); provider-safe tool schemas without `oneOf`/`anyOf` |
| SCM61 | Same | Read the tool schemas | Purchase: properties `commandId, currency, documentDate, lines, originalInvoiceDate, originalInvoiceNo, postingDate, vendorCreditMemoNo, vendorId`, required `commandId, documentDate, lines, postingDate, vendorCreditMemoNo, vendorId`. Sales: properties `commandId, currency, customerId, documentDate, lines, originalInvoiceDate, originalInvoiceNo, postingDate, reason`, required `commandId, customerId, lines, originalInvoiceNo, postingDate`. Reversals: `commandId, creditMemoNo, postingDate`, all required. `purchase.post-credit-memo` and `sales.post-credit-memo` are unchanged (`invoiceNo` required) |
| SCM62 | Same | Pickers | `vendorId` → `vendor`, `customerId` → `customer`, `lines[].account` → `posting-account`, `lines[].taxCategory` → `tax-category`, `lines[].productGroup` → `product-posting-group` (the finance product group lookup); the reversals' `creditMemoNo` → `purchase-credit-memo` / `sales-credit-memo` (new lookups: the posted credit memos, number and party) |
| SCM63 | Same | Events | `purchase.credit-memo-posted` and `sales.credit-memo-posted` have optional `originalInvoiceNo` and `originalInvoiceDate`, and `invoiceNo` is not required; `purchase.credit-memo-reversed` and `sales.credit-memo-reversed` are listed |
| SCM64 | Same | Reasons and scopes | The two reversals carry `requiresReason` (PV40's list gains them, no reason member); the two posting commands do not. Scopes `purchase.post` / `sales.post` |
| SCM65 | — | Every new error code | English and Estonian texts; every code that suggests a command has a next step in both languages |

## 7. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| SCM70 | — | View `purchase.standalone-credit-memo` | Form on `purchase.post-standalone-credit-memo`, preview `journal-lines`, title *Purchase credit memo with lines* / *Ostu kreeditarve ridadega*; header fields `vendorId`, `vendorCreditMemoNo`, `currency`, `documentDate`, `postingDate`, `originalInvoiceNo`, `originalInvoiceDate`; a lines section with `lines`; totals net, tax, total from `purchase.credit-memo-posted`; `lines[].taxCategory` defaults from the event like the invoice form |
| SCM71 | — | View `sales.standalone-credit-memo` | Form on `sales.post-standalone-credit-memo`, preview `journal-lines`, title *Credit memo with lines* / *Kreeditarve ridadega*; header `customerId`, `originalInvoiceNo`, `originalInvoiceDate`, `currency`, `documentDate`, `postingDate`, `reason`; lines; totals from `sales.credit-memo-posted` |
| SCM72 | — | Lists and records | `purchase.credit-memo-list` and `sales.credit-memo-list` get `create` → the new view. The vendor record offers *New credit memo with lines* (`purchase.post-standalone-credit-memo`, `vendorId` = `$self`); the customer record likewise (`customerId` = `$self`). A credit memo record offers *Reverse* (`purchase.reverse-credit-memo` / `sales.reverse-credit-memo`, `creditMemoNo` = `$self`, `postingDate` = `$today`) only while it is standalone and not reversed |
| SCM73 | The web app on the real contracts | Read the commands | The fields of SCM61 with their types (reference, text, date, lines, money in `currency`) and required flags as the schema; labels in both languages |

## Invariants (property-tested)

Over random sequences of EUR and USD purchase and sales invoices, credit memos of invoices, standalone credit memos
(STANDARD, reverse charge, exempt; with and without an original invoice date), their reversals, payments,
applications of credit memos and payments, unapplications and reversals:

- the kernel's harness: every entry balances, simulate equals execute and writes nothing, a refused command changes
  nothing, every committed entry is audited, replay rebuilds identical state;
- **payables and receivables equal the open items**: per party and control account, the open base amounts of the
  items equal the ledger balance, and their open USD amounts the ledger's USD source amounts; a standalone credit
  memo's item is never open past zero;
- **the VAT return equals the tax documents**: each lines box of a period equals the sum of the matching posted tax
  lines read from the events (credit memos negative, their reversals positive), and `P-TAX` equals the movement of
  1310 and `S-TAX` minus the movement of 2410 by tax date in that period;
- for every reverse-charged tax line of a standalone credit memo the deductible and self-assessed amounts are equal;
- **post then reverse restores**: a standalone credit memo and its reversal leave every account, the party's balance
  and its open items as before, and their tax lines net to zero over the periods;
- PC and SC numbers have no gaps; a vendor's credit memo numbers are unique per vendor across both kinds of credit
  memo (trimmed, case-insensitive), also under concurrency on PostgreSQL; retrying a committed command with its id
  is a duplicate and changes nothing.

## Not in this change

- **Issuing a standalone sales credit memo** (PDF, e-mail, e-invoice): open question 8.
- Linking a standalone credit memo to an invoice that is in New Day (a partial credit memo of a posted invoice):
  open question 7.
- A per-document VAT difference to match the VAT printed on the vendor's credit note (as for invoices).
- The refund side of this case: #401 (`payment.record-vendor-refund` applying the credit item, SCM37).
- Importing the 28 credit notes in one go (an agent or a CSV import runs the command 28 times).

## Open questions (with the test author's choices)

1. **A new command per side, not an alternative form of `purchase.post-credit-memo`.** Extending the existing
   command would make `invoiceNo` optional next to `vendorId`, `lines` and `currency`, with an "either the invoice or
   the lines and the vendor" rule that JSON Schema can only state with `oneOf` (which the provider-safe MCP schemas
   leave out), so an agent would see one tool with two meanings and a person one form with half its fields
   irrelevant; it would also change a published, approved contract (`invoiceNo` required). Two new commands keep one
   meaning per contract, the same required fields as the invoice an agent already knows, and leave the approved
   credit memo tests untouched, as refunds open question 1 decided for payments. *Choice:
   `purchase.post-standalone-credit-memo` and `sales.post-standalone-credit-memo`.*
2. **The same event and document kind.** A standalone credit memo is a credit memo: same series, stream, list,
   record, explain, VAT return line kind and open item kind. So it reuses `purchase.credit-memo-posted` /
   `sales.credit-memo-posted` with `invoiceNo` null and the two new optional members, and the tax return, the lists
   and the read models see it without a second code path. The event's `invoiceNo` becomes nullable (`string?`): the
   compiler then lists every consumer that assumed an invoice (documents, e-invoicing, projects, contracts, payments,
   the credit memo read models), which the implementer must make handle null. Alternative: a new event
   `purchase.standalone-credit-memo-posted`, which every consumer (the VAT return first) would have to learn. *Choice:
   the same event.*
3. **The rate of the original invoice's date.** A credit note reverses VAT at the rate that was charged; New Day does
   not have the invoice, so the original invoice date, when given, decides the rate (Estonia went from 22 % to 24 % on
   1 Jul 2025; a credit note in 2026 for a June 2025 invoice must credit 22 %). Without it, the rate an invoice of the
   credit memo's dates would use. The tax date and the period are always the credit memo's own. Alternative: the
   person picks a category per rate (would need a 22 % category). *Choice: as described.*
4. **Compensation by reversal, under the same number.** Design rule 4 needs a compensating command; crediting a credit
   memo with an invoice would invent a vendor invoice. The reversal mirrors `bank-entry.reverse-posting` (same number,
   its own date, a tax document of its own kind in the return) and `payment.reverse` (refused while applied,
   `[RequiresReason]`). Only standalone credit memos are reversed; one of an invoice is corrected by posting the
   invoice again (`purchase.post-invoice` accepts the credited invoice's vendor number, P26). *Choice: as described;
   PV40's approved list gains the two reversals.*
5. **Box 6 or 7, and INF B, for vendor A's credit notes.** The issue says boxes 1, 6 and 5. Box 6 is for
   acquisitions from an EU party; Antares Cloud Inc is a US vendor (treatment non-eu, no EU VAT number), so tax-returns
   open question 5's rule puts its reverse-charge base in **box 7** (SCM51); an EU vendor's goes to box 6 (SCM52).
   INF B lists purchases of normal treatment from partners with an Estonian registry code only, so vendor A's
   credit notes are in no INF B row; a domestic vendor's standalone credit memo is listed under the vendor's credit
   memo number (SCM53). The KMD6 format has no field for the original invoice number; it stays on the document.
   *Choice: as specified; Villem to confirm box 7 for a US vendor.*
6. **The original invoice number is required on a sales credit memo, optional on a purchase one.** A credit memo the
   company issues must refer to the invoice it amends (EU VAT directive art. 219, so not a country rule); a vendor's
   credit note is recorded as received, with or without a reference. *Choice: as described.*
7. **An original invoice number that matches an invoice in New Day** is accepted and not linked (SCM15): a vendor's
   partial credit note of a posted invoice has no other way in yet. The person applies the credit item to the invoice
   with `settlement.apply-credit-memo`. *Proposal for later: a warning `purchase-credit-memo.invoice-in-new-day`
   suggesting `purchase.post-credit-memo` when the amounts are the invoice's in full.*
8. **A standalone sales credit memo is not issued in this change** (no PDF, no e-invoice, no seller-details check):
   the documents and e-invoicing modules contribute to `sales.post-credit-memo` and need the original invoice number
   as text on the PDF and in the e-invoice reference. *Proposal: a follow-up issue "issue standalone sales credit
   memos" (documents and e-invoicing contribute to the new command).*
9. **Error codes** keep the modules' prefixes: `purchase-credit-memo.*` and `credit-memo.*` (sales), the line checks
   under the credit memo's prefix (not `purchase-invoice.*` / `invoice.*`), and `open-item.applied` in payments
   (`payment.applied` stays for payments).
10. **Process.** Approved tests whose pinned lists grow: `PurchaseRegistrationTests` (commands), `SalesLabelTests`
    (commands), `PurchaseCommandScopeTests` (commands), `ProvenanceContractTests.PV40` (marked commands),
    `PurchaseContractTests` (commands). Approved tests amended by this spec (orchestrator, #194):
    `SalesReadRegistrationTests.The_slice_registers_its_records_queries_and_lookups` (the new `sales-credit-memo`
    lookup, SCM62); `UiPolishSalesTests.U16_a_credit_memo_record_has_a_posted_status_tag` and
    `UiPolishContractTests.U15_U16_the_invoice_links_its_credit_memo_and_the_credit_memo_has_a_status_tag_and_a_reason`
    (the credit memo's status options are posted and reversed: a reversed standalone credit memo shows status
    reversed with its `reversedOn`, SCM14/SCM20). Corrected in this spec: SCM6 (`taxDefault` is the group's default
    category plus the party treatment, as vat-from-item T21) and SCM62 (the product group picker is
    `product-posting-group`). Review follow-up (orchestrator, #194): `SalesCommandScopeTests` (the sales command list
    and scopes gain `sales.post-standalone-credit-memo` and `sales.reverse-credit-memo`, `sales.post`, SCM64). SCM45
    (M1): a standalone sales credit memo, posted or reversed, is never issued later either: `e-invoice.send` is refused
    `e-invoice.credit-memo-not-issued` and `documents.request-render` `document.credit-memo-not-issued` (both on
    `documentNo`), and the `sales-credit-memo` record offers *Send e-invoice* only while `invoice` has a value.
    The PR needs `villem-approved` (it is under `docs/specs/` anyway).
11. **Open follow-up: INF B rows of a reversal.** A reversed standalone purchase credit memo gives INF B rows that
    repeat the vendor's credit memo number with alternating signs (KR-77 −, then +, and − again if posted anew,
    SCM23), each under its own tax date. Not yet checked against the KMD6 rules for repeated invoice numbers; to be
    confirmed with the localization before the first such filing.

## Labels

| Member | en | et |
| --- | --- | --- |
| `purchase.post-standalone-credit-memo` | Post purchase credit memo with lines | Kinnita ostu kreeditarve ridadega |
| `sales.post-standalone-credit-memo` | Post credit memo with lines | Kinnita kreeditarve ridadega |
| `purchase.reverse-credit-memo` | Reverse purchase credit memo | Tühista ostu kreeditarve |
| `sales.reverse-credit-memo` | Reverse credit memo | Tühista kreeditarve |
| `originalInvoiceNo` | Original invoice no. | Algse arve nr |
| `originalInvoiceDate` | Original invoice date | Algse arve kuupäev |
| `creditMemoNo` | Credit memo no. | Kreeditarve nr |
| `purchase.credit-memo-reversed` | — | Ostu kreeditarve tühistatud |
| `sales.credit-memo-reversed` | — | Müügi kreeditarve tühistatud |
| view `purchase.standalone-credit-memo` | Purchase credit memo with lines | Ostu kreeditarve ridadega |
| view `sales.standalone-credit-memo` | Credit memo with lines | Kreeditarve ridadega |
| record action | New credit memo with lines; Reverse | Uus kreeditarve ridadega; Tühista |
| other members | as the invoice commands | as the invoice commands |
| `open-item.applied` | The credit memo is applied to other documents; unapply it first. | Kreeditarve on seotud teiste dokumentidega; tühista enne sidumine. |
