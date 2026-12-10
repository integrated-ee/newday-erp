# ADR 0033: Orders: a module of its own, invoice matching through slots, GRNI and SNI takes, the minimal price difference

Status: proposed with `docs/specs/orders.md` (#139); accepted when Villem approves the spec. Date: 2026-12-03.
Aligned with the revised inventory and costing specs and ADR 0032 (ddf44ea). Villem's four decisions are logged on #194.

**Context.** The design doc decides:
- the receipt posts the purchase order's expected cost against GRNI, and the invoice replaces it with the actual
  cost;
- shipments not yet invoiced use a shipped-not-invoiced account;
- inventory cost uses the invoice's exchange rate;
- negative stock is forbidden, and a provisional receipt covers goods that arrive before their paperwork;
- the invariant GRNI = receipts not invoiced.

It does not decide:
- where orders live;
- how a matched invoice reaches GRNI;
- how a price difference is valued while costing is forward-only;
- which value SNI carries.

**Decisions.**

1. **A new module, `NewDay.Modules.Orders`.** It holds purchase and sales orders, receipts, shipments, returns, the
   order posting setup and their read models. It depends on Finance, Purchasing, Sales and Inventory contracts.
   Purchasing and Sales do not depend on it, so a service company runs without stock. Its commands are named by
   domain (`purchase.create-order`, `sales.post-shipment`), as Crm's quotes are.
2. **Stock moves in the order command's transaction** through Inventory's public, pure posting API (orders spec I1).
   Order documents are not stock documents. Their movements carry the order document's number and kind, and
   `stock.reverse` refuses them.
3. **Invoices stay `purchase.post-invoice` and `sales.post-invoice`.** A line may reference a receipt or shipment
   line.
   - Purchasing declares the exclusive slot `purchase.receipt-match`, and Sales `sales.shipment-match`. Without a
     provider, a reference is refused. Orders provides both.
   - On the purchase side the slot returns what to clear on GRNI and the price-difference account, because GRNI
     allows no direct posting and only the owning posting may write it.
   - Orders contributors on invoices, credit memos and credit memo reversals append the matching events, the COGS
     entry and the price-difference stock movement.
4. **Order posting setup per product group.**
   - GRNI and SNI must allow no direct posting and are locked once set.
   - Orders provides them to Finance's `account.uses` slot as uses `grni` and `shipped-not-invoiced`, from an
     append-only row `order-account-uses/{company}`. Finance then refuses to re-enable direct posting on them or to
     name them in other setups, and Inventory refuses them as inventory accounts. Finance's refusal is the
     generic `account.in-use` (args `use`, `owner`) that ADR 0032 settles.
   - A legacy balance on GRNI is a setup warning (`order.unreferenced-balance`), never a handler read. A purchase
     receipt with `opening: true` converts it, as inventory's opening receipt does.
   - COGS and price difference are free; they may be the inventory adjustment account.
5. **GRNI and SNI per document line** hold the uninvoiced (quantity, value), cleared by the inventory partial-take
   rule: round(V × q / Q, 2), and the last take gets V. The ledger balance therefore equals the open lines to the
   cent, per party and in total. Receipt reversal and credit memos restore exactly what was taken. Returns of invoiced
   goods are recorded as "returned, not credited" debits on GRNI until a vendor credit memo matches them.
6. **The price difference, minimal version.** At invoice, D = invoice amount (accounting currency, at the invoice's
   rate) − cleared GRNI.
   - Purchasing posts D to the price-difference account.
   - Orders moves the on-hand share, round(D × min(Q, q) / q, 2), never below −V, into inventory. It does this with
     a quantity-0 `price-difference` movement (valuation `revalue` of the receipt line), dated the later of the invoice
     date and the stream's last movement. So it is never backdated, and GRNI is exact on every date.
   - Under average cost (inventory part A1, the only method O1 needs) the share is final. Under FIFO (costing part B)
     the worker (`CostingService`) values it from the receipt's own layer when it reaches the movement row, and posts
     the difference to the price-difference account.
   - The consumed share is not spread into COGS per consumption. That waits for costing increment 2's recosting,
     which must version the rule.
7. **SNI is kept at the shipment's provisional value.** Cost adjustments of shipments post to COGS, so SNI always
   equals the shipped-not-invoiced value, and COGS ends at actual cost. A receipt reversal or purchase return values
   stock by inventory's reversal rule: GRNI at the original (take) value, and the capped difference to the inventory
   adjustment account.
8. **Numbering.** Series `PO`, `PR`, `PRT`, `SO`, `SH` and `SRT`, not gapless. Order numbers are drawn at creation.
   Reversals keep their document's number. Price-difference and COGS entries carry the invoice's or credit memo's
   number.
9. **Approval is by policy**, with no approval state on orders. Derived policy facts (order net total, price
   variance) are proposed.
10. **No reservations.** Availability is a read model, and stock goes to the first shipment that posts.
11. **The sales VAT date per line follows its shipment** through a new per-line supply date on sales invoice lines.
    The core carries the date, and the localization's tax date rule decides. `Localization.EE` adds a month-end
    warning for shipped, not invoiced goods and a "shipped more than 7 days ago" list (Villem, #194).
12. **All rounding is `MidpointRounding.AwayFromZero`** at currency decimals (`Money.Round`), as in inventory.
13. **Partial credit memos of New Day invoices** (O3): `sales.post-credit-memo` gains optional lines (Villem, #194).

**Consequences.**

- `PurchaseLine.Account` becomes optional (a contract change), and invoice lines gain receipt and shipment
  references.
- Inventory gains:
  - the posting API;
  - the new movement kinds;
  - party and an adjustment offset per movement line;
  - the quantity-0 `revalue` movement;
  - (part B) partial `follows`.
- Costing gains `revalue` and per-line offsets. See the spec's "What orders needs from inventory and costing".
- The first build (O1) needs only inventory part A1 (average cost, receipts, issues, lots, serials, reversal). No
  order increment needs part A2. FIFO lines are refused (`order.fifo-not-available`) until costing part B lands.
- Order documents write the same rows an inventory posting writes (the movement rows, `item-moved` and
  `stock.directory`), through Inventory's posting API.
- GRNI = receipts not invoiced, and SNI = shipments not invoiced, are property-tested at every commit and as of every
  date.
