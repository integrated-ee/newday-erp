# Orders: purchase orders and receipts, sales orders and shipments, returns, goods received not invoiced

**Goal.** A reseller buys and sells stock through orders. A purchase order says what is coming from a vendor and at
what price. A receipt against it puts the goods in stock at the order's price, debiting inventory and crediting
**goods received not invoiced** (GRNI). The vendor's invoice, matched to the receipt lines, clears GRNI. The
difference between the invoice and the receipt cost goes to the stock still on hand, and the rest to a price
difference account. A sales order says what a customer has asked for. A shipment against it takes the goods out of
stock at cost into **shipped not invoiced** (SNI). The sales invoice made from the shipment moves that cost to cost
of goods sold (COGS). Deliveries can be partial on both sides. Returns go back against the receipt or shipment
they come from. Every posting command has a compensating command, and every command can be simulated. The design
doc's test holds as a property: **the GRNI balance equals the receipts not yet invoiced**.

**Status.** Draft for Villem's approval, 3 Dec 2026, under #139. On 3 Dec Villem asked for orders in the same round
as inventory and costing. The four **[Villem]** questions were decided by best practice per Villem and logged on #194.
The other questions were decided by the orchestrator on the author's recommendations. All of them are under
*Decisions*. The accountant confirms decisions 1 and 9 before the first stock pilot. Decisions the design doc does not
make are in `docs/adr/0033-orders.md`. This spec is aligned with the revised inventory and costing specs (ddf44ea).

