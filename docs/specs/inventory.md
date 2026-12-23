# Inventory, increment 1: items, locations and bins, stock documents without orders

**Goal.** A company keeps stock of goods. Each item has a unit, a tracking setting (none, lot or serial) and a
costing method. Stock sits at locations, and in bins at the locations that use them. This increment adds the
documents that change stock without an order: a receipt, an issue, a transfer between locations, a move between bins
and a physical count. Each one moves quantity in the stock ledger, and posts its value to the inventory account and
an offset account through the ledger. Stock never goes negative, and two issues of the last unit cannot both commit.
Every document can be reversed and simulated.

Costing is part B, in `docs/specs/costing.md`: the actual cost of an issue under FIFO, the costing worker, cost
pending and the close block. Here every movement carries the **provisional** value the design doc gives it at
posting.

**Status.** Revised on 3 Dec 2026 after the spec review of e3e35c0, which found one blocker and eight majors. The
orchestrator's decisions are logged on #194. Villem decided his four questions on 3 Dec ("decide by best practice");
see *Decisions*. The remaining open questions carry the author's recommendation.

**Issues.** #140 (inventory and warehouse), under epic #13 and the design issue #138. This increment does not depend
on orders (#139). Purchase receipts, sales shipments, the provisional receipt and the item on sales and purchase lines
come with orders. Write-downs are #445. Decisions that are not already in the design doc are in
`docs/adr/0032-inventory-and-costing-increment-1.md`.

**Parts.** Each scenario is marked with its part. Part A is built first.

| Part | Scope | Costing methods |
| --- | --- | --- |
| **A1** | Items, locations and bins, the posting setup and protected accounts, receipts, issues, lots, serials, reversal of receipts and issues, concurrency, read models, contracts | Average only. `fifo` is refused with `item.costing-method-not-available` until part B |
| **A2** | Transfers, bin moves, counts and their reversals | Average only |
| **B** | Costing (`costing.md`): FIFO, the worker, cost pending, the close blocker, cross-stream `follows`. B1 and B2 ship together | Average and FIFO |

For average items, the provisional value posted in part A is the actual cost (`costing.md`, COST2). So part A is
correct on its own, without the worker.

**Design doc.** The sections this spec builds on:
- *Ledger and inventory*: the stock ledger, and "Lots, serials and bins, from the start".
- *Costing*: provisional cost and the costing worker, negative stock, backdating.
- *Concurrency and consistency*: "Stock checks are conditional updates in phase 2, so two sales of the last unit
  can't both commit".
- *Tests that must always pass*.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
journal lines (debit positive) or a typed error (`code`, field). Amounts are in EUR. Quantities have up to 6
decimals, unit costs 6, and values the accounting currency's decimals (2 for EUR). Every command scenario is also
simulated: the simulation returns exactly what execute writes, including the number preview, and writes nothing
(design rule 3).

## Decisions (Villem, 3 Dec 2026)

1. **No backdating in increment 1.** A movement is never dated before the latest movement of any stock stream it
   touches. Inbound backdating within an open period, as in the design doc, comes with recosting in costing
   increment 2. Outbound movements are never backdated.
2. **The count document** records the count date, the location, who counted, who approved, book against counted
   quantity, the difference and its value, and a reason. It is immutable and is corrected by reversal. Nothing
   country-specific is in the core: a country that needs more adds it in its localization.
3. **Valuation is per item and location.**
4. **Write-downs** are #445. They must land before any pilot that holds stock reaches a year-end.

## Model

### Module

- A new module, **`NewDay.Modules.Inventory`**, holds:
  - items, locations and bins;
  - the inventory posting setup;
  - stock documents, the stock ledger and its read models;
  - costing (part B).

  No existing module has items.
- Inventory depends on Finance's contracts: accounts, product posting groups, dimensions, and the account-uses slot
  below. Purchasing depends on them the same way. Finance does not depend on Inventory.
- The kernel gains one thing: an optional **stock reference** on a journal line (below).
- **Country-neutral.** Nothing in the module names a country, an authority or a format. Accounts come from the
  inventory posting setup, which a country pack fills. Labels are en and et on every command, field, event and error.

### Items

**`item.create`** (`CreateItem`) has these fields:

| Field | Rule |
| --- | --- |
| `no` | 1–20 characters: uppercase letters, digits, `.`, `-`, `_`. Unique per company |
| `description` | Required, at most 100 characters |
| `unit` | 1–10 characters of the same alphabet, e.g. `PCS`, `L`, `KG` |
| `productGroup` | A Finance product posting group. Required, and it must exist |
| `tracking` | `none`, `lot` or `serial`; default `none` |
| `costingMethod` | `average` or `fifo`; default `average` |
| `blocked` | Default false |

- The enums also list values that are refused until their increment:
  - `lot-and-serial` tracking is refused `item.tracking-not-available` (open question 4);
  - `standard` and `specific` costing are refused `item.costing-method-not-available`;
  - in part A, `fifo` is refused the same way, by `item.create` and `item.update` alike. The method check runs
    first, so in part A a `fifo` update is refused `item.costing-method-not-available` even when the item has moved
    (INV4).
- **`item.update`** (`UpdateItem`) takes `no` and any of the fields above; a null field is left as it is. Every change
  makes a new version (master data history, ADR 0006).
- The unit, product group, tracking and costing method are **locked once the item has moved**:
  `item.locked-after-movements`, on the field. Changing the costing method is a later revaluation command, as the
  design doc says.
- **`item-moved/{company}:{item}`** is a sync-projection row. The item's first movement, at any location, creates it,
  and nothing writes it again.
  - `item.update` reads it to decide the lock.
  - A posting reads it as a value read (does it exist?), and creates it when the posting is the item's first
    movement.
  - So an update and a first movement that run concurrently cannot both win (INV84), and later postings never conflict
    on the row.
- Items are a versioned record, `item/{company}:{no}`. Postings read the fields they use as value reads, so renaming
  an item does not rerun a posting in flight.

### Locations and bins

- **`location.create`** (`CreateLocation`) has these fields:
  - `code`: the item alphabet, at most 20 characters.
  - `name`: required, at most 100 characters.
  - `binsRequired`: default false, fixed at creation.
  - `bins`: codes in the item alphabet, at most 20 characters, unique within the location. Allowed only with
    `binsRequired`.
- **`location.update`** (`UpdateLocation`) takes `code`, `name`, `addBins`, `blockBins`, `unblockBins` and
  `blocked`.
  - Bins are never deleted.
  - A blocked bin takes nothing in. Stock can still leave it.
  - A blocked location refuses every movement except a reversal.
- At a location with `binsRequired`, every movement names a bin. At a location without it, no movement may name one.

### Inventory posting setup and protected inventory accounts

**`inventory.set-posting-setup`** (`SetInventoryPostingSetup`) takes `productGroup` (it must exist),
`inventoryAccount` and `adjustmentAccount`. The record is `inventory-posting-setup/{company}:{productGroup}`, with
versions.

- **The inventory account** holds the value of the group's stock on hand.
  - It must exist and must not be blocked.
  - It must **not allow direct posting** (`inventory.account-allows-direct-posting`).
  - It must have no other use (`account.in-use`, below).
  - Once set, it cannot change (`inventory.account-locked`). Moving value to another account is a later revaluation
    command.

  Only stock documents and cost adjustments post to it, just as only sales documents post to receivables.
- **The adjustment account** is the default offset of receipts and issues without an order, and the offset of count
  differences. It also absorbs the difference of a receipt reversal (*Reversal*).
  - It may change.
  - It must exist, must not be blocked and must allow direct posting.
  - It must not be an inventory account.

**Protected accounts (`account.uses`).** Finance declares a chained provider slot, `FinanceSlots.AccountUses`
(`account.uses`). The request is the company. The result is a list of `AccountUse(account, use, owner)`.
- **Finance** provides the accounts its own setups name: receivables, payables, VAT, and the sales and purchase
  accounts. It reads them from new sync projections that index the accounts each setup names (ADR 0032,
  consequences), so the provider reads one row, not every setup.
- **Payments** provides the accounts its payment setup (`payment-setup.set`) names: the write-off gains and losses
  accounts and the realised exchange gains and losses accounts.
- **Inventory** provides every account any inventory posting setup has named as an inventory account, from its row
  `inventory-account-uses/{company}`. The row is append-only: an account named once stays protected.
- **Orders** will provide the goods-received-not-invoiced and shipped-not-invoiced accounts (`orders.md`).
- **One refusal code.** Every check of the slot refuses with `account.in-use` (args `use`, the existing use, and
  `owner`), whatever the use:
  - Finance's `account.update` refuses to turn direct posting back on for an account the slot lists with a use that
    requires no direct posting (inventory; from orders, grni and shipped-not-invoiced), on field `directPosting`;
  - Finance's customer and vendor posting groups, the general posting setup and tax categories refuse an account the
    slot lists for another module's use, on the field;
  - Inventory refuses an inventory account that the slot lists with any other use, including the Payments accounts.
- This is the Ledger's remembered control accounts (`AccountUses` in `LedgerFolds`) done as a slot, so Finance never
  references Inventory, Payments or Orders.

**What the inventory account holds.** The invariant is stated on **stock-referenced lines**: per stock reference, the
inventory account's lines with that reference sum to the value on hand. Lines without a stock reference are a legacy
balance from before inventory, made by journals while the account still allowed direct posting. The setup record
shows that balance as the warning `inventory.unreferenced-balance` (args `balance`). It comes from the explain read of
the account by stock reference; no command handler reads a balance.

**The opening receipt** brings existing stock in. `stock.post-receipt` with `opening: true` takes no offset account
on its lines. Each line's offset is the item's inventory account **without** a stock reference, so the entry turns a
legacy balance into stock-referenced value (INV19). If there is no legacy balance, the opening receipt leaves a
negative unreferenced balance, and the same warning shows it. A company with no stock history uses an ordinary
receipt against its opening balance account (2900).

**Country packs.** `Localization.EE` adds, in a new pack version, the setup for its `GOODS` group: inventory 1500
*Varud*, adjustment 4000 *Kaubad, materjal ja teenused*. A company without a setup row for an item's group cannot post
that item: `inventory.setup-missing` (args `productGroup`, suggestion `inventory.set-posting-setup`).

**The pack upgrade of 1500.** The pack merge rule skips a record that already exists (`SetupStep.Exists`,
`SetupPacks.cs`), so changing 1500's flag in the pack's `account:1500` step does nothing on an existing company. The new
pack version therefore adds two steps:
1. **`account-update:1500:no-direct-posting`**, a new builder step (`SetupPackBuilder.AccountUpdate`) that sends
   `account.update` 1500 with direct posting off. Its own key gives it its own derived command id. Its `Exists` check
   is true, so the step is skipped and the account is left as it is, unless **all** of these hold:
   - the account exists, is not blocked and still allows direct posting;
   - its name and category are still the pack's (*Varud*, asset), so the tenant has not repurposed it;
   - `account.uses` lists no use for it;
   - the adjustment account 4000 is usable (absent, so the pack creates it now, or not blocked and allowing direct
     posting).
2. **`inventory-setup:GOODS`**, which runs `inventory.set-posting-setup` GOODS → 1500 / 4000. It runs only when 1500
   is pack-shaped and 4000 is usable. 1500 is pack-shaped when the pack creates it now (a new company), or when it is
   unchanged and step 1 turns it off direct posting, or when it already has the pack's name and category, is not
   blocked, has direct posting off and has no use in `account.uses`. Otherwise (and when the GOODS setup exists, or the
   system has no inventory module) the step is skipped. Every check reads committed state, so the step does not depend
   on the order the plan evaluates them in, and the upgrade always commits: it never sends a command the setup's own
   validation would refuse. A skipped setup shows on the setup page as the warning `inventory.setup-not-applied` (args
   `productGroup`, `account`, suggestion `inventory.set-posting-setup`); `account` is 4000 when 4000 is the account
   that is unusable, else 1500. (Review of PR #457; decision logged on #194.)

A company whose 1500 was changed, or whose 4000 is blocked or has no direct posting, sets its inventory account up by hand (INV19a).

*Amended by auto-pack-updates (#505):* on an existing company the upgrade may now run in two parts: the automatic
additions of the pack update worker, then a person's *Update pack* for the 1500 update (Modifying) and the GOODS setup
(which requires it). The EE `InventorySetupProvider` reads `SetupPacks.EffectiveVersion` instead of
`AppliedSetupPackState.Version`, so INV19a's warning shows once the 1500 update is moot (AP52, AP56); while the update
waits for confirmation it does not show, and the System modules page says *Needs confirmation*.

### Bookkeeping with inventory before orders (the pilot's flow)

Until orders (#139) exist, purchase invoices keep expensing goods to 4000 *Kaubad, materjal ja teenused*, as the
pilots do today. Inventory moves the value between 4000 and 1500:

1. **The goods arrive.** `stock.post-receipt` at the invoice's unit cost, against 4000 (the default offset). It debits
   1500 and credits 4000, so 4000 then holds only what has not gone into stock.
2. **The goods are sold or used.** `stock.post-issue` debits 4000 and credits 1500 at cost.
3. **The count corrects shrinkage** against 4000.

At the end of the month, 4000 is the cost of goods sold and used (purchases minus the increase in stock), and 1500
equals the stock on hand. Orders will replace step 1 with a purchase receipt against goods received not invoiced,
which no longer depends on the invoice.

### Stock documents and movements

There are five posting commands. Each makes one **document**, numbered from series **`ST`**, in the stream
`stock-document/{company}:{no}`.

| Command | Header | Lines | Stock | Journal |
| --- | --- | --- | --- | --- |
| **`stock.post-receipt`** (`PostStockReceipt`) | `postingDate`, `locationCode`, `opening` | `itemNo`, `quantity`, `unitCost`, `bin`, `lot`, `lotExpiry`, `serials`, `offsetAccount`, `dimensions` | Inbound | Inventory debit, offset credit |
| **`stock.post-issue`** (`PostStockIssue`) | `postingDate`, `locationCode` | `itemNo`, `quantity`, `bin`, `lot`, `serials`, `offsetAccount`, `dimensions` | Outbound | Offset debit, inventory credit |
| **`stock.post-transfer`** (`PostStockTransfer`), A2 | `postingDate`, `fromLocationCode`, `toLocationCode` | `itemNo`, `quantity`, `fromBin`, `toBin`, `lot`, `serials` | Out of one location, into the other | Inventory (to) debit, inventory (from) credit |
| **`stock.move-bins`** (`MoveStockBins`), A2 | `postingDate`, `locationCode` | `itemNo`, `quantity`, `fromBin`, `toBin`, `lot`, `serials` | Bin to bin | None: bin moves never touch the journal (design doc) |
| **`stock.post-count`** (`PostStockCount`), A2 | `postingDate`, `locationCode`, `countDate`, `countedBy`, `reason` | `itemNo`, `bin`, `lot`, `serial`, `countedQuantity`, `expectedQuantity`, `unitCost`, `dimensions` | The difference, in or out | As a receipt or issue, against the adjustment account |

**Line rules.**
- The item exists and is not blocked.
- The quantity is > 0 with at most 6 decimals, and a whole number for serial items.
- `unitCost` is ≥ 0 with at most 6 decimals, and is required on receipts.
- A document has at most 500 lines.
- The location exists and is not blocked.
- Bins follow the location (above).
- Lots and serials follow the item's tracking:
  - `lot` is required for lot items and refused for others;
  - `serials` is required for serial items and refused for others, one serial per unit (the count equals the
    quantity);
  - a serial appears once per document.
- Dimensions are checked as on journals (`dimension.not-found`, `dimension.value-not-found`).

**Offset account** (receipts and issues). The line's `offsetAccount`, or else the setup's adjustment account.
- It must exist, must not be blocked and must allow direct posting.
- It must not be an inventory account (`stock.offset-is-inventory`).
- With `opening: true`, a line may not name an offset (`stock.opening-offset`).

**Dimensions** of a line go on its offset line, never on an inventory line.

**The count document** (decision 2) has these fields:
- `countDate`: the day counted. On or before `postingDate` (`count.date-after-posting`); the period check applies to
  `postingDate` only (#194).
- `countedBy`: one or more person ids of the company's members (no upper limit, #194), from the person picker (picker `person`, a new lookup
  reference over the company's members). No names are stored; identity holds them. Ids are stored and compared in
  canonical form (a GUID as lower-case `D`, #194 m1); a counter named twice, also in two spellings of one GUID, is
  `count.counter-duplicate` on `countedBy[i]`.
- A serial is one unit: it may appear on only one line of a count, whatever the bin; the second line is
  `stock.serial-duplicate` on `lines[i].serial` (#194 M1).
- `reason`: required, free text treated like other document free texts (no length limit, #194).
- Per line: the book quantity, the counted quantity, the difference and its value.
- A count is one movement of kind `count` per stream with differences (#194). A count with no differences still
  draws a number, posts no movement or entry, and reverses with no movement.

**Who approved** is not a command field. The event records `approvedBy` as the person who posted: the actor when it
is a person, or the person an agent acts for.
- An agent with no person behind it is refused `count.needs-person`.
- When the approver is also one of the counters, the count posts and carries the **warning**
  `count.approver-is-counter` (field `countedBy[i]`), in the command result and on the document as
  `StockDocumentView.Warnings` (#194). A one-person company can therefore post counts. A later approval
  policy on `stock.post-count` can enforce separation and makes the approving person the approver.

**Membership, a kernel seam.** Inventory may not reference the host's identity module. `Kernel.Abstractions` gains a
chained provider slot `KernelSlots.CompanyMember` (`company.member`): request (company, person id), result the
membership (person id, status active or revoked) or none. The host fills it from its identity records
(`identity.membership/{person}`, read with `Get`, so a revocation racing a count reruns the count). The in-memory
kernel used in tests has an equivalent provider over a fixed member list, set in the givens. A person who is not an
active member is `count.person-not-member`.

**Erratum #945: only the host fills this slot.** Who is a member is what the host knows, not a rule another module may
answer differently. A slot like that is on the closed list `HostSlots`; `company.member` is the only one today.
- **HS1. At start-up.** Given a module that is not the host's (`IHostModule`), when it registers a provider, a refinement or
  a rule provider for such a slot, by type or by name, or declares the slot a decision rule, then the catalog is not built,
  and the problem names the module and the slot. This holds in every server, also in one without the identity module.
- **HS2. At install.** Given an extension whose manifest has a `Provider` or `RuleProvider` hook on such a slot, when it is
  verified or installed (`extensions.install`, simulated and executed), then it is refused with
  `extensions.invalid-manifest`, field `hooks`, rule `slot-host-only`, argument `slot`, and nothing is saved.
- **HS3. The lists are decisions.** An architecture test pins the slots on the list and the modules of the server that are
  the host's (the identity module only), and checks that every slot the identity module fills is on the list.

**Value of a line** (provisional, fixed at posting). All rounding is `MidpointRounding.AwayFromZero` at the
accounting currency's decimals (`Money.Round`).
- An inbound line with a stated cost (a receipt, or a count surplus with `unitCost`) is worth
  `round(quantity × unitCost)`.
- A count surplus without `unitCost` is valued at the item and location's provisional average when the line is
  posted. It needs stock already there (`count.unit-cost-required`).
- An outbound line is worth `round(V × q / Q)`, where V and Q are the item and location's provisional value and
  quantity before the line. The line that takes the last unit gets exactly V. This is the spike's partial-take rule,
  applied to the whole item and location, so no value is left at quantity zero.
- A transfer's inbound line has exactly its outbound line's value.
- Reversals are valued as in *Reversal*.

Lines of one document are valued **in line order**. The value goes into the movement and the journal. Costing (part
B) assigns the actual cost and posts the difference. Posting never decides valuation (design doc).

**Journal entry.** One per document, with document no. = the number, dated the posting date.
- One inventory line per document line, on the inventory account of the item's product group. It carries a **stock
  reference** (item, location) and no dimensions.
- Offset lines are grouped per (account, dimension set), in order of first appearance. Zero lines are left out.
- A transfer posts two inventory lines on the same account, the destination debit and the source credit, each with
  its own stock reference.
- Texts: `{no} {item description}` on inventory lines, and `{no} {account name}` on offset lines.

**Stock reference on journal lines (kernel).** `JournalLine` gets an optional `Stock`, a `StockRef(item, location)`.
The ledger stores it in two new nullable columns, and `explain` totals an account's balance by stock reference, as it
does by party. This keeps the design doc's "every value line: … item, location". It also makes "inventory account =
value on hand" checkable per item and location (ADR 0032 item 3).

### Streams and rows: the lock, buckets, the stock ledger

**The stock stream.** There is one per item and location, `stock/{company}:{itemNo}:{locationCode}`. Its state holds:
- the quantity per **bucket**, where a bucket is a bin and a lot (either may be null when not used);
- the item and location's total quantity and provisional value;
- the latest posting date.

Serial positions are **not** in it; they live only in the serial streams. Each document appends **one**
`stock.movement-posted` event to every stock stream it touches, so the stream version counts movements. Costing uses
that version as its position.

**`stock.movement-posted`** carries the item, the location, the document number and kind, the posting date, the
**stream version** it creates, and two flags:
- `firstOfStream`: true when the version is 1. Set from the posting's version read of `stock/…`; when true, the
  posting adds the stream to `stock.directory/{company}`.
- `firstOfItem`: true when `item-moved/{company}:{item}` did not exist. Set from the posting's value read of that row;
  when true, the posting creates the row. A transfer's two events are in one command, so only one of them, the
  transfer-out, sets `firstOfItem`; the transfer-in's is false even when both streams are new.

The projections write the directory and `item-moved` only on these flags.

**The movement row**, `stock-movement/{company}:{itemNo}:{locationCode}:{version}`, is the stock ledger. It is an
immutable sync-projection row: the posting that creates the version writes it, and nothing writes it again. It holds:
- the posting date, the document number and the kind;
- every line: bucket, serials, signed quantity, signed provisional value, valuation, offset account and dimensions;
- the **paired stream**, for a line whose value moves to or from another stock stream. A transfer-out names its
  transfer-in's stream, version and line, and the transfer-in names the transfer-out. A reversal names the movement
  it reverses.

Costing, the close and the read models read these rows, never the stock stream (see *Why reads are kept off the stock
stream*).

**`stock.directory/{company}`** is a sync-projection row that lists every item and location that has moved. Only a
stream's first movement writes to it. The close and the worker find items and locations through it.

**Why reads are kept off the stock stream.** In this kernel, every read in a command takes a shared advisory lock in
phase 2, and every write takes an exclusive one (`LockSet.For`). A command that read `stock/…` would wait for postings
on that item and location, and delay them. So only postings read stock streams. Costing and the close read rows that
no posting writes again: movement rows, the directory and `item-moved`.

**No negative stock.** An outbound line needs enough quantity in its bucket at the moment of posting. If there is not
enough, it is refused `stock.insufficient` on field `lines[i].quantity`, with args `item`, `location`, `bin`, `lot`,
`serial`, `available` and `requested`. Lines of one document against the same bucket add up. There is no setting to
allow negative stock (design doc). As a bug guard, the fold refuses to produce a negative bucket.

**Two issues of the last unit cannot both commit.**
- A posting reads every stock stream it touches with a version read (`IReadContext.Get`), and phase 2 takes those
  streams exclusively.
- Any movement committed in between invalidates the posting. The kernel reruns it on the new state, which then refuses
  `stock.insufficient`.
- This is the design doc's "conditional update in phase 2", in this kernel's terms.
- Stock streams are hot rows. The kernel's lock-first fallback for recently conflicting streams applies to them (spike
  Q2/Q3: 0.1–0.4% reruns instead of 17–29%).

**Serials** have their own stream, `stock-serial/{company}:{itemNo}:{serial}`. It says where the serial is (location,
bin, lot), or that it is not in stock. A serial is in one place at a time (design doc).
- Receiving a serial that is in stock anywhere is refused `stock.serial-in-stock`, with args `serial`, `location` and
  `bin`.
- Issuing, moving or transferring a serial that is not at the named location and bin is refused
  `stock.serial-not-in-stock`.
- Postings read the serial streams they touch with a version read, so the same serial received twice at once cannot
  commit twice.
- The on-hand rows of serial items come from the serial streams.

**Lots** are created by their first receipt, as `stock-lot/{company}:{itemNo}:{lot}` with an optional `expiry`.
- A later receipt may leave `lotExpiry` out.
- A different expiry is refused `stock.lot-expiry-conflict`.
- FEFO suggestions come with the scanner.

**Dates: no backdating** (decision 1). A movement may not be dated before the latest posting date of any stock
stream it touches: `stock.backdated` (`postingDate`, args `item`, `location`, `lastDate`). Within a stream, dates then
never decrease in version order, so costing runs strictly forward. The period of the posting date must be open
(`period.closed` and `period.not-open`, as elsewhere).

### Reversal

**`stock.reverse`** (`ReverseStockDocument`) takes `documentNo` and `postingDate`. It is `[RequiresReason]`, like
`payment.reverse`. It reverses a whole document, and is the compensating command of all five posting commands
(design rule 4).

It emits `stock.document-reversed` in the document's stream. It appends one `stock.movement-posted` (kind
`reversal`, naming the reversed version) to every stock stream the document touched. It posts the reversal entry under
the **same document number**, dated the reversal's posting date, and draws no number.

Each line becomes the opposite movement in the same bucket.

- **A `stated` inbound line** (a receipt line, or a count surplus) becomes an outbound line, with valuation `fixed` to
  the original line.
  - Its inventory value P is the original value, capped at the item and location's provisional value V. If it takes
    the last unit, P is exactly V. So value never goes negative, and none is left at quantity zero.
  - **Its offset is reversed at the original value**, so the original offset account nets to zero.
  - Any difference between the original value and P goes to the item's **adjustment account**.
  - Costing later values the line from the original layer (FIFO, part B), and posts any difference to the adjustment
    account as well.

  This rule serves both average and FIFO. Under average it replaces the earlier trade-off, where the offset absorbed
  the cap. The cap stays, but its effect moves from the offset to the adjustment account (INV72).
- **An outbound line** becomes an inbound line, with valuation `follows` the original line. Its value is the original
  line's provisional value, against the original offset. Costing gives it the original line's actual cost (part B).
- **A transfer** is reversed as the transfer back. The destination's line is `fixed` to its transfer-in, and the
  source's line `follows` it.
- **A bin move** is reversed as the move back.
- **A count** is reversed as the opposite of each difference:
  - a surplus by the `fixed` rule; its offset is the adjustment account, so there is no difference;
  - a shortage by `follows`.

The opposite movement must be possible:
- the stock that came in must still be in its bucket, or the reversal is refused `stock.insufficient`;
- a reversed serial must be where the document left it, or it is refused `stock.serial-not-in-stock`.

| Refused | Code |
| --- | --- |
| The document is already reversed | `stock.already-reversed` |
| The document is unknown | `stock.document-not-found` |
| Dated before the document | `stock.reverse-before-document` (`postingDate`) |
| Dated before the latest movement of a touched stream | `stock.backdated` |
| The period is closed | `period.closed` |
| No reason | `kernel.reason-required` |

A blocked item or location does not stop a reversal. A reversal cannot itself be reversed: post the document again.

**Erratum, 22 Dec 2026 (#922, decided by the decision lead, 22 Dec 2026): everything that can be posted can be reversed.**
A plan may touch at most 5,000 names (`slice-4/period-close.md`, decision 17). A reversal could need more than its posting,
so some documents could be posted and never reversed. The reversal of a transfer of 499 lots needed 5,251 names.

1. **The reversal of a document never needs more names than its posting.** It holds for every kind of document that moves
   goods or production: receipts (opening ones too), issues, transfers, bin moves, counts, purchase receipts, shipments, both
   returns, consumption, output and time; for goods with and without lots, serial numbers and bins, by every costing method.
   A new kind of posting gets a row in the test of this rule. A reversal needs more names only where it has more to do:
   - *It posts a difference that its posting did not have,* because the standard cost changed in between or the stock no longer
     holds what the line brought in. The difference goes to the item's adjustment account: one more name, the account's, for
     each different account. Where there is no difference the name is not read.
   - *Time with fixed overhead hours goes back on a date before a month that has hours of the same rule.* The check for a closed
     month (`production.reversal-before-closed-return-month`, `manufacturing.md`, #650) reads two rows of each such month.
2. **The reversal of a transfer or a bin move asks for no trace row.** Neither is traced (`manufacturing.md`, E69), so the rows
   never exist; until now the reversal asked for two for each serial number and each line with a lot. A line of these two kinds
   is known by having no offset account. What the trace shows does not change. The reversal of a bin move reads no posting
   setup either: like the bin move, it posts no entry.
3. **A receipt of standard items keeps the value it moved.** Until now its reversal read the receipt's movement row again for
   each standard item. The posted line gets the value as an optional member. A line without it was posted before this change,
   and the row is read as before. The reversal of a customer's return read that row too and never used it. It no longer reads it,
   whenever the return was posted.
4. **The limit stays 5,000, and nothing new is refused at posting.** No row is rewritten.
5. **What can still be too large:** a document posted before the limit came (16 Dec); a receipt of standard items close to the
   limit, posted before this change; and a document close to it in the two cases of point 1. Its reversal is refused
   `kernel.plan-too-large` and writes nothing. The operator raises `Kernel:MaxPlanFootprint` for that one reversal, to 7,800 at
   most, and sets it back. The goods of a transfer can also go back with two ordinary transfers.

A company's own decision rule or plugin may read more at a reversal than at a posting; the rule does not cover that.

Scenarios: INV110–INV117.

### Read models

All lists are paged with list indexes (`docs/specs/paged-read-models.md`, ADR 0015). A page reads O(page) states.

**`stock.on-hand`** has one row per bucket with quantity > 0, and one row per serial in stock (from the serial
streams).
- Columns: item no., description, unit, location, bin, lot, lot expiry, serial, quantity.
- Filters: `itemNo`, `locationCode`, `bin`, `lot` and `serial`. The partitions are `{company}`, `{company}|item:{no}`
  and `{company}|location:{code}`, with prefix filters on the sort key.
- Sorted by item, location, bin, lot and serial. A bucket at 0 drops out.

**`stock.position`** has one row per item and location in the directory: quantity, value and unit cost (value ÷
quantity, 6 decimals, null at 0). In part A, the value is the provisional value. Part B adds `costPending`, and the
value becomes the provisional value plus adjustments. It has the same partitions as on-hand.

**`stock.lots`** (manufacturing.md MF231; amended by planning.md P2 and erratum PE32) also has **`unitCost`** per row.
For an item whose stock keeps units (specific costing), it is round6(the lot's own remaining layer value ÷ its remaining
quantity); otherwise it is the stock's value ÷ quantity at the location, round6. It is null with nothing on hand. The
value is computed when the list is read, from the stock stream, so it adds no event and replays unchanged. It is
shown under the same read as the rest of the lot list, because `stock.position` already shows value and unit cost
with no stricter scope. The material plan uses the same helper (`LotCosts.UnitCost`).

**`stock.ledger`** has one row per movement line, from the movement rows' list index entries (one entry per line).
- Sorted newest first: by posting date, then the document's **series sequence** (the number's integer part, so ST-10
  sorts after ST-9), then the line (a later line first). Of a transfer, the transfer-in row sorts before the
  transfer-out row (#194). A bin move is one movement of kind `bin-move`, its rows `bin-move-out` and `bin-move-in`.
- Columns: date, document no., kind (`receipt`, `issue`, `transfer-out`, `transfer-in`, `bin-move-out`,
  `bin-move-in`, `count-surplus`, `count-shortage`, `reversal`), item, location, bin, lot, serial, signed quantity,
  signed provisional value, stream and version.
- Filters: `itemNo`, `locationCode`, `documentNo` and the posting date range `postingDateFrom` / `postingDateTo`
  (`[RangeFilter]`; until operations-web.md the hidden `from` and `to`). Of a row, the hidden `documentEntity`
  (derived from `kind`) and `[Link]` on `documentNo` open the document's record (operations-web.md).

**Documents.** The **`stock-document`** record shows the number, kind, dates, location(s), count fields, lines, values
and `reversedOn`. **`stock.document-list`** is newest first, with filters `kind`, `locationCode` (either location of a transfer) and `itemNo`.

**Master data and lookups.**
- `item.list`, and the `item` record with its versions.
- `location.list`, and the `location` record with its bins.
- Lookups: `item` (number and description, contains match), `location`, `bin` (by location, not blocked), `lot` (by
  item, on hand) and `stock-document`.

### Scopes, explain, web

- **Scopes.** `item.*`, `location.*` and `inventory.set-posting-setup` need `inventory.setup`. `stock.*` needs
  `stock.post`. Persons and agents can use them, by the existing patterns. There is no approval policy in this
  increment.
- **Explain.** An inventory line explains its item, location, document and movement kind. The inventory account's
  balance explains by stock reference, with the unreferenced part shown separately.
- **Web.**
  - The generated module routes (`docs/specs/generated-module-routes.md`) give the lists, records and forms. There are
    no designed forms.
  - The item record shows its on-hand stock and stock ledger as related lists.
  - The document record offers *Reverse*.
  - The setup record shows `inventory.unreferenced-balance`.

**Givens.**
- Company "Demo OÜ" in EUR, with the Estonian pack at the new version:
  - the inventory setup `GOODS` → inventory 1500 (no direct posting), adjustment 4000;
  - accounts 2900 (opening balances) and 4100.
- October is closed; November and December are open.
- Dimension DEPT has the values SALES and OPS.
- Persons ANNA and JAAN are members of the company (the in-memory `company.member` provider). ANNA posts unless a
  scenario says otherwise.
- Items, all in `GOODS`:
  - **W** `WIDGET` "Widget", `PCS`, tracking none, average;
  - **P** `PAINT` "Paint", `L`, lot, average;
  - **S** `SCANNER` "Scanner", `PCS`, serial, average;
  - **F** `FILTER` "Filter", `PCS`, none, FIFO. Part B only; `costing.md` uses it.
- Locations:
  - **MAIN** "Main warehouse", bins required, bins `A-01` and `A-02`;
  - **SHOP** "Shop", no bins.

## 1. Items

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV1 | A1 | — | `item.create` WIDGET "Widget", unit PCS, group GOODS | Record `item/{company}:WIDGET` version 1: tracking `none`, costing method `average`, not blocked. It is on `item.list`, and the `item` lookup finds it by "wid" |
| INV2 | A1 | — | `item.create` with: no `widget!`; WIDGET again; a blank description; unit `pieces of 12`; group `NOPE`; costing method `standard`, `specific` and `fifo` (part A); tracking `lot-and-serial` | `item.no-invalid` (`no`); `item.no-taken` (`no`); `item.description-required` (`description`); `item.unit-invalid` (`unit`); `posting.group-not-found` (`productGroup`); `item.costing-method-not-available` (`costingMethod`, args `method`) three times; `item.tracking-not-available` (`tracking`) |
| INV3 | A1 | W, no movements | `item.update` W: description "Widget, blue", tracking `lot`, unit `BOX` | Version 2, with the three changes |
| INV4 | A1 | W with one receipt (INV20) | `item.update` W: tracking `lot`; costing method `fifo`; unit `BOX`; group `SERVICES`; description "Widget, blue" (one command each) | `item.locked-after-movements` on `tracking`, `unit` and `productGroup`, because `item-moved/{company}:WIDGET` exists. The `fifo` change is refused `item.costing-method-not-available` (`costingMethod`), not the lock: in part A the method check runs first. The description change commits as version 2 |
| INV4b | B | Same, in part B | `item.update` W: costing method `fifo` | `item.locked-after-movements` (`costingMethod`) |
| INV5 | A1 | W | `item.update` W blocked true; then a receipt and an issue of W | Both refused `item.blocked` (`lines[0].itemNo`). After unblocking, they post |
| INV6 | A1 | — | `item.update` of `NOPE` | `item.not-found` (`no`), suggesting `item.create` |
| INV7 | A1 | INV3 committed | The `item` record W, versions | Versions 1 and 2, each with its fields. Version 2 names the command that made it |
| INV8 | A1 | W, no movements | `item.update` W: a blank description; group `NOPE`; unit `x y`; costing method `standard` | `item.description-required`; `posting.group-not-found`; `item.unit-invalid`; `item.costing-method-not-available`. Nothing written |

## 2. Locations, bins, posting setup and protected accounts

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV10 | A1 | — | `location.create` MAIN "Main warehouse", bins required, bins A-01 and A-02; then `location.create` SHOP "Shop" | Two records. The `location` record MAIN lists A-01 and A-02, not blocked. The `bin` lookup lists them for MAIN, and none for SHOP |
| INV11 | A1 | — | `location.create` with: code `main warehouse`; MAIN again; a blank name; bins without `binsRequired`; bins A-01 and A-01; bin `a-01`; a bin code of 21 characters | `location.code-invalid` (`code`); `location.code-taken` (`code`); `location.name-required` (`name`); `location.bins-not-used` (`bins`); `location.bin-duplicate` (`bins[1]`); `bin.code-invalid` (`bins[0]`) for each of the last two |
| INV12 | A1 | MAIN | `location.update` MAIN: add bin A-03, block A-02 | Version 2: A-01, A-02 (blocked), A-03 |
| INV13 | A1 | INV12; A-02 holds 5 W | A receipt of W into A-02; an issue of 5 W from A-02 | The receipt is refused `bin.blocked` (`lines[0].bin`). The issue posts: stock can leave a blocked bin |
| INV14 | A1 | MAIN blocked | A receipt and an issue at MAIN; then `stock.reverse` of an earlier MAIN receipt | The receipt and the issue are refused `location.blocked` (`locationCode`). The reversal posts |
| INV15 | A1 | — | `inventory.set-posting-setup` GOODS with: inventory 1500 while 1500 allows direct posting; inventory 9999; adjustment 2100 (no direct posting); adjustment 1500 (an inventory account); group `NOPE` | `inventory.account-allows-direct-posting` (`inventoryAccount`), suggesting `account.update`; `account.not-found` (`inventoryAccount`); `account.no-direct-posting` (`adjustmentAccount`); `inventory.adjustment-is-inventory` (`adjustmentAccount`); `posting.group-not-found` (`productGroup`) |
| INV16 | A1 | Setup GOODS 1500 / 4000 | `inventory.set-posting-setup` GOODS 1510 / 4000; then GOODS 1500 / 4100 | The first is refused `inventory.account-locked` (`inventoryAccount`). The second commits as version 2, with the adjustment account changed |
| INV17 | A1 | Item X in group SPARES, which has no setup row | A receipt of X | `inventory.setup-missing` (`lines[0].itemNo`, args `productGroup` SPARES), suggesting `inventory.set-posting-setup` |
| INV18 | A1 | A company with the Estonian pack at the new version | Read `inventory-posting-setup` GOODS, account 1500 and `account.uses` | GOODS is 1500 / 4000. 1500 *Varud* is no-direct-posting. `account.uses` lists (1500, inventory, the inventory module) |
| INV19 | A1 | A company on the older pack, 1500 unchanged from the pack (*Varud*, asset, direct posting), with 300.00 on 1500 from a general journal | Upgrade the pack and read the GOODS setup record. Then `stock.post-receipt` 2 Nov at MAIN, `opening` true: W 24 × 12.50, A-01. Then read the record again | After the upgrade, the step `account-update:1500:no-direct-posting` ran: 1500 is no-direct-posting (a new account version) and the GOODS row exists. The record warns `inventory.unreferenced-balance` (args `balance` 300.00). The opening receipt posts ST-1: 1500 +300.00 (stock WIDGET/MAIN), 1500 −300.00 (no stock reference). The warning is gone (unreferenced 0.00). A general journal to 1500 is now refused `account.no-direct-posting` |
| INV19a | A1 | A company on the older pack whose 1500 the tenant renamed "Prepayments" (or recategorised, or named in a customer posting group, also with direct posting already off), or whose 4000 is blocked or has no direct posting | Upgrade the pack; read account 1500, the GOODS setup and the setup page | Steps `account-update:1500:no-direct-posting` and `inventory-setup:GOODS` are skipped. 1500 and 4000 are unchanged (same versions) and no GOODS setup exists; the upgrade commits. The setup page shows `inventory.setup-not-applied` (args `productGroup` GOODS, `account` 1500, or 4000 when 4000 is the unusable account). A 1500 that keeps the pack's name and category, has no use and already has direct posting off does get the GOODS setup. A receipt of W is refused `inventory.setup-missing`. Applying the same pack again changes nothing. *Amended by auto-pack-updates (#505): the warning follows `SetupPacks.EffectiveVersion`, so after the automatic additions it shows once the 1500 update is moot* |
| INV32 | A1 | GOODS uses 1500 as its inventory account | `account.update` 1500 to allow direct posting; `posting.create-customer-group` X with receivables 1500; `posting.set-general-setup` DOMESTIC × GOODS with purchase account 1500; a tax category with VAT account 1500 | `account.in-use` (`directPosting`, args `use` inventory, `owner` inventory). Then `account.in-use` (args `use` inventory) on `receivablesAccount`, on `purchaseAccount` and on the category's account field |
| INV33 | A1 | Customer group DOMESTIC uses 1200 for receivables | `inventory.set-posting-setup` GOODS with inventory 1200 (no direct posting) | `account.in-use` (`inventoryAccount`, args `use` receivables) |
| INV33b | A1 | The payment setup names 6890 as the write-off losses account and 6990 as realised exchange losses | `inventory.set-posting-setup` GOODS with inventory 6890; then with 6990 (each no direct posting) | `account.in-use` (`inventoryAccount`, args `use` write-off-losses, `owner` payments); then `account.in-use` (args `use` realised-exchange-losses). Nothing written |
| INV34 | A1 | — | `location.update` of `NOPE`; MAIN blocking bin `Z-9`; MAIN adding A-01 again; SHOP adding a bin | `location.not-found` (`code`), suggesting `location.create`; `bin.not-found` (`blockBins[0]`); `location.bin-duplicate` (`addBins[0]`); `location.bins-not-used` (`addBins`) |

## 3. Receipts

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV20 | A1 | Givens | `stock.post-receipt` 2 Nov at MAIN: W 10 × 12.50, bin A-01 | ST-1. `stock.receipt-posted` in `stock-document/{company}:ST-1`: MAIN, 2 Nov, line W 10, unit cost 12.500000, value 125.00, A-01, offset 4000. `stock.movement-posted` version 1 in `stock/{company}:WIDGET:MAIN`, and the row `stock-movement/{company}:WIDGET:MAIN:1`: 2 Nov, ST-1, receipt, line A-01 +10 +125.00, valuation `stated`, offset 4000. `item-moved/{company}:WIDGET` is created, and the directory lists WIDGET/MAIN. Entry ST-1, 2 Nov: 1500 +125.00 (stock WIDGET/MAIN, text `ST-1 Widget`), 4000 −125.00 (`ST-1 Kaubad, materjal ja teenused`). On hand: W MAIN A-01 10. Position W/MAIN: 10, 125.00, unit cost 12.500000 |
| INV21 | A1 | Givens | Opening stock: a receipt 2 Nov at MAIN of W 10 × 12.50 A-01 with offset 2900, and W 5 × 13.10 A-02 with offset 2900 | ST-1: 1500 +125.00 (W/MAIN), 1500 +65.50 (W/MAIN), 2900 −190.50 (one offset line). Stream W/MAIN at version 1: one movement with two lines. Position: 15, 190.50, unit cost 12.700000 |
| INV22 | A1 | Givens | Receipt 2 Nov at SHOP: W 3 × 3.333333 | Value round(9.999999) = 10.00 |
| INV23 | A1 | Givens | Receipt at SHOP: W at DEPT SALES, and P lot L-9 at DEPT OPS, both to 4000 | Offset lines on 4000, one per dimension set (DEPT SALES, DEPT OPS). The inventory lines carry no dimensions |
| INV24 | A1 | Givens | Receipt 2 Nov at SHOP: P 20 × 4.20, lot L-1, expiry 2027-06-30 | ST-1, value 84.00. Lot `stock-lot/{company}:PAINT:L-1`, expiry 2027-06-30. On hand: P SHOP L-1 20, with the expiry shown |
| INV25 | A1 | INV24 | Receipt P 5 × 4.30 lot L-1 with no expiry; then P 5 lot L-1 with expiry 2027-12-31; then P without a lot; then W with lot X | The first posts and keeps the expiry. Then `stock.lot-expiry-conflict` (`lines[0].lotExpiry`, args `expiry` 2027-06-30); `stock.lot-required` (`lines[0].lot`); `stock.lot-not-used` (`lines[0].lot`) |
| INV26 | A1 | Givens | Receipt 2 Nov at MAIN: S 2 × 350.00, bin A-02, serials SN-1 and SN-2 | Value 700.00. The serial streams SN-1 and SN-2 say MAIN/A-02. The stock stream S/MAIN holds bucket A-02 with quantity 2 and no serials. On hand: two serial rows of quantity 1 |
| INV27 | A1 | INV26 | Receipt of S at SHOP with serial SN-1; S quantity 2 with serials [SN-3]; S 1.5; S 2 with [SN-4, SN-4]; W with serials | `stock.serial-in-stock` (`lines[0].serials[0]`, args `serial` SN-1, `location` MAIN, `bin` A-02); `stock.serial-count-mismatch` (`lines[0].serials`, args `quantity` 2, `serials` 1); `stock.quantity-invalid` (`lines[0].quantity`); `stock.serial-duplicate` (`lines[0].serials[1]`); `stock.serials-not-used` (`lines[0].serials`) |
| INV28 | A1 | Givens | Receipt errors, all at once where they are on one command: no lines; 501 lines; quantity 0, −1 and 1.0000001; unit cost −0.01, 1.0000001 and missing; an unknown item; MAIN without a bin; SHOP with a bin; MAIN with bin Z-9; offset 1500; offset 9999; dimension DEPT value XYZ; an unknown location | `stock.no-lines` (`lines`); `stock.too-many-lines` (`lines`); `stock.quantity-invalid` ×3; `stock.unit-cost-invalid` ×2 and `stock.unit-cost-required` (`lines[i].unitCost`); `item.not-found` (`lines[i].itemNo`); `stock.bin-required` (`lines[i].bin`); `stock.bin-not-used`; `bin.not-found` (args `location`, `bin`); `stock.offset-is-inventory` (`lines[i].offsetAccount`); `account.not-found`; `dimension.value-not-found` (`lines[i].dimensions[0]`); `location.not-found` (`locationCode`). Nothing posted, no number drawn |
| INV29 | A1 | INV20 | A receipt of W to MAIN dated 1 Nov; one dated 2 Nov; a receipt to SHOP dated 31 Oct | `stock.backdated` (`postingDate`, args `item` WIDGET, `location` MAIN, `lastDate` 2026-11-02). The 2 Nov receipt posts: the same date is fine. `period.closed` (`postingDate`) |
| INV30 | A1 | Givens | Simulate INV20 | The same events, rows and lines, and the number preview ST-1. Nothing is written, and the next real document is ST-1 |
| INV31 | A1 | INV20 committed | The same command again, with the same command id | A duplicate: one ST-1, one entry, one movement. Series ST does not advance |

## 4. Issues

Given **G4**: INV21 (W/MAIN: A-01 10, A-02 5, value 190.50).

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV35 | A1 | G4 | `stock.post-issue` 5 Nov at MAIN: W 4 from A-01 | ST-2. `stock.issue-posted`. Movement version 2: A-01 −4, value −50.80, valuation `outbound`; round(190.50 × 4 / 15) = 50.80. Entry ST-2: 4000 +50.80, 1500 −50.80 (W/MAIN). Position: 11, 139.70 |
| INV36 | A1 | INV35 | Issue 6 Nov, in one document: W 6 from A-01 and W 5 from A-02 | Line 1: round(139.70 × 6 / 11) = 76.20. Line 2 takes the last unit: exactly 63.50. Entry: 4000 +139.70, 1500 −76.20, 1500 −63.50. Position: 0, 0.00. No on-hand rows for W at MAIN |
| INV37 | A1 | INV22 (W SHOP 3, 10.00) | Three issues of W 1 at SHOP | 3.33; then round(6.67 × 1 / 2) = round(3.335) = 3.34; then 3.33, the last unit taking what is left. Position: 0, 0.00 |
| INV38 | A1 | INV35 (A-01 6, A-02 5) | An issue of W 7 from A-01; an issue with two lines, W 4 and W 3, both from A-01 | `stock.insufficient` (`lines[0].quantity`, args `item` WIDGET, `location` MAIN, `bin` A-01, `available` 6, `requested` 7). The second is refused on `lines[1].quantity` (`available` 2, `requested` 3): lines of one document add up |
| INV39 | A1 | Givens (no P at MAIN) | Issue P 1, lot L-1, at MAIN A-01 | `stock.insufficient` (`available` 0) |
| INV40 | A1 | INV24 (P SHOP L-1 20) | Issue P 5 without a lot; P 5 lot L-2; P 25 lot L-1 | `stock.lot-required`; `stock.insufficient` (`lot` L-2, `available` 0); `stock.insufficient` (`lot` L-1, `available` 20) |
| INV41 | A1 | INV26 (S MAIN A-02: SN-1 and SN-2, 700.00) | Issue S 1 from A-02, serial SN-1, at DEPT SALES with offset 4100 | Value round(700.00 × 1 / 2) = 350.00. Entry: 4100 +350.00 (DEPT SALES), 1500 −350.00 (SCANNER/MAIN). SN-1 is no longer in stock |
| INV42 | A1 | INV41 | Issue SN-1 again; SN-2 from A-01; SN-9 | `stock.serial-not-in-stock` (`lines[0].serials[0]`, args `serial` SN-1). For SN-2, the args name where it is (`location` MAIN, `bin` A-02). SN-9: `stock.serial-not-in-stock` |
| INV43 | A1 | INV41 | Receipt of S 1, serial SN-1, at SHOP (a returned unit) | Posts: a serial that left stock can come back |
| INV44 | A1 | G4 | Issue W 4 from A-01, dated 1 Nov (before ST-1's 2 Nov) | `stock.backdated` (args `lastDate` 2026-11-02). Outbound movements are never backdated, in later increments too |
| INV45 | A1 | G4 | Simulate INV35; then retry it with its id | The simulation shows the same events and preview ST-2, and writes nothing. The retry is a duplicate |
| INV46 | A1 | Givens | Receipt at SHOP of W 2 × 0.125 (0.25); issue W 1; issue W 1 | The first issue is round(0.25 × 1 / 2) = round(0.125) = **0.13**, away from zero; banker's rounding would give 0.12. The second issue takes what is left: 0.12 |
| INV47 | A1 | INV20 | Issue W 1 from A-01 with: offset 1500; offset 2100 (no direct posting); DEPT value XYZ; location `NOPE` | `stock.offset-is-inventory`; `account.no-direct-posting`; `dimension.value-not-found`; `location.not-found`. Nothing posted |

## 5. Transfers and bin moves

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV50 | A2 | G4 | `stock.post-transfer` 5 Nov, MAIN → SHOP: W 3 from A-01 | ST-2. `stock.transfer-posted`. W/MAIN version 2: A-01 −3, −38.10, transfer-out, `outbound`, paired with W/SHOP version 1 line 1. W/SHOP version 1: +3, +38.10, transfer-in, `follows` W/MAIN version 2 line 1. round(190.50 × 3 / 15) = 38.10. Entry ST-2: 1500 +38.10 (WIDGET/SHOP), 1500 −38.10 (WIDGET/MAIN). Positions: MAIN 12, 152.40; SHOP 3, 38.10 |
| INV51 | A2 | G4 | Transfer MAIN → MAIN; MAIN → SHOP with `toBin` A-01; SHOP → MAIN without `toBin`; W 16 from A-01; to an unknown location | `stock.same-location` (`toLocationCode`); `stock.bin-not-used` (`lines[0].toBin`); `stock.bin-required` (`lines[0].toBin`); `stock.insufficient`; `location.not-found` (`toLocationCode`) |
| INV52 | A2 | INV26 | Transfer MAIN → SHOP: S 1, serial SN-2, from A-02. Then SN-2 again. Then serial SN-1 from A-01 | SN-2's serial stream says SHOP, and 350.00 goes out and in. Then `stock.serial-not-in-stock` (args SN-2 at SHOP). Then `stock.serial-not-in-stock` (args SN-1 at MAIN A-02) |
| INV53 | A2 | INV24 | Transfer SHOP → MAIN A-01: P 5 lot L-1; then P 5 without a lot | P/MAIN A-01 L-1 5, and the lot keeps its expiry. Without a lot: `stock.lot-required` |
| INV54 | A2 | G4 | `stock.move-bins` 5 Nov at MAIN: W 4 from A-01 to A-02 | ST-2. `stock.bins-moved`. One W/MAIN movement, version 2, kind bin-move, with lines A-01 −4 and A-02 +4, each at value 0.00. **No journal entry.** On hand: A-01 6, A-02 9. Position unchanged (15, 190.50) |
| INV55 | A2 | G4 | A move A-01 → A-01; a move at SHOP; a move of 11 from A-01; a move into blocked A-02; a lot item without a lot; a serial not in A-01 | `stock.same-bin` (`lines[0].toBin`); `stock.bin-not-used` (`locationCode`); `stock.insufficient`; `bin.blocked` (`lines[0].toBin`); `stock.lot-required`; `stock.serial-not-in-stock` |
| INV56 | A2 | INV50, INV54 | Simulate each; then retry each with its id | The simulations equal execution and write nothing. The retries are duplicates |

## 6. Counts

Given **G6**: INV35 (W/MAIN: A-01 6, A-02 5, 139.70). JAAN counted, and ANNA posts.

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV60 | A2 | G6 | `stock.post-count` posted 30 Nov at MAIN, `countDate` 30 Nov, `countedBy` [JAAN], `reason` "Month-end count": W A-01 counted 5; W A-02 counted 7 | ST-3. `stock.count-posted`: count date 30 Nov, MAIN, counted by JAAN, approved by ANNA, and the reason. Per line, book / counted / difference / value: A-01 6 / 5 / −1 / −12.70; A-02 5 / 7 / +2 / +25.40. Movement version 3: A-01 −1, round(139.70 × 1 / 11) = 12.70 (`outbound`); A-02 +2 at the provisional average after line 1, round(127.00 × 2 / 10) = 25.40 (`stated`). Entry ST-3: 1500 −12.70, 1500 +25.40 (W/MAIN), 4000 −12.70. Position: 12, 152.40 |
| INV61 | A2 | G6 | A count of A-01 counted 6, with `expectedQuantity` 6; A-02 counted 5 | Document ST-3 with differences 0. **No movement and no entry**; the count is on record |
| INV62 | A2 | G6, then an issue of 1 from A-01 (A-01 is now 5) | A count of A-01 counted 5, with `expectedQuantity` 6 | `count.book-changed` (`lines[0].expectedQuantity`, args `book` 5, `expected` 6): stock moved after counting. Without `expectedQuantity`, the count posts against the current book (difference 0) |
| INV63 | A2 | Givens (W was never at SHOP) | A count at SHOP: W counted 3; then the same with `unitCost` 12.00 | `count.unit-cost-required` (`lines[0].unitCost`). Then +3 valued 36.00 (`stated`); entry 1500 +36.00 (W/SHOP), 4000 −36.00 |
| INV64 | A2 | INV26 (SN-1 and SN-2 at MAIN A-02) | A count at MAIN: S A-02 serial SN-2 counted 0; S A-02 serial SN-9 counted 1 with unit cost 340.00; S serial SN-1 counted 2 | SN-2 goes out at round(700.00 × 1 / 2) = 350.00, and SN-9 comes in at 340.00. The third line is refused `count.serial-quantity` (`lines[2].countedQuantity`: 0 or 1) |
| INV65 | A2 | — | A count with the same bucket twice; counted −1; a lot item without a lot | `count.duplicate-line` (`lines[1]`); `stock.quantity-invalid` (`lines[0].countedQuantity`; 0 is allowed); `stock.lot-required` |
| INV66 | A2 | INV60 | The same count, with lines at DEPT OPS | The adjustment offset (4000) carries DEPT OPS. Buckets not listed are not touched: a count can cover part of a location |
| INV67 | A2 | G6 | A count with: no `countedBy`; `countedBy` [OUTSIDER], who is not a member; no reason; `countDate` 1 Dec with posting date 30 Nov; posted by an agent with no person behind it | `count.counted-by-required` (`countedBy`); `count.person-not-member` (`countedBy[0]`, args `person`); `count.reason-required` (`reason`); `count.date-after-posting` (`countDate`); `count.needs-person`. Nothing posted |
| INV67b | A2 | G6 | `stock.post-count` as INV60, but `countedBy` [ANNA] and posted by ANNA (a one-person company) | ST-3 posts as in INV60, approved by ANNA, with the warning `count.approver-is-counter` (`countedBy[0]`) in the result and on the document |
| INV68 | A2 | G6 | An agent acting for ANNA posts INV60's count | Posts, with `approvedBy` ANNA. The audit records the agent and on-behalf-of |

## 7. Reversal

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV70 | A1 | INV20 only | `stock.reverse` ST-1 on 3 Nov, reason "Wrong item" | `stock.document-reversed` in ST-1's stream (3 Nov). W/MAIN version 2: reversal of version 1, A-01 −10, −125.00, valuation `fixed` to version 1 line 1. Entry ST-1 dated 3 Nov: 1500 −125.00 (W/MAIN), 4000 +125.00. No number drawn. Position: 0, 0.00. Record ST-1 shows `reversedOn` 3 Nov |
| INV71 | A1 | Receipt ST-1 at SHOP: W 5 × 10.00 (50.00). Then ST-2 at SHOP: W 10 × 12.50 (125.00) | Reverse ST-2 | An outbound at ST-2's value, 125.00 (≤ 175.00, and not the last unit). Entry: 1500 −125.00, 4000 +125.00. Position: 5, 50.00, the state before ST-2 to the cent |
| INV72 | A1 | SHOP W: ST-1 3 × 1.00 (3.00, offset 4000); ST-2 1 × 100.00 (100.00, **offset 2900**); ST-3 issue 1, round(103.00 / 4) = 25.75 | Reverse ST-2 | The inventory value is capped: V = 77.25 < 100.00, so P = 77.25. Entry ST-2: **2900 +100.00** (the offset reversed at the original value, so 2900 nets to 0), 1500 −77.25 (W/SHOP), 4000 −22.75 (the adjustment account takes the difference). Position: 2, 0.00 |
| INV73 | A1 | INV35 | Reverse ST-2 (the issue of 4) on 6 Nov | Inbound A-01 +4 at 50.80, valuation `follows` version 2. Entry ST-2 dated 6 Nov: 1500 +50.80, 4000 −50.80. Position: 15, 190.50 |
| INV74 | A1 | INV35 (A-01 has 6 after the issue) | Reverse ST-1 (which received 10 into A-01) | `stock.insufficient` (`documentNo`, args `bin` A-01, `available` 6, `requested` 10) |
| INV75 | A2 | INV50 | Reverse ST-2 (the transfer) | W/SHOP −3, `fixed` to its transfer-in; W/MAIN A-01 +3, `follows` the SHOP reversal line. The rows name each other. Values 38.10. Entry: 1500 +38.10 (W/MAIN), 1500 −38.10 (W/SHOP). Refused `stock.insufficient` if SHOP no longer holds 3 |
| INV76 | A2 | INV54 | Reverse ST-2 (the bin move) | A-02 −4, A-01 +4, no entry. Refused `stock.insufficient` if A-02 no longer holds 4 |
| INV77 | A2 | INV60 | Reverse ST-3 (the count) | A-01 +1 at 12.70 (`follows`). A-02 −2 at 25.40 (`fixed`; its offset is the adjustment account, so there is no difference line). Entry: 1500 +12.70, 1500 −25.40, 4000 +12.70. The count document shows `reversedOn` |
| INV78 | A2 | INV41; then SN-2 moved to A-01 with `stock.move-bins` | Reverse ST-2 (the issue of SN-1); then reverse INV26's ST-1 | SN-1 is back at MAIN A-02. ST-1's reversal needs both serials at A-02, so it is refused `stock.serial-not-in-stock` (args SN-2) |
| INV79 | A1 | INV70 (ST-1 reversed); ST-2, an unreversed W receipt at MAIN posted 3 Nov | Reverse ST-1 again; reverse `ST-99`; reverse ST-2 dated 1 Nov; given a W/MAIN movement on 5 Nov, reverse ST-2 dated 4 Nov; reverse ST-2 without a reason | `stock.already-reversed` (`documentNo`); `stock.document-not-found` (`documentNo`); `stock.reverse-before-document` (`postingDate`); `stock.backdated` (`postingDate`, `lastDate` 2026-11-05); `kernel.reason-required`. Nothing posted |

## 8. Concurrency (PostgreSQL)

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV80 | A1 | W/MAIN A-01 holds 1 | Two `stock.post-issue` of W 1 from A-01, run concurrently over many rounds | In every round exactly one commits. The other reruns and is refused `stock.insufficient` (`available` 0). Exactly one ST number is drawn per round: the loser draws none, so there is no gap |
| INV81 | A2 | W/MAIN A-01 holds 1 | An issue of 1 and a transfer of 1 to SHOP, concurrently | Exactly one commits |
| INV82 | A1 | Givens | Receipts of S serial SN-5 at MAIN A-01 and at SHOP, concurrently | Exactly one commits. The other is refused `stock.serial-in-stock` |
| INV83 | A1 | W at MAIN and at SHOP | Issues from MAIN and from SHOP, run concurrently over many rounds | Both commit in every round. The audit read set of each posting contains no `stock/…` key of the other location (MAIN's issue reads only `stock/{company}:WIDGET:MAIN`, SHOP's only `…:SHOP`) |
| INV83b | A2 | W never moved; MAIN and SHOP empty | `stock.post-receipt` W at MAIN; then a receipt at SHOP; then (on item P, never moved) `stock.post-transfer` P MAIN → SHOP after a receipt of P at MAIN | First receipt: `firstOfStream` true, `firstOfItem` true, version 1. SHOP receipt: `firstOfStream` true, `firstOfItem` false. P's receipt sets both. P's transfer: transfer-out (MAIN, version 2) both false; transfer-in (SHOP, version 1) `firstOfStream` true, `firstOfItem` false. `stock.directory` gains W/MAIN, W/SHOP, P/MAIN, P/SHOP once each |
| INV84 | A1 | W, no movements | `item.update` W tracking `lot`, and the first receipt of W (no lot), concurrently | Either the update commits first, and the receipt reruns and is refused `stock.lot-required`. Or the receipt commits first and creates `item-moved`, and the update reruns and is refused `item.locked-after-movements` |
| INV85 | A1 | W/MAIN A-01 holds 150 | 200 unpaced issues of 1, from 20 writers | 150 commit, and 50 are refused `stock.insufficient`. On hand 0, position 0.00. No bucket is negative at any commit, and no command gives up |

## 9. Read models and explain

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV90 | A1 | INV21, INV24, INV26 | `stock.on-hand` (no filter); `?itemNo=WIDGET`; `?locationCode=SHOP`; `?lot=L-1` | All rows, in the order PAINT/SHOP/L-1; SCANNER/MAIN/A-02/SN-1 and SN-2; WIDGET/MAIN/A-01 and A-02. Each filter gives its subset. A page of 2 has a `next` cursor, and following it gives the rest with no repeats |
| INV91 | A1 | INV36 | `stock.on-hand?itemNo=WIDGET`; `stock.position?itemNo=WIDGET` | On-hand is empty. Position W/MAIN: 0, 0.00, unit cost null |
| INV92 | A2 | INV21, INV35, then a transfer like INV50 as ST-3: round(139.70 × 3 / 11) = 38.10 | `stock.ledger?itemNo=WIDGET` | Newest first: ST-3 transfer-in SHOP +3 / +38.10; ST-3 transfer-out MAIN A-01 −3 / −38.10; ST-2 issue A-01 −4 / −50.80; ST-1 receipt A-02 +5 / +65.50; ST-1 A-01 +10 / +125.00. `?documentNo=ST-1` gives the two ST-1 rows |
| INV93 | A1 | 10,000 movements of W/MAIN | A page of 50 of `stock.ledger?itemNo=WIDGET&locationCode=MAIN` | Reads O(page) states (the paged-read-models bound), whatever the number of rows |
| INV94 | A1 | INV20, posted by an agent for a user | `explain` the 1500 line of ST-1, and the balance of 1500 | The line: item WIDGET, location MAIN, document ST-1, kind receipt, command `stock.post-receipt`, the agent and on-behalf-of. The balance: 125.00 under stock WIDGET/MAIN; unreferenced 0.00 |
| INV95 | A1 | INV70 | `stock-document` ST-1; `stock.document-list?kind=receipt` | Lines, values, `reversedOn` 3 Nov. ST-1 is listed with a reversed marker |
| INV96 | A1 | Documents ST-1 … ST-12, all dated 2 Nov | `stock.ledger` | ST-12, ST-11, ST-10, ST-9 … ST-1: by series sequence, not text order |

## 10. Contracts

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV100 | A1 | The shipped distribution | Generate contracts | `item.create`, `item.update`, `location.create`, `location.update`, `inventory.set-posting-setup`, `stock.post-receipt`, `stock.post-issue` and `stock.reverse` appear in REST, MCP tools (`stock_post_receipt`, …) and UI metadata, labelled en and et on every command and field, nested lines included. Tool schemas are provider-safe, without `oneOf` or `anyOf`. A2 adds `stock.post-transfer`, `stock.move-bins` and `stock.post-count` |
| INV101 | A1 | Same | Tool schemas | `stock.post-receipt`: properties `commandId, lines, locationCode, opening, postingDate`, required `commandId, lines, locationCode, postingDate`. Its line properties are `bin, dimensions, itemNo, lot, lotExpiry, offsetAccount, quantity, serials, unitCost`, required `itemNo, quantity, unitCost`. `stock.reverse`: `commandId, documentNo, postingDate`, all required, with `requiresReason`. `stock.post-count` (A2): required `commandId, countDate, countedBy, lines, locationCode, postingDate, reason`; line fields required `itemNo, countedQuantity`; no `approvedBy` member |
| INV102 | A1 | Same | Pickers | `itemNo` → `item`; `locationCode`, `fromLocationCode` and `toLocationCode` → `location`; `bin`, `fromBin` and `toBin` → `bin`, filtered by the line's location; `lot` → `lot`; `offsetAccount` → `posting-account`; `productGroup` → `product-posting-group`; `documentNo` → `stock-document`; `countedBy[]` → the person picker |
| INV103 | A1 | Same | Events | `stock.receipt-posted`, `stock.issue-posted`, `stock.document-reversed` and `stock.movement-posted` are listed with their schemas. A2 adds `stock.transfer-posted`, `stock.bins-moved` and `stock.count-posted` |
| INV104 | A1 | — | Every new error code | English and Estonian texts. Every code that suggests a command has a next step in both languages |
| INV105 | A1 | The architecture tests | Scan `NewDay.Modules.Inventory` and Finance | No country code, authority or format names (the country-neutral core rule). `Localization.EE` holds the GOODS setup. Finance references no Inventory type: the account-uses slot is Finance's own |

### Everything that can be posted can be reversed (erratum #922, 22 Dec 2026)

Names are counted as the kernel counts them for the limit.

| # | Part | Given | When | Then |
| --- | --- | --- | --- | --- |
| INV110 | A | Each kind of document of rule 1, for goods without tracking, with lots and with serial numbers, average, FIFO, standard and specific, with and without bins, at a place that has had the item and at one that has not, in two sizes by items, by lines and by pieces; also with a posting setup and an adjustment account of its own for each item, and time with fixed overhead hours after some months of them | Post it and reverse it | At each size the reversal needs no more names than the posting, and it grows by no more: so the rule holds at every size |
| INV111 | A | Every kind of stock movement | — | It has a row in INV110, or a stated reason why not |
| INV112 | A | Transfers of 480, 499 and 500 lots of different items, and of 100 items with 14 serial numbers each; a bin move of lots and serial numbers | Reverse it under the default limit | It commits, with 3,845, 3,997, 4,005 and 4,705 names, and at most 256 rows of the cost list (`inventory.cost-posted`; which ones depends on the item numbers); none is a trace row. Stock, bins, serial numbers, accounts and trace rows are as before the document. The same on PostgreSQL |
| INV113 | A | For each kind, the largest document that can be posted under the default limit: 500 lines, or as many serial numbers as fit | Reverse it | It commits under the same limit, and every holding is as before |
| INV114 | A | A transfer of 100 items with 20 serial numbers each, posted without a limit (PostgreSQL) | Reverse it under 5,000; then under 7,800 | Refused `kernel.plan-too-large` (field null, rule `plan-footprint`, args `limit` 5000 and `command`), simulated and executed, with nothing written. Then the same command commits, and every holding is as before |
| INV115 | A | A transfer, a bin move, receipts, an opening receipt, a purchase receipt and a customer's return with standard items; then BOARD's standard goes from 4.00 to 5.00 | Reverse each | The same balances and trace rows as before this change, to the cent: the inventory account is the value of the stock, 2110 is zero, and the change of standard goes to the adjustment account. A reversal of standard items reads no movement row but those it writes |
| INV116 | A | The documents of INV115 in a database written before this change | Reverse each | The same as INV115, but the reversals of the stock receipts still read the movement rows; a replay rebuilds it |
| INV117 | A | **Property.** Random documents of every kind, with up to three sorts of goods | Post and reverse | No more names than the posting, and every holding is as before |

## Invariants (property-tested)

The generator makes random sequences of these commands on W, P and S at MAIN and SHOP, with dates that move forward,
refused commands included:
- item and location setup;
- receipts, with and without lots and serials, and opening receipts;
- issues;
- in A2, transfers, bin moves and counts;
- reversals of random earlier documents.

Over these sequences:
- **The kernel harness holds.**
  - Every entry balances.
  - Simulate equals execute and writes nothing.
  - A refused command changes nothing.
  - Replaying events rebuilds identical state, sync rows, list index entries and read models.
  - Retrying any committed command with its id is a duplicate.
- **No negative stock.** No bucket is ever below zero, and a serial is in at most one place.
- **On hand = the stock ledger.** Each bucket's quantity equals the sum of its movement rows' lines. For a serial
  item, each bucket's quantity equals the number of its serials in stock there.
- **Value is never stranded.** An item and location's provisional value is ≥ 0, and 0 when its quantity is 0.
- **Inventory account = value on hand,** on stock-referenced lines.
  - Per stock reference, the inventory account's lines with that reference sum to the stream's provisional value, at
    every commit.
  - In part B this becomes the provisional value plus adjustments, which equals the open layers once the worker has
    caught up.
  - In total, the stock-referenced lines of all inventory accounts sum to the value over every item and location.
- **Reverse is undo.** Post any document, then reverse it:
  - every bucket's quantity and every serial's place is as before;
  - every offset account other than the adjustment account nets to zero over the pair;
  - for a document whose stock nothing else touched in between, every provisional value and every account balance is
    as before, to the cent.
- **Dates move forward per stream.** Within a stock stream, posting dates never decrease with version.
- **Rows are written once.** No `stock-movement/…` row, `item-moved/…` row or directory entry is ever rewritten.

On PostgreSQL, INV80–INV85 also run as a property over random interleavings. For any set of concurrent postings on
one hot bucket, the committed ones never take more than the bucket held. The refused ones are refused
`stock.insufficient` or `stock.serial-*`, never a kernel conflict.

## Not in this increment

- **With orders (#139):**
  - orders, purchase receipts and sales shipments;
  - the item on purchase and sales lines;
  - **the provisional receipt**: goods that arrive before their paperwork post at the last known cost, and the invoice
    settles them (design doc, "Negative stock"). Until then, a receipt without an order states its cost.
- Backdated inbound movements (decision 1).
- **Warehouse features:** units of measure conversions; lot attributes beyond expiry; `lot-and-serial` tracking;
  FEFO suggestions; pick waves, the scanner app and label printing.
- Counters who are not members of the company (open question 5); an approval policy that separates counter and
  approver.
- Non-stock and service items. Sales and purchase lines keep using product groups.
- Partial reversal of a document; approval policies on stock commands; designed web forms.

## Open questions (with the author's recommendation)

1. **The stock reference on journal lines is a kernel change.** The design doc's journal line "carries … item,
   location", and reports want it in the journal. *Recommendation: add `JournalLine.Stock` (ADR 0032 item 3). The PR
   runs the PostgreSQL CI tier.*
2. **One `ST` series for all stock documents.** Stock numbers need not be gapless. A shared series serialises stock
   postings on its lock, at about 600 per second locally per the spike, which is ample for the pilots.
   *Recommendation: one series now, and a series per kind or per location if a tenant needs more.* *Since #771 (ADR 0064) a
   series of its own still helps, but no longer ends every wait: two documents that move different items can share a row of
   the list the period close reads, and one then waits until the other has committed. That is so for 9 % of pairs of
   documents of 5 lines and 32 % of 10 lines.*
3. **The offset account of a receipt reversal nets to zero, and the adjustment account takes any difference**
   (INV72). The orchestrator decided this (M8). *Recommendation: as specified, for both methods. The stock ledger and
   the adjustment line explain the difference.*
4. **`lot-and-serial` tracking and specific costing are listed and refused,** so the enums do not change the contract
   later. *Recommendation: as described.*
5. **Counters who are not members.** Warehouse staff may count without being users. Storing their names would mean
   storing personal data with no subject record. *Recommendation: members only for now. Add free-text counters later,
   as personal data under the personal-data spec, if a pilot needs them.*
6. **The count's `expectedQuantity`** guards against stock that moved between counting and posting (INV62). A count
   snapshot command that freezes the book is heavier, and it does not fit the stream lock. *Recommendation: the
   optional expected quantity. The web form fills it from on-hand when the count sheet is made.*

## Labels

| Member | en | et |
| --- | --- | --- |
| `item.create` | Create item | Loo kaup |
| `location.create` | Create location | Loo ladu |
| `inventory.set-posting-setup` | Set inventory posting setup | Määra varude konteerimine |
| `stock.post-receipt` | Post stock receipt | Konteeri laosissetulek |
| `opening` | Opening stock | Algjääk |
| `stock.post-issue` | Post stock issue | Konteeri laoväljaminek |
| `stock.post-transfer` | Post stock transfer | Konteeri laoliikumine |
| `stock.move-bins` | Move between bins | Liiguta riiulite vahel |
| `stock.post-count` | Post stock count | Konteeri inventuur |
| `countedBy` | Counted by | Loendajad |
| `approvedBy` | Approved by | Kinnitaja |
| `stock.reverse` | Reverse stock document | Tühista laodokument |
| `tracking` none / lot / serial | None / Lot / Serial number | Puudub / Partii / Seerianumber |
| `costingMethod` average / fifo | Moving average / FIFO | Libisev keskmine / FIFO |
| `bin` | Bin | Riiul |
| `stock.insufficient` | There is not enough {item} in stock at {location}: {available} available, {requested} requested. | Kaupa {item} pole laos {location} piisavalt: saadaval {available}, vaja {requested}. |
| `account.in-use` | Account {account} is already used as {use} by {owner}. | Konto {account} on juba kasutusel: {use} ({owner}). |
| `count.approver-is-counter` | The person approving this count also counted it. | Inventuuri kinnitaja oli ka loendaja. |
| `count.counter-duplicate` | {person} is already named as a counter. | {person} on loendajana juba märgitud. |
| `inventory.setup-not-applied` | The pack did not set up {productGroup}, because account {account} was changed. Set the inventory posting setup by hand. | Pakett ei seadistanud gruppi {productGroup}, sest kontot {account} on muudetud. Seadista varude konteerimine käsitsi. |
| `inventory.unreferenced-balance` | Inventory account {account} has {balance} that no stock document posted. Bring the stock in with an opening receipt. | Varude kontol {account} on {balance}, mida ükski laodokument pole konteerinud. Too varud sisse algjäägi sissetulekuga. |
