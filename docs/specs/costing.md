# Costing, increment 1 (part B): average and FIFO, cost layers, async cost adjustment, cost pending and the close block

**Goal.** Every stock movement from `docs/specs/inventory.md` posts a provisional value. Costing then assigns each
movement its actual cost by the item's method, moving average or FIFO, and posts the difference as an adjustment.

A worker does this in the background, per item and location, a moment after posting. It never invalidates a
posting's read set: it never reads or writes the stock streams, so a posting never reruns because of it. The only wait
a posting can see is the short row lock on `account_period_balance` when both post to the same account and period. While an item and location has movements not yet costed, it shows **cost pending**, and month-end close is
blocked until they are costed.

These invariants hold:
- once the worker has caught up, the inventory account equals the value on hand, which equals the open cost layers;
- running cost adjustment twice changes nothing;
- recosting from the events gives the same result to the cent.

**Status.** Revised 3 Dec 2026 after the spec review of e3e35c0. The orchestrator's decisions are logged on #194, and
Villem decided his questions on 3 Dec (`inventory.md`, *Decisions*). The remaining open questions carry the author's
recommendation. This spec is **part B**: B1 and B2 ship together, after part A (`inventory.md`), with FIFO and
cross-stream `follows`. Every scenario here is part B.

**Issues.** #141 (costing), under epic #13. #141 lists #139 (orders) as a dependency, but this increment does not need
orders. It costs the stock documents of `inventory.md`. Orders will add purchase receipts, with expected cost against
goods received not invoiced, and shipments. Both are movements of the same kinds. Write-downs are #445. The decisions
are in `docs/adr/0032-inventory-and-costing-increment-1.md`.

**Design doc.** This spec builds on *Costing* (methods, cost adjustment, provisional cost and the costing worker,
write-downs) and on *Tests that must always pass*. The kernel spike's Q3 result
(`docs/spikes/results/q3-costing-split.md`) is the proven model, and this spec keeps:
- the split between provisional and actual cost;
- the worker rule;
- the partial-take rounding;
- the batch guards;
- cost pending derived from stream versions;
- the adjustment date rule.

