# Modules.Orders (`src/NewDay.Modules.Orders`)

> Purchase orders, purchase receipts and the matching of purchase invoices to receipts (increment O1, "procure to pay
> with stock"); sales orders, shipments and the matching of sales invoices to shipments (increment O2, "order to
> cash"). A receipt puts stock on hand through Inventory's posting API and credits goods received not invoiced
> (GRNI) at the order's price; a purchase invoice line that names a receipt line clears GRNI instead of naming an
> account, and the price difference's share still on hand moves to stock. A shipment takes stock out at average cost
> into shipped not invoiced (SNI); a sales invoice line that names a shipment line moves its share of SNI to the cost of
> goods sold. People use it through the generated web pages, agents through MCP. It depends on Finance, Purchasing,
> Sales and Inventory and the kernel; none of them references it (Purchasing, Sales and Inventory declare the slots it
> fills). Increment O3 adds returns: return shipments to vendors (`PRT-n`) with the vendor's credit memo matched to
> the return lines, return receipts from customers (`SRT-n`), and the partial credit memo of a sales invoice.

**Specs:** [orders](../../specs/orders.md) (O1, O2 and O3 rows; the O2 and O3 answers are on #194);
[manufacturing](../../specs/manufacturing.md) "Changes to other specs" (standard items, M1);
[price-rules](../../specs/price-rules.md) (#549, the `sales.price` and `purchase.price` decision rules). **ADRs:**
[0033 orders](../../adr/0033-orders.md), [0041 replaceable decision rules](../../adr/0041-replaceable-decision-rules.md).
**Reference:** [commands and events](../reference/orders.md) (generated).

## Concepts

- **Order posting setup** — per product posting group: the GRNI account, the shipped-not-invoiced account (O2), the
  cost-of-goods account (O2) and the price-difference account. GRNI and shipped-not-invoiced must be held accounts
  (no direct posting), and each is fixed once set: a later setup that names another one is refused
  `order.account-locked`.
- **Purchase order** — vendor, currency, location, lines (item, location, quantity, unit price, dimensions); status
  `draft` → `issued` → `closed` or `cancelled`. Every change is a new **version**; issuing records the issued version,
  and the record shows `changedSinceIssue`.
- **Purchase receipt** — posted against an issued order (`GR-n`); each line takes a quantity of an order line into a
  bin/lot/serials of its location. Over-receipt is refused (`purchase.over-receipt`, arg `outstanding`).
- **Opening receipt** — `opening` true: a receipt of goods that came from the old system; it posts the stock and GRNI
  lines plus a pair that turns the unreferenced opening balances of the inventory and GRNI accounts (from the
  migration journal) into referenced ones, so the setup warnings clear (OR40).
- **Match** — an invoice line names `receiptNo` and `receiptLineNo`. C is the receipt line's take for the quantity
  (C = round(V × q / Q, 2) of what is not yet invoiced, the last take gets the rest); D = A − C is the price difference.
- **Sales order** — customer, currency, location, lines (item, location, quantity, unit price, optional tax category,
  requested date, dimensions); status `draft` → `released` → `closed` or `cancelled`; versions as on the purchase side
  (`changedSinceRelease`). Customer and currency lock once anything was shipped.
- **Shipment** — posted against a released order (`SH-n`); each line ships a quantity of an order line from a
  bin/lot/serials of its location, valued at the stream's average cost. Over-shipment is refused
  (`sales.over-shipment`, args `ordered`, `shipped`, `requested`, `outstanding`).
- **Shipment match** — a sales invoice line names `shipmentNo` and `shipmentLineNo`. Its take is the same rule as a
  receipt's: round(V × q / Q, 2) of what is not yet invoiced, the last take gets the rest. There is no price
  difference: revenue is the invoice's, cost is the shipment's.
- **Return shipment** (O3) — goods sent back to a vendor against receipt lines (`PRT-n`). The uninvoiced part u =
  min(q, not invoiced) is valued at the receipt line's GRNI take; the invoiced rest at the take of what the line's
  invoices hold less what earlier returns took of it. GRNI is debited by both: GRNI = receipts not invoiced − returns
  not credited. The invoiced part waits for the vendor's credit memo (`purchase.post-standalone-credit-memo` with lines
  naming `returnShipmentNo` and `returnLineNo`), whose take of the return line's not-credited (quantity, value)
  clears it.
- **Return receipt** (O3) — goods back from a customer against shipment lines (`SRT-n`), at the take of the shipment
  line's not-yet-returned (quantity, value). The uninvoiced part credits SNI by the line's SNI take, the invoiced rest
  credits COGS, both with the customer as party. The money goes back by a credit memo naming the return.
- **Outstanding** — ordered − received (shipped), 0 when closed. A return does not reopen it; a replacement delivery is
  a new order line.

Closing entries (#71): the GRNI reconciliation reads the GRNI account with closing entries included; it is a balance
sheet account, which a year-end close never posts to ([year-end close](../../specs/year-end-close.md)).

## Streams and state

| Stream | State | Fold |
|---|---|---|
| `order-posting-setup/{company}:{group}` | `OrderPostingSetupState` (versioned) | `OrderSetupHandlers.Apply` over `order.posting-setup-set` |
| `purchase-order/{company}:{no}` | `PurchaseOrderState`: header, lines with received quantities, status, versions | `OrderFolds.Order` |
| `purchase-receipt/{company}:{no}` | `PurchaseReceiptState`: order, vendor, date, lines with invoiced quantity and value, returned quantity and the returned invoiced (quantity, value), the standing returns, `ReversedOn` | `OrderFolds.Receipt` (also folds `purchase.receipt-invoiced`, `purchase.receipt-invoice-credited`, `purchase.receipt-return-posted` and `-reversed`) |
| `purchase-return/{company}:{no}` (O3) | `PurchaseReturnState`: vendor, date, lines with the not-credited (quantity, value) and each credit memo's credits, `ReversedOn` | `OrderFolds.PurchaseReturn` |

| `sales-order/{company}:{no}` | `SalesOrderState`: header, lines with shipped and closed quantities, status, versions | `SalesOrderFolds.Order` |
| `sales-shipment/{company}:{no}` | `SalesShipmentState`: order, customer, currency, date, lines with value, takes per invoice (a partial credit leaves one take of what the invoice still holds), returned (quantity, value), the standing returns, `ReversedOn` | `SalesOrderFolds.Shipment` (also folds `sales.shipment-invoiced`, `sales.shipment-invoice-credited`, `sales.shipment-return-posted` and `-reversed`) |
| `sales-return/{company}:{no}` (O3) | `SalesReturnState`: customer, date, lines with the quantity credited memos named, `ReversedOn` | `SalesOrderFolds.SalesReturn` |

Synchronous rows: `order-account-uses/{company}` (the accounts a setup named, for Finance's `account.uses`) and
`purchase-order-invoiced/{company}:{order}` (invoiced quantity per order line, from the receipt-invoiced events), and
`sales-order-invoiced/{company}:{order}` (the same for sales, per invoice, from the shipment-invoiced and credited
events).
List indexes: the order lists, the open order lines, the receipt and shipment lists, received-not-invoiced and
shipped-not-invoiced (per company and per party), returned-not-credited and the return lookups (O3), the availability indexes (stock, open sales lines, open purchase
lines per item and location), and the lookups below. For Planning (#492): `orders.purchase-open-item-lines`
(`OrderStreams.OpenItemLineIndex`), one entry per item line of a draft or issued purchase order with an outstanding
quantity, partition `{company}|{item}|{location}` (`OpenItemLinePartition`), the line number last in the key.
`orders.sales-open-item-lines` (`OrderStreams.SalesOpenItemLineIndex`) is the same for sales: one entry per item line
of a released sales order with an outstanding quantity, in the same partition, keyed by requested date (else order
date), order number and line. A change, close, cancel or reopen moves the entry; it rebuilds on replay and backfills
on first use like every list index.

## Commands

### Setup

- `order.set-posting-setup` (scope `inventory.setup`) — checks the accounts exist, the held ones allow no direct
  posting (`order.account-allows-direct-posting`), GRNI and shipped-not-invoiced differ (`order.accounts-same`), and a
  used GRNI account stays. Emits `order.posting-setup-set`.

### Purchase orders (scope `purchase.order`)

- `purchase.create-order` — draws `PO-n` (series `PO`, not gapless); a line without a unit price is priced by the
  company's `purchase.price` rule (see *Prices on order lines*), whose built-in answer is the average unit cost on hand
  at its location (stock value / quantity, 6 decimals), converted at the order date's rate into the order currency, and
  none when nothing is on hand or there is no rate; no price after the rule is `purchase.unit-price-required` (args
  `item`, `location`, and `rule` when a bound rule gave none; one en/et template whose optional part adds "; the price rule
  {rule} gave none", so without a binding the text is unchanged); version 1, `draft`. It keeps `sourceRef` (planning P3:
  `PLN-n` for an order an accepted proposal set created) in its event, state and record; more than 50 characters is
  `purchase.source-ref-invalid` (arg `max`, erratum PE33).
- `purchase.change-order` — optimistic on `expectedVersion` (`purchase.order-version-conflict`); on an order with
  receipts the vendor and currency lock, received lines keep item and location and cannot drop below received or be
  removed. A new version.
- `purchase.issue-order` — records the issued version; an unchanged issued order is refused
  `purchase.order-already-issued`. Approval is by policy (OR64: an unconditional `ApprovalRequired` policy for agents).
- `purchase.cancel-order` (reason) — only an order that never had a receipt, even a reversed one
  (`purchase.order-has-receipts`, suggestion `purchase.close-order`). Final.
- `purchase.close-order` (reason) / `purchase.reopen-order` — close stops expecting the outstanding quantity of an
  issued order (a draft is refused `purchase.order-not-issued`, suggesting `purchase.cancel-order`); reopen is its
  compensating command and refuses an order that is not closed (`purchase.order-not-closed`).

### Receipts (scope `purchase.receive`)

- `purchase.post-receipt` — draws `GR-n`; checks the order is issued and each line's outstanding quantity; posts the
  stock movement (kind `purchase-receipt`, valuation `stated`, party the vendor, adjustment offset the inventory
  setup's adjustment account) through `StockPostings.Inbound`. Entry: inventory +V per item/location, GRNI −V per
  receipt line (party vendor, the line's dimensions). Emits `purchase.receipt-posted` and `purchase.order-received`.
- `purchase.reverse-receipt` (reason) — the compensating command: refused while any invoice takes from it
  (`purchase.receipt-invoiced`, suggesting `purchase.post-credit-memo`), when already reversed, or dated before the
  receipt. The stock leaves through `StockPostings.ReverseInbound`, fixed to the original movement, at what the stock
  can give back (v′, which average cost may cap below V). Entry under the receipt number on the reversal date: GRNI +V
  per (account, dimensions) with the vendor as party, inventory −v′ with the stock reference, and V − v′ to the
  adjustment account. An opening receipt's reversal also posts its unreferenced pair back at V: inventory +V and GRNI
  −V, both without references. Emits `purchase.receipt-reversed` and `purchase.order-receipt-reversed`. No number is
  drawn. `stock.reverse` of a receipt number is refused
  `stock.reverse-through-source` naming this command.

`item.availability` shows `reservedForProduction` (the stock stream's reserved total, manufacturing I-M8): available =
on hand − reserved for production − on sales orders. A shipment or purchase return takes only what is available
(`stock.reserved`).

A receipt line's `lotAttributes` (manufacturing I-M7) go to Inventory's inbound line, which requires them for a new
lot of an item that declares attributes and refuses a conflict with an existing lot's.

### Invoices matched to receipts (Purchasing's commands)

Orders fills `PurchasingSlots.ReceiptMatch`: it checks receipt found, not reversed, same vendor and currency, line
found, quantity not over-invoiced (running remainders across the invoice's lines) and the price-difference account
not blocked (`account.blocked` on `lines[i].receiptNo`, arg `account`), and answers per line the GRNI
account, the price-difference account and C. Purchasing posts GRNI +C and price difference D. Three contributors then
add, in the same commit:

- `InvoiceContributor` (`purchase.post-invoice`) — `StockPostings.Revalue` of the receipt lines: the share of D for
  what is still on hand (round(D × min(Q, q) / q, 2), where Q is what the invoice's earlier lines left of the
  stream's units on hand; dated the later of the invoice date and the stream's last movement, a closed period there
  refused with inventory's period error) moves from price difference to inventory; emits `purchase.receipt-invoiced`.
  The take records C, A, D and the share.
- `CreditMemoContributor` (`purchase.post-credit-memo` of a matched invoice) — gives back the take the receipt
  recorded (its C, which a credit memo reversal may have corrected, so GRNI equals receipts not invoiced); the share
  leaving stock has the opposite sign of the invoice's share and at most its magnitude (a credit memo never moves
  more out of stock than its invoice moved in); emits `purchase.receipt-invoice-credited`. After a return whose invoiced
  units the vendor credited, the take goes back less those units (review MJ1, as m6 on the sales side): the returned,
  invoiced quantity beyond what the line's other invoices hold, its C of this invoice's takes and its A by the
  partial-take rule (the last exact). The line records them (`ReturnedQuantity`, `ReturnedValue`, and their C as
  `ReturnedCleared`, #605) and the fold lowers `ReturnedInvoicedQuantity`/`Value` by them, so the invoiced quantity never
  goes negative. The memo still credits the invoice's whole A, so what the vendor credited twice stays as the price
  difference (D = A − C). The receipt records each give-back (`PurchaseReceiptState.CreditBacks`: quantity, A, share,
  returned quantity, A and C). A take a memo's reversal recorded counts whole (its kept and left-out units at
  `Cleared + ReturnedCleared`), and what is left out is worked out from the line's returned, invoiced quantity now, not
  from a fixed count (#605): once the return and its credit are reversed, a new memo gives every unit back at the full C.
  A take recorded before #605 (left-out units but no `ReturnedCleared`) keeps the #593 behaviour: the memo gives back
  its kept units at their C and leaves the same returned units out again.
- `CreditMemoReversalContributor` (`purchase.reverse-credit-memo` of that credit memo) — takes exactly the recorded
  give-back again (a receipt row stored before O3 and never rebuilt has none: O2 gave each line back whole), recomputes C
  and emits `purchase.receipt-invoiced` with the original invoice number on the reversal date. A give-back that left
  returned units out moves at most its own share back into stock, and the receipt records the take at the kept units' A.
  The take remembers the returned units it leaves out (`ReceiptTake.ReturnedQuantity`/`Value`, and their C as
  `ReturnedCleared`, carried from the give-back on the `purchase.receipt-invoiced` line, #605) and the fold raises
  `ReturnedInvoicedQuantity`/`Value` by them again, so reversing the memo is undo (#593): a later credit memo of the
  same invoice gives back the same kept units and leaves the same returned units out, and `InvoicedQuantity`/`Value`
  count a take's left-out units with its own.
  A line the memo gave nothing back to (all its invoiced units returned and credited) emits a line of quantity 0 that
  carries the price difference and the returned units left out; it records a take of 0 kept units that leaves them
  out (#593). Lines of quantity 0 with nothing returned are not emitted.

A GRNI correction (C as recomputed minus C as posted) goes against the price-difference account.

**Costing (part B, #141, spec costing "Movements from orders").** The order movements are costed like the stock
documents: a purchase receipt is `stated`, its reversal `fixed` (adjusted against the item's adjustment account), a
shipment `outbound` and its reversal `follows` (adjusted against the movement's cost-of-goods account, dimensions and
customer), and the invoice's `revalue` line carries D (`StockMovementLine.Difference`, passed by `StockPostings.Revalue`)
so a FIFO item's actual share is round(D × left / in) of its receipt line's layer, against the price-difference
account with the vendor. FIFO items are allowed: the planned refusal `order.fifo-not-available` was never raised and is
lifted (orders C2).

### Sales orders (scope `sales.order`)

- `sales.create-order` — draws `SO-n` (series `SO`, not gapless); checks customer (`customer.not-found`,
  `customer.blocked`), currency, location, items, quantities and prices as on the purchase side, and an optional tax
  category (`tax.category-not-found`); the product posting group comes from the item. `unitPrice` is optional: a line
  without one is priced by the company's `sales.price` rule (built-in: none), and a line still without a price is
  refused `sales.order-unit-price-required` (`lines[i].unitPrice`, arg `item`, and `rule` when a bound rule gave none),
  before `sales.order-unit-price-invalid`. Version 1, `draft`.
- `sales.change-order` — optimistic on `expectedVersion`; after a shipment the customer and currency lock, shipped
  lines keep item and location and cannot drop below shipped (`sales.order-quantity-below-shipped`) or be removed.
- `sales.release-order` — records the released version; an unchanged released order is refused
  `sales.order-already-released`.
- `sales.cancel-order` (reason) — only an order that never shipped, even a reversed shipment
  (`sales.order-has-shipments`, suggestion `sales.close-order`). Final.
- `sales.close-order` (reason) / `sales.reopen-order` — close stops expecting the outstanding quantity of a released
  order (a draft is refused `sales.order-not-released`, suggesting `sales.cancel-order`); reopen refuses an order that
  is not closed (`sales.order-not-closed`).

### Reads ahead (#786)

Creating an order names the company, the party, the header's location and every line's item before it reads them
(`OrderRules.PrefetchOrder`), and posting a receipt or a shipment the lines' items, locations and stock streams once the
order is read (`StockPostings.Prefetch`), so that they are loaded together; `StockPostings.Revalue` names the items and
stock streams of a matched invoice's price differences
([ADR 0047](../../adr/0047-prefetch-hint.md)). Hints only: reads, refusals and results are the same.

### Prices on order lines (price rules, #549)

Orders declares two **decision rules** (`OrderSlots.SalesPrice` `sales.price`, `OrderSlots.PurchasePrice`
`purchase.price`; chained, `IModuleBuilder.DecisionRule`), so each is also an extension point. A company keeps the
built-in rule or binds a named provider with `rule-binding.set` (person only). The records are public sealed records:
`SalesPriceRequest` (company, customer, item, quantity, location, order date, requested date, order currency, base
currency) → `SalesPriceAnswer(UnitPrice?)`, and `PurchasePriceRequest` (the same with vendor and expected date, plus
`StockUnitCost` and `StockUnitCostInCurrency`) → `PurchasePriceAnswer(UnitPrice?)`. No personal data and no unit.

- **Built-in rules.** `sales.price` gives no price. `purchase.price` passes `StockUnitCostInCurrency` through: the
  defaulter computes today's stock figures into the request (the stock position read, the rate read only with stock,
  the command's raw currency), so an unbound company's purchase orders price exactly as before.
- **Check** (`OrderPriceRules`, every non-built-in result): a negative price, then more than 6 significant decimals,
  refuse the command `kernel.rule-result-invalid`; null passes (no price). Provider failures refuse it with the kernel's
  `kernel.rule-provider-failed` / `kernel.rule-provider-missing`; there is no fallback.
- **Defaulters** `SalesOrderPriceDefaulter` and `PurchaseOrderPriceDefaulter` run on the create and change commands and
  decide each line: (a) on a change, an existing line with no price or its stored price (numerically) keeps the stored
  price and is not asked; on sales only while its item, location and the order currency are unchanged. Its stored
  `priceRule` is kept unless the item or the order currency changed. (b) a line without a price that the handler can
  accept (item line, item and location codes, sales quantity > 0, the company exists, a change's order open) asks the
  rule with `reads.Provide`; `priceRule` = the bound provider's name when the binding (`rule-binding/{company}:{slot}`,
  read only then) names one other than `built-in`. (c) anything else keeps its price and gets `priceRule` null. A
  `priceRule` the caller sent is always overwritten. Simulate and execute run the same defaulters; the form shows the
  filled price and marker from the simulated event.
- **`priceRule`** (`[Hidden]` on `SalesOrderLineInput` / `PurchaseOrderLineInput`, an init property on `SalesOrderLine`
  / `PurchaseOrderLine`, so on the events and states, and a `[Hidden]` member of the four order line read rows, which the record view shows as the marker under the unit
  price). Null without a
  bound provider, so unbound line records equal the earlier ones. A replayed decided command has the price explicit and
  loses the marker (price-rules decision 9).
- **Agents.** The four order tools say "Leave `unitPrice` out to let the company's price rule set it; an explicit price
  always wins." The module skill `src/NewDay.Modules.Orders/skill.md` (shipped with the output) tells an agent to leave
  the price out, give one only from the person or a source document, never send `priceRule`, and ask the person
  rather than guess on a `unit-price-required` refusal.

Unknown, cancelled and closed orders are refused `sales.order-not-found`, `sales.order-cancelled` and
`sales.order-closed` (suggesting `sales.reopen-order`) on every command that names one.

### Shipments (scope `sales.ship`)

- `sales.post-shipment` — draws `SH-n`; checks the order is released, the lines (`sales.order-line-not-found`,
  `sales.order-too-many-lines`, over-shipment cumulative over the shipment's lines, suggesting `sales.change-order`)
  and the order posting setup of each item's group (`order.setup-missing` on `lines[i].orderLineNo`); takes the stock
  out through `StockPostings.Outbound` (kind `shipment`, valuation `outbound`, party the customer, the order
  line's dimensions, cost adjustment to the setup's cost-of-goods account). Entry: inventory −V per
  item/location/stock, SNI +V per (account, dimensions) with the customer as party. Emits `sales.shipment-posted` and
  `sales.order-shipped`.
- `sales.reverse-shipment` (reason) — the compensating command: refused when not found, already reversed, dated before
  the shipment, or while any invoice takes from it (`sales.shipment-invoiced`, arg `invoices`, suggesting
  `sales.post-credit-memo`). Stock comes back through `StockPostings.ReverseOutbound` at each line's own value; entry
  under the shipment number on the reversal date: inventory +V, SNI −V. Emits `sales.shipment-reversed` and
  `sales.order-shipment-reversed`. `stock.reverse` of a shipment number is refused `stock.reverse-through-source`.

### Invoices matched to shipments (Sales' commands)

Orders fills `SalesSlots.ShipmentMatch`. In order, per line: shipment found (`sales.shipment-not-found`), not reversed,
same customer and currency (`sales.shipment-customer-mismatch`, `sales.shipment-currency-mismatch`, on
`lines[i].shipmentNo`), line found (`sales.shipment-line-not-found`), the line's product group is the shipped item's
(on `lines[i].productGroup`), quantity not over-invoiced (cumulative across the invoice's lines,
`sales.shipment-over-invoiced`, args `notInvoiced`, `requested`) and an order posting setup. The answer gives the
shipment's posting date, which is the line's supply date when it gives none. Sales posts revenue and tax as on any
line. Three contributors add, in the same commit:

- `ShipmentMatching.InvoiceContributor` (`sales.post-invoice`) — the takes in line order; entry under the invoice: COGS +take
  (the setup's current cost-of-goods account, the invoice line's dimensions) and SNI −take (the shipment line's
  dimensions, customer as party). Emits `sales.shipment-invoiced`.
- `ShipmentMatching.CreditMemoContributor` (`sales.post-credit-memo` of a matched invoice) — gives back exactly the takes the
  invoice recorded; emits `sales.shipment-invoice-credited`.
- `ShipmentMatching.CreditMemoReversalContributor` (`sales.reverse-credit-memo` of that credit memo) — takes again under the
  original invoice number on the reversal date (refused on `creditMemoNo` if the shipment was reversed or the
  quantity was invoiced since); emits `sales.shipment-invoiced`.

### Returns to vendors (O3, scope `purchase.receive`)

- `purchase.post-return-shipment` — draws `PRT-n` (series `PRT`, not gapless). Per line, in order: receipt found, not
  reversed and of the command's vendor (`purchase.receipt-not-found`, `purchase.receipt-reversed`,
  `purchase.return-vendor-mismatch` on `lines[i].receiptNo`), line found, serials the receipt line received
  (`purchase.return-serial-not-received`), and at most what was received and not returned
  (`purchase.over-return`, args `received`, `returned`, `requested`; cumulative over the return's lines). A blocked
  vendor is allowed. The stock leaves through `StockPostings.OutboundFixed` (kind `purchase-return`, valuation `fixed`,
  paired to the receipt's movement line, capped at what the stream holds; bin and lot default to the receipt line's).
  Entry: inventory −v per stock (v capped at what the stream holds), GRNI +(uv + iv) with the vendor as party, and the
  cap difference (uv + iv) − v to the adjustment account the receipt line recorded (the inventory setup's adjustment
  account when the receipt posted), without party. Emits `purchase.return-shipment-posted` (return stream) and `purchase.receipt-return-posted`
  (each receipt stream, so concurrent returns serialise on the receipt).
- `purchase.reverse-return-shipment` (reason) — refused when not found, already reversed, dated before the return, or
  while a vendor credit memo is matched to it (`purchase.return-credited`, suggesting `purchase.reverse-credit-memo`).
  Stock comes back through `StockPostings.ReverseOutbound`; the entry is the return's negated. A receipt with standing
  returns cannot be reversed (`purchase.receipt-returned`, suggesting this command), and an invoice cannot be credited
  while an invoiced return of its receipt lines is not yet credited by the vendor (`purchase.receipt-returned` on
  `invoiceNo`, suggesting `purchase.post-standalone-credit-memo`; review m1). Explain names the return and its line on
  a vendor credit memo's GRNI line (review m3).
- The vendor's credit memo: `ReceiptMatching.Provider` answers return lines too (not found, reversed, other vendor,
  line, currency, `purchase.return-over-credited` with arg `notCredited`); Cleared is the take of the return line's
  not-credited (quantity, value), the difference to the price-difference account. `StandaloneCreditMemoContributor`
  emits `purchase.return-shipment-credited` per return; the credit memo's reversal emits
  `purchase.return-shipment-credit-reversed` with exactly what that memo took. An invoice cannot name a return line
  (`purchase.return-line-not-allowed`, Purchasing).

### Returns from customers (O3, scope `sales.ship`)

- `sales.post-return-receipt` — draws `SRT-n` (series `SRT`). Per line: shipment found, not reversed and of the
  command's customer (`sales.return-customer-mismatch` on `lines[i].shipmentNo`), line found, serials the shipment
  shipped (`sales.return-serial-not-shipped`), at most what was shipped and not returned (`sales.over-return`, args
  `shipped`, `returned`, `requested`). Stock comes in through `StockPostings.Inbound` with `Follows` the shipment's
  movement line (kind `sales-return`, valuation `follows`, adjustment account COGS). Entry: inventory +v, SNI −uv and
  COGS −iv with the customer and the shipment line's dimensions. Emits `sales.return-receipt-posted` and
  `sales.shipment-return-posted`.
- `sales.reverse-return-receipt` (reason) — refused when not found, already reversed, dated before, or while a credit
  memo names it (`sales.return-credited`, suggesting `sales.reverse-credit-memo`). Stock leaves through
  `StockPostings.ReverseInbound` (`fixed`), SNI and COGS are given back, and what the stock no longer holds (the cap
  difference) goes to the item's inventory adjustment account; the stock movement itself carries the COGS account, where a later
  change of its cost goes. A shipment with standing
  returns cannot be reversed (`sales.shipment-returned`). The refusal `sales.return-credited` names the credit memos
  (arg `creditMemos`); each return line keeps its credits per memo.
- Credit memos of shipment-matched invoices (Sales S4, as amended by review M1/M2): `ShipmentMatching.CreditMemoContributor`
  handles each memo line on a shipment line. A line naming a return credits that return line (of the invoice line's
  shipment line, at most its invoiced quantity not yet credited, `sales.return-not-of-invoice`). A line naming none
  first credits the shipment line's returned, invoiced units not yet credited, in return-number order. Both emit
  `sales.return-receipt-credited` and move no SNI or COGS. The rest of a partial memo is a price allowance: nothing
  moves and the goods stay invoiced. The rest of a full memo goes back to SNI (`sales.shipment-invoice-credited`, one
  line per shipment line): the whole rest exactly at what the invoice holds less the returned, invoiced units when it
  is the line's only invoice (m6), spread over the invoice's takes so each keeps its COGS account and dimensions (one
  event line per shipment line, COGS account and dimensions). Memo lines naming a return are handled first, then the
  others are attributed to what is left (review m-d). The shipment records what each memo gave back
  (`SalesShipmentState.CreditBacks`, with each give-back's COGS account and dimensions, review m-c), so the memo's
  reversal takes exactly that again under the same account and dimensions and gives the return lines back their credits
  (`sales.return-receipt-credit-reversed`); an allowance's reversal moves no SNI. Legacy fallback (review m-a): O2's
  events carry the credit memo number, so replay builds `CreditBacks` for O2 memos; only a shipment row stored before
  O3 and never rebuilt lacks the record. Such a full O2 memo credited no return and no invoice line and gave every line
  back in full, so its reversal takes the memo's lines again as they are.

### Costing of returns (O3, spec costing "Movements from orders")

A purchase return is costed `fixed` to its receipt line, at min(its own value, the pool value) for an average item
(review B1), so the average adjustment is 0; a sales return `follows` its shipment line for a part
(OR155): its actual cost is the take of the shipment line's not-yet-followed (quantity, actual), recorded as
`CostFollowed` deltas in the cost stream. Reversing a sales return (`fixed` to a `follows` line in the same stream)
gives that share back. No `cost.adjust` reads or writes a return stream (OR188).

## Standard items (manufacturing M1, #150)

A standard item's stock takes the value rule of Inventory (round(Q × s)); what a document is worth beyond it is the
purchase price variance (PPV):
- A purchase receipt line carries `StandardCost`, `PurchasePriceVarianceAccount` and `PurchasePriceVariance` (value −
  the standard value added); the PPV is posted on that account with the vendor. Its reversal gives it back exactly
  (MF43), and takes what the line moved into stock from these members (value − variance), so it reads no movement row (#922). A
  return shipment posts the rule's value minus the receipt's value as PPV with the vendor (MF48).
- A matched purchase invoice or credit memo sends a standard item's price difference to the PPV account
  (`ReceiptMatching.DifferenceAccount`), never to stock, and never through the on-hand share (MF42).
- Shipments, sales return receipts and the reversal of a shipment book a standard line's `Difference` on the inventory
  adjustment account without a party (`OrderRules.StandardDifferences`). The reversal of a sales return receipt books there the
  return's value minus what leaves the stock. It needs no `Difference` and asks for none, so it reads no movement row (#922).
- The explain of a PPV line adds the fact `order.standard` (the standard and its stream).

## Manufacturing M2 (#151)

- `PurchaseReceiptLineInput.LotAttributes` (a lot's measured attributes, passed to the stock receipt) and
  `ItemAvailabilityRow.ReservedForProduction` are declared; the reservations that fill the latter are not built yet.

## Landed-cost charges (manufacturing M3, #516)

Spec [manufacturing](../../specs/manufacturing.md) §13 (MF123–MF126, MF135, MF137, erratum E23).

- The receipt-match provider answers a charge line (`ReceiptMatchLine.Charge`): the receipt must exist and stand
  (`purchase.receipt-not-found`, `purchase.receipt-reversed` on `chargeReceiptNo`), its line must exist
  (`purchase.charge-receipt-line-not-found`); it may be another vendor's and clears no GRNI. On a credit memo the
  charges of one receipt line add up and may not exceed what is not yet credited (`purchase.charge-over-credited` on
  `lines[n].unitPrice`, args `notCredited`, `requested`).
- The contributors of `purchase.post-invoice`, `purchase.post-credit-memo` (whole invoice; refused on `invoiceNo`
  when it would over-credit), `purchase.post-standalone-credit-memo` and `purchase.reverse-credit-memo` record each
  charge as `purchase.receipt-charged` (signed amount) in the receipt stream (`PurchaseReceiptLineState.Charged`) and
  ask `StockPostings.Revalue` for a `landed-cost` revalue of the receipt's stock line with D = the signed amount and
  q = the received quantity; the provisional share (0 on FIFO and specific) moves from the price-difference account
  to stock. A standard item's charge stays on PPV and moves no stock (MF135).
- The stock ledger opens the purchase invoice or credit memo of a `landed-cost` row, as of a `price-difference` row.
- One revalue per document covers its matched takes and its charges (E36); `purchase.receipt-invoiced` lines and
  `purchase.receipt-charged` record the late-cost rule `StockPostings.Revalue` followed on the movement date (also when
  no row was written, including zero-difference and standard-item lines passed through `StockPostings.Revalue`, #528),
  and the receipt keeps each charge (`PurchaseReceiptLineState.Charges`), so a credit memo or reversal compensates with
  the original's rule (E40).
- `purchase.reverse-receipt` is refused while a line carries charges not credited
  (`purchase.receipt-charged-uncredited` on `receiptNo`, args `receipt`, `lines`; E38), and a charge on a reversed
  receipt is refused on every document, credit memos included.

## Subcontract lines (manufacturing M4, #523)

Spec [manufacturing](../../specs/manufacturing.md) §14 (MF140–MF149, MF192), errata E43–E52 and E65.

- A purchase order line has a `kind` (`item`, the default, or `subcontract`). `itemNo` is required only for item lines
  (`purchase.order-line-item-required` on `lines[i].itemNo`; the contract marks it optional). A subcontract line names
  `productionOrderNo` and `operationNo` (`purchase.subcontract-line-reference-required` on the missing one) and no item
  or location (`purchase.subcontract-line-item-not-allowed` on `lines[i].itemNo` or `lines[i].locationCode`); it keeps
  its kind, order and operation once received, and needs a unit price. Its line has an empty item and location and
  the description `{order} {operation}` by default. Create and change ask the exclusive slot
  `purchase.subcontract-link` (`OrderSlots.SubcontractLink`, declared here, provided by Manufacturing) about the
  subcontract lines they add or change (and every subcontract line, vendor only, when the vendor changes); with no
  provider each is refused `purchase.subcontract-unavailable` on `lines[i].kind`.
- `purchase.post-receipt` takes a receipt line's optional `forUnit` (item, lot, serial; E43). A subcontract line moves
  no stock: the slot checks it (purpose `receipt`), it is priced as an item line, and its receipt line carries the
  order's output item, location `""`, stock version 0, `kind`, `productionOrderNo`, `operationNo` and `forUnit`, with
  the GRNI account of the output's product group. Orders posts nothing for it (no GRNI, no stock): Manufacturing's
  contributor posts its WIP and GRNI. A receipt of only subcontract lines runs no stock plan.
  `purchase.reverse-receipt` asks the slot (purpose `receipt-reversal`, errors on `receiptNo`) and likewise leaves
  stock and GRNI of subcontract lines to Manufacturing.
- Matching: the receipt-match provider gives a subcontract receipt line the order posting setup's price-difference
  account (never a standard item's PPV), and the revalue of the matched takes leaves subcontract lines out (no stock
  to revalue); the `purchase.receipt-invoiced` and `purchase.receipt-invoice-credited` lines still carry their D, which
  Manufacturing moves into WIP.
- A landed-cost charge naming a subcontract receipt line is refused `purchase.charge-subcontract-line` on
  `lines[i].chargeReceiptNo`; an opening receipt naming a subcontract line `purchase.opening-receipt-subcontract-line`;
  a subcontract line without a unit price `purchase.subcontract-unit-price-required` (args `order`, `operation`). On a
  change a subcontract line whose order, operation, quantity or price changed is checked in full.
- `purchase.post-return-shipment` naming a subcontract receipt line is refused `purchase.return-line-not-allowed` on
  `lines[i].receiptLineNo` (MF147), before a number is drawn.
- `purchase.received-not-invoiced` rows gain `productionOrderNo` and `operationNo` (null on item lines); a subcontract
  line's row has the output item and location `""` (E52). Subcontract lines are left out of the item partitions of the
  order lists and of `item.availability`'s purchase lines.

## Lot trace party names (manufacturing M5, #524)

Fills `InventorySlots.PartyNames` (`TracePartyNames`): the customer's name for party kind customer and the vendor's
name for party kind vendor, read from their streams, so `lot.trace` rows show who received or delivered a lot.

## Policy facts (#566)

Spec: [policy-order-totals](../../specs/policy-order-totals.md); reference: [policy facts](../reference/policy-facts.md).
`OrderPolicyFacts` declares, through the kernel's `PolicyFacts` hook, `order.total-facts` (`OrderTotalFacts`:
`netTotal`, `currency`, `netTotalBase`, `baseCurrency`) on `purchase.create-order`, `purchase.issue-order`,
`sales.create-order` and `sales.release-order`, and `order.change-facts` (`OrderChangeFacts`: the same plus
`previousNetTotal`, `previousCurrency`, `netTotalChange`) on `purchase.change-order` and `sales.change-order`. Policy
conditions read them as `derived.<name>`, e.g. `derived.netTotalBase > 10000.0`.

- **Net total.** The handlers' line rule: each line's quantity × unit price (0 when none) rounded to the currency's
  decimals with `OrderRules.Round`, summed; net of VAT. Create and change use the decided command (after the price
  defaulters); issue and release use the stored order.
- **Base total.** The total converted at Finance's rate on the order date (`ExchangeRates.Lookup`) and rounded to the
  base currency; equal to the total in the base currency; null when no usable rate is found (the order is not refused;
  a rule comparing it denies, fail closed).
- **Change.** The new currency is the command's or the stored one, the date the command's or the stored one;
  `netTotalChange` is the new total less `previousNetTotal`, the whole new total when the currency changes.
- Pure: everything is read through the read context (company record, currency, rate row), and those reads join the
  step's read set.

## Events

`purchase.receipt-posted` carries every receipt line (order line, item, location, bin, lot, serials, quantity, unit
price, rate, value, GRNI account and dimensions); the line explainer reads it. `sales.shipment-posted` carries every
shipment line the same way (value at average cost, SNI account, dimensions). The order events record the actor.

## Read side

- `order-posting-setup` record (with warnings: GRNI lines without a party, i.e. unreferenced opening balances). The
  `warnings` member is `[Hidden, Warnings]` (#517): the web shows each as a notice above the details.
- `purchase-order` record (header, lines with ordered, received, invoiced, outstanding, the versions with their lines,
  net totals, command and actor), `purchase.order-list`, `purchase.open-order-lines`.
- `purchase-receipt` record and `purchase.receipt-list`.
- `purchase.received-not-invoiced` — one row per receipt line with uninvoiced quantity, and (O3) one row per return
  line with an invoiced part not yet credited, with negative quantity and value; per vendor it equals minus the GRNI
  balance for that party (OR192).
- `sales-order` record (lines with ordered, shipped, invoiced, closed, outstanding; shipment status and invoice
  status `none`/`partial`/`invoiced` measured against ordered − closed; versions; `cancellable`, which shows the
  Cancel action while cancelling is allowed: a draft, or a released order that never shipped), `sales.order-list`,
  `sales.open-order-lines` (released orders only, by requested date).
- `sales-shipment` record (with the journal; lines show `returned`) and `sales.shipment-list`. The order records show
  `returned` per line (O3); `purchase-receipt` lines too.
- `sales.shipped-not-invoiced` — one row per shipment line with uninvoiced quantity; per customer it equals the SNI
  balance for that party.
- `item.availability` — per item and location: on hand, on open sales orders, on open purchase orders, available.
- Lookups (O3): purchase return, sales return, Purchasing's `purchase-return-to-credit` (filter `vendorId`) and
  `purchase-return-line-to-credit` (filter `returnShipmentNo`).
- Return lists and records (#504, `OrderOperationsReads.cs`): `purchase.return-list` and `sales.return-list` (list
  indexes, newest first; filters `reversed` and the `vendor`/`customer` picker; range `postingDate`) and the `purchase-return` and
  `sales-return` records (lines, journal, Reverse while posted).
- `order-posting-setup.list` (in the *Inventory* section) with Edit on the record.
- Web lists (#504, docs/specs/operations-web.md): the order, receipt, shipment and return lists show the party's name
  (`vendorName`/`customerName`, read per page through a small per-page cache, `PartyNames`) with the id hidden and
  filterable through a `vendor` or `customer` picker (`[Filter(Lookup = …)]` on the hidden `vendorId`/`customerId`); `from`/`to` became the date ranges `orderDate`/`postingDate`; status and kind
  are options. The receipt and shipment records carry hidden `CanInvoice` and `InvoiceLines`, so *Invoice* opens the
  purchase or sales invoice form prefilled with the uninvoiced lines (each with the order line's description; the
  command names come from `PostPurchaseInvoice`/`PostSalesInvoice`). Orders answers `inventory.document-records` for
  the stock ledger (`LedgerDocumentRecords`): a reversal of a receipt, shipment or return opens that record; a price
  difference opens the purchase invoice or credit memo. Views (`OrderViews`): Sales, Purchases and the
  order posting setup grid, each naming its bar filters; receipts and shipments say `create: false`.
- Terms: the Estonian word for vendor is *Hankija* in every label and message (was *Tarnija*).
- Lookups: purchase order, purchase receipt, order line (filter `orderNo`), and Purchasing's
  `purchase-receipt-to-invoice` (filter `vendorId`) and `purchase-receipt-line-to-invoice` (filter `receiptNo`); sales
  order, shipment, sales order line (filter `orderNo`), and Sales' `sales-shipment-to-invoice` (filter `customerId`) and
  `sales-shipment-line-to-invoice` (filter `shipmentNo`).

## Extension points

- Fills `PurchasingSlots.ReceiptMatch`, `SalesSlots.ShipmentMatch`, `InventorySlots.DocumentSources` (receipt numbers →
  `purchase.reverse-receipt`, shipment numbers → `sales.reverse-shipment`, `PRT` → `purchase.reverse-return-shipment`,
  `SRT` → `sales.reverse-return-receipt`),
  `FinanceSlots.AccountUses` (the setup's accounts) and declares `OrderSlots.Registered` (the Estonian pack asks it
  before making the GOODS order setup). The receipt and shipment matches start from an earlier provider's errors: each
  refuses its line, and the slot keeps it (#909, [Kernel](Kernel.md#extension-points)).
- Fills `InventorySlots.PartyNames` (M5, above).
- Declares `purchase.subcontract-link` (chained from null; Manufacturing's checks always run, M4 above, and a later
  provider keeps every error, #909).
- Declares the decision rules `sales.price` and `purchase.price` (price rules, above). Planning registers the named
  provider `planning.sourcing-price` on `purchase.price`.
- Contributors on Purchasing's and Sales' invoice, credit memo and credit memo reversal commands, and on
  `purchase.post-standalone-credit-memo` (above).
- `ILineExplainer` (`OrderLineExplainer`): receipt GRNI lines name the receipt, order, order line, quantity and unit
  price; matched GRNI lines name the receipt line, order, C and D; price-difference stock lines name the invoice,
  receipt line, on hand, matched quantity and share (OR196); COGS lines name the invoice, the shipment when every take
  of the line is from it, and the shipment line, order and order line when there is one take.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `sales.create-order` and `purchase.create-order` (kinds `sales.order`/`purchase.order`, SO/PO; order date, the party, the header location, the currency), `sales.post-shipment` (`sales.shipment`, SH) and `purchase.post-receipt` (`purchase.receipt`, GR) with the posting date and the order's location and currency, and the return documents (`sales.return-receipt` SRT, `purchase.return-shipment` PRT; no location). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

None.

## Invariants

- GRNI = receipts not invoiced: the GRNI balance per vendor equals minus `purchase.received-not-invoiced` (OR192,
  property tests in `OrdersPropertyTests`).
- Inventory account balance = value on hand after receipts, reversals, matched invoices and credit memos (property
  tests).
- Every receipt reversal and credit memo reversal restores the matching state (OR70, OR75, OR76).
- SNI = shipments not invoiced: the SNI balance per customer equals `sales.shipped-not-invoiced`; inventory equals
  stock value after shipments, reversals, matched invoices and credit memos (`SalesPropertyTests`).
- O3: GRNI = receipts not invoiced − returns not credited; SNI = shipments not invoiced − the SNI takes of standing
  returns; 0 ≤ returned ≤ received (shipped) per line; the last return or credit takes exactly the rest
  (`OrdersPropertyTests`, `SalesPropertyTests`).

## Person texts (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md). Sales orders never set `personText` on the invoice lines they post (OR120).

## Known limits and follow-ups

- Landed costs. A standalone sales credit memo cannot name a shipment (`sales.shipment-matching-unavailable`); goods
  returned by a customer are credited with a partial credit memo of the invoice naming the return.
- Return list read models (purchase and sales return lists) are deferred; the return records are reached through the
  lookups and the stock ledger.
- A matched invoice whose lines all amount to zero is refused `invoice.nothing-to-post` by Sales, so a shipment
  given away free can only leave SNI with a priced line on the same invoice.
- A GRNI line on a foreign-currency invoice carries no source amount.
- The `PO`, `GR`, `SO`, `SH`, `PRT` and `SRT` series are not gapless. Receipts use `GR`, not `PR`, which is the received-payments series.

## Accent-insensitive lookups (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md): lookup word keys are folded (`ListKeys.SearchFold`, marks off), so the purchase order, receipt, return, to-invoice, return-to-credit, sales order, shipment, sales to-invoice and sales return lookups raised their definition version to 2
and are rebuilt on the next start; a search without accents (`pohja`) finds accented options. Their sort keys are
unchanged (names in this module's lists keep the invariant order; a collated order can follow with the same overload).