**Issues.** #139 (orders), under epic #13. It builds on `docs/specs/inventory.md` (#140) and `docs/specs/costing.md`
(#141). The first increment (O1) needs only **inventory part A1**: items, receipts, issues, lots, serials and their
reversal, average cost only. Part A2 (transfers, counts, bin moves) is not needed by any order increment.
"What orders needs from inventory and costing" lists the changes those specs need, and what waits for costing
part B (FIFO and the worker).

**Design doc.** The relevant sections:
- *Costing*, the decisions table:
  - "Received, not invoiced": the receipt posts the purchase order's expected cost against a GRNI account, and the
    invoice replaces it with the actual cost. Shipments not yet invoiced use a matching shipped-not-invoiced account;
  - "Negative stock": the provisional receipt;
  - "Foreign-currency purchases": inventory cost uses the invoice's exchange rate;
  - "Landed costs": an optional estimate on the purchase order;
  - "Cost adjustment": grouped by dimension set and party.
- *Tests that must always pass*: "The goods-received-not-invoiced balance equals the receipts not yet invoiced".
- *Concurrency and consistency*: "two sales of the last unit can't both commit".
- *Documents* tab:
  - "Purchase order: `purchase.issue-order` commits; series";
  - "Order confirmation: order is released; order number";
  - "Decided (5 Nov): … purchase orders come with release 2".
- *Policies*: the `purchase.post-invoice` price-variance example, and "approvals are commands too".
- *Estonian compliance*: the sales tax point is "the earliest of delivery, service performed or payment received"
  (KMS §11(1)), and the invoice is due within 7 days of supply (KMS §37).

The design doc does not mention reservations, back orders as their own object, drop shipment or an order approval
state. This spec adds none of them (decision 6).

Notation as in `docs/specs/slice-1.md` and `inventory.md`: **Given** state or events · **When** command or read ·
**Then** events, journal lines (debit positive) or a typed error (`code`, field). Amounts are in EUR unless stated.
Quantities have up to 6 decimals, prices and unit costs 6, values 2. All rounding is `MidpointRounding.AwayFromZero`
at the accounting currency's decimals (`Money.Round`), as in `inventory.md`, so `round(x, 2)` below means that. Every
command scenario is also simulated: the
simulation returns exactly what execute writes, including number previews, and writes nothing (design rule 3).

## Increments

The whole of #139 is about three builds. Each one is shippable on its own.

| Increment | Content | Needs | Scenarios |
| --- | --- | --- | --- |
| **O1: procure to pay with stock** (a few days) | Order posting setup. Purchase orders (create, change, issue, cancel, close, reopen, version history). Receipts, partial, with no over-receipt. Receipt reversal. The purchase invoice matched to receipt lines, clearing GRNI. The price difference, average-cost rule. Credit memos of matched invoices and their reversals. GRNI read models. The GRNI property. | Inventory part A1 (average items, receipts, issues, lots, serials, reversal) | OR1–OR79, OR180–OR184, OR190–OR192, OR196–OR198, OR200–OR206 |
| **O2: order to cash** | Sales orders (create, change, release, cancel, close, reopen). Shipments, SNI. Invoicing from shipments, COGS. Shipment reversal. Credit memos of shipment invoices and their reversals. The per-line supply date. The availability read. The SNI property. | O1; inventory part A1 | OR100–OR139, OR185–OR187, OR193–OR195 |
| **O3: returns, and FIFO for orders** | Purchase return shipments, with the vendor's credit matched to them. Sales return receipts. The partial credit memo of a New Day invoice for returned goods (decision 8). The FIFO price difference and the partial `follows`. | O1, O2. Returns of average items need only part A1. The FIFO scenarios (OR155, OR170, OR171) and OR188 need costing part B | OR150–OR179, OR188 |

Deferred past O3:
- reservations;
- drop shipment;
- blanket orders;
- the landed cost estimate on the order (costing increment 2);
- an invoice that arrives before its goods (decision 11);
- over-receipt tolerance;
- prepayments on orders;
- the purchase order and order confirmation documents (the Documents module renders them from `purchase.order-issued`
  and `sales.order-released`);
- designed order layouts;
- credit limits on sales orders. There are no credit limits yet.

## Model

### Module and hooks

- A new module, **`NewDay.Modules.Orders`**, holds purchase orders, receipts, purchase return shipments, sales
  orders, shipments, sales return receipts, the order posting setup and their read models. It depends on the
  contracts of Finance, Purchasing, Sales and Inventory. Neither Purchasing nor Sales depends on it. A service
  company runs without it (ADR 0033 item 1). The commands are named by domain (`purchase.*`, `sales.*`), as the Crm
  module's quotes are (`sales.create-quote`).
- **Stock** is moved through Inventory's public, pure posting API, in the order command's own transaction
  (changes I1–I2). The order documents are **not** stock documents. Their movements carry the order document's number
  and kind, and `stock.reverse` refuses them (I3).
- **Invoices stay invoices.** Matching uses the existing `purchase.post-invoice` and `sales.post-invoice`, so VAT,
  e-invoices, open items, payments and the design doc's invoice-matching policy work unchanged. A line gains an
  optional reference to a receipt line or a shipment line:
  - **Purchasing** declares the exclusive provider slot **`purchase.receipt-match`**. Without a provider, a line with
    a receipt reference is refused (`purchase.receipt-matching-unavailable`). Orders provides it. For each matched
    line it returns the GRNI account and the value to clear, the price-difference account, the item's product group
    (for the tax category default) and any errors. Purchasing then posts the line in two parts: the GRNI clearing and
    the price difference (below).
  - **Sales** declares **`sales.shipment-match`** in the same way. Orders provides it, validates the line and returns
    errors only. Sales posts revenue as today.
  - Orders adds **contributors** to the invoice, credit memo and credit memo reversal commands of both sides (the
    pattern the e-invoicing module uses on `purchase.post-invoice`). They append the matching events to the receipt or
    shipment streams. They also append the COGS entry (sales) or the price-difference stock movement (purchases).

### Order posting setup

**`order.set-posting-setup`** (`SetOrderPostingSetup`) takes `productGroup` (must exist), `grniAccount`,
`shippedNotInvoicedAccount`, `cogsAccount` and `priceDifferenceAccount`. The record is
`order-posting-setup/{company}:{productGroup}`, versioned. The scope is `inventory.setup`.

- **GRNI** and **SNI** must exist, must not be blocked and must **not allow direct posting**
  (`order.account-allows-direct-posting`). Only order documents and the invoices matched to them post to them. This is
  what keeps "GRNI = receipts not invoiced" true, the same way the inventory account is protected. Once set, they
  cannot change (`order.account-locked`).
- **Protection through `account.uses`.** Orders is a provider of Finance's chained slot `FinanceSlots.AccountUses`
  (`account.uses`), as Inventory is (`inventory.md`, *Protected accounts*).
  - It returns `AccountUse(account, "grni", "orders")` and `AccountUse(account, "shipped-not-invoiced", "orders")` for
    every account any order posting setup has named. These come from an append-only row,
    `order-account-uses/{company}`, which `order.set-posting-setup` writes. An account named once stays protected.
  - Finance's checks then apply to them:
    - `account.update` may not turn direct posting back on;
    - customer and vendor posting groups, the general posting setup and tax categories may not name them;
    - `inventory.set-posting-setup` may not name them (Inventory's own `account.in-use` check).

    Finance refuses every use from the slot with the generic **`account.in-use`** (args `use`, `owner`), as the
    inventory spec settles it (`inventory.md`, *Protected accounts*); see F1.
  - Orders checks the slot itself. GRNI or SNI may not have any other use, the inventory account included
    (`account.in-use`, on the field, args `use`, `owner`).
- **A legacy balance is a warning, not a refusal.** As with the inventory account, no handler reads a balance. Lines
  on GRNI or SNI not posted by an order document or a matched invoice are a legacy balance, made by journals while
  the account still allowed direct posting. The setup record shows them as the warning `order.unreferenced-balance`
  (args `account`, `balance`), from the explain read of the account by source document. The opening receipt (below)
  converts them.
- **COGS** and **price difference** must exist, must not be blocked and must allow direct posting. They can change.
  They are not protected and may also be named elsewhere. In the Estonian pack they are the inventory adjustment
  account 4000.
- GRNI ≠ SNI (`order.accounts-same`).
- A posting that needs the setup for an item's group, and finds no row, is refused `order.setup-missing` (args
  `productGroup`, suggestion `order.set-posting-setup`).
- `Localization.EE` adds the `GOODS` row in a new pack version (decision 9). New accounts: 2110 *Saabunud
  arveteta kaubad* (liability, no direct posting) and 1510 *Lähetatud arveteta kaubad* (asset, no direct posting).
  The same version adds the series `PO-` (purchase orders) and `GR-` (purchase receipts). Receipts do not use `PR-`,
  which is the received-payments series.
  COGS and price difference go to 4000 *Kaubad, materjal ja teenused*.

### Purchase orders

- **`purchase.create-order`** (`CreatePurchaseOrder`). It draws a number from series **`PO`** (not gapless) and
  writes `purchase-order/{company}:{no}` version 1, status `draft`. Fields:
  - `vendorId` (exists, not blocked);
  - `orderDate`;
  - `currency` (optional; the base currency when left out);
  - `locationCode` (the default for lines);
  - `expectedDate` (optional);
  - `vendorReference` (optional, at most 50);
  - `lines`, at least 1 and at most 500. Each line has `itemNo` (exists, not blocked, product group set up in
    inventory), `quantity` (> 0, 6 decimals, whole for serial items), `unitPrice` (optional, ≥ 0, 6 decimals, in the
    order currency, net of VAT), `locationCode` (optional; the header's), `description` (optional; the item's, at
    most 100), `expectedDate` (optional) and `dimensions` (optional).
- **Line numbers** are given by the order (1, 2, …) and never reused.
- **The unit price default** is the "last known cost" of the design doc's provisional receipt: the line location's
  current unit cost (`stock.position`, value ÷ quantity) converted to the order currency at the order date's rate.
  With no stock, the price is required: `purchase.unit-price-required` (`lines[i].unitPrice`, args `item`,
  `location`). A defaulter applies it, so the posted command and its simulation show the price.
- **Amounts.** Line amount = round(quantity × unitPrice, 2) in the order currency. Net total = the sum. The order
  holds no VAT. The invoice computes it.
- **`purchase.change-order`** (`ChangePurchaseOrder`) takes `orderNo`, `expectedVersion` (optional; when given and
  stale, the change is refused `purchase.order-version-conflict`), the header fields and `lines`, the **whole new line
  list**:
  - a line with an existing `lineNo` replaces that line;
  - a line without `lineNo` is new and gets the next number;
  - an existing line left out is removed.

  On a line with receipts:
  - `itemNo` and `locationCode` are locked (`purchase.order-line-locked`);
  - `quantity` must stay ≥ received − returned (`purchase.order-quantity-below-received`, args `received`);
  - removing the line is refused (`purchase.order-line-has-receipts`).

  On an order with receipts, `vendorId` and `currency` are locked (`purchase.order-vendor-locked`,
  `purchase.order-currency-locked`). A price change applies to later receipts only. Every change makes a new
  version. If the order was issued, it shows `changedSinceIssue` until it is issued again.
- **`purchase.issue-order`** (`IssuePurchaseOrder`) takes `orderNo` and sets status `issued`, recording the issued
  version. The design doc's purchase order document is rendered from this event (Documents, later). Issuing an
  unchanged issued order is refused `purchase.order-already-issued`. Approval is by policy on this command (open
  question 10).
- **`purchase.cancel-order`** (`CancelPurchaseOrder`, `[RequiresReason]`) is allowed only when nothing was ever
  received, even if every receipt was reversed since (`purchase.order-has-receipts`, suggestion
  `purchase.close-order`). Status becomes `cancelled`, which is
  final.
- **`purchase.close-order`** (`ClosePurchaseOrder`, `[RequiresReason]`) sets status `closed`. Only an issued order
  is closed: a draft is refused `purchase.order-not-issued` (`orderNo`), suggesting `purchase.cancel-order` (review M2). What is outstanding
  is no longer expected and shows as `closedQuantity`. Receipts are refused (`purchase.order-closed`, suggestion
  `purchase.reopen-order`). Invoicing, returns and reversals of its receipts continue.
- **`purchase.reopen-order`** (`ReopenPurchaseOrder`) takes a closed order back to `issued`. It is the compensating
  command of close. An order that is not closed is refused `purchase.order-not-closed` (`orderNo`).
- A cancelled or closed order cannot be changed (`purchase.order-cancelled`, `purchase.order-closed`).
- **Derived per line:**
  - received, returned, invoiced;
  - outstanding = ordered − received, 0 when closed (a return does not reopen it, #139 O3);
  - receipt status `none` | `partial` | `full`.

  "What is left to receive" is outstanding.

### Purchase receipts

**`purchase.post-receipt`** (`PostPurchaseReceipt`) takes `orderNo`, `postingDate`, `vendorDeliveryNote` (optional,
at most 50), `opening` (default false) and `lines`. Each line has `orderLineNo`, `quantity`, `bin`, `lot`, `lotExpiry` and `serials`. It draws
a number from **`GR`** and writes `purchase-receipt/{company}:{no}`.

- **The order** must exist (`purchase.order-not-found`) and be `issued` (`purchase.order-not-issued`, suggestion
  `purchase.issue-order`; `purchase.order-closed`; `purchase.order-cancelled`). The line must exist
  (`purchase.order-line-not-found`, `lines[i].orderLineNo`).
- **No over-receipt.** The quantity must be ≤ outstanding. Lines of one receipt add up.
  - Refusal: `purchase.over-receipt`, field `lines[i].quantity`, args `ordered`, `received`, `requested`,
    `outstanding`.
  - Suggestion: `purchase.change-order` (raise the ordered quantity first, decision 3).
- **Stock.** Each line is an inbound movement of kind **`purchase-receipt`** at the order line's location, with the
  inventory line rules for bins, lots, serials, blocked items and locations, backdating and periods (`inventory.md`,
  same codes).
- **Value (the expected cost, provisional).**
  - Source value = round(quantity × unitPrice, 2) in the order currency.
  - Value = round(source value × rate, 2), with the order currency's rate on the posting date (1 for the base
    currency). With no rate, `currency.no-rate`.
  - Valuation `stated`, party the vendor. A `stated` line is never adjusted. Its reversal's costing difference goes
    to the inventory adjustment account, by inventory's reversal rule, so the line's cost-adjustment offset is that
    account.
  - The receipt records unit price, currency, rate, source value and value per line.
- **Entry** (document no. = the receipt number, dated the posting date):
  - one inventory line per receipt line, at its value, with the stock reference and no dimensions;
  - GRNI lines credited per (account, dimension set), with the **vendor as party** and the order line's dimensions.
    In a foreign currency they also carry the source amount and rate.
  - Texts: `{no} {item description}` and `{no} {account name}`.
- **Events:**
  - `purchase.receipt-posted` in the receipt stream (order, vendor, date, delivery note, lines);
  - `purchase.order-received` in the order stream (receipt no., quantities per order line);
  - Inventory's `stock.movement-posted` per stock stream. Through the posting API (I1), the same rows an inventory
    posting writes are written too: the immutable movement row `stock-movement/{company}:{item}:{location}:{version}`,
    and on a first movement `item-moved/{company}:{item}` and the `stock.directory/{company}` entry.
- **The opening receipt** (`opening: true`, for migration) brings in a receipt that was not invoiced at cutover, as
  an issued order with a receipt dated the cutover. It mirrors inventory's opening receipt:
  - the inventory line (with a stock reference) is offset by the inventory account **without** a stock reference;
  - the GRNI line (receipt-referenced, with the vendor as party) is offset by GRNI **without** a receipt reference.

  So the entry turns both legacy balances, stock and GRNI, into referenced ones. The units must not also be in the
  inventory opening receipt. A receipt line has no offset account field, so the command schema leaves no way to name
  one; the message `purchase.opening-offset` is kept for the contract check of OR205. The receipt then behaves like any
  other: it can be invoiced, returned or reversed. Its reversal reverses its own lines.
- **GRNI per receipt line.** The receipt stream holds per line the uninvoiced **(quantity, value)**, starting at
  (quantity, value). Invoicing q of it clears **round(V × q / Q, 2)**, and the take that clears the last quantity
  clears exactly V. This is the inventory partial-take rule, so a receipt line's GRNI never strands a cent.

### Purchase invoices matched to receipts

A `purchase.post-invoice` line gains two optional members, `receiptNo` and `receiptLineNo`. On such a **matched
line**:

- `account` must be left out (`purchase.receipt-line-account`). The posting accounts come from the setup through
  the slot. **`PurchaseLine.Account` becomes optional** in the contract: it is required on unmatched lines, with
  `purchase-invoice.account-required`.
- `productGroup` defaults to the item's group, so the tax category defaults as on any line (vat-from-item).
  `description` stays required. The read model `purchase.received-not-invoiced` prefills it, together with the
  quantity and the order's price.
- **Checks** (Orders, through the slot; each on `lines[i].<field>`):
  - the receipt and line exist (`purchase.receipt-not-found`, `purchase.receipt-line-not-found`);
  - it is not reversed (`purchase.receipt-reversed`);
  - it is the invoice's vendor (`purchase.receipt-vendor-mismatch`, args `vendor`);
  - it is in the invoice's currency (`purchase.receipt-currency-mismatch`, args `currency`);
  - the quantity is ≤ the uninvoiced quantity (`purchase.receipt-over-invoiced`, args `notInvoiced`,
    `requested`). Lines of one invoice add up.
  - The unit price is free. The difference is the point of matching.
- **Posting** (Purchasing, in the invoice's entry). The line's accounting amount A is net, at the invoice's rate.
  It posts as:
  - **GRNI debit C** = the receipt line's take for the quantity (above), vendor as party, the receipt line's
    dimensions;
  - **price-difference account debit A − C** (a credit when negative), vendor as party, the line's dimensions. Zero
    is left out.

  Tax, payables and the rest are unchanged. `PostedPurchaseLine` gains `receipt` (no, line, quantity, cleared C,
  difference A − C).
- **The price difference reaches stock** (Orders contributor). When D = A − C ≠ 0, the share for stock still on hand
  moves from the price-difference account to inventory. The move is a **`price-difference`** stock movement on the
  receipt line's item and location (I5): quantity 0, valuation `revalue` (naming the receipt's movement line),
  vendor as party.
  - **Share (average items, inventory part A1).** With Q = the quantity on hand at that item and location, q = the
    matched quantity and V = the provisional value, the share is round(D × min(Q, q) / q, 2), never below −V. When
    Q = 0, or the share is 0, there is no movement.
  - The share is the part of the price difference that belongs to units still on hand. Under average cost the
    received units are mixed in the pool, so "the q matched units, or as many as are left" is the rule. The rest stays
    on the price-difference account, which is the cost of what was already used or sold (decision 2).
  - **Date.** The movement is dated **D′ = the later of the invoice's posting date and the stock stream's last
    movement date**, so it is never backdated (inventory has no backdating in increment 1, Villem). Its entry, Dr
    inventory share and Cr price difference, carries the invoice's number, dated D′. When D′ is the invoice's date and
    the result nets to zero on the price-difference account, that line is left out. GRNI is never touched by this
    move, so GRNI is right on every date.
  - **FIFO items** need costing part B. The provisional share is the same, and the worker gives the actual share
    from the receipt line's own layer (C2). Until part B, `purchase.receipt-match` refused a FIFO item's line with
    `order.fifo-not-available`. **Lifted by costing part B (#141, `costing.md` C2):** FIFO items may be received,
    shipped and invoiced from receipts; the refusal is no longer raised.
- **Events** (contributor): `purchase.receipt-invoiced` in each matched receipt stream (invoice no., per line
  quantity, cleared C, amount A, difference D, share).
- **Exchange rates.** The receipt values at the receipt date's rate. The invoice's rate decides A, so the exchange
  difference between receipt and invoice is part of D and goes to stock, as the design doc decides ("inventory cost
  uses the invoice's exchange rate"). Later payment differences are realised exchange gains or losses, as today.
- Unmatched lines on the same invoice post as today. For example, freight to an expense account; landed costs come
  later.

### Purchase credit memos, their reversal, and receipt reversal

- **`purchase.post-credit-memo`** of an invoice with matched lines. Purchasing reverses the invoice's lines as
  today, so GRNI is credited C again and the price difference is reversed. The Orders contributor then:
  - appends `purchase.receipt-invoice-credited` to each receipt stream, so the line's uninvoiced (quantity, value)
    gets back (q, C′) exactly, where C′ is the take the receipt recorded for the invoice (a credit memo reversal may
    have recorded it at another C than the invoice line holds; the difference C′ − C is corrected between GRNI and the
    price-difference account, so GRNI equals receipts not invoiced at every step; review B3);
  - moves the price difference back out of stock as a `price-difference` movement: by the formula on the units on
    hand, but with the opposite sign of the share the invoice moved in and at most its magnitude, so a credit memo
    never moves more out of stock than its invoice moved in (an invoice whose share was 0 moves nothing back; review
    M1), and never more than V on hand. It is dated the later of the credit memo's date and the stream's last date.
    Any part of the difference that does not leave stock stays on the price-difference account.
- **`purchase.reverse-credit-memo`** of such a credit memo matches the lines again. The contributor refuses it with
  `purchase.receipt-over-invoiced` when another invoice has since invoiced the quantity, and with
  `purchase.receipt-reversed` when the receipt was reversed. Purchasing refuses it (#194, O2 review M1, M2) with
  `purchase-invoice.duplicate-vendor-invoice` (`creditMemoNo`, args `vendorNo`, `no` the holder) when another live
  invoice of the vendor now has the credited invoice's vendor invoice number, and with
  `credit-memo.marked-internal-correction` (`creditMemoNo`, arg `no`, suggesting
  `purchase.unmark-internal-correction`) while the credit memo is marked an internal correction. A reversed credit
  memo cannot be marked: `purchase.mark-internal-correction` refuses it `internal-correction.memo-reversed`
  (`creditMemoNo`, arg `no`). Otherwise it posts the same events and price-difference
  rule as the invoice, on the reversal's date. Payments undoes in the same commit the settlement that posting the
  credit memo made with its invoice (`payments.settlement-unapplied` on the reversal date), so the invoice is open
  again; any other settlement of the credit memo still refuses `open-item.applied`, suggesting `settlement.unapply`
  (review B2).
- **`purchase.reverse-receipt`** (`ReversePurchaseReceipt`, `[RequiresReason]`) takes `receiptNo` and `postingDate`.
  It is the compensating command of `purchase.post-receipt` and works on the whole receipt.
  - **Refusals:**
    - any line invoiced and not credited: `purchase.receipt-invoiced` (args `invoices`, suggestion
      `purchase.post-credit-memo`);
    - any line returned: `purchase.receipt-returned`;
    - already reversed: `purchase.receipt-already-reversed`;
    - dated before the receipt: `purchase.reverse-before-receipt`;
    - the inventory refusals (`stock.insufficient`, `stock.serial-not-in-stock`, `stock.backdated`, periods).
  - **What it posts.** Each line is the opposite movement (inventory's receipt reversal rule: valuation `fixed`,
    capped at V). GRNI is debited at the line's **full receipt value**, so the receipt's GRNI goes to exactly zero.
    Any capped difference goes to the **inventory adjustment account**, as the revised inventory spec does for
    receipt reversals. The entry keeps the receipt's number and is dated the reversal's date.
  - **Events:** `purchase.receipt-reversed` in the receipt stream, and `purchase.order-receipt-reversed` in the
    order stream, which gives the quantity back to outstanding.

### Sales orders (O2)

- **`sales.create-order`** (`CreateSalesOrder`). It draws a number from **`SO`** and writes
  `sales-order/{company}:{no}`, status `draft`. Fields:
  - `customerId` (exists, not blocked);
  - `orderDate`;
  - `currency` (optional);
  - `locationCode`;
  - `requestedDate` (optional);
  - `customerReference` (optional, at most 50);
  - `lines`, 1–500. Each line has `itemNo`, `quantity`, `unitPrice` (required, ≥ 0, net), `locationCode`
    (optional), `description` (optional; the item's), `taxCategory` (optional) and `dimensions` (optional).

  The line's product group is the item's, so revenue comes from Finance's general posting setup, as on any sales
  invoice.
- **`sales.change-order`**, **`sales.cancel-order`**, **`sales.close-order`** and **`sales.reopen-order`** work as
  on the purchase side, with shipments in place of receipts (#194, O2 decisions 1–3):
  - `sales.order-customer-locked` (`customerId`) and `sales.order-currency-locked` (`currency`) once anything was
    shipped;
  - `sales.order-not-released` for closing a draft, suggesting `sales.cancel-order`, and `sales.order-not-closed`
    for reopening an order that is not closed;
  - `sales.order-not-found`, `sales.order-line-not-found` and `sales.order-too-many-lines`;
  - `sales.order-line-locked`;
  - `sales.order-quantity-below-shipped`;
  - `sales.order-line-has-shipments`;
  - `sales.order-has-shipments`;
  - `sales.order-closed`;
  - `sales.order-cancelled`;
  - `sales.order-version-conflict`.
- **`sales.release-order`** (`ReleaseSalesOrder`) sets status `released`. The design doc's order confirmation is
  rendered from this event. Releasing an unchanged released order is refused (`sales.order-already-released`). A
  change after release shows `changedSinceRelease`.
- **Derived per line:** shipped, returned, invoiced, and **outstanding** = ordered − shipped, 0 when closed (a
  return does not reopen it, #139 O3). Outstanding after a partial shipment is the back order. There is no separate back-order document. The
  order's invoice status is `none`, `partial` or `invoiced`, measured against ordered − closed (#194, O2 decision 5).

### Shipments (O2)

**`sales.post-shipment`** (`PostSalesShipment`) takes `orderNo`, `postingDate` and `lines`. Each line has
`orderLineNo`, `quantity`, `bin`, `lot` and `serials`. It draws a number from **`SH`** and writes
`sales-shipment/{company}:{no}`.

- **The order** must be `released` (`sales.order-not-released`, suggestion `sales.release-order`; closed; cancelled).
  Quantity ≤ outstanding (`sales.over-shipment`, args `ordered`, `shipped`, `requested`, `outstanding`, suggestion
  `sales.change-order`; #194, O2 decision 4). An unknown order line is `sales.order-line-not-found`. Stock rules are inventory's: `stock.insufficient` and the serial and lot codes.
- **Stock.** An outbound movement of kind **`shipment`**, valuation `outbound` (the provisional average take), with
  the customer as party, the order line's dimensions and the **COGS account as the cost-adjustment offset** (I4).
- **Entry:** SNI debit per (account, dimension set), with the customer as party; inventory credit per line with the
  stock reference.
- **Events:** `sales.shipment-posted` in the shipment stream, `sales.order-shipped` in the order stream, and the stock
  movements.
- **SNI per shipment line:** uninvoiced (quantity, value), taken by the same partial-take rule as GRNI.
- **SNI is kept at the shipment's provisional value.** Cost adjustments of a shipment (costing part B) post to COGS,
  never to SNI. So SNI always equals the shipped-not-invoiced provisional value, and COGS ends at the actual cost
  (decision 4). Under average cost (part A1) adjustments are zero anyway.
- **`sales.reverse-shipment`** (`ReverseSalesShipment`, `[RequiresReason]`), whole shipment. The refusals are:
  - any line invoiced and not credited: `sales.shipment-invoiced`, suggestion `sales.post-credit-memo`;
  - any line returned: `sales.shipment-returned`;
  - already reversed: `sales.shipment-already-reversed`;
  - dated before the shipment: `sales.reverse-before-shipment`.

  Each line comes back inbound at its own value (valuation `follows` the shipment line), SNI is credited the full
  line value, and the entry keeps the shipment's number. The shipped quantity returns to outstanding.

### Invoicing from shipments (O2)

A `sales.post-invoice` line gains `shipmentNo`, `shipmentLineNo` and `supplyDate`, all optional.

- **Checks** (Orders, through `sales.shipment-match`):
  - the shipment exists (`sales.shipment-not-found`) and is not reversed (`sales.shipment-reversed`, on
    `lines[i].shipmentNo`);
  - it is the invoice's customer and currency (`sales.shipment-currency-mismatch` on `lines[i].shipmentNo`);
  - the shipment line exists (`sales.shipment-line-not-found`);
  - the quantity is ≤ the uninvoiced quantity (`sales.shipment-over-invoiced`);
  - `productGroup` is the item's (`sales.shipment-product-group-mismatch`, so revenue and COGS agree).

  The error codes mirror the purchase side. Description and price are free. `sales.shipped-not-invoiced` prefills
  them from the order.
- **Supply date per line.** The `supplyDate` of a matched line defaults to its shipment's posting date. The tax
  engine uses a line's own supply date ahead of the invoice's, so each line's VAT date follows its delivery (KMS
  §11(1) in the Estonian pack; the core only carries the date, decision 1). This is a Sales change (S1).
- **The COGS entry** (Orders contributor; invoice number, invoice posting date). For each matched line, COGS is
  debited with the line's SNI take, with the customer as party and the invoice line's dimensions, and SNI is credited
  with the shipment line's dimensions, as GRNI carries the receipt's (#194, O2 decision 6). The
  contributor appends `sales.shipment-invoiced` to the shipment stream.
- **`sales.post-credit-memo`** of such an invoice gives the shipment lines back their uninvoiced (quantity, value)
  and posts SNI debit and COGS credit at the same values (`sales.shipment-invoice-credited`).
  **`sales.reverse-credit-memo`** matches them again, or is refused `sales.shipment-over-invoiced`. Sales also
  refuses it (#194, O2 review M1, M2) with `sales.issued-no-duplicate` (`creditMemoNo`, args `issuedNo`, `no` the
  holder) when another live document now holds the credited invoice's issued number, and with
  `credit-memo.marked-internal-correction` (`creditMemoNo`, arg `no`, suggesting `sales.unmark-internal-correction`)
  while the credit memo is marked an internal correction. A reversed credit memo cannot be marked:
  `sales.mark-internal-correction` refuses it `internal-correction.memo-reversed` (`creditMemoNo`, arg `no`). Payments
  undoes the settlement the credit memo made with its invoice on posting, as on the purchase side; an invoice whose
  credit memo was reversed can be credited again.
- **`sales.post-standalone-credit-memo`** refuses a line with `shipmentNo` or `shipmentLineNo`
  (`sales.shipment-matching-unavailable`) until returns (O3), as purchase SCM61 (#194, O2 decision 8).

### Availability (O2, read only)

`item.availability` gives one row per item and location:
- on hand;
- on sales orders (outstanding on released and draft orders);
- on purchase orders (outstanding on issued orders);
- available = on hand − on sales orders;
- projected = available + on purchase orders.

It **reserves nothing**. A shipment can take stock another order expects (OR131). Reservations are deferred (open
question 6).

### Returns (O3)

- **`purchase.post-return-shipment`** (`PostPurchaseReturnShipment`) takes `vendorId`, `postingDate` and `lines`.
  Each line has `receiptNo`, `receiptLineNo`, `quantity`, `bin`, `lot` and `serials`. It draws a number from
  **`PRT`**. The rules:
  - the quantity is ≤ received − returned on that receipt line (`purchase.over-return`, args `received`, `returned`,
    `requested`);
  - a serial must be one this receipt line received (`purchase.return-serial-not-received`);
  - the stock rules apply.

  The movement is outbound of kind `purchase-return`, valuation `fixed` to the receipt line (capped at V).

  **GRNI.** The uninvoiced part u = min(q, uninvoiced quantity) goes first.
  - It debits GRNI by the receipt line's GRNI take for u, which reduces the receipts not invoiced.
  - The rest, q − u, was invoiced. It debits GRNI by its invoiced cost: the take of (receipt value + price
    differences) of the invoiced quantity. It is recorded on the return line as **returned, not credited**, until the
    vendor's credit memo matches it.
  - Inventory is credited the stock value. Any difference goes to the inventory adjustment account.

  A vendor who invoices goods that were already returned (O3 review m9): the invoice matches the receipt line as
  usual, for at most what is received and not invoiced, which a return's uninvoiced part already reduced; goods
  returned before they were invoiced cannot be invoiced against the receipt. If the vendor bills them anyway, the
  invoice is posted without the receipt match (an account line) and the vendor's credit memo for the return credits it.

  `purchase.post-standalone-credit-memo` lines gain `returnShipmentNo` and `returnLineNo`. They match through the
  same slot: GRNI is credited the return line's not-credited value, and the difference goes to price difference
  (`purchase.return-over-credited`). **`purchase.reverse-return-shipment`** is refused when any line is credited
  (`purchase.return-credited`).
- **`sales.post-return-receipt`** (`PostSalesReturnReceipt`) takes `customerId`, `postingDate` and `lines`. Each
  line has `shipmentNo`, `shipmentLineNo`, `quantity`, `bin`, `lot` and `serials`. It draws a number from **`SRT`**.
  The rules:
  - the quantity is ≤ shipped − returned (`sales.over-return`);
  - a serial must be one this shipment line shipped (`sales.return-serial-not-shipped`).

  The movement is inbound of kind `sales-return`, valuation `follows` the shipment line for that quantity (partial
  `follows`, I7/C3). The uninvoiced part goes first and is credited to SNI, reducing the shipped-not-invoiced value.
  The invoiced part is credited to COGS, with the customer as party. **`sales.reverse-return-receipt`** is the
  compensating command.
- **The partial credit memo of a New Day invoice** (decision 8, O3). `sales.post-credit-memo` gains optional `lines`.
  Each line has `invoiceLineNo`, `quantity` (≤ the invoiced quantity not yet credited on that line,
  `sales-credit-memo.over-credited`) and an optional `returnReceiptNo` / `returnLineNo`, which picks the return line it
  credits (at most that line's returned, invoiced quantity not yet credited, `sales.return-not-of-invoice`).
  - Without `lines` it credits the whole invoice, as today, which keeps the contract; after partial credits, what is
    left of each line.
  - With them it credits the named quantities at the invoice line's price, tax rate and exchange rate. It refers to
    the invoice (KMS §37), and the invoice is credited once per quantity. The credit that takes a line's last unit
    takes the rest of the line's amount and tax in the accounting currency, so nothing is left to the cent.
  - Its reversal (`sales.reverse-credit-memo`) works as today: it undoes exactly what the memo did (below).
  - **Amended by the O3 review (M1/M2, #194).** On a shipment-matched invoice line, a credit that names no return first
    credits the line's returned, invoiced quantity not yet credited, in return-number order. Neither a named nor an
    attributed return credit moves SNI or COGS (the return already credited COGS). What is left then depends on the
    memo:
    - a **partial memo** (`lines` given): a price allowance. Revenue and tax go down and the quantity counts as credited
      on the invoice line, but SNI and COGS do not move and the goods stay invoiced, so the customer cannot be billed
      for them again;
    - a **full memo** (no `lines`): a cancellation. The units neither returned nor credited go back to shipped not
      invoiced, at what the invoice holds of the shipment line less the returned, invoiced units, and can be invoiced
      again. Quantities an earlier partial memo already credited as an allowance are not given back to SNI by a later
      full memo: they stay invoiced (reading 1).
    `sales.credit-returned-goods` is not needed: a full credit after a full return posts and credits the return lines.

  This amends `standalone-credit-memos.md` (S4). The purchase side keeps matching vendor credits to return lines
  (above).
- A return **does not reopen** the order's outstanding quantity. The order shows `returned`. A replacement delivery
  is a new order line: change the order (decision 7).

### Streams, numbering, concurrency

- **Streams:**
  - `purchase-order/…`, `purchase-receipt/…`, `purchase-return/…`;
  - `sales-order/…`, `sales-shipment/…`, `sales-return/…` (key `{company}:{no}`);
  - `order-posting-setup/…`.
- **Series:** `PO`, `GR`, `PRT`, `SO`, `SH` and `SRT`, one per company, not gapless-critical, drawn at commit like
  every series. Reversals keep the document's number and draw none. Price-difference and COGS entries carry the
  invoice's or credit memo's number.
- **What each command reads and writes:**
  - A receipt or shipment reads with a version read, and writes, its order stream (quantities), the stock streams
    (inventory's stock lock) and its own new stream.
  - A matched invoice reads and writes the receipt or shipment streams it matches, and for a price difference the
    stock stream.
  - So two receipts of the last outstanding quantity, two invoices of the same receipt line, and two shipments of the
    last unit each reach the phase-2 read-set check, and the loser reruns into a typed refusal, never a kernel
    conflict (OR180–OR187).
- **The costing worker** (part B) never writes an order, receipt, shipment or return stream. It reads only the stock
  movement rows.

### Read models

All lists are paged with list indexes (`docs/specs/paged-read-models.md`) and read O(page) states.

- **`purchase.order-list`**: newest first, filters `status`, `vendorId` (a declared filter with the `vendor` picker,
  operations-web.md), `itemNo` (orders with a line of it) and the order date range `orderDateFrom` / `orderDateTo`
  (`[RangeFilter]`; until operations-web.md the hidden `from` and `to`). Rows: no., vendor, date, currency, net total, status, receipt status and invoice status
  (`none` | `partial` | `full`), `changedSinceIssue`.
- **`purchase.order`** record: header, lines with ordered, received, returned, invoiced, outstanding and
  `closedQuantity`, the receipts, and the **versions**, each with its fields, command and actor.
- **`purchase.open-order-lines`**: what is left to receive. One row per order line with outstanding > 0 on issued
  orders, sorted by expected date. Filters `vendorId`, `itemNo`, `locationCode`, `expectedTo`.
- **`purchase.received-not-invoiced`**: one row per receipt line with uninvoiced quantity > 0 (and in O3, per return
  line not credited, signed negative). Each row has the vendor, receipt, order, item, quantity, value, the order's
  unit price and currency. Filters `vendorId`, `receiptNo`, `orderNo`. **Its total, per vendor and overall, equals
  minus the GRNI balance** (OR192). The invoice-matching agent and the "match to receipts" form read it.
- **`purchase.receipt-list`** and the **`purchase.receipt`** record (lines, invoices against each line, `reversedOn`).
- **`sales.order-list`** (filters `customerId`, `status`, `itemNo` and the order date range `orderDateFrom` /
  `orderDateTo`, which replaces the hidden `from` and `to`; operations-web.md), **`sales.order`** (with versions), **`sales.open-order-lines`** (what is left to ship: the
  back orders of released orders only; #194, O2 decision 7), **`sales.shipped-not-invoiced`** (total = the SNI balance), **`sales.shipment-list`**,
  **`sales.shipment`**, and the return lists.
- **`item.availability`** (above).
- **Explain:**
  - A GRNI line names the receipt, the order and the vendor, or the matched invoice with C and D.
  - A price-difference stock line names the invoice, the receipt line, Q, q and the share.
  - A COGS line names the invoice and the shipment line.
- **`stock.ledger`** rows of order documents show their kind and document number, which links to the receipt,
  shipment or return.

### Contracts and web

- Contract names, MCP tools (`purchase_create_order`, …), en and et labels on every command, field and error, and
  next steps on every suggestion.
- Pickers:
  - `orderNo` → `purchase-order` or `sales-order` (open orders);
  - `orderLineNo` → order lines filtered by the order;
  - `receiptNo` and `receiptLineNo` → `purchase.received-not-invoiced` filtered by the vendor;
  - `shipmentNo` and `shipmentLineNo` → `sales.shipped-not-invoiced` filtered by the customer.
- The order record offers *Issue* or *Release*, *Receive* or *Ship* (the form is prefilled with the outstanding
  lines), *Close*, *Cancel* and *Reopen*. The receipt record offers *Invoice* (a purchase invoice prefilled from its
  uninvoiced lines) and *Reverse*. The shipment record offers *Invoice* and *Reverse*.
- Forms are generated in this epic. Designed layouts for the purchase order and the sales order come with the
  design doc's "about eight core documents".

## Givens

Company "Demo OÜ", EUR, with the Estonian pack and `inventory.md`'s givens:
- inventory setup `GOODS` → inventory 1500, adjustment 4000;
- items **W** `WIDGET`, **S** `SCANNER` (serial) and **P** `PAINT` (lot), all average, and **F** `FILTER`
  (FIFO, part B scenarios only), all `GOODS`;
- locations **MAIN** (bins A-01, A-02) and **SHOP** (no bins);
- October closed, November and December open.

Order posting setup `GOODS`:
- GRNI **2110** *Saabunud arveteta kaubad* (no direct posting);
- SNI **1510** *Lähetatud arveteta kaubad* (no direct posting);
- COGS **4010**;
- price difference **4020**.

The scenarios use four distinct accounts so that each line can be seen. The pack's defaults are in decision 9.

Parties:
- Vendor **V1** "Tarnija OÜ": domestic, payables 2100, purchases taxed `STANDARD` 24% deductible to 1310.
- Vendor **V2** "Supplier Inc": invoices in USD, tax category `STANDARD`.
- Customer **C1** "Klient AS" and **C2** "Ostja OÜ": domestic, receivables 1200. `GOODS` sales account 3000, output
  VAT 24% to 2410.
- USD rates: 0.900000 EUR per USD on 10 Nov, 0.920000 on 20 Nov.

Dimension DEPT has the values SALES and OPS.

**G-PO.** `purchase.create-order` 1 Nov: V1, MAIN, line 1 W 10 × 12.50 and line 2 W 4 × 10.00 at SHOP. Then
`purchase.issue-order`. This gives PO-1, issued, version 2.

## 1. Order posting setup (O1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR1 | Givens without an order setup | `order.set-posting-setup` GOODS 2110 / 1510 / 4010 / 4020 | Record `order-posting-setup/{company}:GOODS` version 1 |
| OR2 | — | Setup with: GRNI 2110 allowing direct posting; SNI 1500 (the inventory account); GRNI 2100 (payables of a vendor posting group); GRNI = SNI = 2110; COGS 2111 (no direct posting); price difference 9999; group NOPE | `order.account-allows-direct-posting` (`grniAccount`) suggesting `account.update`; `account.in-use` (`shippedNotInvoicedAccount`, args `use` inventory, `owner` inventory); `account.in-use` (`grniAccount`, args `use` payables, `owner` finance); `order.accounts-same` (`shippedNotInvoicedAccount`); `account.no-direct-posting` (`cogsAccount`); `account.not-found` (`priceDifferenceAccount`); `posting.group-not-found` (`productGroup`) |
| OR3 | OR1 and OR30 posted | Setup GOODS with GRNI 2120; with COGS 4011 | `order.account-locked` (`grniAccount`); the COGS change commits (version 2) |
| OR4 | 2110 holds −80.00 from a migration journal, made before it was set to no direct posting | `order.set-posting-setup` GOODS 2110 / …; read the record | Commits. The record shows the warning `order.unreferenced-balance` (args `account` 2110, `balance` −80.00). No handler read the balance |
| OR6 | OR1 committed | `account.update` 2110 to allow direct posting; `finance.create-vendor-posting-group` X with payables 2110; `finance.set-general-posting-setup` DOMESTIC × GOODS with purchase account 1510; `inventory.set-posting-setup` SPARES with inventory 2110 | Each refused `account.in-use` (on the field, args `use` grni or shipped-not-invoiced, `owner` orders). `account.uses` lists (2110, grni, orders) and (1510, shipped-not-invoiced, orders) (change F1) |
| OR7 | OR1; then `order.set-posting-setup` SPARES with GRNI 2120 | `account.uses` | 2110 and 2120 both listed as grni: a named account stays protected (append-only `order-account-uses`) |
| OR5 | Item X in group SPARES with an inventory setup and no order setup; PO-9 for X issued | `purchase.post-receipt` PO-9 | `order.setup-missing` (`lines[0].orderLineNo`, args `productGroup` SPARES) suggesting `order.set-posting-setup` |

## 2. Purchase orders (O1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR10 | Givens | `purchase.create-order` 1 Nov: V1, location MAIN, line W 10 × 12.50, line W 4 × 10.00 at SHOP, DEPT OPS | PO-1. `purchase.order-created` in `purchase-order/{company}:PO-1` (version 1): status `draft`, currency EUR, line 1 W MAIN 10 × 12.500000 = 125.00 "Widget", line 2 W SHOP 4 × 10.000000 = 40.00 with DEPT OPS; net 165.00. No journal entry, no stock movement. On `purchase.order-list` |
| OR11 | Givens | Create with: unknown vendor; a blocked vendor; no lines; 501 lines; unknown item; blocked item; quantity 0; S quantity 1.5; unit price −1; unknown location; currency `XXX` | `vendor.not-found` (`vendorId`); `vendor.blocked` (`vendorId`); `purchase.order-no-lines` (`lines`); `purchase.order-too-many-lines` (`lines`); `item.not-found` (`lines[0].itemNo`); `item.blocked`; `purchase.order-quantity-invalid` (`lines[0].quantity`) twice; `purchase.order-unit-price-invalid` (`lines[0].unitPrice`); `location.not-found` (`lines[0].locationCode`); `currency.not-found` (`currency`). No number drawn |
| OR12 | W/MAIN on hand 15, value 190.50 (INV21) | Create PO, V1, MAIN, line W 5 without a unit price; then a line of W at SHOP (no stock) without a price | The first commits with unit price 12.700000 (190.50 / 15), amount 63.50. The second is refused `purchase.unit-price-required` (`lines[0].unitPrice`, args `item` WIDGET, `location` SHOP) |
| OR13 | PO-1 (OR10) | `purchase.issue-order` PO-1; then again | `purchase.order-issued` (version 2, issued version 2). The second is refused `purchase.order-already-issued` (`orderNo`) |
| OR14 | G-PO | `purchase.change-order` PO-1: line 1 W 12 × 12.00, line 2 unchanged, a new line W 3 × 11.00 | Version 3; line 3 added; net 144.00 + 40.00 + 33.00 = 217.00; status `issued`, `changedSinceIssue` true. Issuing again clears it |
| OR15 | G-PO and GR-1 (OR30: 6 of line 1 received) | Change PO-1 with: line 1 quantity 5; line 1 item SCANNER; line 1 location SHOP; line 1 left out; vendor V2; currency USD; then line 1 quantity 6 × 13.00; then line 1 quantity 8 × 13.00, issued, and a receipt of line 1 W 2 on 3 Nov | `purchase.order-quantity-below-received` (`lines[0].quantity`, args `received` 6); `purchase.order-line-locked` (`lines[0].itemNo`); the same on `lines[0].locationCode`; `purchase.order-line-has-receipts` (`lines`, args `lineNo` 1); `purchase.order-vendor-locked` (`vendorId`); `purchase.order-currency-locked` (`currency`). The 6 × 13.00 change commits: GR-1's value stays 75.00. After the change to 8, GR-2 receives 2 at 13.000000, value 26.00 |
| OR16 | G-PO version 2 | Change with `expectedVersion` 1 | `purchase.order-version-conflict` (`expectedVersion`, args `version` 2) |
| OR17 | G-PO | `purchase.cancel-order` PO-1, reason "Not needed"; then a receipt, a change and an issue of PO-1 | `purchase.order-cancelled` event, status `cancelled`. The rest are refused `purchase.order-cancelled` (`orderNo`) |
| OR18 | G-PO and GR-1 | `purchase.cancel-order` PO-1 | `purchase.order-has-receipts` (`orderNo`) suggesting `purchase.close-order` |
| OR19 | G-PO and GR-1 (line 1: 6 of 10) | `purchase.close-order` PO-1, reason "Vendor cannot deliver"; then a receipt of line 1 W 1; then `purchase.post-invoice` of GR-1 (OR50) | Status `closed`; line 1 outstanding 0, `closedQuantity` 4; line 2 `closedQuantity` 4. The receipt is refused `purchase.order-closed` (`orderNo`) suggesting `purchase.reopen-order`. The invoice posts |
| OR20 | OR19 | `purchase.reopen-order` PO-1; a receipt of line 1 W 4 | Status `issued`, outstanding 4 again; the receipt posts |
| OR21 | OR14 committed | `purchase.order` record PO-1, versions | Versions 1 (created), 2 (issued), 3 (changed), each with its lines, net total, command and actor; the record shows issued version 2 and `changedSinceIssue` |
| OR22 | Givens | Simulate OR10; then execute it; retry with the same command id | The simulation shows `purchase.order-created` with the number preview PO-1 and writes nothing. Execute gives PO-1. The retry is a duplicate: one PO-1, series not advanced |

## 3. Purchase receipts (O1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR30 | G-PO | `purchase.post-receipt` 2 Nov PO-1, delivery note "DN-501": line 1 W 6 into A-01 | **GR-1.** Events: (1) `purchase.receipt-posted` in `purchase-receipt/{company}:GR-1`, with order PO-1, V1, 2 Nov, "DN-501", and line 1: order line 1, W, MAIN, A-01, 6, unit price 12.500000 EUR, rate 1, value 75.00. (2) `purchase.order-received` in PO-1: line 1 +6. (3) `stock.movement-posted` W/MAIN version 1: kind `purchase-receipt`, document GR-1, A-01 +6, value +75.00, valuation `stated`, party V1, adjustment offset 4000 (the inventory setup's adjustment account). Entry GR-1 2 Nov: 1500 +75.00 (stock WIDGET/MAIN, `GR-1 Widget`) and 2110 −75.00 (party V1, `GR-1 Saabunud arveteta kaubad`). PO-1 line 1: received 6, outstanding 4, receipt status `partial`. `purchase.received-not-invoiced`: GR-1 line 1, 6, 75.00 |
| OR31 | OR30 | `purchase.post-receipt` 4 Nov PO-1: line 1 W 4 into A-02, line 2 W 4 at SHOP | **GR-2.** Entry: 1500 +50.00 (W/MAIN), 1500 +40.00 (W/SHOP), 2110 −50.00 (V1, no dimensions), 2110 −40.00 (V1, DEPT OPS), since GRNI lines group per dimension set. PO-1 receipt status `full`. GRNI 2110 balance −165.00 = −(75.00 + 50.00 + 40.00) |
| OR32 | OR31 | Receipt of PO-1 line 1 W 1; a receipt with two lines on order line 2 of W 3 each, given only OR30 | `purchase.over-receipt` (`lines[0].quantity`, args `ordered` 10, `received` 10, `requested` 1) suggesting `purchase.change-order`. The second is refused on `lines[1].quantity` (`ordered` 4, `received` 0, `requested` 6), because lines add up |
| OR33 | PO-1 created, not issued | `purchase.post-receipt` PO-1 | `purchase.order-not-issued` (`orderNo`) suggesting `purchase.issue-order` |
| OR34 | G-PO | Receipt with: order `PO-99`; order line 9; quantity 0; line 1 without a bin (MAIN needs bins); bin Z-9; dated 31 Oct; dated 1 Nov after a W/MAIN movement on 2 Nov | `purchase.order-not-found` (`orderNo`); `purchase.order-line-not-found` (`lines[0].orderLineNo`); `stock.quantity-invalid` (`lines[0].quantity`); `stock.bin-required` (`lines[0].bin`); `bin.not-found`; `period.closed` (`postingDate`); `stock.backdated` (`postingDate`, args `lastDate` 2026-11-02). Nothing posted, no number drawn |
| OR35 | PO-2: V1, MAIN, line 1 S 2 × 350.00, line 2 P 20 × 4.20; issued | Receipt 3 Nov: line 1 S 2 into A-02 with serials SN-1, SN-2; line 2 P 20 into A-01, lot L-1 with expiry 2027-06-30 | GR-1 values 700.00 and 84.00. SN-1 and SN-2 are at MAIN/A-02, and lot L-1 is created. Serial and lot errors are inventory's (`stock.serial-in-stock`, `stock.serial-count-mismatch`, `stock.lot-required`), on `lines[i].…` |
| OR36 | PO-3: V2, USD, SHOP, line 1 W 10 × 3.00 USD; issued | Receipt 10 Nov, line 1 W 10 | Value round(30.00 × 0.900000, 2) = 27.00; the receipt line records USD 30.00 at rate 0.900000. Entry: 1500 +27.00 (W/SHOP), 2110 −27.00 (V2, source USD −30.00, rate 0.900000) |
| OR37 | PO-3, no USD rate on or before 9 Nov | Receipt dated 9 Nov | `currency.no-rate` (`postingDate`, args `currency` USD) |
| OR38 | G-PO | Simulate OR30; then retry the executed OR30 with its id | The simulation shows the three events, the entry and the preview GR-1, and writes nothing. The retry is a duplicate: one GR-1, one movement, series GR not advanced |
| OR40 | OR4 (2110 −80.00 unreferenced; 1500 +80.00 unreferenced from the old system); PO-8: V1, MAIN, W 8 × 10.00, issued | `purchase.post-receipt` 1 Nov PO-8, `opening` true: W 8 into A-01 | GR-1. Entry: 1500 +80.00 (W/MAIN), 1500 −80.00 (no stock reference), 2110 +80.00 (no receipt reference), 2110 −80.00 (V1, GR-1 line 1). Both warnings clear. `purchase.received-not-invoiced`: GR-1 8 / 80.00. The receipt schema has `opening` and no offset account field |
| OR39 | Item W blocked after G-PO | Receipt of PO-1 line 1 | `item.blocked` (`lines[0].orderLineNo`, args `item` WIDGET). Unblock to receive |

## 4. Purchase invoices matched to receipts (O1)

Given **G-PR**: G-PO, OR30 (GR-1: W 6, 75.00, A-01) and OR31 (GR-2: W 4, 50.00, A-02; W 4 at SHOP, 40.00).
W/MAIN is at 10, 125.00. W/SHOP is at 4, 40.00. GRNI is −165.00.

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR50 | G-PR | `purchase.post-invoice` 5 Nov: V1, vendor invoice "A-77", line 1 matched to GR-1 line 1, "Widget", W 6 × 13.00, no account | **PI-1.** Purchasing: amount 78.00, VAT 18.72, total 96.72. Entry PI-1 5 Nov: 2100 −96.72 (V1), 2110 +75.00 (V1: cleared C), 4020 +3.00 (V1: difference D), 1310 +18.72. `PostedPurchaseLine.receipt` = GR-1/1, 6, C 75.00, D 3.00. Orders contributor: (1) `purchase.receipt-invoiced` in GR-1 (PI-1, line 1: 6, C 75.00, A 78.00, D 3.00, share 3.00). (2) `stock.movement-posted` W/MAIN version 3: kind `price-difference`, document PI-1, 5 Nov, quantity 0, value +3.00, valuation `revalue` of version 1 line 1, party V1. Share = round(3.00 × min(10, 6) / 6, 2) = 3.00. Entry PI-1 5 Nov (contributor): 1500 +3.00 (W/MAIN), 4020 −3.00 (V1). W/MAIN: 10, 128.00. GRNI 2110 −90.00 = −(GR-2's 50.00 + 40.00). 4020 nets to 0 |
| OR51 | G-PR | Invoice line matched to GR-2 line 2 (W 4 at SHOP) at 10.00 | C 40.00, D 0. No 4020 line, no stock movement. The receipt line is fully invoiced |
| OR52 | PO-4: V1, SHOP, W 3 × 3.333333; issued; GR-1 (receipt 3 Nov) W 3, value round(9.999999, 2) = 10.00 | Three invoices, each matching 1 unit at 3.333333 (amount 3.33) | Cleared C: round(10.00 × 1 / 3, 2) = 3.33, D 0. Then round(6.67 × 1 / 2, 2) = 3.34, D −0.01: 4020 −0.01, and a price-difference movement of −0.01 (min(Q, 1) / 1 = 1): 1500 −0.01, 4020 +0.01. Then 3.33, the last take, D 0. GRNI for the line ends at exactly 0.00 |
| OR53 | G-PR | Invoice matching GR-2 line 1 for W 5; an invoice with two lines matching GR-2 line 1 for 3 and 2 | `purchase.receipt-over-invoiced` (`lines[0].quantity`, args `notInvoiced` 4, `requested` 5); the second on `lines[1].quantity` (`notInvoiced` 1, `requested` 2) |
| OR54 | G-PR; GR-3 (OR36, V2, USD) | Invoice with: `GR-99`; GR-1 line 7; V2 matching GR-1; a USD invoice of V1 matching GR-1; a matched line with account 4000; an unmatched line without an account | `purchase.receipt-not-found` (`lines[0].receiptNo`); `purchase.receipt-line-not-found` (`lines[0].receiptLineNo`); `purchase.receipt-vendor-mismatch` (`lines[0].receiptNo`, args `vendor` V1); `purchase.receipt-currency-mismatch` (`lines[0].receiptNo`, args `currency` EUR); `purchase.receipt-line-account` (`lines[0].account`); `purchase-invoice.account-required` (`lines[0].account`) |
| OR55 | G-PR; GR-1 reversed (OR70 first on GR-1) | Invoice matching GR-1 line 1 | `purchase.receipt-reversed` (`lines[0].receiptNo`) |
| OR56 | G-PR | Invoice: matched GR-1 line 1 W 6 × 12.50, and an unmatched line "Freight" 15.00 to 4100 | 2110 +75.00, 4100 +15.00, VAT on both lines; no 4020 line (D 0). Freight is not inventory cost (landed costs come later) |
| OR57 | G-PR | Matched line without a product group or tax category | Product group GOODS from the item; tax category `STANDARD` (vat-from-item default for V1). The line's tax date follows the invoice's dates, as today |
| OR58 | PO-5: V1, SHOP, W 10 × 10.00; GR-1 2 Nov (100.00); ST-1 3 Nov issue W 8 at SHOP (80.00); W/SHOP at 2, 20.00 | Invoice 5 Nov matching GR-1 line 1, W 10 × 11.00 = 110.00 | C 100.00, D 10.00. Share = round(10.00 × min(2, 10) / 10, 2) = 2.00. Entries: 2110 +100.00, 4020 +10.00 (Purchasing); 1500 +2.00 (W/SHOP), 4020 −2.00 (contributor). W/SHOP: 2, 22.00 (the 2 units at the invoice price). 4020 keeps +8.00, the price difference of the 8 units already issued |
| OR59 | OR58, but ST-1 issued all 10 | The same invoice | Q = 0: no price-difference movement and no contributor entry. 4020 +10.00 |
| OR60 | G-PR, then ST-2 8 Nov issue W 1 from MAIN A-01 (W/MAIN's last movement 8 Nov) | OR50's invoice dated **6 Nov** | Purchasing entry PI-1 dated 6 Nov: 2110 +75.00, 4020 +3.00, … The price-difference movement and its entry are dated **8 Nov** (D′): 1500 +3.00, 4020 −3.00. On 6–7 Nov, 4020 carries the 3.00. GRNI is exact on every date. No `stock.backdated` |
| OR61 | GR-3 (OR36: W 10 at SHOP, USD 30.00 at 0.90 = 27.00) | Invoice 20 Nov: V2, USD, matching GR-3 line 1, W 10 × 3.00 USD | A = round(30.00 × 0.920000, 2) = 27.60; C 27.00; D 0.60, all of it to stock (Q 10): 1500 +0.60 (W/SHOP). The stock is now valued at the invoice's rate (design doc). The payment's later exchange difference is a realised gain or loss, never inventory |
| OR62 | G-PR | Simulate OR50 | The same Purchasing entry, contributor events, movement and entry, with the preview PI-1; nothing written; GR-1 still uninvoiced |
| OR63 | A company with Orders not installed | `purchase.post-invoice` with a line carrying `receiptNo` | `purchase.receipt-matching-unavailable` (`lines[0].receiptNo`) |
| OR64 | G-PR; a policy on `purchase.post-invoice` that requires approval for agents, unconditionally (decision 10; the D > 2% of C condition is a later policy) | An agent posts OR50 (D/C = 4%) | Held for approval: the queue item shows the simulation with C, D and the share. Approval commits it unchanged |

## 5. Reversal and credit memos on the purchase side (O1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR70 | G-PR | `purchase.reverse-receipt` GR-2 on 5 Nov, reason "Wrong delivery" | `purchase.receipt-reversed` in GR-2 (5 Nov). `purchase.order-receipt-reversed` in PO-1 (line 1 −4, line 2 −4). W/MAIN version 3: A-02 −4, value −50.00, `fixed` to version 2 line 1. W/SHOP: −4, −40.00. Entry GR-2 dated 5 Nov: 2110 +50.00 (V1), 2110 +40.00 (V1, DEPT OPS), 1500 −50.00 (W/MAIN), 1500 −40.00 (W/SHOP). No number drawn. PO-1 outstanding 4 and 4 again. GR-2 drops off `purchase.received-not-invoiced` |
| OR71 | G-PR and OR50 (PI-1 matches GR-1) | `purchase.reverse-receipt` GR-1 | `purchase.receipt-invoiced` (`receiptNo`, args `invoices` PI-1) suggesting `purchase.post-credit-memo` |
| OR72 | OR70 | Reverse GR-2 again; reverse `GR-99`; reverse GR-1 dated 1 Nov; reverse GR-1 without a reason; reverse GR-1 after W/MAIN A-01 was issued down to 2 | `purchase.receipt-already-reversed`; `purchase.receipt-not-found`; `purchase.reverse-before-receipt` (`postingDate`); `kernel.reason-required`; `stock.insufficient` (`receiptNo`, args `bin` A-01, `available` 2, `requested` 6) |
| OR73 | W/SHOP: PR-a (PO-6 line 1) W 3 × 1.00 = 3.00; PR-b (PO-6 line 2) W 1 × 100.00 = 100.00; ST-1 issue W 1, round(103.00 / 4, 2) = 25.75. V = 77.25 | `purchase.reverse-receipt` PR-b | Stock out at the cap, 77.25 (inventory's rule). GRNI debited the **full** 100.00, so PR-b's GRNI is zero. Entry PR-b: 2110 +100.00 (V1), 1500 −77.25 (W/SHOP), 4000 −22.75 (the inventory adjustment account). GRNI = receipts not invoiced holds |
| OR74 | OR50 (PI-1 on GR-1) | `purchase.post-credit-memo` PI-1 on 10 Nov | PC-1. Purchasing reverses: 2100 +96.72, 2110 −75.00, 4020 −3.00, 1310 −18.72. Contributor: `purchase.receipt-invoice-credited` in GR-1 (PC-1 of PI-1; line 1 gets back 6 / 75.00 uninvoiced). Price-difference movement W/MAIN 10 Nov, value −3.00 (V 128.00 ≥ 3.00); entry PC-1: 1500 −3.00, 4020 +3.00. GRNI −165.00 again. GR-1 can be invoiced again, or reversed |
| OR75 | OR74 | `purchase.reverse-credit-memo` PC-1 on 11 Nov | The PI-1 matching comes back: GR-1 line 1 uninvoiced 0; the price-difference movement +3.00 (Q 10). Entries as in OR50, dated 11 Nov |
| OR76 | OR74, then PI-2 matching GR-1 line 1 for 6 | `purchase.reverse-credit-memo` PC-1 | `purchase.receipt-over-invoiced` (`creditMemoNo`, args `receipt` GR-1, `line` 1, `notInvoiced` 0, `requested` 6). Nothing posted |
| OR77 | OR50; then all of W/MAIN issued except 1 unit (V 12.80) | `purchase.post-credit-memo` PI-1 | The price-difference reversal is capped: round(−3.00 × min(1, 6) / 6, 2) = −0.50, and the remaining −2.50 stays on 4020. GRNI back to 75.00 for GR-1 line 1 |
| OR78 | OR74 committed | `purchase.reverse-receipt` GR-1 | Allowed (the invoice is credited). GRNI to 0 for GR-1 |
| OR79 | OR70 | Simulate `purchase.reverse-receipt` GR-1 | The events and entry as executing would write; nothing written |

## 6. Sales orders and shipments (O2)

Given **G-S**: inventory ST-1 2 Nov W 10 × 12.50 into MAIN A-01 (W/MAIN 10, 125.00). Then `sales.create-order` 3 Nov:
C1, MAIN, line 1 W 8 × 20.00 with DEPT SALES. Then `sales.release-order`. This gives **SO-1**, released.

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR100 | Givens and ST-1 | `sales.create-order` 3 Nov: C1, MAIN, W 8 × 20.00, DEPT SALES | SO-1. `sales.order-created` in `sales-order/{company}:SO-1`: draft, line 1 W 8 × 20.000000 = 160.00, group GOODS. No entry, no movement |
| OR101 | Givens | Create with: unknown customer; blocked customer; no lines; unknown item; quantity 0; no unit price; price −1 | `customer.not-found` (`customerId`); `customer.blocked`; `sales.order-no-lines`; `item.not-found` (`lines[0].itemNo`); `sales.order-quantity-invalid`; schema refusal (`unitPrice` required); `sales.order-unit-price-invalid` |
| OR102 | SO-1 draft | `sales.release-order` SO-1; again; change line 1 to W 9; `sales.release-order` | `sales.order-released`; `sales.order-already-released` (`orderNo`); version 3 with `changedSinceRelease`; released again |
| OR103 | G-S | `sales.post-shipment` 5 Nov SO-1: line 1 W 5 from A-01 | **SH-1.** `sales.shipment-posted` in `sales-shipment/{company}:SH-1`. `sales.order-shipped` in SO-1 (line 1 +5). W/MAIN version 2: kind `shipment`, A-01 −5, value −62.50 (round(125.00 × 5 / 10, 2)), valuation `outbound`, party C1, DEPT SALES, adjustment offset 4010. Entry SH-1 5 Nov: 1510 +62.50 (party C1, DEPT SALES, `SH-1 Lähetatud arveteta kaubad`), 1500 −62.50 (W/MAIN). SO-1 line 1 shipped 5, outstanding 3 (the back order). `sales.shipped-not-invoiced`: SH-1 line 1, 5, 62.50 |
| OR104 | OR103 | Ship SO-1 line 1 W 4 | `sales.over-shipment` (`lines[0].quantity`, args `ordered` 8, `shipped` 5, `requested` 4) suggesting `sales.change-order` |
| OR105 | SO-1 draft; G-S | Ship SO-1; ship W 3 from A-02 (no stock there) | `sales.order-not-released` (`orderNo`) suggesting `sales.release-order`; `stock.insufficient` (`lines[0].quantity`, args `bin` A-02, `available` 0, `requested` 3) |
| OR106 | G-S, SO-1 closed with nothing shipped | Ship SO-1 | `sales.order-closed` suggesting `sales.reopen-order` |
| OR107 | G-S, SO-1 with SH-1 | `sales.cancel-order` SO-1; `sales.close-order` SO-1 | `sales.order-has-shipments` suggesting `sales.close-order`; closed: line 1 `closedQuantity` 3, outstanding 0 |
| OR108 | S at MAIN A-02: SN-1, SN-2 (700.00); SO-2 C1 S 1 × 500.00 released | Ship SO-2 S 1 serial SN-2 from A-02; then ship SN-2 again on SO-3 | Value 350.00; SN-2 not in stock. The second is refused `stock.serial-not-in-stock` |
| OR109 | OR103 | `sales.reverse-shipment` SH-1 on 6 Nov, reason "Not collected" | `sales.shipment-reversed`; W/MAIN A-01 +5 at 62.50 (`follows` version 2 line 1); entry SH-1 6 Nov: 1500 +62.50, 1510 −62.50 (C1, DEPT SALES). SO-1 outstanding 8 again; SNI 0 |
| OR110 | OR103 | Simulate the shipment; retry the executed one with its id | Preview SH-1, nothing written; the retry is a duplicate |

## 7. Invoicing from shipments (O2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR120 | OR103 (SH-1: W 5, 62.50) | `sales.post-invoice` 6 Nov: C1, line matched to SH-1 line 1, "Widget", W 5 × 20.00, GOODS, DEPT SALES | **SI-1.** Sales: 1200 +124.00 (C1), 3000 −100.00 (DEPT SALES), 2410 −24.00. The line's supply date defaults to 5 Nov (the shipment), so its tax date is 5 Nov. Orders contributor: `sales.shipment-invoiced` in SH-1 (SI-1, line 1, 5, 62.50). Entry SI-1 6 Nov: 4010 +62.50 (C1, DEPT SALES, `SI-1 …`), 1510 −62.50 (C1, DEPT SALES). SNI 0. COGS 62.50 |
| OR121 | Shipment SH-1 of W 3 valued 10.00 | Three invoices of 1 each | SNI takes 3.33, 3.34, 3.33; COGS 10.00 in total; SNI ends at exactly 0.00 |
| OR122 | OR103 | Invoice SH-1 line 1 for 6; C2 invoicing SH-1; a USD invoice of SH-1 (SO-1 is in EUR); matched line with group SERVICES; a reversed shipment; `SH-99` | `sales.shipment-over-invoiced` (`lines[0].quantity`, args `notInvoiced` 5, `requested` 6); `sales.shipment-customer-mismatch` (`lines[0].shipmentNo`); `sales.shipment-currency-mismatch`; `sales.shipment-product-group-mismatch` (`lines[0].productGroup`); `sales.shipment-reversed`; `sales.shipment-not-found` |
| OR123 | OR103 | Invoice SH-1 line 1 W 5 at 19.00 (the order says 20.00) | Posts: revenue 95.00. The invoice price is the price. COGS 62.50 as in OR120 |
| OR124 | G-S; SH-1 28 Nov W 2, SH-2 2 Dec W 3 (SO-1) | One invoice SI-1 on 3 Dec matching both | Line 1 tax date 28 Nov, line 2 tax date 2 Dec. Line 1 is in the November VAT return, line 2 in December (KMS §11(1), the Estonian pack's tax date rule from the line's supply date; decision 1) |
| OR125 | OR120 | `sales.post-credit-memo` SI-1 on 10 Nov | SC-1. Sales reverses revenue and VAT as today. Contributor: `sales.shipment-invoice-credited` in SH-1 (5 / 62.50 uninvoiced again); entry SC-1: 1510 +62.50, 4010 −62.50 (C1, DEPT SALES). Now SH-1 can be reversed (OR109) or invoiced again |
| OR126 | OR125 | `sales.reverse-credit-memo` SC-1; or, after SI-2 invoiced SH-1 line 1 again, the same | The SI-1 matching comes back (4010 +62.50, 1510 −62.50); or `sales.shipment-over-invoiced` (`creditMemoNo`). Nothing posted then |
| OR127 | OR120 | `sales.reverse-shipment` SH-1 | `sales.shipment-invoiced` (`shipmentNo`, args `invoices` SI-1) suggesting `sales.post-credit-memo` |
| OR128 | Sales module without Orders | `sales.post-invoice` with `shipmentNo` | `sales.shipment-matching-unavailable` (`lines[0].shipmentNo`) |
| OR129 | OR103 | Simulate OR120 | Sales' entry, the contributor's event and COGS entry, preview SI-1; nothing written |

## 8. Availability (O2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR130 | G-S (W/MAIN 10; SO-1 W 8 released); PO-1 issued for W 6 at MAIN | `item.availability?itemNo=WIDGET&locationCode=MAIN` | On hand 10, on sales orders 8, on purchase orders 6, available 2, projected 8 |
| OR131 | OR130; SO-2 C2 W 5 released | Ship SO-2 W 5 | Posts: nothing is reserved. Availability: on hand 5, on sales orders 8 (SO-2 is fully shipped), available −3 (shown negative as a shortage); SO-1 can no longer ship in full (decision 6) |

## 9. Returns (O3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR150 | OR103 (SH-1 W 5, 62.50, not invoiced) | `sales.post-return-receipt` 7 Nov: C1, SH-1 line 1, W 2 into A-01 | **SRT-1.** W/MAIN inbound kind `sales-return`, +2, value round(62.50 × 2 / 5, 2) = 25.00, `follows` SH-1's line for 2. Entry SRT-1: 1500 +25.00 (W/MAIN), 1510 −25.00 (C1, DEPT SALES). SH-1 line 1: shipped 5, returned 2, uninvoiced 3 / 37.50. SO-1 line 1 shows returned 2; outstanding unchanged (3) |
| OR151 | OR120 (SH-1 invoiced) | Return receipt SH-1 line 1 W 1 | Value 12.50 (`follows`). Entry: 1500 +12.50, 4010 −12.50 (C1, DEPT SALES). The customer's credit is a separate credit memo (decision 8) |
| OR152 | OR103 and a later SI-2 invoicing 3 of SH-1 line 1 | Return W 4 | Uninvoiced part first: 2 → 1510 −25.00. Invoiced part 2 → 4010 −25.00. 1500 +50.00 |
| OR153 | OR150 | Return SH-1 line 1 W 4; return to SHOP of a serial SH never shipped; C2 returning SH-1 | `sales.over-return` (`lines[0].quantity`, args `shipped` 5, `returned` 2, `requested` 4); `sales.return-serial-not-shipped` (`lines[0].serials[0]`); `sales.return-customer-mismatch` (`lines[0].shipmentNo`) |
| OR154 | OR150 | `sales.reverse-return-receipt` SRT-1 | W/MAIN −2 at 25.00 (`fixed` to the return line); 1510 +25.00, 1500 −25.00; SH-1 line 1 returned 0 |
| OR156 | OR120 (SI-1: W 5 from SH-1); OR151's return SRT-1 of W 1 | `sales.post-credit-memo` SI-1 with lines: invoice line 1, quantity 1, return SRT-1 line 1; then a second partial credit of 5 | SC-1 credits 20.00 + VAT 4.80; no SNI or COGS change (the return already credited COGS). The second is refused `sales-credit-memo.over-credited` (`lines[0].quantity`, args `notCredited` 4) |
| OR155 | Costing part B: F (FIFO) at SHOP, layers 10 × 2.00 and 10 × 3.00; SH-3 ships F 15 (provisional 37.50, actual 35.00; CA posts 1500 +2.50 against **4010**, C1) | Return F 3 of SH-3 | Provisional round(37.50 × 3 / 15, 2) = 7.50. Actual: a partial `follows` of SH-3's actual 35.00 for 3 of 15, round(35.00 × 3 / 15, 2) = 7.00. The worker posts −0.50 to 1500 against 4010 (C1) |
| OR160 | G-PR (GR-2 line 1: W 4, 50.00, not invoiced) | `purchase.post-return-shipment` 6 Nov: V1, GR-2 line 1, W 1 from A-02 | **PRT-1.** W/MAIN outbound kind `purchase-return`, −1, `fixed` to GR-2's line: round(50.00 × 1 / 4, 2) = 12.50 (≤ V). Entry PRT-1: 2110 +12.50 (V1), 1500 −12.50. GR-2 line 1: received 4, returned 1, uninvoiced 3 / 37.50. GRNI −152.50 = −(75.00 + 37.50 + 40.00) |
| OR161 | OR50 (GR-1 line 1 invoiced: C 75.00 + D 3.00 = 78.00) | Return GR-1 line 1 W 2 | Invoiced part 2 at its invoiced cost round(78.00 × 2 / 6, 2) = 26.00: 2110 +26.00 (V1, **returned, not credited**), 1500 −26.00. `purchase.received-not-invoiced` shows PRT-n line 1 at −26.00. GRNI = receipts not invoiced − returns not credited |
| OR162 | OR161 | `purchase.post-standalone-credit-memo` V1, vendor credit memo "CN-9", line matched to the return line, W 2 × 13.00 | PC-n: 2110 −26.00 (V1), VAT −6.24, 2100 +32.24; D 0. With W 2 × 12.00 instead: 2110 −26.00, 4020 +2.00, VAT −5.76. The return line is credited |
| OR163 | OR161 | Credit 3 against the return line of 2; V2 crediting it; return GR-1 line 1 W 5 (6 received, 2 returned) | `purchase.return-over-credited` (`lines[0].quantity`, args `notCredited` 2); `purchase.return-vendor-mismatch`; `purchase.over-return` (args `received` 6, `returned` 2, `requested` 5) |
| OR164 | OR162 | `purchase.reverse-return-shipment` PRT-n | `purchase.return-credited` suggesting `purchase.reverse-credit-memo` (reverse the vendor's credit memo first) |
| OR165 | OR160 | `purchase.reverse-return-shipment` PRT-1 | W/MAIN A-02 +1 at 12.50 (`follows` the return line); 2110 −12.50, 1500 +12.50; GR-2 line 1 uninvoiced 4 / 50.00 again |
| OR166 | OR35 (GR-1 serials SN-1, SN-2) | Return GR-1 line 1 serial SN-9 | `purchase.return-serial-not-received` (`lines[0].serials[0]`) |
| OR170 | Costing part B: F (FIFO) at SHOP, GR-5 2 Nov F 10 × 2.00 (layer L1), GR-6 3 Nov F 10 × 3.00 (L2), ST 4 Nov issue F 12 (L1 emptied) | Invoice 5 Nov matching GR-5 line 1, F 10 × 2.50 (D 5.00) | Provisional share round(5.00 × min(8, 10) / 10, 2) = 4.00: 1500 +4.00, 4020 net +1.00. The worker costs it as `revalue` of L1: L1 left 0 of 10, so the actual share is 0.00, an adjustment of −4.00. The CA posts 1500 −4.00 (F/SHOP) and 4020 +4.00 (V1). F/SHOP = L2 8 / 24.00. 4020 carries all 5.00 |
| OR171 | As OR170 | Invoice 5 Nov matching GR-6 line 1, F 10 × 3.50 (D 5.00) | Provisional share 4.00; actual round(5.00 × 8 / 10, 2) = 4.00 (L2 left 8 of 10), no adjustment. L2: 8 / 28.00 |

## 10. Concurrency (PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR180 | G-PO, line 1 outstanding 4 (after OR30's 6) | Two receipts of line 1 W 4, concurrently, many rounds | Exactly one commits each round. The other reruns on the order stream's new version and is refused `purchase.over-receipt` (`received` 10). One PR number per round |
| OR181 | G-PR | Two invoices matching GR-2 line 1 for 4, concurrently | Exactly one commits. The other reruns on GR-2's new version and is refused `purchase.receipt-over-invoiced` (`notInvoiced` 0). The loser draws no PI number |
| OR182 | G-PR | `purchase.reverse-receipt` GR-2 and an invoice matching GR-2 line 1, concurrently | Either the reversal commits and the invoice is refused `purchase.receipt-reversed`, or the invoice commits and the reversal is refused `purchase.receipt-invoiced` |
| OR183 | G-PO with OR30 | `purchase.change-order` line 1 quantity 6 and a receipt of line 1 W 4, concurrently | Either the change commits and the receipt is refused `purchase.over-receipt` (`ordered` 6, `received` 6), or the receipt commits and the change is refused `purchase.order-quantity-below-received` (`received` 10) |
| OR184 | G-PO with OR30 | `purchase.close-order` and a receipt, concurrently | Either the close commits and the receipt is refused `purchase.order-closed`, or both commit in the order receipt, close |
| OR185 | W/MAIN A-01 holds 1; SO-1 and SO-2 each released for W 1 | Two shipments, one per order, concurrently | Exactly one commits. The other reruns and is refused `stock.insufficient` (`available` 0). This is the design doc's "two sales of the last unit can't both commit" |
| OR186 | OR103 | Two invoices matching SH-1 line 1 for 5; separately, an invoice and `sales.reverse-shipment` SH-1 | One invoice commits, the other `sales.shipment-over-invoiced`. Invoice versus reversal: one commits, the other `sales.shipment-reversed` or `sales.shipment-invoiced` |
| OR187 | G-PR and OR50's invoice | OR50 and a `stock.post-issue` W 1 from MAIN, concurrently | Both commit (the second reruns on the stock stream). The share uses the Q of the state it committed on. Inventory = value on hand at every commit |
| OR188 | Costing part B running | Every `cost.adjust` commit in the order suites | Its write set holds no order, receipt, shipment or return stream (COST71 extended) |

## 11. Read models and explain

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR190 | G-PR and OR50; PO-3 | `purchase.order-list`; `?status=issued&vendorId=V1`; `?itemNo=WIDGET` | PO-3, PO-1 (newest first) with net totals, receipt status (`full` for PO-1) and invoice status (`partial`). Filters give their subsets. Paging has a `next` cursor and no repeats |
| OR191 | G-PO with OR30 | `purchase.open-order-lines?vendorId=V1` | PO-1 line 1 W MAIN outstanding 4; line 2 W SHOP outstanding 4. After OR31: none |
| OR192 | Any history of the O1 commands | `purchase.received-not-invoiced` totals per vendor and overall | Each equals minus the GRNI accounts' balance for that vendor (party), and overall. After G-PR and OR50: GR-2 line 1 4 / 50.00, GR-2 line 2 4 / 40.00; total 90.00; 2110 −90.00 |
| OR193 | G-S, OR103 | `sales.open-order-lines?customerId=C1` | SO-1 line 1 W outstanding 3 (the back order), requested date |
| OR194 | Any history of the O2 commands | `sales.shipped-not-invoiced` totals | Per customer and overall, equals the SNI balance. After OR103: SH-1 line 1, 5, 62.50 |
| OR195 | OR103, OR120 | `sales.order` SO-1 | Line 1: ordered 8, shipped 5, returned 0, invoiced 5, outstanding 3; shipments SH-1; invoices SI-1; versions |
| OR196 | OR50, by an agent for a user | `explain` the 2110 +75.00 line of PI-1; the 1500 +3.00 line; the 2110 −75.00 line of GR-1 | PI-1's GRNI line: receipt GR-1 line 1, order PO-1, V1, C 75.00, D 3.00, the agent and on-behalf-of. The 1500 line: price difference of PI-1 on GR-1 line 1, Q 10, q 6, share 3.00. GR-1's line: receipt of PO-1 line 1, W 6 × 12.50 |
| OR197 | OR30, OR50 | `stock.ledger?itemNo=WIDGET&locationCode=MAIN` | PI-1 `price-difference` 0 / +3.00, GR-1 `purchase-receipt` +6 / +75.00, newest first, each linking its document |
| OR198 | 10,000 receipts | A page of 50 of `purchase.received-not-invoiced?vendorId=V1` | O(page) states read |

## 12. Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| OR200 | The shipped distribution | Generate contracts | Commands: `order.set-posting-setup`; `purchase.create-order`, `purchase.change-order`, `purchase.issue-order`, `purchase.cancel-order`, `purchase.close-order`, `purchase.reopen-order`, `purchase.post-receipt`, `purchase.reverse-receipt`; (O2) `sales.create-order`, `sales.change-order`, `sales.release-order`, `sales.cancel-order`, `sales.close-order`, `sales.reopen-order`, `sales.post-shipment`, `sales.reverse-shipment`; (O3) `purchase.post-return-shipment`, `purchase.reverse-return-shipment`, `sales.post-return-receipt`, `sales.reverse-return-receipt`. Each in REST, MCP and UI metadata, en and et labels on every command and field (nested lines included), provider-safe tool schemas without `oneOf`/`anyOf` |
| OR201 | Same | Tool schema of `purchase.post-receipt`; `purchase.post-invoice` line | Receipt: `commandId, lines, opening, orderNo, postingDate, vendorDeliveryNote`, required `commandId, lines, orderNo, postingDate`; line `bin, lot, lotExpiry, orderLineNo, quantity, serials`, required `orderLineNo, quantity`. Invoice line: gains `receiptNo`, `receiptLineNo`; **`account` is no longer required** (the one contract change to an existing command, with `purchase-invoice.account-required` on unmatched lines) |
| OR202 | Same | `sales.post-invoice` line | Gains `shipmentNo`, `shipmentLineNo`, `supplyDate` (optional); the required list is unchanged |
| OR203 | Same | Events | `order.posting-setup-set`, `purchase.order-created`, `purchase.order-changed`, `purchase.order-issued`, `purchase.order-cancelled`, `purchase.order-closed`, `purchase.order-reopened`, `purchase.order-received`, `purchase.order-receipt-reversed`, `purchase.receipt-posted`, `purchase.receipt-reversed`, `purchase.receipt-invoiced`, `purchase.receipt-invoice-credited`, and the sales and return twins, each with its schema |
| OR204 | Same | Pickers and scopes | As in *Contracts and web*. Scopes: `purchase.order` (orders), `purchase.receive` (receipts and their reversal), `sales.order`, `sales.ship`, `inventory.setup` (the order setup). Persons and agents by the existing patterns |
| OR205 | — | Every new error code (O1 adds `purchase.order-not-closed`, and `purchase.order-not-issued` on `purchase.close-order` of a draft; `purchase.opening-offset` stays as a message only; O3 adds `sales.return-not-of-invoice`, `sales.return-credited`, `sales-credit-memo.line-not-found`, `project.partial-credit-not-allowed`, `contract.partial-credit-not-allowed`, `purchase.return-line-not-allowed`, and `purchase.receipt-returned` on `purchase.post-credit-memo`) | English and Estonian texts; every suggestion has a next step in both |
| OR206 | The architecture tests | Scan `NewDay.Modules.Orders` | No country code, authority or format; Purchasing and Sales do not reference Orders; `Localization.EE` holds the GOODS order setup |

## Invariants (property-tested)

Over random sequences of order setup, purchase orders (create, change, issue, close, reopen, cancel), receipts,
receipt reversals, matched and unmatched purchase invoices at random prices and in EUR and USD, credit memos and
their reversals, inventory issues and receipts in between, and (O2) sales orders, shipments, shipment reversals,
invoices from shipments, credit memos and their reversals, and (O3) returns of both kinds with vendor credits. All
use random dates moving forward and include refused commands:

- **GRNI = receipts not yet invoiced** (the issue's done-when, the design doc's test). At every commit, and as of
  every posting date, the balance of the GRNI accounts equals minus:
  - the sum over receipt lines of their uninvoiced value;
  - plus, from O3, the sum over return lines of their not-credited value.

  It holds per vendor (party) and in total, and equals the `purchase.received-not-invoiced` read model;
- **SNI = shipments not yet invoiced** (O2), at provisional value, per customer and in total, and equals
  `sales.shipped-not-invoiced`;
- **inventory = value on hand**: inventory's invariant (provisional, and in part B provisional + adjustments = open
  layers) holds over every order document and price-difference movement;
- **no negative stock**, and a serial is in at most one place;
- **quantities stay in bounds** on every order line and document line:
  - 0 ≤ received − returned ≤ ordered;
  - invoiced ≤ received, and credited ≤ returned;
  - 0 ≤ shipped − returned ≤ ordered;
  - invoiced ≤ shipped;
- **cost is conserved per receipt line**: once the line is fully invoiced, the sum of its invoices' amounts A equals
  the receipt value plus the price differences. Each price difference is split exactly into its stock share and the
  price-difference account. No cent is created or lost by the takes;
- **reverse is undo**: a receipt or shipment reversed, or an invoice credited and the credit memo reversed, leaves
  quantities, GRNI and SNI as before. For a document whose stock nothing else touched, every account is as before to
  the cent (except the inventory's documented cap);
- **average adjustments stay zero**, because the price-difference share of an average item is final at posting;
- **the kernel harness**: simulate equals execute and writes nothing; a refused command changes nothing; replay
  rebuilds identical state and read models; a retry is a duplicate.

On PostgreSQL, as a property over random interleavings of OR180–OR187: a quantity bound, a GRNI or SNI value and a
stock bucket are never exceeded at any commit, and losers are refused with a typed order or stock error, never a
kernel conflict.

## What orders needs from inventory and costing

These are changes to `docs/specs/inventory.md`, `docs/specs/costing.md` and ADR 0032. They were checked against the
revised specs (ddf44ea). Inventory part A1 is average cost only, with items, receipts, issues, lots, serials and
reversal. Part A2 is transfers, bin moves and counts. Part B is costing: FIFO, and the worker (`CostingService`, a
`BackgroundService` reading the log through an `EventSubscriber` under a `SubscriberLease`). Each item is marked
**satisfied** (nothing to change), **still needed** or **changed**.

**Inventory:**
- **I1. A public posting API (part A1). Still needed.** Inventory exposes a pure function that other modules call
  inside their own handler.
  - It takes the movement lines with kind, document number, document kind and party.
  - It reads the stock streams, serial streams and `item-moved` the way inventory's own postings do: version reads,
    and a value read for `item-moved`.
  - It returns:
    - the `stock.movement-posted` events;
    - the sync-projection writes for the movement rows (`stock-movement/{company}:{item}:{location}:{version}`), and
      on a first movement for `item-moved/{company}:{item}` and `stock.directory/{company}`;
    - the inventory journal lines with stock references;
    - or inventory's typed errors.

  It is a declared contract of the module, so Orders depends on it and not on internals. Only postings read stock
  streams (inventory's lock rule), and order receipts, shipments and returns are postings.
- **I2. New movement kinds (A1). Still needed.** `purchase-receipt`, `purchase-return`, `shipment`, `sales-return` and
  `price-difference` go in the `stock.ledger` kind list, with labels. Reversals of order documents use inventory's
  `reversal` kind, naming the reversed movement as the revised row already does.
- **I3. Movements of other documents (A1). Still needed.** A movement row carries `documentNo` and also
  `documentKind`. `stock.document-list` lists only stock documents. `stock.reverse` of an order document is refused
  with a new code, `stock.reverse-through-source`, which suggests the owning command (for example
  `purchase.reverse-receipt`). Today it would be refused `stock.document-not-found`, which misleads.
- **I4. Party and adjustment offset per line. Changed, still needed.** The revised movement row already holds each
  line's offset account and dimensions. It still needs `party` and `adjustmentAccount` (the cost-adjustment offset,
  defaulting to the offset account). For a shipment line the offset is SNI and the adjustment account is COGS.
- **I5. A value-only `price-difference` movement (A1). Still needed.**
  - The line has quantity 0, a signed value and valuation `revalue`. Through the row's paired reference it names the
    inbound line of the same stream that it revalues.
  - Provisional value: round(D × min(Q, q) / q), never below −V. It is skipped when Q = 0 or the share is 0.
  - It is dated D′ (never backdated) and exempt from the "quantity > 0" line rule.
  - Its row is what costing part B reads (C2).
- **I6. The provisional receipt. Satisfied.** No inventory change is needed. Order receipts at the order price,
  defaulted to the location's provisional unit cost (OR12), are the design doc's provisional receipt, and
  `stock.post-receipt` keeps requiring `unitCost`. Inventory's "With orders (#139)" pointers are resolved by this
  spec. Orders' opening receipt reuses the pattern of inventory's opening receipt (unreferenced offset on the same
  account).
- **I7. Partial `follows` (part B, O3). Still needed.** A sales return follows part of a shipment line. Provisionally
  it takes round(V_line × q / Q_line) of the shipment line's value by the partial-take rule, which is fine in part A1.
  In part B its actual cost is a take of the followed line's not-yet-followed (quantity, actual cost).
- **I8. Blocked items. Satisfied.** `item.blocked` refuses order receipts and shipments too (OR39).
- **I9. Protected accounts. Changed, still needed (in Finance).** Inventory's `account.uses` slot is the right
  mechanism, and Orders provides to it (*Order posting setup*). See F1.

**Finance:**
- **F1. Generic refusal for protected accounts (A1). Settled.** The final inventory spec has Finance refuse any use
  from the slot with **`account.in-use`** (args `use`, `owner`); `account.used-as-inventory` no longer exists. Orders
  adds two more uses, `grni` and `shipped-not-invoiced`, which Finance then refuses the same way with no further
  change:
  - turning direct posting back on;
  - naming them in customer and vendor posting groups, the general posting setup or tax categories.

**Costing (part B):**
- **C1. Offsets and party of adjustments. Changed, still needed.** Costing already groups adjustments by (account,
  dimension set, party), with party null until orders. What it still needs is to use the line's `adjustmentAccount`
  and `party` (I4):
  - **shipments:** COGS with the customer, never SNI;
  - **receipt reversals** (`fixed`): the inventory adjustment account, by the revised reversal rule. This was the
    price-difference account in the first draft, and it is changed to match inventory;
  - ~~**purchase returns** (`fixed`): the inventory adjustment account~~ **purchase returns** (`fixed`): the
    price-difference account with the vendor, see the erratum below (#919);
  - **`revalue` lines:** the price-difference account with the vendor.

  **Erratum to C1, 23 Dec 2026 (#919, decided by the orchestrator): what costing changes on a purchase return is a price difference
  with the vendor.** C1 put a return's base cost on the adjustment account, and `manufacturing.md` (*A revaluation of a layer*, MF112)
  puts its share of a late cost on the price-difference account with the vendor. Taken apart, goods returned after an invoice at a
  higher price would get the same amount on each account with opposite signs, although nothing is open (OR208). Now:
  1. **One account.** Everything a `cost.adjust` entry changes on a purchase return, its base cost and its share of late
     costs, goes to the item's price-difference account (4020 in the Estonian pack), but for what point 3 says.
  2. **The party is the vendor the goods went back to,** never the carrier who invoiced the freight. This is also so when the
     return takes from a layer another vendor delivered.
  3. **What stays on the adjustment account:** the difference made when the return is posted, because the stock holds less
     than the goods are worth (*Returns (O3)*), and everything on a receipt reversal. When the base cost of that return is then
     found, costing first clears what the posting put on the adjustment account; only the rest goes to the price-difference account
     (OR215). A share of a late cost clears nothing: it is no part of that difference.
  4. **What was posted comes back out of the account it was posted to.** When the return is reversed or the late cost credited,
     costing reads the account and party from what it posted, and does not work them out again. So in books from before this change an old
     share, or an old base adjustment, leaves the adjustment account, and the price-difference account does not move. Nothing
     is migrated, and nothing is corrected by itself. When a return has shares on both accounts and a credit takes back only
     some of them, the newest share goes first (OR216): a credit names the receipt line, not the freight invoice.
  5. **Average items: only a late cost after the return has a share for it.** An average return leaves at its receipt value and has no
     adjustment, on purpose: freight that was in the pool before stays with the goods that are left (OR211).
  6. **Open, not covered here.** (a) An average item, the freight, the return, then the freight credited: the return had none of the
     freight and takes its part of the credit. The −1.50 on 4020 (V1) is accepted for now; that stock then stands at
     15.50 and not at 14.00 is another fault. (b) Whether goods that were never invoiced should take a share of the invoice difference of
     the others (OR209 follows the formula as it is).

  10 at 2.00 from V1 (GR-5), late-cost rule 2. A return is 3 of them; freight is 5.00 on GR-5 from the carrier V4. In OR210,
  10 more at 3.00 come from V3 (GR-6). The results are the same whether costing keeps up or is behind.

  | # | Item | Steps | Result |
  | --- | --- | --- | --- |
  | OR207 | FIFO | (a) The return and the freight, in either order (MF112). (b) Then the return reversed; or the return, its reversal, then the freight. (c) (a), then the freight credited. (d) The return, the freight, the reversal, the credit | (a) 4020 +1.50 (V1), 4000 0.00, 4020 with V4 0.00, stock 17.50. (b) 4020 0.00, stock 25.00. (c) 4020 0.00, stock 14.00. (d) 4020 0.00, stock 20.00 |
  | OR208 | FIFO | V1 invoices the 10 at 2.50, then the return. (b) Then the return reversed. (c) The invoice, and the freight before or after the return | The return is posted at 7.50; the layer gives 6.00 and a share of 1.50, so costing posts nothing. 4000 and 4020 0.00, stock 17.50. (b) 0.00 on both, stock 25.00. (c) 4020 +1.50 (V1), stock 21.00 |
  | OR209 | FIFO | The return, then V1 invoices the other 7 at 2.50 | The 3.50 is shared over the layer's 10: 4020 +1.05 (V1), 4000 0.00, stock 16.45 |
  | OR210 | FIFO | (a) The return to V1 and 4 of GR-6 to V3; the freight, and 10.00 on GR-6. (b) 12 issued first, so that GR-5's layer is empty; the return. (c) (b), then the freight on GR-6. (d) (b) or (c), then the return reversed | (a) 4020 +1.50 (V1), +4.00 (V3), stock 41.50. (b) Posted at 6.00, cost 9.00: 4020 +3.00 (V1), stock 15.00. (c) 4020 +4.50 (V1), 4000 +1.00 for the issue, stock 17.50. (d) 4020 0.00; stock 24.00 or 28.00 |
  | OR211 | Average | (a) The return, then the freight. (b) The freight, then the return. (c) (a) or (b), then the return reversed. (d) (a), then the freight credited | (a) 4020 +1.50 (V1), stock 17.50. (b) Nothing on 4020, stock 19.00. (c) 4020 0.00, stock 25.00. (d) 4020 0.00, stock 14.00 |
  | OR212 | FIFO | GR-6 as well; 8 issued; GR-5 reversed | Posted at 20.00, cost 28.00: 4000 +8.00, 4020 0.00, stock 6.00 |
  | OR213 | Average | (a) 3 at 1.00 and 1 at 100.00 received, 1 issued; the 100.00 returned. (b) 1 at 1.00 and 4 at 100.00 received, 2 issued; 3 of the 4 returned, then freight of 5.00 on the 4 | (a) Posted at 77.25: 4000 −22.75, 4020 0.00. (b) Posted at 240.60: 4000 −59.40, and the freight does not clear it. Oldest first, the freight is for the 2 issued and 2 of the returned: 4000 +2.50, 4020 +2.50 (V1); stock 0.00 |
  | OR214 | Both | PostgreSQL, books costed before this change: returns with their 1.50 of freight, with 3.00 of another layer, and of invoiced goods | Returns reversed or the freight credited: the amount leaves 4000, 4020 does not move. A second freight goes to 4020; the reversal then takes 1.50 from each |
  | OR215 | FIFO | OR213 (a)'s goods. (a) The 100.00 returned. (b) Then the return reversed. (c) (a), then freight of 5.00 on it | (a) Posted at 77.25 with −22.75 on 4000; costing finds 100.00 and clears it: 4000 and 4020 0.00, stock 2.00. (b) 0.00 on both, stock 102.00. (c) 4020 +5.00 (V1), 4000 0.00, stock 2.00 |
  | OR216 | FIFO | OR214's books, a return with 1.50 on 4000; after the change a freight of 10.00, 3.00 of it on 4020. Then 5.00 is credited and then 10.00, or the other way round | 5.00: 4020 −1.50, then 10.00: 4020 −1.50 and 4000 −1.50. The other way: 4020 −3.00, then 4000 −1.50. Stock 14.00 at the end |
- **C2. `revalue` under FIFO. Still needed.** The actual share is round(D × left / in) of the named inbound line's
  layer when costing reaches the movement, never below −left value, and it is added to that layer. Under average the
  actual equals the provisional, so "average adjustments are zero" stays true.
- **C3. Partial `follows`. Still needed** (I7).
- **C4. Scope moves. Still needed (wording).** `costing.md` *Not in this increment* still lists "invoice price
  differences, and goods received not invoiced (with orders, #139)" under increment 2. It should say that GRNI and the
  minimal price difference are in `orders.md`, and that increment 2 keeps recosting, backdating and landed costs.
  If increment 2 later spreads the consumed share into COGS per consumption (design doc), the `revalue` row must
  carry a rule version, so that replaying older movements gives the same cents.
- **C5. The close. Satisfied.** The close does not block on GRNI or SNI balances. They are legitimate open items. The
  EE month-end warning for shipped-not-invoiced goods (decision 1) is a warning, not a blocker.
- **C6. The worker. Satisfied.** `CostingService` reads movement rows only, and never order, receipt, shipment or
  return streams. Its write set is unchanged (OR188 extends COST71's check).

**Sales and Purchasing:**
- **S1. `SalesLine.supplyDate` (O2). Still needed.** It is optional, and the tax engine uses it ahead of the
  invoice's.
- **S2 (O1 purchase, O2 sales). Still needed.**
  - `PurchaseLine.account` becomes optional, and lines gain `receiptNo` and `receiptLineNo`.
  - Sales lines gain `shipmentNo` and `shipmentLineNo`.
  - Two new slots: `purchase.receipt-match` and `sales.shipment-match`.
  - `PostedPurchaseLine.receipt` is new.
- **S3 (O3). Still needed.** Standalone purchase credit memo lines gain `returnShipmentNo` and `returnLineNo`.
- **S4 (O3, new). Still needed.** `sales.post-credit-memo` gains optional `lines` for the partial credit memo
  (decision 8). This amends `standalone-credit-memos.md` and `slice-1.md` V4.

**Inventory's pilot flow.** *Bookkeeping with inventory before orders* posts goods to 4000 at the invoice and moves
them with `stock.post-receipt`. A company that switches to orders must stop it for the goods it receives through
orders, or the cost is counted twice. This is a go-live step, not a rule. The setup record could warn when
`stock.post-receipt` against the adjustment account is used for an item with open purchase order lines. That is
recommended for O1, warning `order.stock-receipt-with-open-order`.

## Not in this epic's increments

These are listed under *Increments* as deferred:
- reservations;
- drop shipment;
- blanket orders;
- the landed cost estimate;
- invoice before receipt;
- tolerances;
- order prepayments;
- order documents and designed layouts;
- credit limits.

Also not included:
- non-stock lines on orders. Services and charges are invoiced directly on the invoice;
- units of measure on order lines;
- discounts on order lines. Invoices have none today;
- non-deductible VAT as inventory cost;
- quote-to-order conversion. `sales.accept-quote` exists; an order `quoteId` is a small follow-up.

## Decisions

Decisions 1, 2, 8 and 9 were **[Villem]** questions. They were decided by best practice per Villem and logged on #194,
3 Dec 2026. The accountant confirms 1 and 9 before the first stock pilot. The others were decided by the orchestrator
on the author's recommendation.

1. **[Villem, decided] The VAT tax point of goods is the shipment.** In the Estonian pack the sales tax point is the
   earliest of delivery or payment (KMS §11(1)), and the invoice is due within 7 days (KMS §37).
   - An invoice made from shipments gives each line its shipment's date as the supply date (S1), and the line's VAT
     date follows (OR124).
   - `Localization.EE` adds a **month-end warning**, through `PeriodSlots.CloseBlockers` as a warning and never a
     blocker, for shipments in the closing month that are not yet invoiced, with their value.
   - It also adds a list, **"shipped more than 7 days ago, not invoiced"**, read from `sales.shipped-not-invoiced` by
     shipment date.
   - The core carries dates only.
2. **[Villem, decided] The minimal price difference is accepted for O1–O3.** The share for stock still on hand goes
   to inventory, and the rest to the price-difference account with the vendor as party. Recosting the consumed share
   into COGS per consumption (design doc) is revisited with costing increment 2 (C4).
3. **Decided: no over-receipt tolerance.** A receipt above the outstanding quantity is refused, and suggests changing
   the order. A per-vendor tolerance comes later if pilots ask.
4. **Decided: SNI is kept at provisional value.** Cost adjustments of shipments go to COGS, so SNI always equals the
   shipments not invoiced.
5. **Decided: a new module, `NewDay.Modules.Orders`,** with slots and contributors on the existing invoice commands
   (ADR 0033).
6. **Decided: no reservations in this epic.** Availability is a read, and stock goes to the first shipment that posts.
   The order intake agent checks availability before releasing an order.
7. **Decided: returns do not reopen the order quantity.** A replacement is a deliberate order change.
8. **[Villem, decided] The partial credit memo for returned goods comes in O3.** `sales.post-credit-memo` with
   `lines` (S4, OR156) credits named quantities of a New Day invoice and refers to it (KMS §37).
9. **[Villem, decided] Estonian pack accounts:**
   - 2110 *Saabunud arveteta kaubad* (GRNI, no direct posting);
   - 1510 *Lähetatud arveteta kaubad* (SNI, no direct posting);
   - 4000 *Kaubad, materjal ja teenused* for COGS and price differences.

   The accountant confirms them before the first stock pilot.
10. **Decided: approval of orders and of price variances is by policy**, with no approval state on the order. The
    handlers expose derived policy facts, `order.netTotal` on `purchase.issue-order` and `invoice.maxPriceVariancePct`
    on `purchase.post-invoice`, in O1 if the kernel's policy context allows. Otherwise they come in the next increment,
    and OR64 waits for them.
    **Since #566** ([policy-order-totals](policy-order-totals.md)), `order.netTotal` on `purchase.issue-order` is
    delivered as `derived.netTotal`, also on `purchase.create-order`, `purchase.change-order`, `sales.create-order`,
    `sales.change-order` and `sales.release-order` (policy-order-totals decision 10). `invoice.maxPriceVariancePct` on
    `purchase.post-invoice`, and so OR64's conditional policy, still wait; they can now be built as facts on that
    command.
11. **Decided: an invoice before its goods is not matched in O1.** The invoice-matching agent keeps it in the queue
    until the receipt posts. "Invoiced not received" (a GRNI debit per order line, cleared by the receipt) is added
    when a pilot needs it.
12. **Decided: order numbers are drawn at creation.** `PO` and `SO` are not gapless, so gaps from cancelled drafts are
    fine.
13. **Decided: the purchase price default is the location's provisional unit cost**, the design doc's "last known
    cost". Price lists come with Finance's price list work.

## Labels

| Member | en | et |
| --- | --- | --- |
| `purchase.create-order` | Create purchase order | Loo ostutellimus |
| `purchase.issue-order` | Issue purchase order | Saada ostutellimus |
| `purchase.post-receipt` | Post purchase receipt | Konteeri kauba vastuvõtt |
| `purchase.reverse-receipt` | Reverse purchase receipt | Tühista kauba vastuvõtt |
| `purchase.post-return-shipment` | Post return to vendor | Konteeri tagastus hankijale |
| `sales.create-order` | Create sales order | Loo müügitellimus |
| `sales.release-order` | Release sales order | Kinnita müügitellimus |
| `sales.post-shipment` | Post shipment | Konteeri lähetus |
| `sales.reverse-shipment` | Reverse shipment | Tühista lähetus |
| `sales.post-return-receipt` | Post customer return | Konteeri kliendi tagastus |
| `order.set-posting-setup` | Set order posting setup | Määra tellimuste konteerimine |
| `outstanding` | Outstanding | Täitmata |
| vendor (every field, text and message) | Vendor | Hankija (never *tarnija*; operations-web.md decision 11) |
| GRNI | Goods received not invoiced | Saabunud arveteta kaubad |
| SNI | Shipped not invoiced | Lähetatud arveteta kaubad |
| `purchase.over-receipt` | Only {outstanding} of this line is still expected: {ordered} ordered, {received} received. | Sellelt realt oodatakse veel ainult {outstanding}: tellitud {ordered}, vastu võetud {received}. |
| `purchase.receipt-over-invoiced` | Only {notInvoiced} of this receipt line is not yet invoiced. | Sellest vastuvõtu reast on arveta veel ainult {notInvoiced}. |