It extends the spike in four ways:
- moving average;
- transfers between locations;
- reversals;
- adjustments grouped by dimension set and party (decision 11 on #194).

Notation is as in `docs/specs/slice-1.md` and `inventory.md`, with the same givens, except that **P (PAINT, lots)
and S (SCANNER, serials) are FIFO items here**. Part B allows FIFO; W stays average and F is FIFO. "The worker" is the
costing worker. In tests, the in-memory kernel runs it to quiescence after each step, unless a scenario says it is
stopped.

## Model

### What is valued, and how

- **Per item and location** (Villem's decision 3). Each stock stream `stock/{company}:{item}:{location}` has one
  **cost stream**, `cost/{company}:{item}:{location}`. Only `cost.adjust` writes it. Its state holds:
  - the **position**: the last stock version costed, and that movement's posting date;
  - for an average item, the **pool** (quantity, value; its value is a base and a late part, erratum #923);
  - for a FIFO item, the **open layers**, oldest first, each with its movement (version, line), date, quantity and
    value in, and quantity and value left;
  - the **adjustment total**: the sum of every adjustment to this item and location's value.
- **Value on hand = provisional value + adjustment total = the open layers (or the pool)**, per item and location,
  once costing has reached the stream's version. The provisional value lives in the stock stream (`inventory.md`), and
  the adjustment total in the cost stream. With the two halves in two streams, the worker never writes what a posting
  locks.
- **Rounding** is `MidpointRounding.AwayFromZero` at the accounting currency's decimals (`Money.Round`), as at
  posting (`inventory.md`, INV46).
- **Actual cost of a movement line**, by the valuation recorded on its movement row:

  | Valuation | Kinds | Average | FIFO |
  | --- | --- | --- | --- |
  | `stated` | Receipt, count surplus | Its value, added to the pool | Its value, as a new layer |
  | `outbound` | Issue, transfer-out, count shortage | `round(V × q / Q)` of the pool before it. The last unit takes exactly V | From the oldest open layers. Each take is `round(left value × taken / left quantity)`, and the take that empties a layer gets exactly what is left |
  | `fixed` (to an inbound line) | Reversal of a receipt, a count surplus or a transfer-in | Its inbound line's value, capped at V. The last unit takes exactly V | From its own inbound line's layer first, as far as that layer has quantity left; the rest from the oldest layers. Each take uses the partial-take rule |
  | `follows` (another line) | Transfer-in (follows its transfer-out); reversal of an outbound line (follows that line) | The followed line's actual cost, added to the pool | The followed line's actual cost, as a new layer |
  | none | Bin moves | No value | No value |

  These rules depend only on the cost state before the line and on the line itself, so the cents do not depend on how
  movements are batched (spike Q3: "any rounding that derives a unit cost per batch breaks it").

  Layers do not travel with a transfer. The destination gets one layer at the transfer-out's actual cost, dated the
  transfer (open question 4).
- **Average items never differ from their provisional value in this increment.** Posting values an average item's
  lines with the same pool rule, over the same movements. A `follows` line follows a line that was itself not
  adjusted. So every adjustment of an average item is 0.

  Backdating and landed costs (increment 2) will make average adjustments non-zero. The worker still costs average
  items, so that cost pending, the close block and the invariants work the same way for both methods (open question
  5).

### Cross-stream `follows`

- A `follows` line in stream B whose source line is in another stream A can be costed only once A's position has
  reached the source version.
- Its adjustment is posted by **A's** batch. That batch costs the outbound side and posts the outbound side's
  adjustment against B's inventory, with B's stock reference. When B's batch reaches the `follows` line, it values the
  line at the source's actual cost and records the same adjustment in B's adjustment total, without posting.
- The source of a cross-stream `follows` is always an `outbound` or `fixed` line **of the same document**: a
  transfer-out, or a destination's transfer-reversal line. That line's cost depends only on A's own earlier movements.
  So waits never form a cycle, and every pending `follows` line can eventually be costed.
- The movement rows name the paired stream on both sides. When A's batch costs a line with a paired stream, its
  `cost.applied` lists B in `dependants`, and the worker wakes B.
- A `follows` line in the same stream (a reversal of an issue) follows an earlier version of that stream. It is costed
  in order, and its batch posts its own adjustment.

**Erratum, 22 Dec 2026 (#911, decided by the orchestrator): goods that come back bring back what was forwarded to them.** A
reversal used the cost its goods had when their taking was costed. A share of a late cost forwarded to them after that
(`manufacturing.md`, *Costing part C*) stayed in the expense, COGS or work in progress for good, and stock was too low by the
same amount. A late cost after the reversal was right (MF83), so the balances depended on the order of the bookings. Now:

1. **Rule.** Goods that come back by a reversal come back at the cost they were taken at **plus everything forwarded to them
   later**, credits included. Stock, the account of the taking, COGS and WIP end the same whether a late cost comes before or
   after the reversal.
2. **Which movements.** Everything that brings an outbound line back: the reversal of an issue, a count shortage, a shipment,
   a consumption, a transfer or a purchase return, and a customer's return, also of a part. FIFO, specific and average items;
   a standard item's takes get no share, so nothing changes there.
3. **How much.** For each take of the line: round(share × quantity back / quantity of the line), cumulative over what came
   back, less what earlier ones got. It is the split of MF111, so the last part gets exactly the rest.
4. **Where it goes.** Out of the account the share was posted to, with its party, dimensions and order, into the item's
   inventory, in the `CA` entry of the batch that costs the reversal.
   - *FIFO and specific:* the new layer's base is the base cost taken, without any share; the share is the layer's revaluation R,
     also a share that was there when the taking was costed. So the layer is the same whenever the late cost came, and
     so are the cents of later takes. When the layer is taken again, its R goes along.
   - *Average:* into the pool (since #923: base to base and late part to late part, see the next erratum).
   - *Consumption:* the order hears of the share once, in the reversal's cost or in a notice, never in both.
5. **Average items, two more cases.** They follow from the rule and were wrong too:
   - *A transfer that was reversed* takes no share of a late cost that comes afterwards, as a reversed shipment already does not.
     Before, the share went to the other location and stayed there without stock. *(Since #1069 it gets the part of goods it took
     from the receipt in place of its own, see that erratum.)*
   - *A customer's return that was reversed* takes the returned goods out again with their share, so COGS holds what it would
     without the return. *Known limit, ended by #923 (next erratum, point 3; #929):* this held while the pool still has goods. When other postings took the last of
     them, those took the pool's whole value, the returned goods' share included, and the reversal posts that share a second
     time. Example: 10 WIDGET, 4 shipped, 1 returned, freight 5.00, 6 issued, the return reversed: 4010 can have 1.50 instead of
     2.00, with the 0.50 on 4000. The total is right, the account is not.
6. **Date.** The entry has the date of the batch that costs the reversal: the reversal's date, or the first later day a period
   accepts `cost.adjust` (COST21). The month in which the share reached the goods does not change, so a closed month stays as it is.
   A share dated after the reversal but posted before it comes back on the reversal's date too, as a new take of a layer
   gets its share at once; the months can then differ from the other order of the bookings (#894), the balances cannot.
7. **Cents.** FIFO and specific items without transfers: the same to the cent. With an average item's one pool, or a transfer
   that was reversed (it comes back at one amount, base and share together), a balance can differ by some cents.
   An average transfer that is reversed after **other** goods left the location it went to is not covered by point 1. A moving
   average mixes them, so there the balances depend on which was booked first, the late cost or the reversal
   (next erratum, point 7, #923).
8. **Books that already hold such a rest.** There is no migration, and nothing is corrected by itself: `cost.up-to-date` still
   holds for reversals that are costed. A later late cost brings back **its own share only**. It never picks up the old rest,
   because a person may have corrected it. A reversal posted before the fix but not costed yet is costed by the new rule.
   What a person can do:
   - *Issue, COGS and the like:* `stock.post-issue` of the units, then `stock.post-receipt` of the same units at what they just
     cost plus the rest, per unit; both with the account that holds the rest as offset account. (The unit cost has 6
     decimals.) The rest is then in stock.
   - *WIP:* a rest on an open order is part of the order's cost and goes to its outputs. Without outputs, closing the order posts it
     as abnormal loss (`manufacturing.md`, E1).
   - Work in progress of an order with nothing on it shows such a rest. For expenses and COGS there is no list; the
     `CA` lines of a document that was reversed later show it.
9. **Not here:** the reversal of a production output (#910, its ruling is in the issue, after #904), and of a receipt.

Given **G-F**: `manufacturing.md`'s G-STOCK, late-cost rule 2; PASTE (FIFO), WIDGET (average) and BOARD (standard) 10 each and
CONTROLLER (specific) S-1 and S-2, all received at 2.00 on 2 Nov; freight is 5.00. Given **G-S**: MO-1 (KIT 10) and MO-2
(KIT-BOX 10); on 28 Nov MO-1 consumes SCREW 40 and outputs KIT 4 (1.60); SCREW 10 more later is +0.40 for them.

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST83 | C | G-F; 4 (S-1) taken on 5 Nov by an issue, count, transfer, consumption, purchase return or shipment; or 4 shipped and 1 returned by the customer | Freight before the reversal; twice before; before and after; after; before the taking and again before the reversal; before the taking and credited before the reversal | Every balance is as if the goods had never been taken (the customer's return: as if 3 had been shipped). PASTE with one freight: stock 25.00, the taking's account 0.00 |
| COST84 | C | G-S; KIT 2 issued, shipped or consumed by MO-2 on 29 Nov; SCREW 10 on 30 Nov; reversed 5 Dec | `cost.adjust` KIT PLANT, simulated and executed | One entry, 5 Dec: 1530 +0.20; 4000, 4010 or 1520 (MO-2) −0.20. The new layer: base 0.80, R 0.20. KIT 2.00, MO-2's WIP 0.00. Again: `cost.up-to-date`. When MO-2 then uses 2 other KIT and outputs 2 boxes, they cost what they would without the first two |
| COST85 | C | G-F; PASTE 3 shipped; freight 3.33 (their share 1.00) | 1 returned; freight 0.03 (share 1.01); 1 returned; 1 returned | The first return brings 0.33. At the end the three layers have R 0.34, 0.33, 0.34; COGS 0.00, stock 23.36. Two units of two receipts, freight 0.01 on each, one returned: 0.02 comes back (each take rounded), not 0.01 |
| COST86 | C | G-F; PASTE 4 issued, freight, reversed; then all 10 shipped | Freight again; the shipment reversed | COGS has freight 5.00, then 10.00, then 0.00; stock 30.00 |
| COST87 | C | G-F; WIDGET 4 to SHOP and back | Freight before the reversal; after it | PLANT 25.00, SHOP 0.00 both times |
| COST88 | C | G-F; 4 shipped, 1 returned, the return reversed (CONTROLLER 1, 1) | Freight before the return; between; after | COGS has the share of all 4: 2.00 (CONTROLLER 2.50). Also when other postings took the last goods of the pool, since #923 (COST109) |
| COST89 | C | G-S; KIT 2 issued 28 Nov | (a) SCREW 30 Nov, November closed, reversed 5 Dec. (b) SCREW 30 Nov, reversed 30 Nov with item costing behind, November soft-closed without `cost.adjust`. (c) SCREW 5 Dec, then reversed 29 Nov | The 0.20 comes back on (a) 5 Dec, November unchanged; (b) 1 Dec; (c) 29 Nov |
| COST90 | C | COST84, item costing behind for both the late cost and the reversal | Item costing starts | Every month has the amounts of a company whose late cost of 30 Nov was posted after the reversal |
| COST91 | C | PostgreSQL, books written before the fix: rests of 2.00 on 4000 (PASTE), 2.00 on 4010 (WIDGET) and 1.00 in MO-1's WIP; the reversal of an issue of S-1 not costed | Every event again to new workers; freight on each item; a person's issue and receipt; MO-1 closed | S-1 comes back whole. The rests do not change until the person moves them: then 4000 and 4010 are free of them, and MO-1's 1.00 is abnormal loss |
| COST92 | C | *Found in the review.* G-F; WIDGET taken in COST83's ways on average, then `item.change-costing-method` to FIFO, or that and its reversal (no other change is allowed) | The goods brought back; without freight, or with it before the taking, before the change, after the change or after the reversal | Every balance is as if the goods had never been taken, with the same change. Without freight: stock 20.00 (the customer's return of 1 of 4: 14.00). 4 shipped, 1 returned, freight, the change, the return and then the shipment reversed: stock 25.00, COGS 0.00 |
| COST93 | C | *Found in the review.* PostgreSQL, books written before the fix: all 10 WIDGET to SHOP and back; of 10 WIDGET-2, 4 shipped, 1 returned and 7 issued, 10 more received, the return reversed | After the upgrade, freight 5.00 on WIDGET, then on the first WIDGET-2 | WIDGET: PLANT 25.00, SHOP 0.00. WIDGET-2: COGS 2.00 (all 4), 4000 +3.00 (6 of the 7), stock 18.00 as before |
| COST94 | C | *Found in the review.* G-F; WIDGET 4 shipped, 1 returned, freight 5.00; with and without the return reversed. COST84's KIT that came back | The effect of a method change at past dates; `cost.layers` | The carrying value counts the returned goods' share once: 7 at 17.50, after the return's reversal 6 at 15.00. Each layer: value left 0.80, later costs left 0.20; an average pool has no such amount |
| COST95 | C | *Found in the second review.* PostgreSQL, at most 150 names per plan, 200 more movements between the receipt and the charge. New books: 10 WIDGET to SHOP. Old books (COST93), the 10 issued after they came back: the movements after the upgrade, or before it | Freight 5.00, twice | New books, and old books with the movements after the upgrade: both freights are costed, so the movements are not read. Before the upgrade: the first is refused `kernel.plan-too-large`; with the limit raised it is costed, and the second one is costed under the old limit again (*at the product's limit of 5,000 names nothing is refused since #943: a batch ends at 2,500*) |

COST83, COST84 and COST87 also hold on PostgreSQL, COST84 with two workers at once. After each, delivering every event again to new workers
changes nothing. **Property:** random histories of taking and bringing back, once with the late costs anywhere and once
with all of them last, have the same balances (point 7), and an order with nothing on it has no work in progress.

**Erratum, 22 Dec 2026 (#923, decided by the decision lead, 22 Dec 2026): a late cost of an average item counts from the
movement it names.** Late-cost rule 2 sends a late cost after the goods that were moved to another location, in a notice
(`manufacturing.md`, E30). E30 put the notice into the average pool wherever costing happened to stand. A worker that kept up had
already costed the goods that left, so they got none of it; a worker that was behind gave them their share. In the example of
#889 (point 6, *Average items*) that is 10.00 or 9.00 left in stock. **9.00 is right.** Now:

> A late cost that reaches an average item by a notice counts from the movement it names, as if the goods had arrived with it. It
> does not count from the moment costing reads it.

1. **Two pools.** An average item at a location has a **base**, from its movements only, which no notice changes, and a **late
   part**, from notices. The value on hand is their sum. Everything that shows or uses the pool's value uses the sum:
   `cost.layers`, the stock position, a method change, a cycle's start value.
2. **The late part follows the movements in the order they were booked.**

   | Movement | Late part |
   | --- | --- |
   | Goods in | Adds all notices that name the line |
   | Goods out | Takes round(late part × quantity / quantity on hand). The last unit takes all of it |
   | Goods brought back: an issue, count, shipment or consumption reversed, or a customer's return | Bring back what they took; a part of them by quantity, cumulative (#911, point 3) |
   | An arrival reversed, such as a transfer sent back | Takes the late part of that line, at most what is left. The last unit takes all of it |

   So the late part is 0 when the quantity is 0: a location that is sold out keeps no value.
3. **Movements that are costed already.** When a notice changes their late part, the change is posted as part C posts a share: to the
   account of the taking with its party and dimensions, to the order, or as a notice to the next location. A movement costed later
   takes its late part at once. A transfer, also one sent back, always passes its late part on in a notice, never inside its base cost.
   *A customer's return that is reversed* gives its share to the shipment's account, also when its goods are the last in stock
   and the reversal takes the whole value (#929). Only what goes beyond that share is the item's adjustment account's. This holds at
   the receipt's own location too.
   After a change to FIFO too (#932, COST134).
4. **Date.** The later of the notice's date and the movement's date, then the first day the period accepts `cost.adjust`.
5. **Unchanged,** except for #929 in point 3: late-cost rule 1 (no notice is sent), the receipt's own location under rule 2
   (decision 26; amended by #1069, next erratum), standard items, and the cycle settlement of cycle members. *A new member:* an item can have late parts from before it
   became a member. The settlement takes each line at its cost now, late part included, and also what a transfer passed on in a
   notice, so that a location's value in the settlement is its account's (COST135). *Months settled before that* (#995): an open one
   is settled again. A closed one is final (`manufacturing.md`, decision 72), and its stored closing value starts the next month also when
   it is not the account's; the difference then stays, and nothing books it (COST137). To see it, compare a location's closing value in
   `cost.cycle` with its stock account at that month's end. It needs late-cost rule 2 and an average item that had a late cost before it became a member.
   A line of the settled month itself, changed by a late cost before the upgrade, is still taken at the cost it had first.
6. **Reads.** Costing a movement reads nothing more. A notice needs one pass over the location's movements, from the earliest one it
   names, for all notices of the run together. The pass stops where the late part is what it was before, or where stock was 0. A batch
   changes at most 500 lines and leaves a cursor; until the pass is done the item has cost pending there.
   *Books of before #923:* the pass needs the quantity on hand before its first line, and lines costed before do not say it. It is
   found by adding up the lines from there on, to the first one that says it or to the pool. These lines count towards the 500 as well:
   the search also leaves a cursor, and the pass starts when the quantity is known (COST136).
7. **What "replaying costs gives the same result to the cent" means.** The same bookings in the same order give the same balance per
   account, party, item, location and order, however fast costing ran, in whatever batches and after any restart. Months can differ
   (#894), balances cannot. It does **not** promise the same result for another order of the bookings, because a moving average
   depends on that:
   - *The receipt's own location:* PLANT has 10 at 8.00, receives 10 more at 8.00 and issues 5. Freight of 10.00 on the receipt leaves
     125.00 when it is booked after the issue and 127.50 before it.
   - *A transfer sent back:* SHOP has 10 at 8.00, gets 2 from PLANT and issues 6; then the 2 go back. With the freight booked before
     that, 4000 has 49.00 and PLANT 89.00; with the freight after it, 48.00 and 90.00.
   - *A transfer sent back that takes goods of another receipt* (#1069): at 5.00 a piece, 4 are moved to SHOP and issued, SHOP receives
     5, and the transfer is reversed. Freight of 5.00 on the 5 leaves 6.00 for the last piece when it is booked last, as for a FIFO item, and
     10.00 when it is booked before the reversal.
8. **Books that already hold such a difference.** Nothing is corrected by itself, because a person may have done it and months may be
   closed. The late part starts at 0, and a later late cost brings only its own share. A notice that was not applied yet follows the
   new rule.
   - *Who can have one:* companies on late-cost rule 2 with average items that were moved between locations before a late cost came.
   - *What happens to it:* it leaves with the units still in stock. In a location without stock it stays until goods arrive.
   - *What a person can do:* `stock.post-issue` of the units and `stock.post-receipt` of the same units at what they should cost, both
     with the account that should have the difference as offset account. In COST100's case 1: out at 10.00, in at 9.00. Without stock:
     receive one unit and issue it again, both against that account; the issue takes the rest along.
   - *How it is seen:* there is no list. A location with quantity 0 and a value in `cost.layers` shows one kind. A method change
     restates such a value (`manufacturing.md`, E19, which now concerns old books only).
   - *What the user is told:* two sentences in the release note, for example: "Freight and price differences on average items that were
     moved between warehouses are now shared with the units already sold or used. Earlier differences are not corrected by
     themselves."
9. **A method change** (`item.change-costing-method`, average to FIFO) closes both pools into the layer it opens, and its reversal gives
   both back. Goods that left before the change and come back after it bring back what they took. A late cost that is booked after
   the change, for a receipt before it: see the next erratum (#932).
10. **Explain.** The `CA` line of a share names the late cost and the transfer it came through, as it does for FIFO items.

Given **G-A**: `manufacturing.md`'s G-STOCK, late-cost rule 2; WIDGET (average) 10 at 8.00 received at PLANT on 2 Nov, 2 of them moved to
SHOP on 28 Nov; freight is 10.00 on the receipt, dated 30 Nov, so 2.00 is for the two and PLANT keeps 8 pieces, 72.00.

COST100's cases:

| Case | Then | Result |
| --- | --- | --- |
| 1 | 1 issued at SHOP on 5 Dec | 4000 9.00, SHOP 9.00 |
| 2 | SHOP already had 10 at 8.00; 6 issued | 4000 49.00, SHOP 49.00 |
| 3 | Both issued | 4000 18.00, SHOP 0.00 |
| 4 | 1 moved on to STORE | SHOP 9.00, STORE 9.00 |
| 5 | 1 consumed by an order | WIP 9.00, SHOP 9.00 |
| 6 | 1 issued and the issue reversed, freight before or after the reversal | 4000 0.00, SHOP 2 pieces, 18.00 |
| 7 | The transfer reversed with nothing issued, freight before or after the reversal | PLANT 10 pieces, 90.00; SHOP 0.00 |
| 8 | Case 1, then the freight credited | 4000 8.00, SHOP 8.00, PLANT 64.00 |
| 9 | Case 1 under late-cost rule 1 | 4000 8.00, SHOP 8.00, PLANT 72.00; 2.00 stays on 4020 |
| 10 | SPENT (average): 4 moved to SHOP at 4.00 in all, an order gives back 4 more at 4.00, 4 issued, the order's posting reversed; the freight for the 4 moved is 2.00 | 4000 5.00, SHOP 0.00. The reversal takes the last 4 at 5.00; they were posted at 4.00, and the order keeps the 1.00 (its reversal difference, #910: in WIP while it is open, on 4059 at its close) |

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST100 | C | G-A | Each case, costing keeping up | The amounts of the table. `cost.layers` shows the same quantity and value |
| COST101 | C | G-A | Each case, item costing stopped before any of its bookings and started after any later one | The same amounts every time |
| COST102 | C | G-A, SHOP has 10 more at 8.00 | SHOP issues 2 on 27 Nov, before the move; 5 on 5 Dec; receives 5 at 8.00; issues 5 on 7 Dec; then the freight | Of the 2.00 the first issue gets nothing, the second 1.00, the third 0.50. 5 pieces and 40.50 stay |
| COST103 | C | G-A; both pieces at SHOP shipped to C1; 3 more received there at 8.00 | The freight; then the customer returns 1; then all 4 issued | COGS +2.00 and the three stay at 24.00; COGS 1.00 and SHOP 33.00; SHOP 0.00 |
| COST104 | C | G-A; 1 of the two issued | (a) Issued 5 Dec, freight 30 Nov. (b) Issued 29 Nov, freight 10 Dec. (c) Issued 29 Nov, freight 30 Nov with costing behind, November soft-closed without `cost.adjust` | The 1.00 on 4000 is dated (a) 5 Dec, (b) 10 Dec, (c) 1 Dec |
| COST105 | C | 1,200 WIDGET moved to SHOP, 1,100 issued on lines of 1; freight 12.00; the worker stopped | `cost.adjust` SHOP until nothing is pending, simulated and executed | At least 3 batches with at most 500 shares each, 1,100 in all; `cost.pending` lists SHOP between them. 4000 +11.00; 100 pieces and 801.00 stay |
| COST106 | C | Case 1 | The `CA` line on 4000 explained | It names the freight invoice, the transfer and the issue |
| COST107 | C | Point 7, both examples | Costing keeping up, and behind | 125.00 and 127.50; 49.00 and 89.00, 48.00 and 90.00. The same both times |
| COST108 | C | PostgreSQL, books written before the fix: 1 piece at SHOP at 10.00 (1.00 too much), STORE 0 pieces and 2.00, and a second freight of 10.00 that nothing has costed | Every event again to new workers; then a person's receipts and issues; or a method change and its reversal | The second freight brings SHOP 1.00 and 4000 3.00; SHOP is 11.00 and STORE still 2.00. The person moves the rests to 4000: SHOP 10.00, STORE 0.00. The method change restates STORE's 2.00 and its reversal gives it back |
| COST109 | C | G-A without the move: PLANT ships 4, issues 6, C1 returns 1. Or 3 moved to SHOP, which ships 2 and issues 1, C1 returns 1 | The return reversed; the freight before the return, before the reversal, after it; costing keeping up, and behind | COGS has the share of all the shipped pieces, PLANT 4.00 and SHOP 2.00; 4000 has the issue only, 54.00 and 9.00; the location has 0.00 |
| COST122 | C | Case 1 | The freight, then WIDGET changed to FIFO on 10 Dec; or changed and changed back, the freight before or after that; then nothing, or the issue reversed | The amounts of case 1, or of case 6 when the issue is reversed |
| COST123 | C | G-A without the move: 10 WIDGET at 8.00 at PLANT | WIDGET changed to FIFO on 1 Dec, 3 issued on 5 Dec, the issue reversed; costing keeping up, and behind | `cost.layers` has two rows, 7 at 56.00 and 3 at 24.00: goods that come back are a layer of their own. Together 10 and 80.00, as the stock account |
| COST135 | C | SOLVENT (average), 100 at 2.00 at PLANT on 2 Nov, 20 moved to L1 on 5 Nov, 10 issued there on 6 Nov, freight 10.00 of 5 Nov; costing keeping up, and behind. A BOM valid from 1 Dec makes it a member of a cycle | December is settled; also with the 20 or 10 of them moved on, moved or sent back within December (L1 empty before, or with 10 of its own at 3.00, all there or 5 issued in between; one of two transfers), all but 5 issued moved back, sent back in December after a move in November, or issued or sent back in January before the settlement | L1 starts and closes at 21.00, PLANT starts at 168.00. Goods sent back leave no rest: nothing is written off, and L1's own 10 are 30.00 again. With 10 moved on, L1 and L2 close at 21.00 each. Every location's closing value, pool and account are the same, and so are the balances of both runs. Also on PostgreSQL |
| COST138 | C | COST135's "sent back within December" without the freight, L1 empty before; December settled by the code of before, which wrote the 40.00 of the 20 that came back off to the adjustment account (#1003); December open, and closed | The period-end pass | Open: December is settled again, the 40.00 are in stock at PLANT and off the adjustment account, and closing value, pool and account are the same. Closed: nothing is posted, the row stays. On PostgreSQL |
| COST137 | C | COST135's first case, December settled by the code of before and closed: its fingerprint is not the one worked out now, or its closing values were wrong as well (PLANT 136.00 for 134.40, L1 22.00 for 21.00) | The period-end pass; `cost.settle-cycle` for December; an issue in January, the pass and the close of January | December is never settled again (`period.closed` by hand), nothing is posted into it, and its rows stay as they were. January is settled once, starts at December's stored closing values, and keeps the difference: 1.60 and 1.00, not booked. Also on PostgreSQL |
| COST136 | C | SHOP has 1 WIDGET, 2 come from PLANT, then 1,201 lines of 1, all costed before #923 | Two freights, one after the other; the same with 3 movements costed since; on PostgreSQL with a limit of 1,600 names | Each `cost.adjust` stays within the limit, and the balances are those of books that record the quantity |

COST100 (all cases but 9) and COST101 also hold on PostgreSQL, case 4 with two workers at once. **Property, both kernels:** random histories of an
average item received at several locations, moved there and back, issued, shipped, consumed, returned in part and reversed, with late costs on any of the receipts, credits and method changes, item
costing stopping at random. Every balance equals that of a worker that kept up, to the cent, quantity 0 has value 0, a replay
rebuilds the state, and every event again changes nothing.

**Erratum, 22 Dec 2026 (#932, decided by the decision lead, 22 Dec 2026): a late cost for goods booked before a change of the costing
method.** All of it stayed on the price-difference account, although the goods were still there. Now:

> A late cost for goods booked before the change is shared as if the item were still an average item, up to the change. The part of the
> goods that were on hand then goes to the layer the change opened, and from there the FIFO rule holds.

1. **Goods that had left before the change** take their part by the average rules: at the receipt's own location the oldest takings after
   the receipt first, up to the quantity received (decision 26); at a location that got the goods by a transfer, as #923 says. If they
   came back before the change, they count as on hand. If they come back after it, they bring their part to their new layer (#911).
2. **The rest revalues the layer of the change**, spread over all its units. What was taken from that layer since gets its share by
   quantity, and later takings get theirs.
3. **With `openingValue: fifo`** the layer holds the goods that the opening value counted, which are the last ones received. So only the
   units of the receipt that it did *not* count can have left before the change; they take their part oldest taking first, also at a
   location that got the goods by a transfer. The restatement and its equity account are not touched.
   - *Goods that came back before the change* (case 11) count as if they had never left: the layer gets the share of the quantity that
     came back. What was issued and did not come back keeps its share where the issue put it.
   - *Two transfers to one location* (case 12): each names its own takings. Where the opening value cannot tell them apart, the
     goods of the earlier transfer left first, by the order of the movements. The same holds for purchase receipts and outputs, and for two
     lines of one document with the item: the first line's goods left first, as the opening value counts them (COST151). A plain
     stock receipt can have no late cost and names none.
4. **Late-cost rule 1:** goods that had left before the change get nothing and their part stays on the price-difference account, as for
   an average item. The rest follows FIFO under rule 1: freight goes to the whole layer and what was taken from it, a price difference
   only to what is still on hand.
5. **The order of booking decides, not the date.** The share's date is as before: the later of the late cost's date and the movement's.
6. **The change reversed.** A late cost booked before the change or after its reversal is an average item's, as if nothing had changed.
   With one booked in between the reversal is refused, `item.moved-since-method-change`, as after any other booking; also when it was
   credited. No other pair of methods has earlier goods: the method then changes only while the item has never moved.
7. **A customer's return from before the change, reversed after it** (found in the review of #923, decided by the orchestrator): the
   shipment's account gets back what the return cost at the change, late costs included, and what the layers the reversal takes the
   goods from have got in late costs for those units since; at most what the goods cost now. The rest of the reversal's cost is on the
   item's adjustment account. In #923's review example (10 at 2.00, 4 shipped, 6 issued, 1 returned, freight 5.00) that is 2.00 for the
   shipment and 15.00 on 4000, at every point of the freight and however far behind costing was. So #929's rule (#923, point 3) also
   holds across the change. If the customer returns those goods again, they bring back both parts, so the shipment keeps nothing of them.
   *Exception:* with `openingValue: fifo` and goods bought at different prices the reversal takes them at the restated price, but they come
   back again at the shipment's own cost. The difference per unit stays on the shipment's account, with the opposite in the stock's value
   (COST142: 0.24). *Known limit, open: #1075.*
8. **A transfer from before the change, sent back after it** (case 13): the share travels back with the goods to the layer they make, by
   quantity. What was issued at the other location in between keeps its share there. The freight can be booked before or after that.
   Sent back *before* the change, it follows the average rules (point 1): it has no share of a late cost that comes afterwards
   (#911, point 5; #923, point 7).
9. **Reads:** one pass from the receipt or the transfer to the change, at most 500 lines a batch and then a cursor (#923, point 6).
   What the layer's takings get counts towards the same batch, whose names are limited too (#943); the next batch goes on from there. Under late-cost rule 1 the movements after a price difference wait until
   it is shared: `cost.adjust` for them is refused, `cost.source-pending`.
10. **Books that already have such a late cost.** It stays on the price-difference account and nothing is corrected by itself. A credit
    booked after the fix is shared by the new rule, although its late cost never reached the stock: the stock is then too low by the
    credit. A person issues the units and receives them back at what they should cost, both against that account. The release note says so.

COST124's cases. WIDGET (average): 10 received at PLANT at 8.00, 2 of them moved to SHOP on 28 Nov, FIFO from 29 Nov, then freight of 10.00
on the receipt, late-cost rule 2. GLUE: `manufacturing.md` MF68's, bought; FIFO from 1 Jan, freight of 10.00 in January.

| Case | Then | Result |
| --- | --- | --- |
| 1 | Nothing else | PLANT 8 pieces, 72.00; SHOP 2 pieces, 18.00; 4020 0.00 |
| 2 | SHOP issues 1, before or after the change | 4000 9.00, SHOP 9.00, PLANT 72.00 |
| 3 | PLANT issues 2 after the change, before or after the freight | 4000 18.00, PLANT 6 pieces, 54.00, SHOP 18.00 |
| 4 | The 2 are sent back after the change, before or after the freight | PLANT 90.00, SHOP 0.00 |
| 5 | Case 2, then the freight credited | 4000 8.00, SHOP 8.00, PLANT 64.00 |
| 6 | Case 3 under late-cost rule 1 | *Freight:* 4000 18.00, PLANT 54.00, SHOP 16.00, 2.00 stays on 4020. *A price difference of 10.00 after the issue:* 4000 16.00, PLANT 54.00, SHOP 16.00, 4.00 stays on 4020 |
| 7 | No move. PLANT had 10 more at 8.00 before the receipt; it issues 5 before the change and 5 after | 4000 45.00 and 41.67; PLANT 10 pieces, 83.33 |
| 8 | No move. PLANT issues 4 before the change, the issue is reversed after it, before or after the freight | 4000 0.00; layers of 6 pieces, 54.00, and 4 pieces, 36.00 |
| 9 | GLUE, freight on the receipt of 1 Dec | `carrying`: 4000 +10.00, layer 150.00. `fifo`: layer 210.00, 4000 unchanged, 2900 stays at −50.00 |
| 10 | GLUE, freight on the receipt of 1 Nov | 4000 +10.00; layer 150.00 with `carrying`, 200.00 with `fifo` |
| 11 | No move, `fifo` from 1 Jan. PLANT issues 4 and then 3, and the 4 come back, all in December | 4000 27.00; layer of 7 pieces, 63.00 |
| 12 | `fifo` from 1 Jan. PLANT gets 10 more at 8.00 after the receipt. It moves 8 to SHOP and then 4, of which 2 are the receipt's; SHOP consumes 8 and then issues 2, all in December | WIP 72.00 (the first transfer's 8.00); 4000 17.00 and SHOP 2 pieces, 17.00 (1.00 each, of the second's 2.00); PLANT 8 pieces, 64.00 |
| 13 | 4 moved to SHOP instead of 2. After the change SHOP issues 3 and gets 3 others at 8.00; then the transfer is sent back, before or after the freight | The issue 27.00; PLANT 10 pieces, 87.00, of them 4 at 33.00; SHOP 0.00 |

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST124 | C | As above | Each case, costing keeping up | The amounts of the table; `cost.layers` shows the same quantity and value |
| COST125 | C | As above | Each case, item costing stopped before any of its bookings and started after any later one (the change itself needs settled costs) | The same amounts every time |
| COST126 | C | Cases 7 and 8 | `cost.layers`; the `CA` lines | Case 8 has two layers, 6 at 54.00 and 4 at 36.00. Case 7's shares are 5.00 and 1.67 |
| COST127 | C | 10 WIDGET at PLANT, or 5 of them at SHOP; 2 taken out by an issue, count, shipment, consumption, transfer or purchase return, before the change of 1 Jan or after it; both opening values | Freight; then the 2 come back | Every piece costs 9.00 wherever it is; then every balance is as if the 2 had never been taken |
| COST128 | C | 2 at SHOP, 1 of them issued; freight 10.00 before the change. Or 4 to SHOP before the change, 3 of them to STORE after it, 2 of those issued | After the change freight 5.00, the goods invoice 10.00 higher, the first freight credited. Or freight 10.00 twice | Every piece costs 9.50: PLANT 76.00, SHOP 9.50, 4000 9.50, 4020 0.00. Or 10.00: PLANT 60.00, SHOP 10.00, STORE 10.00, 4000 20.00 |
| COST129 | C | The change, both opening values | Freight, also credited, then the change reversed; or the change reversed first and then freight | `item.moved-since-method-change` (`itemNo`), nothing written, the item stays FIFO. Or the balances of a company that never changed |
| COST130 | C | PostgreSQL, books written before the fix: case 1 with 10.00 on 4020, and a second freight of 10.00 that nothing has costed | Every event again to new workers; the first freight credited; a person's issues and receipts | PLANT 72.00, SHOP 18.00, 4020 10.00; then 64.00, 16.00, 10.00; then 72.00, 18.00, 0.00 |
| COST131 | C | 1 issued at SHOP on 28 Nov, 1 on 10 Dec, freight dated 5 Dec; case 2 | The shares' dates; the `CA` line explained | 5 Dec and 10 Dec; it names the freight invoice, the transfer and the issue |
| COST132 | C | 1,200 WIDGET at PLANT, or moved to SHOP; 1,100 issued on lines of 1 before the change; freight 12.00; the worker stopped | `cost.adjust` until nothing is pending, simulated and executed | At most 500 shares a batch, 1,100 in all, the location pending between them. 4000 +11.00; 100 pieces and 801.00 stay |
| COST133 | C | **Property.** Random histories with other goods, transfers, takings, goods brought back, freight and credits before and after the change, both opening values, costing stopping at random | — | Every balance is that of a worker that kept up; quantity 0 has value 0; a replay rebuilds the state and every event again changes nothing. A freight after the change adds to each balance what the rule says, calculated apart from the code. Just before or just after a `carrying` change it gives the same, apart from some cents |
| COST134 | C | 10 WIDGET at PLANT at 8.00; 4 shipped, 6 or 3 issued, C1 returns 1; FIFO; the return reversed | Freight 10.00 before the return, after it, after the change, or after the reversal; costing keeping up, and behind | COGS has the shipment's 4.00; 4000 has the issue only, 54.00 or 27.00; 0.00 or 3 pieces and 27.00 stay |
| COST139 | C | *Found in the review.* 10 WIDGET at PLANT at 8.00; 4 shipped, C1 returns 1; FIFO, or no change; the return reversed; C1 returns all 4 | Freight 10.00 before the change, after it, after the reversal, or at the end; costing keeping up, and behind | PLANT 90.00; COGS, 1510 and 4000 0.00 |
| COST140 | C | *Found in the review.* 5,000 WIDGET at 8.00; 490, 300 or no shipments of 1, FIFO, then 1,000 more, each a document of its own | Freight 50.00 | Every `cost.adjust` stays within the limit; each piece has 0.01 |
| COST141 | C | *Found in the review.* Late-cost rule 1, 800 of 1,200 issued before the change, a price difference after it, then an issue of 200 | `cost.adjust` by hand for the price difference, then for the issue | The second is refused, `cost.source-pending`, until the price difference is shared; the amounts are the worker's |
| COST142 | C | *Found in the review.* 10 WIDGET at 8.00 and 10 at 6.00; 4 shipped at 7.00, C1 returns 1; FIFO from 1 Jan; the return reversed; C1 returns all 4 | With and without freight 10.00 after the reversal | `carrying`: nothing stays on the shipment. `fifo`: −0.24 stays (point 7, exception) |
| COST143 | C | *Found in the review.* COST140 with the 5,000 moved to SHOP and shipped from there; 490, 300 or 1,000 before the change | Freight 50.00 | As COST140 |
| COST151 | C | One receipt with WIDGET on two lines at 8.00, 1 piece and then 2, or 1 and then 1; 1 issued, then 1 shipped; FIFO from 1 Jan with `fifo` | Freight 1.00 on the first line, or on the second | On the first: 4000 has all of it. On the second: the shipment and the piece on hand have 0.50 each, or the shipment 1.00 where nothing is on hand |

COST124, COST125 and COST133 also hold on PostgreSQL, case 2 with two workers at once.

**Erratum, 23 Dec 2026 (#1069, decided by the decision lead, 23 Dec 2026): a receipt has no more pieces left than the location has
on hand.** Late-cost rule 2 shares a late cost on an average item between what left after the receipt and what is left of the receipt
(`manufacturing.md`, decision 26). A transfer or a customer's return that is reversed takes its own goods back (#911), so it counted as
neither. But when some of its goods have left before, it takes other goods, and these can be the receipt's. The receipt still counted as
there, and a location without stock could keep the late cost. In case 1 below, SHOP had 0 pieces and 1.00. Now:

> When a late cost is shared over what left after the receipt, the receipt never has more pieces left than the location has on hand. A
> reversed transfer, or a reversed customer's return of goods shipped before the receipt, takes the location's other goods first. What it
> takes beyond them are pieces of the receipt: it takes their part of the late cost and passes it on.

1. **The other goods** are one number, counted in the order of the bookings. It starts at the quantity on hand just before the receipt, and
   the document's other lines of the item count as goods in.

   | Booked after the receipt | The other goods |
   | --- | --- |
   | Goods in, also goods that come back from a taking booked before the receipt | Go up |
   | A transfer reversed; a customer's return reversed, when its goods were shipped before the receipt | Go down. Below 0, the missing pieces are the receipt's: this line gets their part. The number is 0 again |
   | Goods out, what brings them back, and a return of them that is reversed | Stay. These goods are taken from the receipt, less what came back (decision 26, #911) |

2. **Where the part goes.** A reversed transfer passes it on, in a notice, to the location its goods went back to. A reversed customer's
   return gives it to the item's adjustment account, as when the late cost comes first (#929). The shipment's account has the share of its
   own goods only.
3. **The order of the bookings.** When the reversal leaves no stock, the balances are the same whether the late cost is booked just before it or
   after it. When goods are left they can differ (previous erratum, point 7).
   - *A return of goods that were shipped after the receipt* stays as it was before #1069. When it is reversed, the late cost is with the
     goods that are still there, if it was booked before the reversal, and in the cost of sales if it was booked after it. No value is lost.
     Example at 8.00 a piece: PLANT has 10 and moves 1 to SHOP. SHOP receives 1, ships 1, moves 1 to PLANT and gets the shipped one back;
     that return is reversed. A late cost of 1.00 on SHOP's receipt gives PLANT 81.00 and 4010 0.00 before the reversal, 80.00 and 1.00 after it.
4. **Unchanged:** every history without such a reversal after the receipt, a late cost that comes in a notice, late-cost rule 1, and FIFO
   and specific items, whose reversals take layers.
5. **Books that exist.** Nothing is worked out again. What a location without stock has kept stays until goods arrive there or a person moves it
   (previous erratum, point 8). A credit memo for an invoice of before follows the new rule: in case 1, SHOP has 1.00 from before, the credit
   takes 1.00 from PLANT, and SHOP keeps its 1.00.
   - *What the user is told,* in the release note: "Freight and price differences no longer stay at a location without stock after a transfer or
     a customer's return was reversed. Amounts that are there already are not corrected by themselves. A credit memo for an earlier invoice is
     shared by the new rule."
   - *Books of before #923* do not say what was on hand before the receipt. It is looked for, as in COST136, but only when a reversal takes more
     than what came in since the receipt.
   - *Known limit:* a transfer whose reversal was costed before #911. Those books do not say which line of the other location to tell, so the
     part stays at the location, as before.

Given **G-R(n, p)**: late-cost rule 2; WIDGET (average), n pieces at p received at PLANT on 2 Nov. "Receives" is a second purchase
receipt, and the late cost is for that one.

COST144's cases. No sales invoice is posted, so what shipped goods cost is on 1510 (shipped not invoiced), and only their part of the late cost is
on 4010. The issues' cost is on 4000, which is named where a returned piece's part goes there too:

| Case | Bookings | Late cost, booked last | Booked before the reversal |
| --- | --- | --- | --- |
| 1 | G-R(10, 8.00); 2 moved to SHOP, 1 of them issued; SHOP receives 1 at 5.00; the transfer reversed | 1.00: SHOP 0.00, PLANT 78.00 | The same |
| 2 | Case 1, then SHOP receives 5 more at 5.00 | 1.00: SHOP 25.00, PLANT 78.00 | The same |
| 3 | G-R(10, 5.00); 4 moved to SHOP and issued; SHOP receives 5 at 5.00; the transfer reversed | 5.00: SHOP has 1 piece, 6.00, PLANT 54.00 | SHOP 10.00, PLANT 50.00 |
| 4 | G-R(10, 8.00); 5 moved to SHOP, 1 issued; SHOP receives 1 at 5.00; the transfer reversed, then the issue | 1.00: SHOP 8.00, PLANT 78.00 | The same |
| 5 | G-R(10, 8.00); 2 moved to SHOP, both issued; SHOP receives 1 at 5.00; the issue reversed, then the transfer | 1.00: nothing is missing; SHOP 6.00, PLANT 80.00 | The same |
| 6 | G-R(10, 8.00); 2 moved to SHOP; SHOP receives 1 at 5.00, issues 1; the transfer reversed, then the issue | 1.00 stays with the piece that came back: SHOP 8.00, PLANT 78.00 | The same |
| 7 | G-R(1, 8.00); shipped, returned by the customer and issued; PLANT receives 1 at 5.00; the return reversed | 1.00: PLANT 0.00, 1510 8.00, 4010 0.00, 4000 6.00 | The same |
| 8 | G-R(5, 8.00); all shipped, 2 returned, then 1, and the 3 issued; PLANT receives 2 at 5.00; the return of 2 reversed | 2.00: PLANT 0.00, 1510 32.00, 4010 0.00, 4000 20.00 | The same |
| 9 | Case 8, but PLANT receives 4 at 8.00 | 4.00: PLANT has 2 pieces, 18.00, 1510 32.00, 4010 0.00, 4000 26.00 | PLANT 20.00, 1510 32.00, 4010 0.00, 4000 24.00 |
| 10 | G-R(3, 8.00); all shipped, 1 returned and issued; PLANT receives 4 at 8.00, ships 2, and both are returned; the first return reversed, then the second | 4.00: PLANT has 1 piece, 9.00, 1510 40.00, 4010 2.00, 4000 9.00 | PLANT 10.00, 1510 40.00, 4010 2.00, 4000 8.00 |
| 11 | PLANT has only the receipt of 10 at 8.00; 4 shipped, returned, the return reversed (as before #1069) | 10.00: PLANT 54.00, 1510 32.00, 4010 4.00 | The same |
| 12 | G-R(10, 8.00); 2 moved to SHOP and issued; SHOP receives 1 and 2 at 8.00 on two lines of one receipt; the transfer reversed | 1.00 on the line of 1: it takes the 2 of the other line. SHOP 9.00, PLANT 80.00 | The same |

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST144 | C | The table | Each case with the late cost in both places, all on one day and on a day each | The amounts of the table. Cases 1, 3 and 9 also on PostgreSQL |
| COST145 | C | The cases with a few cents more on every price and late cost; PLANT then issues what it has piece by piece | Item costing stops before each of the bookings in turn and starts at the end; it has batches of 8 names, also with books of before #923; someone costs by hand, simulated and executed | Every balance and the cost of every line are those of a worker that kept up |
| COST146 | C | Case 1, but SHOP receives 5 at 5.00 and issues 4 of them one by one. The version before has shared a part of the late cost of 5.00 out, and has not come to the reversal | The rest is costed; then a credit memo of 5.00 | What the version before began ends as it began: SHOP 1.00, PLANT 75.00. The credit follows the new rule: SHOP 1.00, PLANT 74.00 |
| COST147 | C | Case 1, but SHOP receives 1,601 at 5.00 and issues 1,600 on lines of 1, all costed before #923 | A late cost of 16.01; the same with 3 lines booked since; the same without the reversal | Every balance and line cost is that of books that record the quantity, in batches of at most 2,520 names. The search looks through 500 lines a batch. Without the reversal there is no search |
| COST149 | C | Case 1, its reversal costed before #911 | The late cost | SHOP 1.00, PLANT 77.00, for the account and the cost of both. Nothing is pending |
| COST150 | C | Each case without its late cost; then WIDGET is changed to FIFO from 1 Jan, with the opening value `carrying` or `fifo`; also with books of before #923 | The late cost | It goes where the table has it when it is booked last. Only with `fifo` two cases differ, because that value counts the last goods received as the ones on hand. Case 4: SHOP's piece is the one the late cost is for, so the 1.00 stays at SHOP. Case 12: SHOP's piece is of the line of 2, so the piece of the line of 1 went back, and the 1.00 goes to PLANT. Nothing is pending |

**Property (COST148):** random receipts, transfers there and back, issues, shipments and returns of a part, and reversals at one location; then
a late cost on each of its receipts. Each line gets the pieces that the rule, counted over the documents, gives it. No location without stock
has a value. Nothing of a late cost stays when the location was empty at any time since the receipt, unless goods taken after the receipt came back later.
What stays is never more than the pieces on hand. A third of the histories are costed in batches of 8 names, and a third also with books of before #923.

### Movements from orders (added 4 Dec 2026, `orders.md` C1, C2)

Orders O1 and O2 shipped before part B, so their movements exist and part B costs them. The rules above apply by
valuation, with these additions:

| Movement (kind) | Valuation | Adjustment offset |
| --- | --- | --- |
| Purchase receipt (`purchase-receipt`) | `stated`, like a receipt | None: a stated line is never adjusted |
| Receipt reversal | `fixed` to the receipt line | The item's **adjustment account** (as other `fixed` reversals of a `stated` line) |
| Shipment (`shipment`) | `outbound` | The movement row's `adjustmentAccount`, dimensions and **party** (the customer): COGS, never SNI (C1) |
| Shipment reversal | `follows` the shipment line | Same as the shipment it reverses |
| Price difference (`price-difference`, `revalue` of a named receipt line) | `revalue` | The price-difference account with the vendor as party (C1) |

**`revalue` (C2).** A `revalue` line changes value only, never quantity. Its provisional share was posted by the
invoice (`orders.md`, at on-hand quantity). Its actual share is:
- **average:** equal to the provisional share, so the adjustment is 0 and "average adjustments are zero" stays true;
- **FIFO:** round(D × left / in) of the named receipt line's layer when costing reaches the movement, where *in* is
  the layer's original quantity and *left* what is left of it; never below −(left value). The actual share is added to
  that layer. The difference from the provisional share is the adjustment, against the price-difference account with
  the vendor.

The `revalue` row carries D: `StockMovementLine.difference` (added in part B, null on every other line and on rows
written before it) is the invoice's difference for the named receipt line, so costing reads D from the movement row
alone. A `revalue` row without it is costed at its provisional share (adjustment 0).

With C2 in place, part B lifts `orders.md`'s refusal `order.fifo-not-available`: FIFO items may be received,
shipped and invoiced from receipts. OR170 is a part B scenario. The partial `follows` for returns (C3) stays with
orders O3.

**Offsets with a party.** Offset lines are grouped per (account, dimension set, party), with the party taken from the
movement row. The COGS split noted on #194 (the invoice's COGS at the invoice-time account and the invoice line's
dimensions, the shipment's adjustment at the shipment-time account and the order line's dimensions) stands: the
adjustment is always copied from the movement row, as for every other movement.

### `cost.adjust`: one batch

**`cost.adjust`** (`AdjustCost`) takes `itemNo`, `locationCode`, `fromVersion` (optional) and `toVersion` (optional).
It needs scope `cost.adjust`. It is the close step that PC2 of the period-close spec suggests. The worker sends it,
and a person or agent may send it too.

**What it reads** (B1). It reads its cost stream (`Get`), the item record (value read of the method), the inventory
setup (value read of the adjustment account), and the stock movement rows `stock-movement/…` from `fromVersion`
through `toVersion`. For a cross-stream `follows` line, it also reads the source's cost movement row. It **never reads
`stock/…`**: every read takes a shared advisory lock, and the stock stream is what postings lock. It reads only rows
that no posting writes again: movement rows are written once, and nothing but `cost.adjust` writes the cost streams.
- With `toVersion` given (the worker always gives it), it reads exactly the rows `fromVersion` … `toVersion`. A
  missing row is `cost.version-invalid` (`toVersion`, args `version`, the first missing).
- Without `toVersion` (a person's command), it reads forward from `fromVersion` until a row is missing. The missing
  row's absence is in its read set, so a posting that commits that version in between reruns the command. Only a
  person's command takes this cost.

**The batch** starts at `fromVersion`, which defaults to position + 1. It covers consecutive movements that have the
same posting date as the first one. A movement is **never split**. The batch **ends early** at the first of:
- the end of the read range;
- the next movement with another posting date;
- the movement that would take the batch past **1,000 lines**. A single movement of more lines still forms a batch on
  its own, and documents have at most 500 lines (*500 lines under `manufacturing.md` decision 101, #788*);
- the next movement for which the batch may have too few names left (*`manufacturing.md`, C4, #943*);
- a movement with a late cost of an average item that the batch does not share out to the end (*`manufacturing.md`,
  Forwarding is paged, #943*);
- a cross-stream `follows` line whose source is not yet costed.

`cost.applied.toVersion` records where the batch really ended. The worker continues from there.

**Guards** (spike Q3):

| Condition | Result |
| --- | --- |
| `fromVersion` given and not position + 1 | `cost.stale-batch` (`fromVersion`, args `position`). So the same movements in other batch boundaries change nothing |
| Nothing to cost (row position + 1 missing) | `cost.up-to-date` (`itemNo`). Nothing is written |
| The first movement has a cross-stream `follows` line whose source is not costed | `cost.source-pending` (`itemNo`, rule `source-costed`, args `item`, `location`, `version` of the source), suggesting `cost.adjust` for the source |
| `sources` with a notice that names a movement not costed yet (*erratum of 22 Dec 2026, #889, below*) | `cost.source-pending` (`itemNo`, rule `source-costed`, args `item`, `location`, `version` of that movement), suggesting `cost.adjust` for the item and location |
| Movements given while a late cost of the average item is still shared out there (*`manufacturing.md`, Forwarding is paged, #943*) | Not refused. The batch goes on with the late cost and costs none of the movements, with the warning `cost.late-cost-first` (`fromVersion`, args `item`, `location`, `version` of the movement to cost next) |
| Movements given while a cost notice is dated before them and the next notice can be applied (*the same erratum*) | `cost.source-pending` (`itemNo`, rule `notices-first`, args `item`, `location`, `date` of the earliest notice), suggesting the same |
| An unknown item or location | `item.not-found`, `location.not-found` |

The worker derives each batch's command id from (company, item, location, from, to), so a batch sent twice is a
duplicate. Together with the stale guard, this makes running cost adjustment twice change nothing.

**Events.** `cost.applied` goes into the cost stream with:
- `itemNo`, `locationCode`, `fromVersion`, `toVersion`;
- `movementDate` (the batch's posting date), `entryDate`, `documentNo` (or null when there is no entry);
- per line: `version`, `line`, `kind`, `quantity`, `provisional`, `actual`, `adjustment` and `takes` (each with layer
  version and line, quantity and value);
- the layers opened;
- `dependants`: the paired streams to wake.

The fold moves the position, the pool or layers, and the adjustment total. A synchronous projection writes one **cost
movement row** per costed line, `cost-movement/{company}:{item}:{location}:{version}:{line}`. Only `cost.adjust`
writes these rows.

**Adjustment of a line** is its actual cost minus its provisional value, as a change to the value on hand:
- for an `outbound` or `fixed` line, it is provisional − actual;
- for a `follows` line, it is actual − provisional;
- a `stated` line's adjustment is always 0.

**The adjustment's offset.** Offsets are **copied from the movement row, not validated again**. An account or
dimension value blocked since posting still takes its adjustment (COST18).

| Line | Offset |
| --- | --- |
| An issue or an issue's reversal | Its own offset account and dimensions, from the movement row |
| A count shortage | The adjustment account |
| A `fixed` line reversing a `stated` line (a receipt or count surplus) | The item's **adjustment account**. The original offset was already reversed at the original value (`inventory.md`, *Reversal*) |
| A transfer-out, or a destination's transfer-reversal line | The paired stream's inventory line, with that stream's stock reference |

**The adjustment entry.** There is one per batch, with document no. from series **`CA`**:
- one inventory line per stock reference, with its net amount, on the item's inventory account;
- offset lines grouped per (account, dimension set, party). The party is always null until orders bring customers and
  vendors. This follows the design doc: "grouped by dimension set and party … within each item and location batch";
- lines that group to zero are left out. With no line left, there is no entry and no number (COST46);
- texts are `{no} {item description}` and `{no} {account name}`;
- it is **dated** the batch's movement date if `cost.adjust` may post on that date: the period is open, or soft-closed
  and allows `cost.adjust`. Otherwise it is dated the first day after that on which it may post. If there is none, the
  command is refused `period.not-open` (`itemNo`, args `date`), and the movements stay pending. This is the design
  doc's rule ("original date if that period is open, otherwise the first open period").

**The period is checked only when an entry results.** A batch with no entry commits in any period state (COST24).

**Simulate** shows the event and the entry, with the `CA` number preview, and writes nothing. A simulated stock
posting does not run the worker, because the worker only sees committed events. So it shows the provisional value
and cost pending.

### The worker

**How it runs: the existing host worker pattern, not `IAsyncReactor`.** `IAsyncReactor` is declared in the kernel
abstractions, but nothing dispatches it in the running server: `AsyncReactorDispatch` is used only in tests, and no
module registers an async reactor. So the worker follows `TaxFilingService` and the e-invoicing workers:
- `InventoryServer` registers the hosted service `CostingService` (a `BackgroundService`) through `IHostedModule`, when
  the PostgreSQL kernel runs.
- `CostingService` reads the event log through an `EventSubscriber` named `inventory.costing`, which keeps its
  position.
- One instance runs at a time, under a `SubscriberLease`. Delivery is at least once.
  When the lease is lost: [every worker's lease](e-invoice-channel-seams.md#erratum-22-dec-2026-every-workers-lease-906)
  (WL1 to WL16, #906).
- It polls on a configurable interval (default 100 ms, as in the spike) and hands each event to `CostingWorker`.
  `CostingWorker` is a plain class that takes the event, committed reads and `IKernel`. Tests drive it directly
  against the in-memory kernel ("runs it to quiescence").

Wiring `IAsyncReactor` dispatch into the host (a subscriber, a lease, delivery) is not part of this increment.

The worker handles these events:
- `stock.movement-posted`, for that item and location;
- `cost.applied`, to continue that item and location, and to wake its `dependants` (*the erratum of 22 Dec 2026 below:
  not read for again when the worker's own batch left nothing*);
- `period.opened`, `period.soft-closed` and `period.reopened` (M7). On these it walks the directory
  (`stock.directory/{company}`) and retries every item and location with cost pending (*since #771 it finds them in the
  close rows of ADR 0064; one that fails does not keep the others from their turn, erratum of 22 Dec 2026, #927*).

It also tries the pending items without an event, at the start and regularly (*Pending items are tried again*, #924).

It reads committed state outside a command, so it takes no locks. It sends commands as
`new Actor("inventory.costing", ActorKind.System)`, the precedent being the bank inbox worker
(`BankImports.Actor`, `ActorKind.System`).

**The loop for one item and location.**
- **Skip.** An event whose stream version is at or below the cost stream's committed position is skipped; nothing is
  sent. Redelivered and stale events end here.
- **The range.** `fromVersion` = position + 1. `toVersion` = the newest movement row that exists, read from committed
  state when the batch is formed, never a version taken from an event, and at most `fromVersion` + 999 (a batch never
  costs more than 1,000 movement lines, so a longer backlog is sent as several batches; *500 lines and
  `fromVersion` + 499 under `manufacturing.md` decision 101, #788*). If `fromVersion` > `toVersion`, nothing is
  sent: the worker never sends a range with from > to.
- It sends `cost.adjust` under the derived id. Then, by result:

| Result | Next |
| --- | --- |
| Committed | Re-read the position (now `cost.applied.toVersion`) and the newest row; continue while position < newest (*may be skipped when the batch left nothing, erratum of 22 Dec 2026 below*) |
| A duplicate | Take the stored `cost.applied.toVersion` and continue |
| `cost.stale-batch` | Re-read the position and continue |
| `cost.up-to-date` | Stop |
| `cost.source-pending` | Stop. The source's `cost.applied` (its `dependants`) wakes it |
| `period.not-open` | Stop. A period event wakes it |
| Any other refusal | Stop and log the typed error. The item and location stays pending, so the close shows it, and the next movement, period event or pass (#924) retries it |

So COST73 holds: redelivery, a second worker, or a crash between steps end only in skips, duplicates or stale
refusals (spike Q3: "two
workers would race only into refused stale batches").

**Erratum, 22 Dec 2026 (#786): a batch that left nothing is not read after.** Reading costs one round trip a stream, and
after most batches there is nothing to find. So the worker may leave out two reads of an item and location:

1. *What may be left out:* the re-read after a committed batch, and the read when that batch's own `cost.applied` is
   delivered to the same worker. Its `dependants` are still handled as before.
2. *When:* only after a batch of movements this worker committed itself (not a duplicate, a stale or refused batch, a run
   of notices or a forwarding page) that left nothing: the read before it found no unapplied notice, no forwarding page
   and its newest row before the 500-movement limit; the batch reached that row, left no forwarding page and sent its own
   stream no notice. In every other case the table above holds as written.
3. *Why nothing is missed:* whatever gives the item and location new work commits an event of its own (a movement, a
   `cost.applied` or production costing that names it in `dependants`, a period event), after the read that found nothing.
   The subscriber delivers that event too, and it is read for. What the worker remembers is one command id per item and
   location, in the process only; after a restart, or in another worker, everything is read as before.
4. *Results are identical:* the position, the rows, the derived ids and every amount are the same. Only when an event is
   skipped after a failure is there a difference in time: one whose own re-read was left out finds the notice at its next
   movement, a period event or the next pass instead of at that re-read. It stays cost pending until then, so
   `cost.pending` blocks the close. (*Before #927 the event's remaining `dependants` were not handled either.*)

**Erratum, 22 Dec 2026 (#889, decided by the orchestrator; the rule of #879 for production orders): a notice that waits for
its movement.** An item and location's cost notices (`manufacturing.md`, *Costing part C*) are applied in the order they were
sent. They go before its movements while one of them is dated before the next movement. Together these two stopped an item
for good when item costing was behind: the next notice named a movement not costed yet, so it was refused, and that movement
was refused because a notice sent later was dated earlier. Nothing was thrown, nothing committed, and `cost.pending` blocked
the close. Now:

1. A notice **waits** while it names a movement of the item and location that is not costed yet. A notice that names several
   waits for the last of them.
2. A run of notices the worker sends, or `cost.adjust` picks itself, **ends before the first notice that waits**, also when
   the notices before and after it have the same date.
3. When the **next** notice waits, the movements go first, whatever the notices' dates: from the position up to and including
   the movement it names, and **no further** while a notice is dated before them. A batch that would go further ends early
   there, as at another posting date. After that the old order holds again: notices first while one is dated before the next
   movement.
4. **One rule in three places:** the worker's next batch, the check of `cost.adjust` with versions, and what `cost.adjust`
   with neither versions nor `sources` does. That last form is what the close blocker suggests, so sending it again and again
   costs everything, unless a transfer's source is not costed or no period takes the entry. The order is a deterministic
   calculation, not a choice a company makes, so it is no replaceable rule.
5. **Given by hand too early** it is refused `cost.source-pending`, field `itemNo`, with nothing written; simulate says the
   same. The code, field, rules and args have not changed. The texts have: the old catalogue text told a person to adjust the
   cost of the item whose cost they were adjusting (*Labels*). Both suggest `cost.adjust` with the item and location only,
   which now commits:

   | Given | Rule | Args | Message |
   | --- | --- | --- | --- |
   | `sources` with a notice that waits. The whole run is refused, also when the notices before it could be applied | `source-costed` | `item`, `location`, `version` (a movement the notice names that is not costed yet) | Stock movement {version} of {item} at {location} must be costed before its notice. |
   | Movements while the next notice can be applied and one is dated before them | `notices-first` | `item`, `location`, `date` (the earliest notice) | A cost notice of {item} at {location} dated {date} must be applied first; the next notice in order is {n}. |

6. **Amounts.** Nothing is lost or counted twice, and every history ends with nothing pending. The amounts per month and
   account are those of a worker that was never behind, with the exceptions below. All of them are older than this erratum
   and need no dead end; they are open.
   - *Cents.* A share posted with its movement or later, in a notice, can fall a cent apart, in a month and in a balance.
   - *A later notice before an earlier movement.* "Notices first" looks at every notice, but they are applied in the order they
     were sent. So a notice dated in December goes before a movement of November that waits, when a notice sent after it is dated
     earlier still. The movement then takes its share of the December cost in November. Balances are the same.
   - *A reversed output or receipt* (#894). Balances are the same.
   - *Goods brought back.* When an issue, consumption or shipment is reversed **after** it was given a share of a late cost, the
     reversal brings back its base value only and the share stays in the expense, work in progress or COGS. A late cost that
     comes after the reversal comes back whole (MF83). This also happens when costing is never behind, and it makes balances
     depend on what came first. It is a fault of its own, not decided here (#911).
   - *Average items.* Decided since by #923 (erratum above): 9.00 is left in stock, whether costing was behind or not. Before, a notice
     went into the average pool and was not shared with units already issued: 2 units at 8.00 come to SHOP on 28 Nov, 1 is
     issued on 5 Dec, and freight dated 30 Nov adds 2.00 to the two; 10.00 was left when costing kept up.
7. **Items stuck before this release** continue by themselves when the server starts (*#924, COST121; before it, the worker
   acted on new events only, and such an item needed a period event, a new movement or notice, or one `cost.adjust` with
   the item and location*).

Given **G-N**: `manufacturing.md`'s G-STOCK; MO-1 and MO-2, KIT 10 each, released 20 Nov. On 28 Nov MO-1 consumes SCREW 40
(4.00) and outputs KIT 4 (v1, 1.60). All of this is costed; then item costing is stopped, and production costing runs on.

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST76 | C | G-N; KIT 1 issued 5 Dec (v2); 10 Dec MO-2 outputs KIT 4 (v3) and consumes RESIN 1 of L-R1: notice 1, +3.40, names v3; 30 Nov MO-1 consumes SCREW 10: notice 2, +0.40, names v1 | Item costing starts | KIT/PLANT: movements 2–2, 3–3, notice 1, notice 2, in this order. KIT is 2.00 in November and +2.70 in December (MO-2's 3.20, RESIN's lot being 8.00, less the 0.50 issued); 1520 is 3.00 and 4.80; 4000 has the 0.50 in December. Nothing is pending; November and December close |
| COST77 | C | COST76, item costing still stopped | `cost.adjust` KIT PLANT, again and again; and the refusals: `sources` {1, 1} and {1, 2} | {1, 1} and {1, 2} are refused `source-costed`, version 3. `cost.adjust` commits the four batches of COST76, simulated and executed alike, then `cost.up-to-date` |
| COST78 | C | COST76 with KIT 1 issued on 10 Dec (v4) and on 12 Dec (v5), both posted before SCREW | Movements from 2, from 3 (to 5), then from 4 | 2–2; 3–3 and no further, although v4 has the same date; from 4 is refused `notices-first`, date 2026-11-30. The worker's order is 2–2, 3–3, notice 1, notice 2, 4–4, 5–5 |
| COST79 | C | G-N; MO-2 outputs KIT 4 on 5 Dec (v2) and on 10 Jan (v4), each followed by RESIN 1; KIT 1 issued 8 Dec (v3); then MO-1's SCREW of 30 Nov (notice 3) | Item costing starts | 2–2, notice 1, 3–3, 4–4, notice 2, notice 3: each notice right after its movement |
| COST80 | C | G-N and MO-2's output of 10 Dec with its RESIN, costed; KIT 1 issued 12 Dec (v3); on 12 Jan that output is reversed (v4), KIT 2 is output (v5) and RESIN 0.5 consumed; MO-1's SCREW of 30 Nov. Notices 3, 4 and 5 are dated 12 Jan; 3 names v2, 4 and 5 name v5; 6 is dated 30 Nov | `sources` {3, 5}; item costing starts | {3, 5} is refused `source-costed`, version 5. Notice 3, 3–3, 4–5, notices 4–5, notice 6 |
| COST81 | C | An ordinary month end: K with CNC hours, OH-CNC `fixed`; KIT output on 28 Nov, costed; KIT issued 2 Dec, output by MO-2 on 3 Dec, then hours; November's fixed overhead settled (dated 30 Nov) | Item costing starts | 2–2, 3–3, notice 1, notice 2; November closes |
| COST82 | C | No production: RESIN moved to SHOP from SUB-V3 (28 Nov, costed) and from PLANT (10 Dec, v3), issued from SHOP on 5 Dec (v2); freight on both receipts; a person costs PLANT, then SUB-V3 | Item costing starts | RESIN/SHOP: 2–2, 3–3, notice 1, notice 2 |

COST76 and COST78–COST82 hold on both kernels, and COST78 also with two workers at once. After each, delivering every event
again to new workers changes nothing. A property over random histories proves point 6.

**Erratum, 22 Dec 2026 (#924, #927, decided by the orchestrator): pending items are tried again.** The worker acted on events
only. An item whose event had passed waited for its next one: after a failure, or when an earlier version had left it stuck
(#889). And the first item that threw ended the loop over a period event's items or an event's `dependants`, so those after it
were not tried. Now:

1. **The pass.** `CostingWorker.CostPendingAsync` tries every item and location of the given companies that the close rows
   list as pending (ADR 0064), whatever its date, by *the loop for one item and location*, until nothing of it is left or it
   stops. An archived company's items are tried too: costing what was posted before the archive is not stopped
   (`company-archive.md`, CA46).
2. **When.** `CostingService` runs it when it has the lease, at the start, and then every **`Costing:PendingPassInterval`** (a
   `TimeSpan`; default 15 minutes, as the production period-end pass; zero: no pass at all, also not at the start). It does so
   for every tenant it serves and every company with something listed, read from the store, so a restart forgets none.
   The interval is zero or from 100 ms to one day, and so is `Costing:CyclePassInterval` (the cycle settlement pass). With any
   other value the server does not start, and the failure names the setting. A number alone counts days: `60` is 60 days.
3. **An item that waits** for something that has not come (`period.not-open`, `cost.source-pending`) costs one look: at most one
   read and one `cost.adjust`, whose refusal is not stored. It is no failure, and the log has no warning or error of it.
4. **An item that throws does not hold the others.** The pass, the period events and the loop over an event's own item and
   `dependants` give each its turn. What failed is thrown after the loop: one as its `CostingFailedException`, several as an
   `AggregateException` of these. The service logs each with its item, location and company. An attempt that is refused for
   another reason is logged as before (COST74), now with the company too.
5. **Three things end a loop at once:** a database that cannot be reached, a server that stops, and a lease that is lost
   (#906). A command or a lock that timed out is that item's own failure, although the database's client calls it transient
   too: the worker then asks whether the database answers, and goes on when it does (the rule of `manufacturing.md`, *One
   order does not hold the others*). An item that fails as the server stops, or as the lease is lost, does not make the
   service skip its event: the others had no turn, so the event counts as not delivered, and the next server gets it again.
6. **The retry rule is unchanged.** An event that failed is delivered again, at most 3 times, when any of its failures is
   transient; otherwise it is skipped at once. A failed pass is not repeated before the next.
7. **Reads.** The list is one read for a company, also when it is empty. Each listed item costs one more, and one more after
   each batch that may have left something (erratum of #786).
8. **Nothing is costed twice.** Only the server with the lease runs the pass, and another begins with a pass when it takes the
   lease over. A server that stops gives the lease back when its last event and its last pass have ended. Before each
   `cost.adjust` the pass asks whether its server still has the lease, and it ends when the lease is lost (#906,
   [every worker's lease](e-invoice-channel-seams.md#erratum-22-dec-2026-every-workers-lease-906)). A batch that is under way
   then can meet the same one of the next server. The derived ids and the version check hold, as for events (COST37): each
   movement is costed once.
9. **Amounts** do not depend on whether an event or a pass costed an item. The exceptions are those of the erratum of #889,
   point 6.

Given **G-3**: FILTER at MAIN, SHOP and STORE, at each 10 × 2.00 (2 Nov) and 10 × 3.00 (3 Nov); 15 go out on 4 Nov for 37.50 and
cost 35.00, so a location's costing posts 2.50 to its stock. "Missed" means that no event comes for it.

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST110 | B | G-3, all missed; also an issue at SHOP missed in a company that is then archived | A pass | Nine batches with the derived ids; 2.50 at each location on 4 Nov; nothing pending. A second pass, and every event after all, add nothing. The archived company's issue is costed |
| COST111 | B | G-3 with the issues on 30 Nov, missed; no period after November; MAIN throws, or STORE, or both | `period.opened` (December), `period.soft-closed` or `period.reopened` (November) | The healthy locations are costed, dated 1 Dec after `period.opened`, else 30 Nov. What failed is thrown, each naming its location, and the caller has what was sent |
| COST112 | B | MAIN costed; on 4 Nov 5 move to SHOP and 5 to STORE; on 5 Nov 1 goes out of MAIN. A person costs the transfers, so `dependants` are SHOP and STORE | That event, with MAIN, SHOP or STORE throwing | The other two are costed |
| COST113 | B | COST110, MAIN and STORE throwing; also two companies, one of which throws, in both orders | Two passes; then a third without the fault | SHOP is costed by the first, which reports MAIN and STORE together. The second tries those two once each and reports them again. The third costs them. The other company is costed |
| COST114 | B | 15 move from MAIN to SHOP on 30 Nov; November soft-closed without `cost.adjust`, no period after | Three passes; later December opens, that event missed, and one more pass | MAIN waits for a period and SHOP for MAIN: at most 3 reads and one `cost.adjust` each a pass, nothing written, thrown or logged. Then both are costed on 1 Dec, MAIN +2.50 and SHOP −2.50 |
| COST115 | B | Nothing pending; then 150 items missed, 3 of them throwing | A pass | One read and no command; then 147 costed, 3 reported, and at most 151 reads |
| COST116 | B | COST110; for the stop also a `period.soft-closed` event without a pass, whose first item throws as the server stops | The database goes away after the first read; a command of MAIN times out; the server stops during the first item | The pass ends after at most one more call; SHOP and STORE are costed and MAIN is reported; the pass ends and sends no more. The event comes again to the next server, which costs all three |
| COST117 | B | Random receipts, issues and transfers of a FIFO and an average item between three locations; the worker gets some events and misses others; passes in between, some with a location that throws. Also FILTER moved SHOP → STORE → SHOP → MAIN → STORE → MAIN with every event missed | Passes until one costs nothing: at most one more than there were transfers, because each arrival waits for the location before it (a property); four for the FILTER moved back and forth | Nothing is pending and every cost equals that of a worker that missed nothing; another pass adds nothing |
| COST118 | B | PostgreSQL, the hosted service. A server whose costing of FILTER threw has skipped G-3's events | A new server without the pass; one with it; one with it on which MAIN still throws at first | Without it all three stay pending. With it they are costed after the start and November closes. MAIN's failure is logged, and a regular pass costs it once the fault is gone |
| COST119 | B | The same, no pass. One location throws on a bug; another loses its connection twice; in both orders | `period.soft-closed` | The event is delivered three times and the second location is costed; the first stays pending |
| COST120 | B | COST118 with two servers; and two passes at the same time over 40 items and locations, transfers among them | The first holds the lease, then stops; both passes run | The second sends nothing until it has the lease, then its pass costs all. No pass throws, and every movement is costed once, with the costs of one worker |
| COST121 | C | A database that the version before #889 wrote: COST76's history, stuck, every event delivered | The server starts with this version | KIT/PLANT is costed with COST76's amounts though nobody sends or posts anything; nothing is pending; November and December close |

**It never writes what a posting locks, and never reads it.** A `cost.adjust` commit:
- writes only its cost stream, its cost movement rows, the journal, the `CA` series and, since #771 (ADR 0064), the close
  row `inventory.cost-reached` of its item and location, which no posting writes;
- reads only its cost stream, cost movement rows, stock movement rows, the item record, the inventory setup, the period
  calendar and the series.

It never reads or writes `stock/…`, `stock-serial/…`, `stock-lot/…` or `stock-document/…`. This is asserted on
every `cost.adjust` in the tests (COST71).

### Cost pending and the close block

- **Cost pending is derived, never written** (design doc, spike Q3). An item and location has cost pending while the
  movement row at its cost position + 1 exists. `stock.position` shows `costPending`. The value it shows is the
  provisional value plus the adjustment total, which is the actual value once nothing is pending.
- **Close blocker `cost.pending`** is hard, raised through `PeriodSlots.CloseBlockers`
  (`docs/specs/slice-4/period-close.md`).
  - **What it reads** (*corrected with #771, ADR 0064; before it, the cost stream and the movement row p + 1 of every item
    and location in the directory*). For the period [start, end], the provider reads the directory
    `stock.directory/{company}` with `Get`, and the close rows of ADR 0064, which tell the items and locations with costing
    work left. It reads nothing of the others. Of each of these it reads the first movement row past the last one the close
    rows know to be costed, by its date. When that is dated after `end`, and no forwarding page or notice is left, nothing
    there is pending in the period. Otherwise it reads the cost stream with `Get` (position p), the movement row p + 1 by
    its date, and the cost inbox with `Get` when a notice waits. It never reads `stock/…`.
  - **When it blocks.** Dates within a stream never decrease (`inventory.md`, decision 1), so that one row decides. If
    the row exists and is dated on or before `end`, it blocks.
  - **The blocker:** subject `{itemNo}:{locationCode}`; args `item`, `location`, `date` (that row's date) and
    `version` (p + 1); rule `cost-adjusted`; suggestion `cost.adjust` with `itemNo` and `locationCode`.
  - **Concurrency.** A batch, a notice, a new item and location's first movement (which writes the directory), or a
    movement that makes an item and location pending invalidates the close's read set, so the close reruns (PC9).
    Ordinary postings to one that is already pending change no answer the close has read, so they never rerun it. A
    movement dated after `end` does not block.
- The close reads the items and locations with costing work left, not all of them (*#771, ADR 0064; before it, O(item ×
  location) states once per close, open question 8*).

### Read models

- **`stock.position`** (from `inventory.md`) gains `costPending`, and `value` = provisional value + adjustment total,
  with `unitCost` derived from it.
- **`stock.ledger`** rows gain `cost` (the actual cost, signed, null while pending) and `costStatus` (`pending` or
  `costed`). Both are read from the cost movement row, by key.
- **`cost.layers`** (`?itemNo&locationCode`, both required) lists the open FIFO layers, oldest first. Each row has the
  document, date, quantity and value in, quantity and value left, and unit cost (6 decimals), all of the base cost, and
  the later costs left (R, #911). For an average item, there is one row: the pool.
- **`cost.pending`** lists the items and locations with cost pending, each with the first pending version and its
  date. It is read from the directory, and it is the close workbench's list.
- **`explain`** of a `CA` line shows the batch, the movements with their provisional and actual cost and their takes
  (each `cost.applied` line carries its movement's `documentNo` for this),
  and the command: `cost.adjust`, sent by the worker (`inventory.costing`, a system actor) or by a person.

## 1. Moving average

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST1 | B | SHOP: ST-1 2 Nov W 10 × 12.50; ST-2 2 Nov W 5 × 13.10; ST-3 5 Nov issue W 4 (provisional 50.80) | The worker runs | Two batches, `cost.adjust` W SHOP 1–2 (2 Nov) and 3–3 (5 Nov), each under its derived id. Batch 2's `cost.applied`: line v3/1, outbound, provisional 50.80, actual round(190.50 × 4 / 15) = 50.80, adjustment 0.00; `documentNo` null; **no entry and no CA number**. Pool 11 / 139.70. Position 3, 5 Nov. Adjustment total 0.00 |
| COST2 | B | Any sequence of `inventory.md` documents on average items (a property) | The worker runs | Every line's actual cost equals its provisional value. No `CA` entry is ever posted. At every position, the pool equals the provisional quantity and value |
| COST3 | B | INV72 (the capped reversal of W at SHOP) | The worker runs | The `fixed` line's actual cost is 77.25, capped at the pool, as its provisional value was. Pool 2 / 0.00. No entry |

## 2. FIFO

Given **G10**: SHOP: ST-1 2 Nov F 10 × 2.00 (20.00); ST-2 3 Nov F 10 × 3.00 (30.00).

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST10 | B | G10; ST-3 4 Nov issue F 15, offset 4000 (provisional round(50.00 × 15 / 20) = 37.50) | The worker runs | Batch 3–3 takes ST-1 10 / 20.00 (emptying it) and ST-2 5 / round(30.00 × 5 / 10) = 15.00: actual 35.00, adjustment +2.50. Entry **CA-1** 4 Nov: 1500 +2.50 (stock FILTER/SHOP, `CA-1 Filter`), 4000 −2.50. Layers: ST-2 5 / 15.00. Provisional 12.50 + adjustment total 2.50 = 15.00 = the layers. 1500 for FILTER/SHOP: 20.00 + 30.00 − 37.50 + 2.50 = 15.00 |
| COST11 | B | COST10; ST-4 6 Nov issue F 2 | The worker runs | Provisional round(12.50 × 2 / 5) = 5.00; actual round(15.00 × 2 / 5) = 6.00; adjustment −1.00. CA-2 6 Nov: 4000 +1.00, 1500 −1.00. Provisional 7.50 + total 1.50 = 9.00 = ST-2 3 / 9.00 |
| COST12 | B | COST11; ST-5 7 Nov issue F 3 (the last) | The worker runs | Provisional 7.50 (all that is left); actual 9.00 (all of ST-2); adjustment −1.50; CA-3. Quantity 0, provisional 0.00, total 0.00, no layers. 4000 over ST-3 to ST-5 nets +50.00 = 20.00 + 30.00, the actual cost of everything issued |
| COST13 | B | SHOP: F 3 × 3.333333 (10.00); three issues of F 1 | The worker runs | Takes of 3.33, 3.34 and 3.33: each from the layer's remaining value and quantity, and the last takes what is left. Provisional values are the same, so there are no entries |
| COST14 | B | G10; ST-3 4 Nov issue: F 8 at DEPT SALES, F 7 at DEPT OPS | The worker runs | Provisional: 20.00 (round(50.00 × 8 / 20)) and 17.50 (round(30.00 × 7 / 12)). Actual: 16.00 (8 of ST-1), and 4.00 (ST-1's last 2) + 15.00 (5 of ST-2) = 19.00. Adjustments: +4.00 and −1.50. CA-1: 1500 +2.50 (FILTER/SHOP), 4000 −4.00 (DEPT SALES), 4000 +1.50 (DEPT OPS) |
| COST15 | B | SHOP: ST-1 2 Nov receipt F 10 × 2.00; ST-2 2 Nov issue F 4 | The worker runs | One batch, 1–2 (same date). Actual 8.00 = provisional. No entry |
| COST16 | B | MAIN: ST-1 2 Nov S 1 × 350.00, serial SN-1 (A-02); ST-2 3 Nov S 1 × 380.00, SN-2 (A-02); ST-3 4 Nov issue S, serial SN-2 | The worker runs | FIFO takes the oldest layer, ST-1's 350.00, not SN-2's own cost. Provisional round(730.00 × 1 / 2) = 365.00; adjustment +15.00 (CA-1). Specific costing comes later (open question 2) |
| COST17 | B | SHOP: P lot L-1 10 × 4.00 (2 Nov); lot L-2 10 × 5.00 (3 Nov); issue P 5 lot L-2 (4 Nov) | The worker runs | FIFO runs over the item and location, not the lot. The issue takes 5 of the 2 Nov layer: 20.00. Provisional round(90.00 × 5 / 20) = 22.50; adjustment +2.50 |
| COST18 | B | G10; ST-3 4 Nov issue F 15 with offset 4100 at DEPT SALES; then 4100 blocked and DEPT SALES blocked before the worker runs | The worker runs | CA-1: 1500 +2.50, 4100 −2.50 (DEPT SALES). The offset and its dimensions are copied from the movement row, not validated again |
| COST19 | B | SHOP: F 2 × 0.125 (0.25); issue F 1; the worker runs | — | The take is round(0.25 × 1 / 2) = round(0.125) = **0.13** (away from zero; banker's rounding would give 0.12), equal to the provisional value. The next take is the 0.12 left |

## 3. Adjustment dates and periods

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST20 | B | G10 and ST-3 (as COST10) dated 30 Nov; the worker stopped until 2 Dec | The worker runs on 2 Dec | CA-1 is dated **30 Nov**: November is open |
| COST21 | B | The same; November soft-closed, allowing only `revaluation.post` | The worker runs | CA-1 is dated **1 Dec**. `cost.applied` has `movementDate` 30 Nov and `entryDate` 1 Dec |
| COST22 | B | The same; November soft-closed, allowing `cost.adjust` | The worker runs | CA-1 is dated 30 Nov |
| COST23 | B | The same; November soft-closed without `cost.adjust`, and no period after November | `cost.adjust` FILTER SHOP; then `period.open` December | `period.not-open` (`itemNo`, args `date` 2026-11-30), suggesting `period.open`. Nothing written; cost still pending. When December opens, the worker (woken by `period.opened`) posts CA-1 dated 1 Dec |
| COST24 | B | W at SHOP (average) with a movement dated 30 Nov; November soft-closed without `cost.adjust`; no period after | The worker runs | The batch commits: there is no entry, so the period is not checked. W/SHOP is no longer pending |

## 4. Batches, idempotency, simulate

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST30 | B | COST10, committed by the worker | Send the worker's batch 3–3 again with its derived id | A duplicate: one CA-1, one `cost.applied` |
| COST31 | B | COST10 committed (position 3) | `cost.adjust` FILTER SHOP with `fromVersion` 3; with `fromVersion` 2 | `cost.stale-batch` (`fromVersion`, args `position` 3) both times. Nothing written |
| COST32 | B | COST10 committed; an item and location that never moved | `cost.adjust` FILTER SHOP; `cost.adjust` WIDGET SHOP; `cost.adjust` NOPE SHOP | `cost.up-to-date` (`itemNo`) both times, and nothing written; `item.not-found` (`itemNo`) |
| COST33 | B | G10 and ST-3, the worker stopped (versions 1, 2 and 3 on 2, 3 and 4 Nov) | `cost.adjust` FILTER SHOP with `toVersion` 1, by a person; then the worker | The person's batch is 1–1. The worker then sends 2–2 and 3–3; its earlier view, 1–1, would be stale. The layers, takes, CA-1 and every cent equal COST10's |
| COST34 | B | SHOP: a receipt of F 3,000 × 2.00 on 10 Nov, then 2,500 one-line issues of F 1 on 10 Nov | The worker runs | Batches of 500 lines: 1–500, 501–1,000, 1,001–1,500, 1,501–2,000, 2,001–2,500 and 2,501–2,501 (*amended by `manufacturing.md` decision 101, #788; before it, 1,000, 1,000 and 501 lines*). The receipt is in the first batch; no movement is split. Each batch is its own `cost.applied`, every adjustment is 0.00 (one layer), and there are no entries. Position 2,501 |
| COST35 | B | Stream FILTER/SHOP at version 5, position 3 | `cost.adjust` with `toVersion` 9; with `fromVersion` 4 and `toVersion` 3 | `cost.version-invalid` (`toVersion`, args `version` 6: the first missing row); `cost.version-invalid` (`toVersion`) |
| COST36 | B | G10 and ST-3, the worker stopped | Simulate one plan of three steps: `cost.adjust` FILTER SHOP 1–1, 2–2 and 3–3 | The simulation returns three `cost.applied` and CA-1, with the number preview CA-1 on step 3. Nothing written: the position is still 0, and cost is still pending |
| COST37 | B | The worker's derived ids | Two workers on two app servers process the same events (PostgreSQL) | Every batch commits once. The others end as duplicates, `cost.stale-batch` or `cost.up-to-date`. The **business fingerprint** (journal, stock and cost events, cost state, cost movement rows) equals a single worker's run. The command log and audit differ only by the refused commands |
| COST38 | B | A person's `cost.adjust` FILTER SHOP without `toVersion`, while a posting creates version 4 between the command's phases | — | The command reruns: the absence of row 4 was in its read set. It then costs through version 4 |

## 5. Transfers and reversals

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST40 | B | MAIN A-01: ST-1 2 Nov F 10 × 2.00; ST-2 3 Nov F 10 × 3.00. ST-3 4 Nov: transfer F 15 MAIN A-01 → SHOP (provisional 37.50 out and in) | The worker runs | MAIN batch 3–3: transfer-out actual 35.00; CA-1 4 Nov: 1500 +2.50 (FILTER/MAIN), 1500 −2.50 (FILTER/SHOP); `dependants` [FILTER/SHOP]. SHOP batch 1–1: the transfer-in follows MAIN v3 line 1: actual 35.00, adjustment −2.50 recorded, **no entry**. SHOP layer: ST-3 15 / 35.00. MAIN: 12.50 + 2.50 = 15.00 (ST-2 5 / 15.00). SHOP: 37.50 − 2.50 = 35.00. The 1500 balance per stock reference equals each |
| COST41 | B | COST40's postings, the worker stopped | `cost.adjust` FILTER SHOP | `cost.source-pending` (`itemNo`, args `item` FILTER, `location` MAIN, `version` 3), suggesting `cost.adjust` FILTER MAIN. Once MAIN is costed, the worker costs SHOP without being asked, woken by MAIN's `cost.applied` |
| COST42 | B | SHOP: ST-1 2 Nov receipt F 5 × 4.00; then COST40's transfer on 4 Nov (SHOP version 2); MAIN not yet costed | `cost.adjust` FILTER SHOP | Batch 1–1 commits and ends early, before the transfer-in (`cost.applied.toVersion` 1). SHOP is still pending at version 2 |
| COST43 | B | G10 | ST-4 5 Nov: `stock.reverse` ST-1 (untouched) | Posting: the `fixed` line at 20.00, and the offset 4000 +20.00. Costing takes ST-1's own layer, 10 / 20.00: adjustment 0.00, no entry. Layers: ST-2 10 / 30.00 |
| COST44 | B | G10; ST-3 4 Nov issue F 5 (provisional 12.50, actual 10.00 from ST-1, CA-1 +2.50) | ST-4 5 Nov: `stock.reverse` ST-1 (10, with 15 on hand) | Posting: inventory 20.00 (ST-1's value, ≤ 37.50); offset 4000 reversed at 20.00, no difference. Costing: ST-1's layer has 5 / 10.00 left, which it empties, then 5 of ST-2, 15.00: actual 25.00, adjustment −5.00. CA-2 5 Nov: 1500 −5.00 (FILTER/SHOP), 4000 +5.00. That is the **adjustment account**; in these givens it is also ST-1's offset account. Provisional 17.50 + total −2.50 = 15.00 = ST-2 5 / 15.00 |
| COST45 | B | COST10 (ST-3 issue 15, actual 35.00, CA-1) | ST-4 5 Nov: `stock.reverse` ST-3 | An inbound line that `follows` v3: provisional 37.50, actual 35.00, adjustment −2.50. CA-2 5 Nov: 1500 −2.50, 4000 +2.50 (ST-3's offset). New layer ST-4 15 / 35.00, after ST-2's 5 / 15.00. 4000 nets to 0 over ST-3, CA-1, the reversal and CA-2. Value 50.00 = the layers |
| COST46 | B | G10; ST-3 4 Nov issue F 15, and ST-4 4 Nov its reversal; the worker stopped | The worker runs | One batch, 3–4: the reversal follows the line costed just before it in the same batch. The adjustments +2.50 and −2.50 cancel per stock reference and offset group, so both lines are dropped: no entry, no number |
| COST47 | B | G10 | ST-3 4 Nov: a count at SHOP, F counted 17 (book 20) | Provisional shortage round(50.00 × 3 / 20) = 7.50; actual 3 of ST-1 = 6.00; adjustment +1.50. CA-1: 1500 +1.50, 4000 −1.50. A later count surplus of 2 at unit cost 2.50 opens a layer 2 / 5.00, with adjustment 0 |
| COST48 | B | MAIN: W receipt (v1, 2 Nov), bin move A-01 → A-02 (v2, 3 Nov) | The worker runs | Batch 2–2 costs the move: two lines with no value, no entry; position 2. Cost pending was true until then |
| COST49 | B | COST40 costed (SHOP layer ST-3 15 / 35.00; MAIN layer ST-2 5 / 15.00) | ST-4 5 Nov: `stock.reverse` ST-3 (the transfer); the worker runs | Posting: SHOP −15, `fixed` to its transfer-in, provisional 37.50 (it takes the last unit, so exactly V); MAIN A-01 +15, `follows` the SHOP line, 37.50; entry 1500 +37.50 (MAIN), 1500 −37.50 (SHOP). SHOP's batch: actual 35.00 (its own layer), adjustment +2.50, paired with MAIN. CA-2 5 Nov: 1500 +2.50 (FILTER/SHOP), 1500 −2.50 (FILTER/MAIN); `dependants` [FILTER/MAIN]. MAIN's batch: the line follows, actual 35.00, adjustment −2.50 recorded, no entry; new layer ST-4 15 / 35.00. End state: SHOP 0 / 0.00; MAIN provisional 50.00 + total 0.00 = 50.00 = ST-2 5 / 15.00 + ST-4 15 / 35.00 |

## 6. Cost pending and the close

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST50 | B | G10 and ST-3, an issue dated 28 Nov; the worker stopped | `period.close` November | Refused. `errors[0]`: `period.close-blocked`, field `start`, rule `cost-adjusted`, suggestion `cost.adjust`, args `from` 2026-11-01, `to` 2026-11-30, `count` 1, `blockers` `cost.pending`. `errors[1]`: `cost.pending`, field `start`, args `item` FILTER, `location` SHOP, `date` 2026-11-28, `version` 3, suggestion `cost.adjust` with `itemNo` FILTER and `locationCode` SHOP. Nothing written. The close's read set has no `stock/…` key |
| COST51 | B | COST50 | The worker runs, or a person sends `cost.adjust`; then `period.close` November | It closes: `period.closed`, warnings null |
| COST52 | B | November costed; one pending movement, dated 2 Dec | `period.close` November | It closes: pending cost dated after the period does not block |
| COST53 | B | COST40's transfer dated 29 Nov; nothing costed | `period.close` November | Two blockers, in subject order: `FILTER:MAIN` (date 2026-11-02, version 1) and `FILTER:SHOP` (date 2026-11-29, version 1); `count` 2 |
| COST54 | B | COST50 | Simulate `period.close` November | The same refusal as executing, with nothing written (the preview, PC5) |
| COST55 | B | November soft-closed, allowing `cost.adjust` (the month-end workflow); ST-3 pending, dated 28 Nov | The worker runs; then `period.close` November | CA-1 is dated 28 Nov. Then the close commits |
| COST56 | B | PostgreSQL, many rounds | A stock posting dated 30 Nov, a `cost.adjust` and `period.close` November, concurrently | There is never a committed close whose decision missed a movement or batch committed before it. Either the posting commits first and the close reruns and is refused `cost.pending`, or the close commits first and the posting is refused `period.closed`. A posting to a stream that was already pending never makes the close rerun |
| COST57 | B | The `cost.pending` list after COST50, and after COST51 | `cost.pending` | FILTER / SHOP, version 3, 28 Nov. Then empty |

## 7. Read models and explain

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST60 | B | COST10, before and after the worker runs | `stock.position?itemNo=FILTER&locationCode=SHOP` | Before: quantity 5, value 12.50, unit cost 2.500000, `costPending` true. After: 5, 15.00, 3.000000, false |
| COST61 | B | The same | `stock.ledger?documentNo=ST-3` | Before: provisional −37.50, `cost` null, `costStatus` pending. After: `cost` −35.00, costed |
| COST62 | B | COST10 | `cost.layers?itemNo=FILTER&locationCode=SHOP` | One row: ST-2, 3 Nov, in 10 / 30.00, left 5 / 15.00, unit cost 3.000000. For W at SHOP after COST1: one pool row, 11 / 139.70, unit cost 12.700000 |
| COST63 | B | COST10 | `explain` CA-1's 1500 line | Batch FILTER/SHOP 3–3; movement ST-3 (issue, 4 Nov): provisional 37.50, actual 35.00, takes ST-1 10 / 20.00 and ST-2 5 / 15.00; command `cost.adjust`, by the system actor `inventory.costing` |
| COST64 | B | COST40 | `explain` the balance of 1500 by stock reference | FILTER/MAIN 15.00 (ST-1, ST-2, ST-3, CA-1); FILTER/SHOP 35.00 (ST-3, CA-1) |

## 8. The worker and contracts

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| COST70 | B | The shipped distribution | Generate contracts | `cost.adjust` in REST, MCP (`cost_adjust`) and UI metadata, with en and et labels. Properties `commandId, fromVersion, itemNo, locationCode, toVersion`, required `commandId, itemNo, locationCode`. Scope `cost.adjust`. Event `cost.applied`. Reads `cost.layers` and `cost.pending`. Every new error code has en and et texts and next steps. `item.create` now accepts `fifo` |
| COST71 | B | Every `cost.adjust` commit and every `period.close` in the test suites | Inspect the read set and the write set | `cost.adjust` writes only `cost/…`, `cost-movement/…`, journal lines and the `CA` series (since #771 the kernel also folds the close row `inventory.cost-reached` from it, ADR 0064). It reads only `cost/…`, `cost-movement/…`, `stock-movement/…`, the item record, the inventory setup, the period calendar and series. `period.close` reads for inventory the directory, the close rows of ADR 0064 (#771) and, of the items and locations these list, `cost/…`, `stock-movement/…` and the cost inbox. Neither reads or writes a `stock/…`, `stock-serial/…`, `stock-lot/…` or `stock-document/…` key |
| COST72 | B | **Load scenario** (run on demand with the load tests, not in CI). PostgreSQL: F at SHOP, 100 issues/s for 60 s with receipts in between, and the worker running | Inspect every rerun | No rerun's changed read is a `cost/…`, `cost-movement/…` or `CA` key: postings rerun only because of other postings on the same stock stream. Cost pending clears within 5 s of the load stopping |
| COST73 | B | Any committed history | Redeliver every `stock.movement-posted`, `cost.applied` and period event to the worker | Only skipped events (version at or below the position), duplicates, `cost.stale-batch` and `cost.up-to-date`; no `cost.adjust` with `fromVersion` > `toVersion` is ever sent. The business fingerprint (as COST37) does not change |
| COST74 | B | A `cost.adjust` refused for a reason the loop does not handle (injected) | The worker | It stops for that item and location and logs the typed error. The item and location stays pending, and `cost.pending` and the close blocker list it. The next movement, period event or pass (COST113) retries it |
| COST75 | B | **Host test** (PostgreSQL, `NewDay.Server` started as in the e2e and hosting tests, `CostingService` registered) | Post COST10's documents through REST; wait; then stop the host after one batch, restart it, and start a second host process | Without anyone sending `cost.adjust`, CA-1 is posted and `cost.pending` is empty within 5 s. After the restart, the `inventory.costing` subscriber resumes from its stored position, and nothing is costed twice (business fingerprint as COST37). With two hosts, one holds the lease and the other's `CostingService` waits. This proves the worker runs in the host, not only in tests |

## Invariants (property-tested)

The generator makes random sequences of `inventory.md` documents (receipts, issues, transfers both ways, bin moves,
counts, and reversals of random earlier documents), on W (average) and F, P and S (FIFO) at MAIN and SHOP, with dates
moving forward. In the same runs:
- the worker runs to quiescence at random points, and is stopped at others;
- people send `cost.adjust` with `toVersion`, giving random batch boundaries;
- periods are soft-closed and opened at random.

Over these, the following hold:

- **Inventory account = value on hand = open layers**, on stock-referenced lines, once the worker has caught up. Per
  stock reference, the inventory account's lines sum to the provisional value + adjustment total. That equals the
  value left in the open layers (FIFO) or the pool value (average), and the quantities match too. It also holds in
  total. This is the design doc's first test.
- **Running cost adjustment twice changes nothing.** After the run, every batch the worker sent is sent again
  (duplicates), the same movements are sent in other boundaries (stale), a fresh worker pass runs (up to date), and
  every event is delivered again. The business fingerprint does not change: the journal, the stock and cost events,
  the cost state, the cost movement rows and the stock state.
- **Replaying costs gives the same result to the cent.** Recosting every item and location from its movement rows in
  one pass, from version 1, gives every stored take, actual cost, adjustment and layer, cent for cent. The same holds
  for any random split into batches.
- **Replaying events rebuilds identical state.** The cost state and the cost movement rows rebuilt from `cost.applied`
  alone are identical.
- **FIFO order.** Every outbound take comes from the oldest layer with quantity left, except a `fixed` line's takes
  from its own layer. No layer is taken below zero.
- **Value is never stranded.** Layer and pool values are ≥ 0, and 0 when their quantity is 0.
- **Average adjustments are zero** in this increment.
- **Offsets net as decided.** Over a receipt and its reversal, the receipt's offset account nets to zero. Any
  difference is on the adjustment account.
- **Cost pending clears.** After the worker runs to quiescence and every needed period is open, nothing is pending,
  and closing any period that has only stock postings succeeds.
- **Costing stays off the posting locks** (COST71).

The spike's broken variants carry over as tests that must each fail a check:
- an adjustment one cent off;
- consuming the newest layer first;
- a unit cost derived per batch;
- an event without its takes;
- a batch without the version guard;
- a worker that skips an item;
- (new) a `cost.adjust` that reads `stock/…`, which COST71 must fail.

## Not in this increment

- **In `orders.md` (#139), already built (O1, O2):** goods received not invoiced, shipped not invoiced, and the
  minimal invoice price difference. Part B costs their movements (see *Movements from orders*). Increment 2 keeps
  recosting from an earlier point, backdating and landed costs. If increment 2 later spreads the consumed share of a
  price difference into COGS per consumption, the `revalue` row must carry a rule version, so that replaying older
  movements gives the same cents (`orders.md` C4).
- **Costing increment 2:** backdated inbound movements, recosting from an earlier point, and landed costs. All of these
  need the same machinery: undo the consumptions from a point, cost again, and append the differences.
- **Standard cost** (roll-up, versions, variances) and **specific cost** by lot or serial (open question 2).
- **Cost elements:** every layer has one value in this increment (open question 3).
- **Write-downs** to net realisable value, and their reversal: #445. They must land before any pilot holding stock
  reaches a year-end (Villem, 3 Dec).
- Changing an item's costing method (a revaluation command), revaluation scenarios, work in progress and production.
- An index of pending items and locations for the close (open question 8).

## Open questions (with the author's recommendation)

1. **Decided by Villem, 3 Dec:** valuation per item and location (decision 3), and write-downs in #445 before any
   stock pilot's year-end (decision 4). Both are recorded here for the reader.
2. **Standard and specific costing are deferred.** The design doc lists four methods, chosen per item. Increment 1
   refuses `standard` and `specific` at item creation, so no item can have a method that does not work. Serial items
   are FIFO meanwhile (COST16), which values serialized equipment at the oldest unit's cost, not its own.
   *Recommendation: specific costing next. It is a small change, because a serial or lot names its layer, the way a
   `fixed` line already does. Standard comes with manufacturing.*
3. **Cost elements are deferred.** The design doc says every layer keeps its value split by cost element. With only
   receipts at a stated cost, every value is "material", and splitting it adds a dimension to every take and
   adjustment for no information. *Recommendation: add elements with landed costs (increment 2), as an optional member
   of `cost.applied` that defaults to one material element on older events, so no event is rewritten.*
4. **Layers do not travel with a transfer.** The destination gets one layer at the transfer-out's actual cost, dated
   the transfer, so FIFO there is by arrival at the location. The alternative copies the source's takes as layers with
   their original dates. It needs more state, and differs only when a transfer spans several source layers.
   *Recommendation: one layer.*
5. **The worker costs average items too,** although their adjustments are zero in this increment. Skipping them would
   need a second definition of cost pending. *Recommendation: cost them. The batches are cheap: the spike costed
   50,000 movements in 2 s locally.*
6. **Adjustments into a soft-closed period move to the first day the worker may post** (COST21), as the design doc
   says. The month-end workflow soft-closes a month before its close steps, so its default allowed list should
   include `cost.adjust`. Otherwise the month's cost differences land in the next month. *Recommendation: add
   `cost.adjust` to the month-end workflow's allowed commands (ledger month-end G42) when this ships.*
7. **The transfer adjustment is posted by the outbound side's batch,** on both stock references, and the inbound side
   records it. In between, the inbound side's journal balance and its value on hand differ by that adjustment. The
   design doc's invariant holds "once the worker has caught up", so this is within it. *Recommendation: as described.
   The alternative only moves the gap to the other side.*
8. **The close reads every item and location.** That is fine for the reseller pilots, which have hundreds to a few
   thousand items. *Recommendation: add a pending index when a tenant passes about 10,000 item-locations, or when
   close takes over a second. The index would be a list of streams with a movement row past their cost position,
   maintained without a row that both sides write.* *Done in #771 (ADR 0064): the last movement posted and the last one
   costed are kept in rows of their own, each written by one side, and the close compares them.*

## Labels

| Member | en | et |
| --- | --- | --- |
| `cost.adjust` | Adjust cost | Korrigeeri kulu |
| `cost.applied` | Cost applied | Kulu arvestatud |
| `costPending` | Cost pending | Kulu arvestamata |
| `cost.layers` | Cost layers | Kulukihid |
| `cost.pending` | Cost is pending for {item} at {location} from {date}. | Kauba {item} kulu laos {location} on alates {date} arvestamata. |
| `cost.stale-batch` | This cost batch does not start where costing stands (version {position}). | See kulupakett ei alga sealt, kus kuluarvestus on (versioon {position}). |
| `cost.source-pending` | The cost of {item} at {location} must be brought up to date in order first. | Kauba {item} kulu laos {location} tuleb enne järjekorras lõpuni arvestada. |
| `cost.late-cost-first` | A late cost of {item} at {location} was passed on first. Movement {version} is not costed yet. | Enne jagati edasi kauba {item} hilinenud kulu laos {location}. Liikumine {version} on veel arvestamata. |
| `cost.version-invalid` | Stock movement {version} of {item} at {location} does not exist. | Kauba {item} laoliikumist {version} laos {location} pole olemas. |
