# Price rules: `sales.price` and `purchase.price` (#549)

**Goal.** ADR 0041 applied to prices, item 3 of its retrofit order. A company can:
- keep the built-in price rules, which change nothing it sees today;
- bind either rule to another provider: its own .NET module today, a Wasm plugin later, or the shipped
  `planning.sourcing-price` for purchase prices;
- let an outside pricing system (a CPQ, a price engine, an agent) price the whole line, by sending the unit price
  explicitly on the existing order commands.

**Status.** Draft by the orchestrator's spec agent, 5 Dec 2026, for Villem's approval with ADR 0041. Builds on
[rule-bindings](rule-bindings.md) and follows the shape of [planning-extensions](planning-extensions.md) (X1) and the
`projects.invoice-line-text` rule of [invoice-line-person-names](invoice-line-person-names.md).

**Issue.** #549 (plan item 3). Touches the Orders module (the two order defaulters, the line records, the errors),
Planning (one shipped provider) and the web order forms. Amends `orders.md`, `planning.md` and `rule-bindings.md`;
the amendments are listed in *Changes to other specs*.

**Design doc.** *Inventory*, the provisional receipt: a purchase order line without a price is received at the "last
known cost". That stays the built-in purchase rule (orders.md decision 13). The design doc has no sales price
determination, and orders.md decision 13 leaves price lists to later work. Nothing here changes a design-doc decision.
Every rule stays deterministic (design rule 2) and runs on the same path in simulate and commit (design rule 3).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows
or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns exactly what execute
writes and writes nothing.

## Decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov). Each is logged on #194 with this spec's PR.
None needs escalation: no money, production, legal commitment or reversal of a Villem decision.

1. **[orchestrator] Two decision rules, declared by Orders.** Orders declares, with `IModuleBuilder.DecisionRule`:
   - `sales.price`, the unit price of a sales order line given without one;
   - `purchase.price`, the unit price of a purchase order line given without one.

   Orders declares both because the order lines are the only lines that name an item, and the purchase default lives
   there today (`PurchaseOrderPriceDefaulter`, `PurchaseOrderHandlers.cs` 689–764). The slot names follow the order
   commands' contract names (`sales.create-order`, `purchase.create-order`). A price-list module depends on Orders
   and registers a named provider; it needs nothing else.

2. **[orchestrator] `purchase.price` keeps today's behaviour exactly.** The built-in rule is today's
   `PurchaseOrderPriceDefaulter`: the average unit cost on hand at the line's location (value ÷ quantity, round6),
   converted to the order currency at the order date's rate (round6), or no price when there is no stock or no rate.
   Reasons:
   - a company without a binding gets the same prices, amounts, events and refusals (PR100);
   - it is the design doc's provisional receipt and orders.md decision 13;
   - planned purchase orders already carry the sourcing price explicitly: `planning.save-proposals` stores the
     sourcing price on every proposal whose sourcing is in the order currency, and acceptance passes it to
     `purchase.create-order` (planning.md, *Proposal sets*). In an unbound company only hand-made orders and outside
     plans reach the rule. In a bound company acceptance leaves a sourcing-defaulted price out, so the bound rule
     decides it (decision 14);
   - planning.md keeps "`purchase.create-order` does not default prices from [sourcing]" as a decision, so changing
     the default would reverse it silently.

   **Sourcing first is offered, not imposed.** Planning ships the named provider **`planning.sourcing-price`**
   (*Model*). A company that wants hand-made orders priced from sourcing binds it with `rule-binding.set`; it falls
   back to the built-in answer when the item has no usable sourcing at the vendor.

3. **[orchestrator] `sales.price`'s built-in rule gives no price.** No master data holds a sales price today:
   - `ItemState` has no price field;
   - `CustomerState` has no price group or discount;
   - the only price list is a co-product BOM's `sales-value` allocation list (manufacturing M3). It is a costing
     input valid by release date, not a selling price per customer or currency. Reusing it would let costing data
     decide revenue, so it is not used.

   With no binding a line without a price is therefore refused, as today. Only the form of the refusal changes:
   today a missing `unitPrice` fails the contract schema, from now on the handler refuses it
   `sales.order-unit-price-required` (decision 8). Price lists are a later module that registers a named provider on
   `sales.price` (*Not in this spec*).

4. **[orchestrator] The rules are asked by the order defaulters, only for a line without a price.**
   - `PurchaseOrderPriceDefaulter` (today's, rewritten) and a new `SalesOrderPriceDefaulter` run on
     `CreatePurchaseOrder`, `ChangePurchaseOrder`, `CreateSalesOrder` and `ChangeSalesOrder`. They ask the slot with
     `reads.Provide` and never call the built-in function to decide (ADR 0041 item 1).
   - **An explicit price always wins.** A line with a `unitPrice` keeps it, and the rule is not asked for it.
   - **On a change, an existing line keeps its price** (case a under *Model*). A line whose `lineNo` names an existing
     line, and that gives no price or the stored price (numerically equal), keeps the stored price and is not asked.
     - **Purchase:** always, as today, whatever else changed.
     - **Sales:** only when the line's item, its location and the order currency are unchanged. Otherwise the rule is
       asked, as for a new line. Before, the sales price was required.
     - **Both:** the stored marker is cleared when the item or the order currency changed (decision 9).
   - **The rule is asked only for a line the handler can accept.**
     - Purchase, as today: an `item` line (not `subcontract`) whose item code and location code are well-formed
       (`OrderRules.IsCode`).
     - Sales: the same code checks, and quantity > 0.
     - Both: the company exists (`OrderRules.AccountingCurrency(reads)` is not null). This is what "the currency is
       known" means. A currency that does not exist is left to the handler, as today.
     - On a change: the order exists and is not cancelled or closed.

     Otherwise the line is left as it is and the handler refuses it as today.
   - **Why a defaulter.**
     - The decided command carries the price (orders.md: "A defaulter applies it, so the posted command and its
       simulation show the price"), and validators and policies see it.
     - For an approval, only **derived follow-ups** are compared with what the approver saw (reactor-follow-up-policy
       decision 8). A planning acceptance's purchase orders are follow-ups, so a price or binding change before
       approval makes the approval stale (PR35).
     - A **submitted** order held for approval runs its defaulters again when it is approved. A line without a price is
       then priced by the rule in force at approval, unchecked against what was shown. Today's stock-cost default
       already behaves this way (*Known limits*).

5. **[orchestrator] The request carries what the command already reads, and nothing personal.**
   - The request holds the party's id (`CustomerId`, `VendorId`), the item, the quantity, the line's location, the
     order date, the requested or expected date, and the order currency with the base currency. These come from the
     command, the order (on a change) and the records the handler reads anyway: the company, the currency. Asking
     the rule adds only the binding stream to the read set.
   - The customer's name and other personal data are not in the request. A provider that needs customer data (a
     price group, say) reads the customer record itself. Its read enters the read set like any provider read, and
     only in companies that bind it.
   - **No unit.** Order lines have no unit of measure: a price is per the item's own unit. The request gains `Unit`
     when units of measure arrive.
   - **The purchase request carries the stock cost.** The built-in rule has no reads (ADR 0041 item 1), so the
     defaulter computes today's figures into the request: `StockUnitCost` (base currency) and
     `StockUnitCostInCurrency` (the order currency). It reads the stock position and the rate exactly as today: the
     rate only when there is stock. A sales request carries no cost: a stock read on every sales order would make it
     conflict with every receipt of the item. A cost-plus sales provider reads the stock position itself.

6. **[orchestrator] The result is one unit price, or none.** `UnitPrice` (`decimal?`) in the order currency, net of
   VAT. Null means "no price": the handler then refuses the line (decision 8). The check (*Model*) refuses a negative
   price and more than 6 decimals; it does not round, so a provider rounds its own answer. There is no free-text note
   in the result: the provider's localized title says where the price came from (decision 9), and its reads (a
   price-list version, a sourcing record) are in the audit record's read set. A per-line note can be added later
   without changing the slot.

