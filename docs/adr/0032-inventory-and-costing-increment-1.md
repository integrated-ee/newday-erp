# ADR 0032: Inventory and costing, increment 1

The decisions covered here: streams and rows off the posting lock, the stock reference, protected inventory accounts,
valuation rules, forward-only costing, and the host worker.

**Status:** proposed with `docs/specs/inventory.md` (parts A1, A2) and `docs/specs/costing.md` (part B), under #138,
for #140 and #141. Revised on 3 Dec 2026 after the spec review of e3e35c0, and recording Villem's decisions of the
same day. Accepted when the specs are approved. **Date:** 2026-12-03.

## Context

The design doc decides the inventory and costing model:
- one stock ledger;
- a provisional cost at posting, which is the item and location's moving average;
- a costing worker that never writes the rows that postings lock;
- "cost pending" derived from stream versions;
- batches with derived ids and a stale-batch guard;
- adjustments grouped by dimension set and party, dated on the movement's date or in the first open period;
- no negative stock;
- the invariants.

The kernel spike (#19, Q3) proved this model for FIFO shipments at one location.

Two facts about this kernel shape the decisions below:
1. **Every read in a command takes a shared advisory lock in phase 2, and every write takes an exclusive one**
   (`LockSet.For`). A command that *reads* a stock stream therefore waits for, and delays, postings on that stream,
   just as a command that writes it would.
2. **`IAsyncReactor` is not dispatched in the running server.** `AsyncReactorDispatch` is used only in tests, and no
   module registers an async reactor. The workers that do run in the host (`TaxFilingService`, the e-invoicing
   workers) are hosted services that read the event log through `EventSubscriber`, under a `SubscriberLease`.

## Decisions

**Villem's decisions of 3 Dec.** Villem said "decide by best practice", and the following was decided:
- no backdating in increment 1;
- the count document's fields;
- valuation per item and location;
- write-downs in #445, before any stock pilot reaches its year-end.

The specs record these. The numbered decisions below were made in the specs and the review.

1. **One module.** `NewDay.Modules.Inventory` holds items, locations, bins, the inventory posting setup, stock
   documents, the stock ledger and costing. It depends on Finance's contracts.

   The work ships in parts:
   - **A1**: inventory, average only (`fifo` is refused);
   - **A2**: transfers, bin moves, counts;
   - **B**: costing with FIFO and cross-stream `follows`.

2. **Streams and rows.** Only postings read the stock stream.

   | Stream or row | Holds | Written by |
   | --- | --- | --- |
   | `stock/{company}:{item}:{location}` | Bucket quantities per (bin, lot), the provisional quantity and value, the last date | Postings, which also read it with a version read. This is the lock that makes "two issues of the last unit cannot both commit" hold |
   | `stock-serial/…` | A serial's position (the only place it is kept) | Postings |
   | `stock-lot/…` | A lot's expiry | Postings |
   | `stock-document/…` | The document | Postings |
   | `stock-movement/{company}:{item}:{location}:{version}` | One immutable row per movement: date, lines, valuation, offsets, the paired stream. This is the stock ledger | The posting that creates the version, once |
   | `stock.directory/{company}` | Every item and location that has moved | Only a stream's first movement |
   | `item-moved/{company}:{item}` | That the item has moved | Only the item's first movement |
   | `cost/{company}:{item}:{location}`, `cost-movement/…` | Position, layers or pool, adjustment total; per-line costs | Only `cost.adjust` |

   Costing, the close and `item.update` read only rows that no posting writes again: movement rows, the directory,
   `item-moved`, and cost streams. This keeps them off the posting locks (kernel fact 1).

3. **`JournalLine.Stock`.** Journal lines get an optional `StockRef(item, location)`, stored in two nullable columns
   added to `journal_line` by a kernel migration. Explain totals by it.

   The inventory invariant is stated on stock-referenced lines. Lines without a reference on an inventory account are
   a legacy balance. The setup record shows that balance as a warning, from the explain read. No handler reads a
   balance.

   An **opening receipt** (`opening: true`) takes its offset from the same inventory account without a stock
   reference, which converts a legacy balance into referenced value.

4. **Inventory posting setup and protected accounts.** The setup is per product posting group, with an inventory
   account and an adjustment account.
   - The inventory account must not allow direct posting, cannot change once set, and must have no other use.
   - Finance declares a chained provider slot, `account.uses` (`FinanceSlots.AccountUses`). Finance fills it with the
     accounts its own setups name. Inventory fills it with every inventory account ever named, from an append-only
     row.
   - Payments fills it with its payment setup's write-off and realised exchange accounts; orders will add GRNI and
     shipped-not-invoiced.
   - Every check refuses with one generic code, `account.in-use` (args `use`, `owner`): Finance refuses turning direct
     posting back on for a protected use and naming a protected account in its setups; Inventory refuses an account
     with any other use.
   - Finance never references Inventory, Payments or Orders. This mirrors the Ledger's remembered control accounts
     (`AccountUses`).
   - `Localization.EE` sets `GOODS` → 1500 / 4000 in a new pack version. Because the pack merge skips existing records,
     turning 1500's direct posting off is a new step, `account-update:1500:no-direct-posting` (`account.update`),
     that runs only when 1500 still has the pack's name and category and no other use. Otherwise the account is left
     alone, the GOODS setup is skipped, and the setup page warns `inventory.setup-not-applied`.

5. **No backdating in increment 1** (Villem). Within a stream, posting dates never decrease with version, so costing
   is the spike's forward-only fold. The close needs only the date of the row at position + 1.

6. **Valuation is recorded per movement line**, as one of:
   - `stated`;
   - `outbound`;
   - `fixed`, to an inbound line;
   - `follows`, another line's actual cost;
   - none, for bin moves.

   One partial-take rule is used at posting and in costing: `round(V × q / Q)`, with `MidpointRounding.AwayFromZero` at
   the accounting currency's decimals. The take that empties gets exactly V, and a `fixed` take is capped at V.

   **A receipt reversal** reverses its offset at the original value, so the offset nets to zero. Any difference, from
   the cap at posting or from consumed layers in costing, goes to the item's adjustment account. This rule applies to
   both FIFO and average.

   **Transfers** carry the source's actual cost into one destination layer.

7. **Cross-stream `follows`.** A `follows` line whose source is in another stream is costed once the source's
   position reaches the source version.
   - The source side's batch posts the adjustment on both stock references. The inbound side records it without
     posting.
   - Sources are always outbound or `fixed` lines of the same document, so waits never form a cycle.
   - `cost.applied.dependants`, taken from the movement rows' paired stream, wakes the other side.

8. **Batches.** `cost.adjust(item, location, fromVersion?, toVersion?)` reads exactly the movement rows from
   `fromVersion` through `toVersion`; a missing row is `cost.version-invalid`. A person's command without `toVersion`
   reads forward until a row is missing.

   A batch has one posting date. It is capped at 1,000 lines, and never splits a movement. It ends early before an
   uncosted cross-stream source. `cost.applied.toVersion` is where it really ended.

   Guards: `cost.stale-batch`, `cost.up-to-date`, `cost.source-pending`.

   Adjustments copy each line's offset and dimensions from the movement row, without validating them again. The
   period is checked only when an entry results.

9. **The worker runs on the existing host worker pattern, not `IAsyncReactor`** (kernel fact 2).
   - `InventoryServer` registers `CostingService` (a `BackgroundService`) through `IHostedModule`.
   - The service reads the log through `EventSubscriber` "inventory.costing", under a `SubscriberLease`, at least once.
   - It hands events to a plain `CostingWorker` class that sends `cost.adjust` under ids derived from (company, item,
     location, from, to).
   - It acts as `ActorKind.System` (`inventory.costing`), as the bank inbox worker does.
   - It skips an event at or below the position, takes `toVersion` as the newest existing row from committed state,
     and never sends from > to.
   - It reacts to `stock.movement-posted`, `cost.applied` (including `dependants`), `period.opened`,
     `period.soft-closed` and `period.reopened`. Its loop exits are defined in `costing.md`.
   - A host test (COST75) proves it runs in `NewDay.Server`: it resumes after a restart, and the lease admits one
     instance.
   - Wiring generic `IAsyncReactor` dispatch into the host is left for a later kernel issue.

10. **Close blocker `cost.pending`** (hard).
    - It reads the directory, each cost stream (`Get`), and the movement row at position + 1 with
      `Use(row, r => r is not null && r.Date <= end)`.
    - It never reads `stock/…`, so ordinary postings to an already pending stream never rerun the close. Costing never
     invalidates a posting's read set either; the only shared wait is the short row lock on `account_period_balance`.
    - It is O(item × location) per close. A pending index is deferred. *(Amended by ADR 0064, #771: the close finds the
      pending items and locations by rows of its own and reads this of them alone.)*

11. **Numbering.**
    - All stock documents use one series, `ST`.
    - Reversals keep the document's number and draw none.
    - Cost adjustments use `CA`.

12. **Counts.**
    - The count document records `countDate`, `countedBy` (person ids of members, no names stored) and `reason`.
    - `approvedBy` is the posting person: the actor, or the person an agent acts for. It is never a command field.
    - Per line, it records book quantity, counted quantity, difference and value.
    - An optional `expectedQuantity` refuses a count whose book quantity moved after counting.
    - A counter who also approves gets the warning `count.approver-is-counter`, not a refusal, so a one-person company
      can count. An approval policy can enforce separation later.
    - Membership comes through a kernel seam, the `company.member` slot in `Kernel.Abstractions`, filled by the host's
      identity records (an in-memory equivalent in tests). `countedBy` uses a new `person` lookup.

13. **First-movement flags.** `stock.movement-posted` carries the stream version it creates and two flags,
    `firstOfStream` and `firstOfItem`, set from the posting's version and value reads. Only these flags write
    `stock.directory` and `item-moved`. A transfer sets `firstOfItem` on its transfer-out only.

## Consequences

- **Kernel.** The kernel gains the stock reference: a migration, `JournalLine.Stock`, `JournalEntryBuilder` overloads,
  and explain by stock reference. The PR runs the PostgreSQL CI tier.
- **Finance.** Finance gains the `account.uses` slot and its checks, and **new sync projections** that index the
  accounts each of its setups names (posting groups, the general posting setup, tax categories), so its provider reads
  one row per company. The existing setups' tests gain `account.in-use` scenarios. Payments fills the slot from its
  payment setup. `SetupPackBuilder` gains an `AccountUpdate` step with a guarded `Exists`.
- **Kernel.** `Kernel.Abstractions` gains the `company.member` slot; the host provides it from identity.
- **Plan limit (decided during #140, logged on #194).** Estonian pack version 12 adds two steps a new company runs
  (`inventory-setup:GOODS`, series `ST`). With every shipped module, creating a company and applying the pack in one
  plan then took 102 steps, over the plan runner's 100 (ADR 0027 item 7 left "a split pack or a larger plan"). The
  larger plan was chosen: `CommandPlan.DefaultMaxSteps` is 250, the default of `PlanRunner` and
  `PostgresKernelOptions.MaxSteps`, and the pack limit stays tied to it (`SetupPacks.MaxSteps` = limit − 1,
  `countrypack.too-large`). The limit still only guards against reactor loops. Limits with their own reason are
  unchanged, e.g. the contract billing run's 50 periods per run. `EstonianPackHeadroomTests` pins 100 of 250 steps.
- **Account uses.** `AccountUse.NoDirectPosting` defaults to false; the owning module sets it (Inventory: true).
  Finance knows no use names.
- **Increment 2.** Increment 2 keeps recosting, backdating and landed costs; invoice price differences and GRNI move
  to orders (`orders.md`, minimal form). It replaces decision 5 with recosting from an earlier point. Decisions 6–10 stay. The
  close then needs the earliest pending date rather than the next row's.
- **Pilot timing.** Average and FIFO cover the reseller pilots. Write-downs (#445) must land before the year-end of
  any pilot that holds stock.
- **Orders.** The first increment does not depend on orders (#139). Orders add movement kinds (purchase receipt,
  shipment) with the same valuations, plus goods received not invoiced. Until then, the pilot's flow moves value
  between 4000 and 1500 (`inventory.md`, *Bookkeeping with inventory before orders*).