7. **[orchestrator] Currency conversion is the provider's job; the answer is in the order currency.**
   - The request gives `Currency` (the order's) and `BaseCurrency`. The result has no currency member, so it cannot
     disagree with the line.
   - A provider whose prices are in another currency converts them with Finance's `ExchangeRates.Lookup` on `reads`.
     That reads the rate row as a value, which enters the read set. Without a rate it answers `previous` or null,
     never a guess.
   - The built-in purchase rule converts as today: round6(unit cost ÷ rate of the order currency on the order date).
   - The core still knows no country or currency: the rules see ISO codes only.

8. **[orchestrator] Refusals.**
   - **No price after the rule.** Purchase: `purchase.unit-price-required` (existing; `lines[i].unitPrice`, args `item`,
     `location`). Sales: the new `sales.order-unit-price-required` (`lines[i].unitPrice`, args `item`). When the
     line carries a `priceRule`, both also carry arg `rule`, and the message names the rule. Without a binding the
     purchase refusal is today's, byte for byte.
   - **The arg `rule`** is the line's `priceRule` when it is set (decision 9). The handler reads no binding: it takes
     the name from the line the defaulter returned.
   - **Provider failures** refuse the whole command with the kernel's errors (rule-bindings §5):
     `kernel.rule-result-invalid`, `kernel.rule-provider-failed`, `kernel.rule-provider-missing`. Field null, args
     `slot` and `provider` (and `problem`). Nothing is written and no number is drawn. There is no fallback to the
     built-in answer (rule-bindings decision 7). A rule refusal raised in a defaulter is caught by
     `PlanRunner.RunStep` and refuses that step like any other refusal.
   - A line with an explicit price never asks the rule, so an uninstalled or failing provider does not block an order
     whose lines are all priced (PR31).

9. **[orchestrator] The line records which rule set its price (`priceRule`).**
   - `SalesOrderLineInput` and `PurchaseOrderLineInput` gain the hidden member `[Hidden] string? PriceRule`. The order
     line records (`SalesOrderLine`, `PurchaseOrderLine`) gain `PriceRule` as an init property, and so do the line
     states, which hold those records. The read rows list it under *Model*.
   - **The defaulter reads the binding** with `reads.Get<RuleBindingState>(RuleBindings.RecordOf(company, slot))`.
     Orders owns the slot, so this read is allowed. It is the stream `reads.Provide` reads anyway, so the read set does
     not grow.
   - **The defaulter always derives it** (coordinator ruling, 5 Dec 2026). When the rule was asked for a line and
     the company's binding names a provider other than `built-in`, `priceRule` is that provider's name, whatever it
     answered: a price, `previous` passed through, or null. In every other case it is null. The value is the provider's name,
     and the UI shows its title. The defaulter never calls the built-in function (`slot.Initial`).
   - **A value the caller sends is overwritten.** The defaulter sets `priceRule` on a line the rule priced and clears
     it on every other line. A caller can therefore never mark a price it set itself.
   - **On a change, case (a) keeps the stored marker** (decision 4): the stored price and stored `priceRule` are kept,
     and the rule is not asked. The marker is cleared when the line's item or the order currency changed. A different
     price is an explicit price and clears it.
   - **Without a binding it is always null**, so every line record of an unbound company equals today's as a record
     (PR100). Built-in purchase defaults carry no marker, as today (*Known limits*).
   - **The JSON change is additive.** Order line events and states of every company gain the member `priceRule`, null
     when no bound provider priced the line. Nothing is removed or renamed, and every existing reader ignores it
     (coordinator ruling, 5 Dec 2026).
   - **A decided command does not round-trip its marker.** The audit record stores the command after defaulters, with
     the filled `unitPrice`. When that command runs through the defaulter again, the line has an explicit price, so the
     rule is not asked and `priceRule` is cleared. Prices and amounts are the same; only the marker differs (PR41,
     *Known limits*). A conflict rerun starts from the submitted command, so it is not affected. Any generic replay
     of decided commands (rule-bindings RB53) sees the same loss (PR104).

10. **[orchestrator] Command side only; no read-side ask, no prefetch.**
    - Prices are asked only while a command is decided. No read computes a price, so no `IRuleSession` is opened, and
      prefetch (rule-bindings decision 12) and the read cap do not apply.
    - Every provider read enters the command's read set. A price-list change that lands before the order commits
      conflicts it, and the kernel reruns it at the new price (PR42).
    - **No wire change for the form.** The form simulates before commit, as every command form does. It shows each
      filled price and marker from the simulated event's lines (`sales.order-created`, `purchase.order-created` and
      the change events), which carry `unitPrice` and `priceRule`. There is no separate price-preview read.
    - **A refused simulation shows no filled prices.** `sales.order-unit-price-required` and
      `purchase.unit-price-required` name the line in their field (`lines[i].unitPrice`). The kernel's rule refusals
      have field null (rule-bindings §5) and name the slot and provider, so the form shows them for the whole form.

11. **[orchestrator] Outside pricing uses the existing commands (ADR 0041 item 6).** An outside price engine
    computes the prices and sends them as `unitPrice` on `sales.create-order`, `sales.change-order`,
    `purchase.create-order` or `purchase.change-order`. Those run the same validation, simulation and policies as a
    rule-priced line. No new command is needed. The engine's lines carry no `priceRule`, because no rule set their
    price.

12. **[orchestrator] No refinements are shipped.** No module registers an ordinary or statutory refinement on either
    slot. A localization that enforces a regulated price (a legal maximum, say) registers a statutory refinement
    (rule-bindings decision 14), which runs after the bound provider.

13. **[orchestrator] Agents may not bind, and must not invent prices.** Binding stays person-only (rule-bindings
    decision 9). The Orders module skill (*Model*) tells an agent:
    - leave `unitPrice` out to let the company's rule price a line;
    - give it only when the person or a source document says so;
    - never send `priceRule`;
    - report a missing price as a question to the person rather than guessing one.

14. **[orchestrator] Planning acceptance lets a bound rule price a sourcing-defaulted proposal (option b).**
    - `planning.save-proposals` fills a missing proposal price from the sourcing (planning.md, *Proposal sets*).
      `SavedProposal` gains `bool? PriceDefaulted`: true when the price came from that default, and null otherwise (a
      price the caller gave, no price, or a set stored before this change). Null is treated as given, so records with
      a given price are unchanged.
    - **Saves from the plan read leave the sourcing price out** (coordinator ruling, 5 Dec 2026).
      - The web's *Save proposals* and the scheduled save (`PlanningProposalsInput`) send no `unitPrice` for a purchase
        proposal whose price is the plan read's sourcing default. Every purchase proposal the planner makes has that
        price, so the scheduled save never sends one.
      - The web sends `unitPrice` only when a person changed the proposal's price in the form. An agent that wants the
        sourcing default leaves it out too (planning skill). A typed price is sent and counts as given.
      - `planning.save-proposals` then fills the price itself with the same `PriceOf` logic
        (`ProposalValidator.cs` 293–305) and sets `PriceDefaulted` true.
    - **For unbound companies the saved price is the same as today.** The read's price and `PriceOf` agree, which was
      checked against the code:
      - The planner offers a sourcing version only when it is the latest with `ValidFrom` ≤ the proposal's order date
        (`Planner.Candidates`, `Planner.cs` 340–373: a version is skipped when the order date reaches the next
        version's `ValidFrom`). It must also not be blocked and must have a rate. `CutStep` uses the same
        `Candidates`, so cut-created purchase proposals agree too.
      - The proposal takes that version's `UnitPrice` and `Currency` (`Planner.cs` 322–326, `CutStep.cs` 410–417).
      - `PriceOf` takes the latest version with `ValidFrom` ≤ the proposal's `orderDate` for the same item and vendor.
        The currency is the one given, or that version's. It gives the version's price when the currencies match. With
        the read's vendor, order date and currency (or none), that is the same version, so the same price and
        currency.
    - **They can differ only when the input changes between the read and the save:**
      - **The sourcing changed in between.** A new version valid on or before the order date was set, or the version
        was blocked. `PriceOf` reads the sourcing at save time and does not skip blocked versions, so it takes the new
        or the blocked version's price. The planner would now choose differently. A save with a basis is flagged
        `planning.proposals-stale` by the set record's stale check. The scheduled save reads and saves in one
        occurrence, but in two transactions, so the window is short but not zero.
      - **A person edits the vendor, the order date or the currency in the form.** `PriceOf` then prices the edited
        values. This is intended: the read's price belonged to the old values.
      - In both cases the save prices from current state, which is what a bound or unbound acceptance should use.
    - When it builds a `purchase.create-order` follow-up, the `AcceptanceReactor` reads
      `rule-binding/{company}:purchase.price`. That read is recorded with the reactor's reads on the follow-up step.
      - When the binding names a provider other than `built-in`, a proposal with `PriceDefaulted` true is sent
        **without** `unitPrice`. The bound rule then prices it in the order's defaulter, with its marker.
      - In every other case the saved price is sent, as today: no binding, a `built-in` binding, or a price the caller
        gave.
    - This amends planning.md's erratum PE52 (*Changes to other specs*).
    - Unbound companies are unchanged: the sourcing price is still sent explicitly (PR3, PR100).
    - The reason is that a company that binds `purchase.price` has chosen how purchase prices are set. Planning's own
      sourcing default would otherwise override that choice on every planned order.

## Model

### The slots (Orders, `OrderSlots`)

All records are public `sealed record`s in `NewDay.Modules.Orders`, because a provider module codes against them.

```csharp
[ContractName("sales.price-request")]
public sealed record SalesPriceRequest(CompanyId Company, Guid CustomerId, string ItemNo, decimal Quantity,
    string LocationCode, DateOnly OrderDate, DateOnly? RequestedDate, string Currency, string BaseCurrency)
    : IRuleRequest;
[ContractName("sales.price-result")]
public sealed record SalesPriceAnswer(decimal? UnitPrice);

[ContractName("purchase.price-request")]
public sealed record PurchasePriceRequest(CompanyId Company, Guid VendorId, string ItemNo, decimal Quantity,
    string LocationCode, DateOnly OrderDate, DateOnly? ExpectedDate, string Currency, string BaseCurrency,
    decimal? StockUnitCost, decimal? StockUnitCostInCurrency) : IRuleRequest;
[ContractName("purchase.price-result")]
public sealed record PurchasePriceAnswer(decimal? UnitPrice);

public static readonly ProviderSlot<SalesPriceRequest, SalesPriceAnswer> SalesPrice =
    ProviderSlot.Chained<SalesPriceRequest, SalesPriceAnswer>("sales.price", _ => new(null), PriceRules.CheckSales);
public static readonly ProviderSlot<PurchasePriceRequest, PurchasePriceAnswer> PurchasePrice =
    ProviderSlot.Chained<PurchasePriceRequest, PurchasePriceAnswer>(
        "purchase.price", r => new(r.StockUnitCostInCurrency), PriceRules.CheckPurchase);
```

**Request members.** For a create, from the command; for a change, the command's value, else the order's:

| Member | Sales | Purchase |
| --- | --- | --- |
| party | `CustomerId` | `VendorId` |
| `ItemNo`, `Quantity` | the line's, as given (trimmed code) | the same |
| `LocationCode` | the line's, else the header's | the same |
| `OrderDate` | the order date | the order date |
| second date | `RequestedDate`: the header's, or null | `ExpectedDate`: the line's, else the header's, or null |
| `Currency` | the order currency as the handler resolves it (given, trimmed; else the order's on a change; else the base currency) | the same |

The built-in purchase figures below use the currency value exactly as today's defaulter passes it to
`ExchangeRates.Lookup`: the raw command value, else the order's, untrimmed. That keeps them equal to today's (PR100).
Trimming it is not fixed here.
| `BaseCurrency` | the company's (`OrderRules.AccountingCurrency`) | the same |
| `StockUnitCost` | — | round6(value ÷ quantity) of `inventory.stock/{company}:{item}:{location}` when its quantity > 0, else null |
| `StockUnitCostInCurrency` | — | `StockUnitCost` in the base currency; otherwise round6(`StockUnitCost` ÷ rate) when `ExchangeRates.Lookup(company, rawCurrency, orderDate)` finds a rate; else null. The rate is read only when `StockUnitCost` is set, as today |

**Built-in rules.**
- `sales.price`: `UnitPrice` null.
- `purchase.price`: `UnitPrice` = `StockUnitCostInCurrency`. This equals `PurchaseOrderPriceDefaulter.Priced`
  (`PurchaseOrderHandlers.cs` 730–763) for every input.

**Checks** (both slots; for every result that did not come from the built-in rule; the first failure is the problem):
1. `UnitPrice` < 0: "The unit price must be 0 or more."
2. `UnitPrice` has more than 6 significant decimals: "The unit price may have at most 6 decimals." Trailing zeros do
   not count (`OrderRules.DecimalsOf`), so 20.1000000 passes.

Every comparison of prices in this spec is numeric: 20.00 equals 20.000000.

Null passes: it is "no price" and leads to decision 8's refusal, not to `kernel.rule-result-invalid`.

**Effect.** The defaulter returns the command with each asked line's `UnitPrice` (and `PriceRule`, decision 9) set.
Nothing else in the handlers changes: the amount is round(quantity × unit price) at the currency's precision, as for
an explicit price.

### Lines, defaulters and handlers (Orders)

```csharp
// SalesOrderLineInput: UnitPrice becomes optional, and the line gains the marker.
[Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6), Hint(...)] decimal? UnitPrice = null,
[Label("en", "Price rule"), Label("et", "Hinnareegel"), Hidden] string? PriceRule = null
// PurchaseOrderLineInput gains [Hidden] string? PriceRule = null.
// SalesOrderLine, PurchaseOrderLine gain: public string? PriceRule { get; init; }
// SalesOrderLineState and PurchaseOrderLineState hold the line record, so they carry it unchanged.
// Read rows gain string? PriceRule (null when unset): SalesOrderLineView, SalesOrderVersionLineView,
// PurchaseOrderLineView, PurchaseOrderVersionLineView.
// Planning: SavedProposal gains bool? PriceDefaulted = null (decision 14); true only for a save-defaulted price.
```

`SalesOrderLineInput`'s members keep their order. `UnitPrice` keeps its position and gains a default, so typed callers
that pass a `decimal` compile unchanged. The new members go last.

**Per line, the defaulter does the first that applies:**

| # | The line | The defaulter |
| --- | --- | --- |
| a | Change: `lineNo` names an existing line; no `unitPrice`, or one numerically equal to the stored price; and, for sales only, the line's item and location and the order currency are unchanged | Stored price. Stored `priceRule`, or null when the item or the order currency changed. No ask |
| b | No `unitPrice`, and decision 4's conditions hold | Asks the rule: `unitPrice` = the answer; `priceRule` = the bound provider's name when the binding names one, else null |
| c | Anything else (an explicit price, or the conditions do not hold) | `unitPrice` unchanged, `priceRule` null |

Whatever `priceRule` the caller sent is replaced by this result.

**Handlers.**
- The sales order handler refuses a line whose `unitPrice` is still null with `sales.order-unit-price-required`. It
  runs before today's `sales.order-unit-price-invalid` check, which then applies to non-null prices only.
- The purchase handler keeps `purchase.unit-price-required`. Both refusals add arg `rule` = the line's `priceRule`
  when it is set. The handlers read no binding (decision 8).
- Both copy `PriceRule` from the line input to the line record.
- The subcontract price rules are unchanged: a subcontract line never asks `purchase.price`.

### `planning.sourcing-price` (Planning)

Planning registers a named rule provider on `OrderSlots.PurchasePrice`, with
`IModuleBuilder.Rule(OrderSlots.PurchasePrice, definition, provider)`. It is **not** the default; a company binds it.

- **Reads** `planning-sourcing/{company}:{item}:{vendor}` (request's `ItemNo`, `VendorId`). The read enters the read
  set, at version 0 when absent.
- **Version:** the version with the latest `ValidFrom` ≤ `OrderDate`. When there is no version, or that version is
  blocked, the answer is `previous`.
- **Price:**
  - the version's currency equals `Currency`: the version's `UnitPrice`;
  - otherwise round6(`UnitPrice` × r_s ÷ r_o). Here r_s and r_o are the rates (base per unit) of the version's
    currency and of `Currency` on `OrderDate`, from `ExchangeRates.Lookup`, and 1 for the base currency;
  - when either lookup fails, `previous`.
- It never reads company data to decide whether it applies; the binding decides that (ADR 0041 item 7).
- The order's vendor need not be the vendor planning would choose. The provider prices the vendor on the order.

### Web and agents

- **Forms.** The sales and purchase order forms make *Unit price* optional, with the hints under *Labels*. The form
  simulates before commit, as every command form does. For a line the user left without a price, it shows the price
  from the simulated event's line and, when that line's `priceRule` is set, *Price rule: {provider title}*. Nothing
  new is sent over the wire (decision 10). A refused simulation shows no filled prices. Its refusal names the line
  for the two `unit-price-required` codes, and is shown for the whole form for the kernel's rule refusals.
- **Record views.** `sales.order` and `purchase.order` show, on a line with a `priceRule`, *Price rule: {provider
  title}* under the unit price. A line without one shows nothing extra.
- **Generated contracts.** `sales.price-request` and `sales.price-result`, and the same pair for `purchase.price`,
  appear in the schemas and on the reference's *Decision rules* page. `unitPrice` leaves the `required` list of
  `sales.create-order` and `sales.change-order` lines. `priceRule` is in the contract and marked hidden in the UI
  metadata. The MCP tool descriptions of the four order commands say: "Leave `unitPrice` out to let the company's
  price rule set it; an explicit price always wins."
- **Orders module skill.** `src/NewDay.Modules.Orders/skill.md` ships with the module, as Planning's does (MRP86).
  Its *Prices on order lines* section says:
  - leave `unitPrice` out to use the company's price rule, and simulate to see the price it gives;
  - give a price only when the person or a source document states it. An explicit price always wins;
  - never send `priceRule`: the system sets it, and overwrites any value you send;
  - a refusal `sales.order-unit-price-required` or `purchase.unit-price-required` means no rule gives a price. Ask
    the person for the price; never guess one, never take one from an unrelated document;
  - changing which rule prices a company's orders (`rule-binding.set`) is a person's job. You may suggest it.
- **Explain.** Orders post no journal entry, so explain has no order-line facts to add. The audit record of the order
  command shows the read set: `rule-binding/{company}:sales.price@v` and what the provider read (a price list, a
  sourcing record, a rate). The receipt and shipment explainers keep naming the order line and its unit price (OR196),
  whose record shows the price rule.

### Errors

| Code | Field | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- |
| `sales.order-unit-price-required` (new) | `lines[i].unitPrice` | `order-unit-price-given` | `item`; `rule` = the line's `priceRule` when set | none |
| `purchase.unit-price-required` (existing) | `lines[i].unitPrice` | `order-unit-price-given` | `item`, `location`; `rule` = the line's `priceRule` when set (new) | none |
| `kernel.rule-result-invalid` (existing) | — | `rule-result-valid` | `slot`, `provider`, `problem` | `rule-binding.set` with `built-in` |
| `kernel.rule-provider-failed` (existing) | — | `provider-total` | `slot`, `provider` | `rule-binding.set` with `built-in` |
| `kernel.rule-provider-missing` (existing) | — | `bound-provider-installed` | `slot`, `provider` | `rule-binding.set` |

## Givens

- **G-PRICE.** The orders givens (`orders.md` *Givens*: Demo OÜ, EUR, items W `WIDGET`, locations MAIN and SHOP,
  vendors V1 EUR and V2, customers C1 and C2, USD rates 0.900000 on 10 Nov and 0.920000 on 20 Nov). In addition:
  - W/MAIN on hand 15, value 190.50 (as OR12). W/SHOP has no stock;
  - item **K** `KNOB` (average, `GOODS`): K/MAIN on hand 4, value 30.00. No stock elsewhere;
  - Planning installed. Sourcing for W at V1: from 1 Nov, 11.80 EUR; from 20 Nov, 12.10 EUR. For W at V2: from
    1 Nov, 13.00 USD. K has no sourcing;
  - no binding record.
- **G-TOY-PRICE.** A test module `toy.prices` registers these rule providers. Each counts its calls (spy). A spy
  count in a scenario is the number of calls in one run of the decision, counted again on each simulate, execute or
  conflict rerun.

  | Provider | Slot | Answer |
  | --- | --- | --- |
  | `toy.list-price` | sales and purchase (two registrations, one name per slot) | Reads `toy-price/{company}:{item}` (`ToyPrice(decimal Price, string Currency)`). None → `previous`. Same currency as the request → `Price`. Otherwise round6(`Price` × r_list ÷ r_order) with `ExchangeRates.Lookup`; a failed lookup → `previous` |
  | `toy.quantity-break` | sales | 18.00 when `Quantity` ≥ 100, else 20.00 |
  | `toy.none` | sales | null |
  | `toy.negative` | sales | −1 |
  | `toy.seven-decimals` | sales | 20.1234567 |
  | `toy.throws` | sales | throws `InvalidOperationException` |
  | `toy.markup` | purchase | round6(`previous` × 1.1) when `previous` is set, else `previous` |
  | `toy.pass` | purchase | `previous` |
  | `toy.zero` | purchase | 0 |

  Titles: *Toy list price*, *Toy quantity break*, and so on.
- **G-CO.** As rule-bindings: person P with `setup.admin` binds; companies A (Demo OÜ) and B (the same givens).

## Scenarios

### 1. Declarations

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR1 | The shipped catalog | `GET /system/modules` for Demo OÜ | `Rules` has `sales.price` and `purchase.price`, module `orders`, `Provider` `built-in`. `purchase.price` lists the provider `planning.sourcing-price` (module `planning`); `sales.price` lists none. The catalog's rules are main's rules plus exactly these two (six on main today, so eight with this spec; nine since [bank-entry-rules](bank-entry-rules.md) adds `bank.entry-proposal`; twelve since [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md) adds three, #549) |
| PR2 | The shipped catalog | Run the contracts generator | Schemas `sales.price-request` (`company`, `customerId`, `itemNo`, `quantity`, `locationCode`, `orderDate`, `requestedDate`, `currency`, `baseCurrency`), `sales.price-result` (`unitPrice`), and the purchase pair with `vendorId`, `expectedDate`, `stockUnitCost`, `stockUnitCostInCurrency`. The *Decision rules* page lists both. `sales.create-order`'s line schema no longer requires `unitPrice`; `priceRule` is present and hidden in the UI metadata |

### 2. The defaults unchanged

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR3 | Every given of OR10–OR22, OR100–OR107, OR120–OR128, MRP70–MRP89 and PX30–PX44, no binding record | The same commands | The same outcomes, events (equal as records), numbers and refusals as their expected results, except OR101's "no unit price" case (PR6). Every order line's `priceRule` is null. A saved proposal whose price the save defaulted from sourcing gains `priceDefaulted` true (additive); every other saved proposal is unchanged. Acceptance read sets gain `rule-binding/{company}:purchase.price@0`. The orders and planning test suites pass without other edits. This holds for unbound companies only: in a company that binds `purchase.price`, acceptance follows decision 14 (PR37) |
| PR4 | G-PRICE, G-TOY-PRICE installed | OR12: `purchase.create-order` 12 Nov, V1, MAIN, line W 5 without a price; then a line of W at SHOP without a price | The first commits: 12.700000, amount 63.50, `priceRule` null. The read set has `inventory.stock/{A}:WIDGET:MAIN` and `rule-binding/{A}:purchase.price` at version 0. The second is refused `purchase.unit-price-required` (`lines[0].unitPrice`, args `item` WIDGET, `location` SHOP; no `rule`), with today's message. No toy provider ran (spies 0) |
| PR5 | G-PRICE | `purchase.create-order` 12 Nov, V2, currency USD, MAIN, W 5 without a price | 14.111111 (12.700000 ÷ 0.900000, round6), amount 70.56 USD. The USD rate was read, as today |
| PR6 | G-PRICE | `sales.create-order` 12 Nov, C1, MAIN, W 8 without a price | Refused `sales.order-unit-price-required` (`lines[0].unitPrice`, args `item` WIDGET; no `rule`). No number drawn |
| PR7 | G-PRICE | OR100 (W 8 × 20.00); a purchase order whose lines all have prices | Committed as today. The read sets have no `rule-binding` stream: no line asked a rule |
| PR8 | G-PRICE, SO-1 = OR100 | `sales.change-order` SO-1: line 1 (lineNo 1) W 9 without a price | Version 2, line 1 9 × 20.000000 = 180.00 (the stored price). No rule asked |
| PR9 | G-PRICE, SO-1 = OR100 | `sales.change-order` SO-1: line 1 (lineNo 1) item K, no price | Case (a) does not apply (the item changed), so the rule is asked: refused `sales.order-unit-price-required` (`lines[0].unitPrice`, args `item` KNOB) |

### 3. A bound provider

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR10 | G-PRICE, G-TOY-PRICE. P: `rule-binding.set` `sales.price` `toy.list-price`. `toy-price/{A}:WIDGET` = 20.00 EUR (version 1) | `sales.create-order` 12 Nov, C1, MAIN, W 8 without a price | SO-n line 1 W 8 × 20.000000 = 160.00, `priceRule` toy.list-price. The decided command (audit record) carries `unitPrice` 20.000000 and the marker. The read set has `rule-binding/{A}:sales.price@1` and `toy-price/{A}:WIDGET@1` |
| PR11 | PR10 | Line 1 W 8 without a price, line 2 W 2 × 19.00 | Line 1 20.000000 (`toy.list-price`), line 2 19.000000 with `priceRule` null. The provider ran once (line 1 only) |
| PR12 | G-PRICE, G-TOY-PRICE; P: `rule-binding.set` `sales.price` `toy.quantity-break` | Two orders: W 100 without a price; W 99 without a price | 18.000000 and 20.000000, each with `priceRule` toy.quantity-break |
| PR13 | G-PRICE; P binds `purchase.price` to `planning.sourcing-price` | `purchase.create-order` 12 Nov, V1, MAIN, W 5 without a price; the same on 21 Nov | 11.800000, amount 59.00, `priceRule` planning.sourcing-price. On 21 Nov 12.100000. The read set has `planning-sourcing/{A}:WIDGET:{V1}@2` |
| PR14 | PR13 | V1, MAIN, K 2 without a price (K has no sourcing; K/MAIN 30.00 / 4) | 7.500000, the built-in answer passed through. `priceRule` planning.sourcing-price: the bound provider was asked. The read set has `planning-sourcing/{A}:KNOB:{V1}@0` |
| PR15 | PR13 | V1, SHOP, K 2 without a price (no sourcing, no stock) | Refused `purchase.unit-price-required` (args `item` KNOB, `location` SHOP, `rule` planning.sourcing-price); the message names the rule |
| PR16 | G-PRICE, G-TOY-PRICE; P binds `purchase.price` to `toy.markup` | Two orders: W 5 at MAIN without a price; K 1 at SHOP without a price | W: 13.970000 (12.700000 × 1.1), `priceRule` toy.markup. K: refused `purchase.unit-price-required` (`rule` toy.markup) |
| PR17 | G-PRICE, G-TOY-PRICE; P binds `purchase.price` to `toy.pass` | W 5 at MAIN without a price | 12.700000, `priceRule` toy.pass: the marker names the bound provider that was asked, whatever it answered |
| PR18 | PR10 committed as SO-n; then `toy-price/{A}:WIDGET` = 21.00 (version 2) | `sales.change-order` SO-n: line 1 (lineNo 1) quantity 9, no price; a new line W 2 without a price | Line 1 9 × 20.000000, `priceRule` toy.list-price kept (case a; not asked). Line 2 21.000000, `priceRule` toy.list-price. The provider ran once |
| PR19 | PR18 | Change line 1 with 20.00 and no marker; then with 22.00 | First: `priceRule` toy.list-price kept (case a: the stored price). Then 22.000000 with `priceRule` null |
| PR20 | PR10 (list 20.00) | Create with W 8 × 15.00 and `priceRule` toy.list-price; then W 8 × 20.00 and `priceRule` acme.other; then W 8 without a price and `priceRule` acme.other | First: 15.000000, `priceRule` null. Second: 20.000000, `priceRule` null. In both the rule is not asked (spy 0): an explicit price wins and a sent marker is overwritten. Third: 20.000000, `priceRule` toy.list-price |
| PR22 | PR18; `toy-price/{A}:KNOB` = 9.00 EUR | `sales.change-order` SO-n: line 1 (lineNo 1) item K, no price; then, on the result, `currency` USD with every line without a price | First: K 9.000000, `priceRule` toy.list-price (asked: the item changed). Then each line is asked again (the currency changed): K 10.000000 (9.00 ÷ 0.900000), W 23.333333 (21.00 ÷ 0.900000), both with `priceRule` toy.list-price |
| PR23 | PR16's purchase order PO-n (line 1 W 5 × 13.970000, `priceRule` toy.markup) | `purchase.change-order` PO-n: line 1 item K, no price | Line 1 K 5 × 13.970000, the stored price, as today (purchase case a keeps the price whatever changed). `priceRule` null: the item changed. No rule asked |
| PR21 | G-CO: A bound as PR10, B unbound, both with the toy price record | The same order in B | Refused `sales.order-unit-price-required`; the provider did not run in B |

### 4. Refusals

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR25 | `sales.price` bound to `toy.negative` | PR10's order | Refused `kernel.rule-result-invalid` (args `slot` sales.price, `provider` toy.negative, `problem` "The unit price must be 0 or more."). Nothing written, no number drawn |
| PR26 | Bound to `toy.seven-decimals` | The same | `kernel.rule-result-invalid` (`problem` "The unit price may have at most 6 decimals.") |
| PR27 | Bound to `toy.none` | The same | `sales.order-unit-price-required` (`lines[0].unitPrice`, args `item` WIDGET, `rule` toy.none) |
| PR28 | Bound to `toy.throws` | The same | `kernel.rule-provider-failed` (args `slot`, `provider`); the exception's text is not in the refusal (RBE8) |
| PR29 | PR10, and line 2 of K where `toy-price/{A}:KNOB` = −5 EUR | Lines W 8 and K 1, both without a price | `kernel.rule-result-invalid` for the whole command. Line 1's valid price is not committed |
| PR30 | `purchase.price` bound to `toy.zero` | W 5 at MAIN without a price | Commits at 0.000000, amount 0.00, `priceRule` toy.zero |

### 5. An uninstalled provider

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR31 | PR10; the catalog rebuilt without `toy.prices` | PR10's order without a price; the same order with W 8 × 20.00 | First: refused `kernel.rule-provider-missing` (args `slot` sales.price, `provider` toy.list-price; suggests `rule-binding.set`). Nothing written. Second: commits (the rule was not asked) |
| PR32 | PR31 | P: `rule-binding.set` `sales.price` `built-in`; then the order without a price | The binding commits. The order is refused `sales.order-unit-price-required` without `rule` |
| PR33 | `purchase.price` bound to `toy.markup`, then `toy.prices` uninstalled. A set saved without a basis (X2) at MAIN holds one purchase proposal: K 2, V1, EUR, order date 12 Nov, due 20 Nov, no unit price (K has no sourcing, so it stays without one) | P: `planning.accept-proposals` | The follow-up `purchase.create-order` step is refused `kernel.rule-provider-missing`. The acceptance is refused as a whole and nothing is written (planning.md: a refused follow-up refuses the acceptance) |
| PR34 | PR33 with `toy.prices` installed | The same acceptance | PO-n line K 2 × 8.250000 (7.500000 × 1.1), `priceRule` toy.markup, `sourceRef` PLN-1 |
| PR35 | G-PRICE, G-TOY-PRICE; `purchase.price` bound to `toy.markup`; `po-approve (person, purchase.create-order, approval-required)` (reactor-follow-up-policy FP60). Set S1 at MAIN saved without a basis with one purchase proposal W 5, V1, EUR, order date 12 Nov, due 20 Nov, no price (saved 11.80, `priceDefaulted` true). Ann accepts S1: the approval stores `followUps` [`purchase.create-order` with line W 5 × 13.970000, `priceRule` toy.markup] | One at a time, before Ben approves: (i) a stock receipt W 5 × 14.10 into MAIN (W/MAIN 20, 261.00); (ii) P binds `purchase.price` to `toy.pass`; (iii) `toy-price/{A}:WIDGET` = 13.97 EUR and P binds `purchase.price` to `toy.list-price`. Then Ben approves | Each time refused `approval.follow-ups-changed` (field `approvalId`, args `command` purchase.create-order, `change` changed). (i) The price is now 14.355000. (ii) It is 12.700000 with marker toy.pass. (iii) The price is the same, 13.970000, but the marker is toy.list-price, and that difference alone makes it stale. The approval stays pending; nothing is drawn or written |
| PR36 | PR35's approval; then `toy.prices` uninstalled | Ben approves | Refused `kernel.rule-provider-missing` (args `slot` purchase.price, `provider` toy.markup). The approval stays pending; nothing is written |
| PR37 | G-PRICE, G-TOY-PRICE. Set S2 at MAIN saved without a basis: P-1 W 5, V1, EUR, order date 12 Nov, no price (saved 11.80, `priceDefaulted` true); P-2 K 2, V1, EUR, 12 Nov, `unitPrice` 8.00 (given) | P accepts S2: unbound; then, on fresh copies, with `purchase.price` bound to `toy.markup`, to `planning.sourcing-price`, and bound and then set back to `built-in` | Unbound: one `purchase.create-order` with W 5 × 11.800000 and K 2 × 8.000000, both sent explicitly, markers null, as today. The follow-up step's reads include `rule-binding/{A}:purchase.price@0`. `toy.markup`: W is sent without a price and priced 13.970000 with `priceRule` toy.markup; K stays 8.000000 with `priceRule` null. `planning.sourcing-price`: W 11.800000 with `priceRule` planning.sourcing-price; K 8.000000. Back to `built-in` (binding version 2): as unbound, and the read is `@2` |
| PR38 | G-PRICE, G-TOY-PRICE; `purchase.price` bound to `toy.markup`. The web's *Save proposals* (mock) for a plan read with purchase proposal P-1 W 5, V1, EUR, order date 12 Nov (the read shows 11.80); P-2 K 2, V1, where the person typed 8.00 | Save, then P accepts the set | The save command has no `unitPrice` for P-1 and 8.00 for P-2. Saved: P-1 11.800000 with `priceDefaulted` true (the same price as the read, decision 14); P-2 8.000000, `priceDefaulted` null. Acceptance: W 13.970000 with `priceRule` toy.markup; K 8.000000 with `priceRule` null. Unbound, the same set is accepted with W 11.800000 and K 8.000000 sent explicitly, as today |
| PR39 | MRP79's schedule (scheduled save) on 7 Dec, unbound | The run | `planning.save-proposals` carries no `unitPrice` on its purchase proposals. The saved prices equal the read's, each with `priceDefaulted` true. Everything else is as MRP79 |

### 6. Simulation, replay and concurrency

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR40 | PR10 | Simulate the order, then execute it | The simulation returns the same decided command (`unitPrice` 20.000000, `priceRule` toy.list-price), events, read set and number preview, and writes nothing. Execute commits exactly that |
| PR41 | PR4, PR10, PR13, PR18, PR20 committed | Re-simulate each committed command (its audit record's decided command) at its recorded read versions | The same prices, amounts, numbers and refusals. `priceRule` is the one difference: a line that the rule priced comes back with `priceRule` null, because the decided command already holds the price and the rule is not asked (decision 9). PR4's marker was null, so its decision is identical |
| PR42 | PR10 on PostgreSQL | The order reads `toy-price/{A}:WIDGET@1`; before it commits, the price record moves to 21.00 (version 2) | The order's read set conflicts; the kernel reruns it and it commits at 21.000000. No order commits with a price-list version that is not current at its commit |
| PR43 | PR10 on PostgreSQL | The order reads the binding at version 1; before it commits, P binds `sales.price` to `toy.quantity-break` | The order reruns and commits at 20.000000 with `priceRule` toy.quantity-break |

### 7. Multi-currency

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR45 | PR10 (list 20.00 EUR) | `sales.create-order` 12 Nov, C1, currency USD, W 8 without a price | 22.222222 (20.00 × 1 ÷ 0.900000, round6), amount 177.78 USD, `priceRule` toy.list-price. The read set has the USD rate read |
| PR46 | G-PRICE, G-TOY-PRICE; P binds `sales.price` to `toy.list-price`; `toy-price/{A}:WIDGET` = 25.00 USD | `sales.create-order` 25 Nov, C1, EUR, W 8 without a price | 23.000000 (25.00 × 0.920000), amount 184.00 |
| PR47 | PR46 | The same order dated 5 Nov (no USD rate before 10 Nov) | The provider answers `previous` (null): refused `sales.order-unit-price-required` (`rule` toy.list-price) |
| PR48 | PR13 (`planning.sourcing-price`) | Three separate orders on 12 Nov, each W 5 without a price: V2 in USD; V2 in EUR; V1 in USD | V2 USD: 13.000000 (same currency), 65.00. V2 EUR: 11.700000 (13.00 × 0.900000), 58.50. V1 USD: 13.111111 (11.80 ÷ 0.900000, round6), 65.56. Each with `priceRule` planning.sourcing-price |
| PR49 | PR13 | 5 Nov: V2 in EUR, W 5 without a price (no USD rate yet) | `previous`: the built-in 12.700000 (EUR, no rate needed). `priceRule` planning.sourcing-price: the bound provider was asked (decision 9, as PR14 and PR17) |

### 8. Web, MCP and the skill

| # | Given | When | Then |
| --- | --- | --- | --- |
| PR55 | Web (mock), PR10 | Open *New sales order* as P, leave *Unit price* empty, simulate | *Unit price* is optional with the hint. The simulated line shows 20.000000 and *Price rule: Toy list price*. *Price rule* is not an input |
| PR56 | Web (mock), SO-n of PR10 and OR100's SO-1 | Open each record | SO-n line 1 shows *Price rule: Toy list price* / *Hinnareegel: …*; SO-1's line shows none |
| PR57 | MCP | List the tools; read the Orders skill | `sales_create_order` and `purchase_create_order` describe the optional `unitPrice` as decision 11 says. `src/NewDay.Modules.Orders/skill.md` has *Prices on order lines* with the five points under *Web and agents* |
| PR58 | Agent G (for P) | `rule-binding.set` `sales.price` `toy.list-price` | `rule-binding.needs-person` (RB30) |

## Invariants (property-tested)

Over random G-PRICE-like states (stock positions, sourcing versions, toy price records in several currencies,
rates), random order commands (create and change; lines with and without prices and with random markers; base and foreign
currencies) and random bindings to random valid and invalid providers:

| # | Property |
| --- | --- |
| PR100 | **No binding, no change.** With no binding record and no refinement, every purchase order command decides exactly as today's code (prices, amounts, events as records, refusals and their args), and every sales order command whose lines all have a price decides as today. Every `priceRule` is null. Read sets are compared as sets of streams: each is today's plus `rule-binding/{company}:{slot}@0` when a line asked, or when an acceptance built a purchase follow-up. This is for unbound companies only; a bound company's acceptance follows decision 14 |
| PR101 | **An explicit price wins.** Every line given a `unitPrice` commits with exactly that price, whatever the binding and marker, and never calls a provider |
| PR102 | **Checked or refused.** Every committed price is ≥ 0 with at most 6 decimals. A command either commits, is refused with one of the order or kernel codes of *Errors*, or is refused for another reason it would have today. It never throws |
| PR103 | **The marker is derived.** A committed line has `priceRule` = R exactly when either the rule was asked for that line and, at the command's read versions, the company's binding named R (not `built-in`); or the line is case (a) and its stored line had R (and its item and the order currency did not change). The marker the caller sent never changes the result |
| PR104 | **Simulate is execute, and replay is stable.** Simulating gives the decided command, events and read set that execute commits. Re-simulating a committed command's decided command at its read versions gives the same prices, amounts, numbers and refusals; only `priceRule` may change, from set to null (decision 9). Any generic replay of decided commands, such as rule-bindings RB53's property, sees this loss and must compare prices and amounts, not markers |
| PR105 | **Companies are independent.** A binding or a provider record in company A never changes a price decided in company B |
| PR106 | **The binding and provider reads are in what decided.** Every committed command that asked a price rule has the slot's binding stream and every stream its provider read in its read set. Changing any of them before commit reruns the command |

## Labels (en / et)

| Key | en | et |
| --- | --- | --- |
| `sales.price` | Sales price | Müügihind |
| `sales.price` description | The unit price of a sales order line given without one. Built-in: none, so a price must be given. | Ilma hinnata antud müügitellimuse rea ühikuhind. Sisseehitatud reegel ei anna hinda, seega tuleb hind sisestada. |
| `purchase.price` | Purchase price | Ostuhind |
| `purchase.price` description | The unit price of a purchase order line given without one. Built-in: the unit cost on hand at the line's location, in the order currency. | Ilma hinnata antud ostutellimuse rea ühikuhind. Sisseehitatud reegel: rea lao keskmine ühikukulu tellimuse valuutas. |
| `planning.sourcing-price` | Sourcing price | Hankeallika hind |
| `planning.sourcing-price` description | The vendor's sourcing price valid on the order date, converted to the order currency; otherwise the built-in price. | Tellimuse kuupäeval kehtiv hankija hankeallika hind tellimuse valuutas; muul juhul sisseehitatud reegli hind. |
| `priceRule` | Price rule | Hinnareegel |
| line marker | Price rule: {title} | Hinnareegel: {title} |
| sales `unitPrice` hint | Left empty, the company's price rule sets it; without a rule the price is required. | Tühjaks jättes määrab selle ettevõtte hinnareegel; reegli puudumisel on hind kohustuslik. |
| purchase `unitPrice` hint | Left empty, the company's price rule sets it; by default the unit cost on hand at the location. | Tühjaks jättes määrab selle ettevõtte hinnareegel; vaikimisi lao keskmine ühikukulu. |
| `sales.order-unit-price-required` | Give a unit price for {item}. | Sisesta ühiku hind kaubale {item}. |
| … with `rule` (sales) | Give a unit price for {item}: the price rule {rule} gave none. | Sisesta ühiku hind kaubale {item}: hinnareegel {rule} ei andnud hinda. |
| `purchase.unit-price-required` (PRE3) | Give a unit price: {item} has no stock at {location} to take the cost from[; the price rule {rule} gave none]. | Sisesta ühiku hind: kaubal {item} pole laos {location} varu, mille hinda kasutada[; hinnareegel {rule} ei andnud hinda]. |

## Changes to other specs

- **orders.md**:
  - *Purchase orders*, "The unit price default": the default is the built-in rule of `purchase.price` (this spec).
    `purchase.unit-price-required` gains arg `rule` = the line's `priceRule` when set.
  - *Sales orders (O2)*: `unitPrice` is optional. A line without one is priced by `sales.price`, or refused
    `sales.order-unit-price-required`. On a change an existing line without a price keeps its price while its item,
    location and the order currency are unchanged (decision 4).
  - **OR101**: "no unit price" gives `sales.order-unit-price-required` (`lines[0].unitPrice`, args `item`) in place of
    the schema refusal. This changes an approved test on main. Accepted by the coordinator (5 Dec 2026), who labels
    the PR `villem-approved` (process.md, *Approved tests*).
  - Order line records and states gain `priceRule`, an additive JSON member, null without a bound provider.
    *Errors* gains the new code; *Labels* gains the hints.
  - Decision 13 gains: "Since #549 the default is the built-in rule of `purchase.price`; price lists come as
    providers of `sales.price` and `purchase.price`."
- **planning.md, erratum PE52** ("The purchase price and currency default from sourcing"). It gains: "In a company
  whose `purchase.price` binding names a provider other than `built-in`, acceptance sends a sourcing-defaulted price
  as no price, so the bound rule prices it. `SavedProposal.PriceDefaulted` records which prices the save defaulted,
  and the acceptance reactor reads the binding record (price-rules decision 14)." The acceptance scenarios gain PR37
  and PR38 by reference.
- **planning.md, P3 (*Proposal sets*: the web's *Save proposals* and `PlanningProposalsInput`).**
  - Both send no `unitPrice` for a purchase proposal whose price is the plan read's sourcing default. The web sends it
    only when a person changed it.
  - `planning.save-proposals` fills it with `PriceOf` and sets `priceDefaulted` true.
  - For unbound companies the saved price is unchanged (decision 14).
  - The expected `planning.proposals-saved` of MRP79 and of the web's save (MRP82–MRP83) gain `priceDefaulted` true on
    their purchase proposals. The web's save command no longer carries those prices. These change approved tests on
    main, so they need `villem-approved` with this PR.
  - MRP70 (an agent passing the read's prices) is unchanged.
  - The planning module skill (`Planning/skill.md`, section 4) gains: "Leave a purchase proposal's `unitPrice` out to
    keep the sourcing price; send it only when you mean a different price."
- **planning.md**, *Not in this spec* ("`purchase.create-order` does not default prices from [sourcing]") gains:
  "unless the company binds `purchase.price` to Planning's `planning.sourcing-price` (price-rules spec)". Planning's
  module page lists the provider.
- **reactor-follow-up-policy.md**, *Not covered*, gains: "A submitted command's defaulters run again when its approval
  runs, and their output is not compared. A submitted order line without a price is therefore priced by the price
  rule in force at approval (price-rules *Known limits*). Follow-ups, such as a planning acceptance's purchase orders,
  are compared, and a changed price or price-rule marker makes the approval stale (price-rules PR35)."
- **rule-bindings.md §6**: the shipped catalog lists eight rules: the five planning rules, `projects.invoice-line-text`,
  `sales.price` and `purchase.price`.
- **docs/system**: `components/Orders.md` (the slots, the defaulters, `priceRule`), `components/Planning.md` (the
  provider), `components/Web.md` (the optional price and the marker), and the generated reference.

## Known limits

- **No sales price data yet.** Until a price-list module exists, `sales.price` gives a price only through a
  company's own provider. Unbound sales orders need explicit prices, as today.
- **The answer's currency is not checked.** The result has no currency member. A provider that returns a list price
  without converting it gives a wrong price that passes the check. Conversion is the provider's job (decision 7).
- **No upper bound on a price**, the same as an explicit price today. A provider's huge price can make the amount
  overflow just as a caller's can.
- **A replayed decided command loses its marker.** Re-running the audit record's decided command clears `priceRule`
  on rule-priced lines, because the price is now explicit. Prices and amounts are the same (PR41). Carrying the marker
  through would need the defaulter to trust a caller-sent marker, which the ruling excludes.
- **The marker names the bound provider, not the source of the value.** A provider that passed the built-in answer
  through is still named (PR14, PR17).
- **A submitted order held for approval is repriced at approval.** Its defaulters run again when the approval runs,
  and the outcome is not compared with what the approver saw (reactor-follow-up-policy decision 8 compares derived
  follow-ups only). A line left without a price gets the price the rule gives at approval. Today's stock-cost default
  already behaves this way. Follow-ups are compared (PR35). When a facts rule held it, a changed total is refused
  `approval.facts-changed` (#566, policy-order-totals POT31).
- **Marker edge cases.**
  - The marker is set whenever a bound provider was asked, even when it answered null. The line is then refused,
    and the marker shows only as the refusal's `rule` arg.
  - A case (a) line keeps its stored marker after the binding changes, because it is not asked again. The marker
    names the provider that priced it then.
  - An outside engine's explicit prices never carry a marker (decision 11).
  - On purchase, a case (a) line keeps its price but loses its marker when the item or currency changes (PR23).
- **Only untyped sourcing prices are left to a bound rule.**
  - The web and the scheduled save leave the read's sourcing price out, so a bound `purchase.price` prices those
    proposals at acceptance (PR38, PR39).
  - A price a person typed, or one an agent or outside planner sent, counts as given and is never repriced.
  - The saved sourcing default is priced from save-time state. It differs from the read's price only when the sourcing
    changed between the read and the save, or the person edited the vendor, order date or currency (decision 14).
- **The built-in purchase default carries no marker**, as today. A line priced at stock cost looks like a line priced
  by the caller. The audit record's read set (the stock position, no bound provider) tells them apart.
- **Prices are fixed when a line is entered.** A later price-list or binding change does not reprice an existing line.
  Shipments and invoices do not reprice either: the invoice price is the price given on the invoice (OR123).
- **No units of measure, discounts or price notes** in the request or result (decisions 5 and 6).
- **No tenant allow-list yet** (rule-bindings decision 15): any installed provider can be bound.

## Not in this spec

- A price-list module (sales or purchase price lists by customer, vendor, currency, quantity and date). It will
  register named providers on these slots. ADR 0041 alternatives: parameters live in the provider's own records.
- Prices on quotes (`sales.create-quote`), direct sales invoices, purchase invoices, and project or contract billing.
  Their lines name no item, and their prices come from their own records (resource prices, contract lines).
- Line or document discounts, and repricing an existing order when a price changes.
- A read that previews a price without a command. The form uses the simulation (decision 10).
- A refinement of either slot (decision 12).

## Errata

- **PRE1 (decision 14, PR37; coordinator ruling, 5 Dec 2026).** The kernel records a sync reactor's reads on the step
  that triggered it. Decision 14's "That read is recorded with the reactor's reads on the follow-up step" therefore
  reads: "That read is recorded with the reactor's reads on the `planning.accept-proposals` step that triggered it."
  PR37's "The follow-up step's reads include `rule-binding/{A}:purchase.price@0`" (and `@2` after binding back to
  `built-in`) reads "the acceptance step's reads". A follow-up whose line asks the bound rule still reads the binding
  on its own step, through the order's defaulter (PR10).
- **PRE2 (Labels, `sales.order-unit-price-required`; coordinator ruling on the #572 review, 5 Dec 2026).** The sales
  refusal text is one template with an optional part: en "Give a unit price for {item}[: the price rule {rule} gave
  none].", et "Sisesta ühiku hind kaubale {item}[: hinnareegel {rule} ei andnud hinda]." The bracketed part is shown
  only when arg `rule` is set. It replaces both sales rows of the Labels table ("… the company has no price rule that
  gives one." and the shared "… with `rule`" row, which now applies to `purchase.unit-price-required` only). The
  purchase text without `rule` is unchanged from today.
- **PRE3 (Labels, `purchase.unit-price-required`; coordinator ruling on the #572 review, 5 Dec 2026).** The purchase
  refusal keeps today's text and adds an optional part shown only when arg `rule` is set: en "Give a unit price: {item}
  has no stock at {location} to take the cost from[; the price rule {rule} gave none].", et "Sisesta ühiku hind: kaubal
  {item} pole laos {location} varu, mille hinda kasutada[; hinnareegel {rule} ei andnud hinda]." It replaces the
  separate "… with `rule`" purchase row, so the unbound text is byte-for-byte today's.
- **Note (#566).** *Known limits*, "A submitted order held for approval is repriced at approval", gains the facts
  comparison from [policy-order-totals](policy-order-totals.md) (its *Changes to other specs*).
