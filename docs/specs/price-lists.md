# Price lists and discounts (#62)

**Goal.** Sales and purchase prices for items and resources, kept as data and applied by the price rules that exist
since #549. A company can:
- keep price lists for one customer, a price group, all customers or one vendor, in any currency, with start and end
  dates, quantity breaks and a discount per price;
- give a customer a price group and a standard discount;
- give any sales line a discount percent (orders, invoices, standalone credit memos, quotes), printed on documents and
  sent in e-invoices;
- give a sales invoice an invoice discount percent (see Q1);
- price project hours from the customer's price lists.

**Status.** Draft by the orchestrator's spec agent, 22 Dec 2026, for Villem's approval. Builds on
[price-rules](price-rules.md) (the `sales.price` and `purchase.price` slots and their defaulters), [rule-bindings](rule-bindings.md)
and ADR 0041 (replaceable decision rules, #549). Follows the shape of [planning](planning.md)'s sourcing record and of
the sales assistant's data on the customer record ([sales-assistant](sales-assistant.md)).

**Issue.** #62 ("Price lists per customer/group/currency with dates; line discounts", milestone R1 Service business). It
depends on #60 (customers and vendors), whose remaining parts (customer currency, credit limit) are not needed here.
Touches a new module `NewDay.Modules.Pricing` and Orders, Sales, Crm, Projects, Documents, EInvoicing,
Localization.EU, Localization.EE and the web. Amends specs listed in *Changes to other specs*.

**Design doc.** Part 1, *Releases and build order*, step 3 names price lists among the master data, and part 4,
*Data migration*, step 4 migrates them. Part 1, *Extension model*, makes the unit price a provider slot; ADR 0041 made
it a chained slot with a built-in rule, ordinary refinements and one bound provider. A price list is a named provider
of that slot, which is what price-rules decision 1 planned ("a price-list module depends on Orders and registers a
named provider; it needs nothing else"). The design doc's example, "base €10.00, volume discount −€1.00, result €9.00",
is what a priced line shows: unit price, discount and amount, with the rule's name on the line and the price list
record in the audit's read set. Part 2 (KMS §37(7), Verified) requires the invoice to show the price excluding VAT and
the discount; the document layout does (PL-6). Nothing here changes a design-doc decision. Every rule stays deterministic
(design rule 2), simulates on the commit path (design rule 3), and every record keeps its versions (design rule 4).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, records,
rows or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns exactly what
execute writes and writes nothing.

## For Villem

**What you get**
- Price lists for a customer, a price group, all customers or a vendor; in any currency; with start and end dates on
  the list and on each price; quantity breaks; an optional discount per price. A customer gets a price group and a
  standard discount.
- A discount % on every sales line: orders, invoices, standalone credit memos and quotes. Shipments and invoices carry
  the order line's discount. Documents print it, e-invoices send it.
- An invoice discount % on sales invoices, if you keep it in this issue (Q1).
- Hourly prices per customer for project resources.
- Every price change is a version and can be set back. A price change that an agent proposes from a document waits for
  approval (consequence class *Price*).

**What does not change**
- Price lists price nothing until a person binds a price rule to *Price lists* on the System page. Without a binding,
  and without discounts, every order, invoice, time entry, document and e-invoice is exactly as today.
- Purchase lines get no visible discount: a vendor list's discount is taken into the unit price.
- Discounts reduce revenue. There is no separate discount account.

**What you should know**
- **The most specific level wins:** the customer's own lists, then its price group's, then those for all customers. A
  cheaper general list never overrides a customer's agreed price. Within one level the lowest price wins, so a dated
  campaign list beats the general list without editing it. A company that wants another rule binds another provider.
- A price a person types never gets the customer's standard discount: the rule is not asked for that line.
- Changing the quantity of a line that a price rule priced prices it again, so quantity breaks work on changes too. A
  typed price stays. This amends price-rules decision 4 and changes one approved scenario (PR18).
- The work is 14 increments of one to three hours (*Increments*). PL-13 and PL-14 are the invoice discount.

**Please decide**

| # | Question | Recommendation |
| --- | --- | --- |
| Q1 | #62 names line discounts only; this spec also specifies an invoice (document) discount % on `sales.post-invoice` (PL-13, PL-14). Keep it in #62? | Keep it, as the last two increments: it reuses the line discount's arithmetic and e-invoice mapping, and it is cut cleanly if you prefer a follow-up issue (nothing else depends on it) |

## Existing behaviour this builds on (read in the code, 22 Dec 2026)

- **Price rules (#549).** `OrderSlots.SalesPrice` and `OrderSlots.PurchasePrice` (`src/NewDay.Modules.Orders/PriceRules.cs`:
  request and answer records 21–35, checks from 69, `SalesOrderPriceDefaulter` 113–211, `PurchaseOrderPriceDefaulter`
  from 215), declared in `OrdersModule.cs` 138–149. `SalesPriceAnswer(decimal? UnitPrice)` has no discount. The only
  named provider is `planning.sourcing-price` (`src/NewDay.Modules.Planning/PlanningModule.cs` 115). Unbound, a sales
  line without a price is refused `sales.order-unit-price-required`.
- **No sales price data.** `ItemState` (`src/NewDay.Modules.Inventory/InventoryStreams.cs`) has no price;
  `CustomerState` (`src/NewDay.Modules.Sales/Customers.cs`) has no price group or discount. No module holds price lists.
- **Sales order lines.** `SalesOrderLineInput` (`SalesOrderCommands.cs`) and `SalesOrderLine` (`SalesOrderEvents.cs`)
  have no discount. The handler sets `Amount = OrderRules.Round(quantity × unitPrice, decimals)`
  (`SalesOrderHandlers.cs` 465–486), and `NetTotal` is the sum of the amounts. The policy facts recompute
  Σ round(q × p) (`OrderPolicyFacts.cs` 126–129) and must equal `NetTotal` (policy-order-totals POT-P1).
- **Shipments and the invoice prefill.** A shipment line copies the order line's `UnitPrice` (`ShipmentHandlers.cs`
  147–163; `SalesShipmentPostedLine`, `SalesOrderEvents.cs` 148–164). The *Invoice* prefill builds `SalesLine`s from
  the shipment lines at that price (`OrderOperationsReads.cs` 500–517).
- **Invoice lines.** `SalesLine` (`src/NewDay.Modules.Sales/SalesDocuments.cs` 34–45) is the line of
  `sales.post-invoice`, `sales.post-standalone-credit-memo`, `sales.create-quote` and `sales.update-quote`. Project
  billing (`Projects/BillingHandlers.cs` 122–123, 204), contract billing (`Contracts/BillingHandlers.cs` 310), the
  invoice of an accepted quote (`Crm/QuoteHandlers.cs` 332) and the shipment prefill build it. One rule computes its
  amount: round(q × p) half away from zero (`SalesLineChecks.cs` 40), and tax is computed per line on that amount.
  `PostedSalesLine` (`SalesDocuments.cs` 229) carries it as `Amount`. Line checks: quantity > 0, unit price ≥ 0, both
  at most 6 decimals (`InvoiceHandlers.cs` 807–838). A partial credit memo takes each line's `Amount` and `TaxAmount`
  by round(v × q / Q), the last take the rest (`InvoiceHandlers.cs` 544–545, 591–592).
- **No discount anywhere.** No sales line has a discount. Documents print No, Description, Quantity, Unit price, Tax
  rate, Amount (`src/NewDay.Modules.Documents/SalesDocumentLayout.cs` 180) from `DocumentLine` and `DocumentTotals`
  (`DocumentModel.cs` 77–87, 106).
- **E-invoices.** `EInvoiceLine` (`src/NewDay.Modules.EInvoicing/EInvoice.cs` 111–119) has `NetPrice` = unit price and
  `NetAmount` = amount, and no allowances. The builder writes allowance and charge totals of 0
  (`EInvoiceBuilder.cs` 121–147). The PEPPOL writer writes `LineExtensionAmount` and `PriceAmount`
  (`src/NewDay.Localization.EU/PeppolBisBilling.cs` 335–347). The e-arve writer writes `ItemSum` = net amount and the
  item VAT as round(net × rate) (`src/NewDay.Localization.EE/EstonianEInvoicing.cs` 302–313). The readers already
  understand e-arve discounts ([e-invoice-channel-seams](e-invoice-channel-seams.md) decisions 40–44).
- **Resources and time.** A resource has dated prices in the base currency (`resource.create`, `resource.set-price`,
  `src/NewDay.Modules.Projects/Resources.cs`, consequence class *Price*). A project may override a resource's price
  (`ProjectResourcePrice`, `Projects.cs` 60–65). `project-entry.record-time` fixes the price in the handler: the
  project's price, else `ProjectRules.PriceOn` (`EntryHandlers.cs` 62–80, `ProjectRules.cs` 114–116). There is no
  slot. Projects bill in the base currency only (slice-3/services).
- **Policy.** `ConsequenceClass.Price` (`src/NewDay.Kernel.Abstractions/Policies.cs`). A command marked with it is at
  most approval-required for an agent or plugin whose provenance names a document ([policy-engine](slice-4/policy-engine.md)
  decision 7).
- **Versioned records.** `Decision.Save` keeps every version; `record.versions` lists them; `record.restore-version`
  (`Records.cs` 63–74) sets one back, and modules add validators to it (`SalesAssistant/AccountHandlers.cs`,
  `RestoreGuard`).
- **Module data on the customer record.** The sales assistant keeps its own record per customer and shows it with
  `ExtendRecord("customer", related, actions)` (`SalesAssistantModule.cs` 73–84).
- **Reads in handlers are point reads.** List indexes (`ListIndexes.cs`) are read-side only, so a provider cannot ask
  "which lists does this customer have". Pricing therefore keeps index records (decision 4).

## Decisions

The orchestrator's decisions under Villem's delegation (5 Nov), each logged on #194 with this spec's PR, except Q1.

1. **[orchestrator] A new module, `NewDay.Modules.Pricing` (`pricing`).** It owns price groups, customer pricing, price
   lists, their prices and the three named providers. It depends on Finance (currencies, rates), Sales (customers),
   Purchasing (vendors), Inventory (items), Orders (the price slots) and Projects (resources, the time-price slot).
   Nothing depends on it. It is core and country-neutral, so it joins the architecture test's core assemblies. New
   scope `pricing.setup` (`price-group.*`, `price-list.*`, `customer-pricing.*`).

2. **[orchestrator] Price lists work through bound rules only.** Pricing registers the provider `pricing.price-list` on
   `sales.price`, `purchase.price` and the new `projects.time-price` (decision 10). A company turns price lists on per
   rule with `rule-binding.set` (a person with `setup.admin`, rule-bindings decision 9). A company with lists but no
   binding prices nothing from them (PL151). The price list page says when its rule is not bound (PL29).

3. **[orchestrator] A price list is a header and one record per item or resource.**
   - The header has code, name, assignment (`Customer`, `PriceGroup`, `AllCustomers` or `Vendor`), currency, optional
     start and end dates, and blocked.
   - **Assignment and currency are fixed at creation,** as a project's customer is. Another assignment or currency is
     another list. So the index (decision 4) only grows, and restoring a version never moves a list to other parties.
   - Each item's or resource's prices in a list are one record. A price has a minimum quantity (0 for any), a unit
     price (list currency, net of VAT, at most 6 decimals), an optional discount % (0–100, at most 2 decimals) and
     optional start and end dates.
   - **Why one record per item.** An order reads exactly the prices it uses, so it conflicts only with a change to
     them. Each item's price history is its record's versions. A list of thousands of items is not rewritten in full,
     as every version of a single record would be (ADR 0006).
   - Vendor lists have item prices only. Resource prices have minimum quantity 0 and no discount (decision 10).

4. **[orchestrator] Index records say which lists apply.** `price-list.create` adds the new code to the index record of
   its assignment: `customer:{id}`, `price-group:{code}`, `all-customers` or `vendor:{id}`. Providers read the index
   records, then the headers, then the prices, all by key. The index is bookkeeping: `record.restore-version` refuses
   it (`price-list.restore-not-allowed`).

5. **[orchestrator] How `pricing.price-list` prices a sales line.** For customer C, item I, quantity q, order date d,
   order currency X, base currency B:
   1. **Levels**, in order: the lists assigned to C; those assigned to C's price group, when C has one; those for all
      customers. Each level's lists are taken in code order (ordinal).
   2. **A list is usable** when it is not blocked, its dates contain d, and its currency is X, or it is B while X is
      not and X has a rate on d. A list in any other currency never applies.
   3. **A list's price** is, among its prices for I whose dates contain d and whose minimum quantity ≤ q, the one with
      the greatest minimum quantity. The overlap rule (PL44) makes it unique.
   4. **The discount** of a price is its own `discountPercent` when set (0 included), else C's standard discount, else
      none.
   5. **The answer** comes from the first level where a usable list has a price. Lists in X go before lists in B. Among
      those, the lowest net price p × (100 − discount) wins (compared exactly, before rounding); a tie goes to the
      lower list code. A price from a list in B is converted to round6(p ÷ rate of X on d), the discount unchanged.
   6. No level has a price: the answer is `previous` (the built-in: no price).

   **Why.** A customer's agreed prices must not be undercut by a general list. That is how customer price lists work
   in the tools our customers leave, and it makes the price explainable from one list. Lowest-within-a-level lets a
   dated campaign list beat the general list without editing it. The rule is replaceable: a company that wants the
   lowest price over all levels binds another provider (ADR 0041).

6. **[orchestrator] Price groups and the customer's standard discount.** `customer-pricing.set` gives a customer a price
   group and a standard discount % in Pricing's own record, shown on the customer record (like `sales-account.set`).
   The standard discount applies to a list price without its own discount. A price with discount 0 is a net price: the
   standard discount does not apply to it.

7. **[orchestrator] A discount % on every sales line.**
   - `discountPercent` (0–100, at most 2 decimals) on sales order lines and on `SalesLine` (invoices, standalone credit
     memos, quotes, and so invoice drafts).
   - **Arithmetic**, at the document currency's precision, half away from zero: gross G = round(q × p); discount
     L = round(G × r ÷ 100); net N = G − L. This is one function, `SalesLineAmounts.Of`, used by every sales line.
   - **`Amount` stays the line's net** (after the discount): the revenue and the VAT base. Every reader that sums line
     amounts (totals, posting, tax, credit memo shares, reports, VAT returns) stays right unchanged. Lines gain
     `discountPercent` and `discountAmount`.
   - **No discount has one form:** a discount of 0 or none is stored as null, and such a line equals today's record.
   - VAT is computed on N: price discounts granted at the time of supply are not part of the taxable amount (VAT
     Directive Art. 79(b)). The invoice shows the price and the discount (Art. 226(8); KMS §37(7)).

8. **[orchestrator] The discount follows the price; `sales.price` answers a discount; a rule-priced line is repriced
   when its quantity changes.**
   - **The discount follows the price (PL-5).** The sales order defaulter sets a line's discount by the price-rules
     case of its price: (a) the stored price is kept: the given discount, else the stored one; (b) the rule is asked:
     the given discount, else the answer's; (c) a typed price: the given discount, else none. A given discount always
     wins, and 0 means none.
   - **Replay (PL-5).** As with the price (price-rules decision 9), the decided command carries the decided discount:
     the defaulter writes the percent when the line has one, and 0 when it has none while its stored line had one. So
     re-simulating the decided command at its read versions gives the same discount (PL309). Without discounts the
     decided command is today's.
   - **The answer (PL-8).** `SalesPriceAnswer` gains `DiscountPercent`. The check refuses a discount outside 0–100,
     with more than 2 decimals, or without a unit price.
   - **Case (a) amended (PL-8):** a line that gives no `unitPrice`, whose stored line has a `priceRule`, and whose
     quantity changed is not case (a). It is asked again (case b), so quantity breaks apply. A line that sends the
     stored price stays case (a), and a line without a marker keeps its price on a quantity change, both as today.
   - **The change form (PL-8)** shows a line with a stored `priceRule` with its unit price and discount empty, the
     stored values as placeholders. It sends them only when the person types them, so the web behaves as the API.

9. **[orchestrator] Purchase lists price the vendor's lines; their discount goes into the price.** For vendor V the only
   level is V's lists, with decision 5's usability, quantity, date and currency-order rules. The answer is the lowest
   round6(p′ × (100 − discount) ÷ 100), p′ being p or round6(p ÷ rate), ties by code; else `previous` (the stock
   cost).
   Purchase lines keep one unit price: receipts, goods received not invoiced and invoice matching work on it.

10. **[orchestrator] Time prices become a rule.** Projects declares `projects.time-price`. Its built-in rule is today's
    handler logic, computed into the request: the project's price for the resource, else the resource's price on the
    day. `pricing.price-list` answers `previous` when the project has its own price. Otherwise it uses decision 5's
    levels for the project's customer, with lists in the base currency only (projects bill in it), and answers
    `previous` when none has a price. Hours get no discount: resource prices have none, and the customer's standard
    discount is a line discount of item lines. `ProjectTimeRecorded` gains `priceRule`. An outside app sets the project's
    resource prices (`project.update`), which always win.

11. **[orchestrator] The invoice discount (Q1) is explicit.** `sales.post-invoice` gains `invoiceDiscountPercent`. With
    B = Σ line nets: I = round(B × r ÷ 100). I is shared over the lines in proportion to their nets by largest
    remainder (each line gets its share rounded down to the currency's unit, and the units left go to the largest
    remainders, ties in line order), so no share is negative or above its line's net. Each line's VAT is computed on
    its net minus its share, and the posted `Amount` is that. Lines gain `invoiceDiscountAmount`. No rule defaults it,
    so no slot is needed; a later `sales.invoice-discount` slot can (*Not in this spec*).

12. **[orchestrator] Discounts reduce revenue.** Revenue is posted net, as IFRS 15 and the Estonian standards measure it.
    Posting discounts to their own accounts is a later posting-setup option (*Not in this spec*).

13. **[orchestrator] Price changes are consequence class *Price*.** `price-list.create`, `price-list.update`,
    `price-list.set-prices` and `customer-pricing.set` carry it, so a change an agent proposes from a document (a
    vendor's price list by e-mail) is never auto-run (design doc *Policies*). `price-group.*` changes no price and does
    not carry it.

14. **[orchestrator] E-invoices carry discounts as line allowances.** A line discount is a line allowance (BG-27) with
    base, percent and reason code 95. An invoice discount share is a second line allowance on its line, amount only.
    The line net amount (BT-131) is the posted `Amount`, so VAT, BT-106 and the VAT breakdown equal the posting, and
    no document-level allowance (BG-20) is written.

15. **[orchestrator] Agents.** Pricing ships a module skill: read prices and lists; propose list changes only from a
    person or a stated source; never invent a price or discount; binding a rule is a person's job, which the agent may
    suggest. The Orders skill gains the discount rules of decision 8.

## Model

### Records (Pricing)

All public `sealed record`s in `NewDay.Modules.Pricing`. Saved with `Decision.Save`, so every change is a version.

| Record | Key | State |
| --- | --- | --- |
| Price group | `price-group/{company:D}:{code}` | `PriceGroupState(string Code, string Name, long Version)` |
| Customer pricing | `customer-pricing/{company:D}:{customer:D}` | `CustomerPricingState(Guid CustomerId, string? PriceGroup, decimal? DiscountPercent, long Version)` |
| Price list | `price-list/{company:D}:{code}` | `PriceListState(string Code, string Name, PriceListAssignment AssignTo, Guid? CustomerId, string? PriceGroup, Guid? VendorId, string Currency, DateOnly? StartDate, DateOnly? EndDate, bool Blocked, long Version)` |
| Prices of one target | `price-list-prices/{company:D}:{list}:item:{itemNo}` or `…:resource:{resource:D}` | `PriceListPricesState(string ListCode, string? ItemNo, Guid? ResourceId, IReadOnlyList<PriceListPrice> Prices)`; `PriceListPrice(decimal MinimumQuantity, decimal UnitPrice, decimal? DiscountPercent, DateOnly? StartDate, DateOnly? EndDate)`, sorted by minimum quantity, then start date (none first) |
| Index | `price-list-index/{company:D}:customer:{id:D}`, `…:price-group:{code}`, `…:all-customers`, `…:vendor:{id:D}` | `PriceListIndexState(IReadOnlyList<string> Lists)`, codes in ordinal order |

`public enum PriceListAssignment { Customer, PriceGroup, AllCustomers, Vendor }`. Dates are inclusive; null is open.

### Commands (Pricing)

```csharp
[ContractName("price-group.create")]
public sealed record CreatePriceGroup(Guid CommandId, string Code, string Name) : Command(CommandId);

[ContractName("price-group.update")]
public sealed record UpdatePriceGroup(Guid CommandId, string Code, string Name, long? ExpectedVersion = null)
    : Command(CommandId);

// The customer's whole pricing: null clears a member. Shown on the customer record.
[ContractName("customer-pricing.set"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record SetCustomerPricing(Guid CommandId, Guid CustomerId, string? PriceGroup = null,
    [Scale(2)] decimal? DiscountPercent = null, long? ExpectedVersion = null) : Command(CommandId);

// Currency null: the base currency. Exactly the member of the assignment is given.
[ContractName("price-list.create"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record CreatePriceList(Guid CommandId, string Code, string Name, PriceListAssignment AssignTo,
    Guid? CustomerId = null, string? PriceGroup = null, Guid? VendorId = null, string? Currency = null,
    DateOnly? StartDate = null, DateOnly? EndDate = null) : Command(CommandId);

// Left out keeps a member; the dates are cleared by an explicit null. No assignment or currency members.
[ContractName("price-list.update"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record UpdatePriceList(Guid CommandId, string Code, string? Name = null,
    Optional<DateOnly?>? StartDate = null, Optional<DateOnly?>? EndDate = null, bool? Blocked = null,
    long? ExpectedVersion = null) : Command(CommandId);

// Every target named in Lines gets exactly its lines as prices; every target in Remove gets none; others unchanged.
[ContractName("price-list.set-prices"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record SetPriceListPrices(Guid CommandId, string ListCode, IReadOnlyList<PriceListLineInput> Lines,
    IReadOnlyList<PriceTargetInput>? Remove = null) : Command(CommandId);

public sealed record PriceListLineInput(string? ItemNo, Guid? ResourceId, [Scale(6)] decimal UnitPrice,
    [Scale(6)] decimal MinimumQuantity = 0m, [Scale(2)] decimal? DiscountPercent = null,
    DateOnly? StartDate = null, DateOnly? EndDate = null);
public sealed record PriceTargetInput(string? ItemNo, Guid? ResourceId);
```

- **Codes** follow `OrderRules.IsCode`: 1–20 characters, capital letters, digits, `.`, `-`, `_`.
- **`price-list.create`** saves the header (version 1) and the assignment's index record with the code added.
- **`price-list.set-prices`** takes at most 500 lines and at most 500 targets to remove, and at least one of either. It
  saves one prices record per named target whose prices change. A command that changes nothing saves nothing; so do
  `price-group.update`, `customer-pricing.set` and `price-list.update` when nothing changes.
- **Validation** collects every error, each on its own field (*Errors*). References: the customer, vendor, price group,
  currency, items and resources must exist; blocked parties and items are allowed (their orders are refused anyway).
- **Restore.** `record.restore-version` works on price groups, customer pricing, headers and prices. Pricing's
  validator refuses the index records (`price-list.restore-not-allowed`). Because assignment and currency never change,
  every header version has the same ones (PL311).

### Reads and views (Pricing)

| Read | Rows | Filters |
| --- | --- | --- |
| `pricing.price-groups` | code, name | — |
| `pricing.price-lists` | code, name, assignment, customer / group / vendor, currency, dates, blocked | `assignTo`, `customerId`, `priceGroup`, `vendorId`, `blocked` |
| `pricing.prices` | list, item or resource, minimum quantity, unit price, discount %, dates, currency | `listCode`, `itemNo`, `resourceId` |
| `pricing.party-price-lists` | the lists that apply to a customer or vendor, in resolution order, with their level | `customerId` or `vendorId` |
| `pricing.customer-pricing` | the customer's price group and standard discount, or no row | `customerId` |
| record `price-list` | the header, `ruleBound` (the slot of its side is bound to `pricing.price-list`), the prices | — |

**Views.** The Sales area of the navigation gains *Price lists* (grid, create `price-list.create`) and *Price groups*
(grid, create `price-group.create`). The price list record shows its prices (related list `pricing.prices`) and the
actions *Change* (`price-list.update`) and *Set prices* (`price-list.set-prices`). When `ruleBound` is false it shows
"These prices are not used yet: the company's {rule} rule is not bound to Price lists." with a link to the System page.
`ExtendRecord` adds related lists: on the customer, *Pricing* (`pricing.customer-pricing`) and *Price lists*
(`pricing.party-price-lists`) with the action *Set pricing* (`customer-pricing.set`); on the vendor, *Price lists*; on
the item and the resource, *Prices* (`pricing.prices`).

### Decision rules (ADR 0041)

| Slot | Owner | Request → result | Built-in | Check | Pricing's provider | An outside app sends |
| --- | --- | --- | --- | --- | --- | --- |
| `sales.price` | Orders | `SalesPriceRequest` → `SalesPriceAnswer(UnitPrice, DiscountPercent)` | no price | price ≥ 0, ≤ 6 decimals; discount 0–100, ≤ 2 decimals; no discount without a price | `pricing.price-list` (decision 5) | `unitPrice`, `discountPercent` on `sales.create-order`, `sales.change-order` |
| `purchase.price` | Orders | `PurchasePriceRequest` → `PurchasePriceAnswer(UnitPrice)` (unchanged) | stock cost in the order currency | unchanged | `pricing.price-list` (decision 9) | `unitPrice` on `purchase.create-order`, `purchase.change-order` |
| `projects.time-price` (new) | Projects | `TimePriceRequest` → `TimePriceAnswer(UnitPrice)` | the project's price, else the resource's price on the day | price ≥ 0, ≤ 6 decimals | `pricing.price-list` (decision 10) | `resourcePrices` on `project.create`, `project.update` |

```csharp
// Orders (additive): the existing record gains a member; existing callers compile unchanged.
public sealed record SalesPriceAnswer(decimal? UnitPrice, decimal? DiscountPercent = null);
// OrderPriceRules.CheckSales: after today's two problems, in this order:
//   "The discount must be from 0 to 100 percent." / "The discount may have at most 2 decimals." /
//   "A discount needs a unit price."

// Projects (new), in ProjectSlots:
public const string TimePriceSlot = "projects.time-price";
[ContractName("projects.time-price-request")]
public sealed record TimePriceRequest(CompanyId Company, string ProjectCode, Guid CustomerId, Guid ResourceId,
    string? RoleCode, DateOnly Date, decimal Hours, string BaseCurrency, decimal ResourceUnitPrice,
    decimal? ProjectUnitPrice) : IRuleRequest;
[ContractName("projects.time-price-result")]
public sealed record TimePriceAnswer(decimal UnitPrice);
public static readonly ProviderSlot<TimePriceRequest, TimePriceAnswer> TimePrice =
    ProviderSlot.Chained<TimePriceRequest, TimePriceAnswer>(
        TimePriceSlot, r => new(r.ProjectUnitPrice ?? r.ResourceUnitPrice), CheckTimePrice);
// ProjectTimeRecorded gains: public string? PriceRule { get; init; }
```

- The time request carries no personal data (no resource name). `ResourceUnitPrice` is `ProjectRules.PriceOn(resource,
  date).UnitPrice`; `ProjectUnitPrice` the project's `ResourcePrices` entry or null. The handler asks
  `reads.Provide(ProjectSlots.TimePrice, …)` where it computes the price today; cost and everything else are unchanged.
  `priceRule` is set as on order lines: the bound provider's name when the binding names one other than `built-in`.
- Pricing registers its providers with `IModuleBuilder.Rule(slot, definition, provider)`, all named
  `pricing.price-list`. They never read company data to decide whether they apply; the binding decides (ADR 0041
  item 7). Every record they read enters the command's read set, in the order of decision 5; a level that is not
  reached is not read.

### Sales lines (Sales, Orders, Crm)

```csharp
// Sales
public static class SalesLineAmounts
{
    // G = round(q × p, d); L = r is null or 0 ? 0 : round(G × r / 100, d); N = G − L. Half away from zero.
    public static SalesLineAmount Of(decimal quantity, decimal unitPrice, decimal? discountPercent, int decimals);
}
public sealed record SalesLineAmount(decimal Gross, decimal Discount, decimal Net);
public static class InvoiceDiscounts
{
    // Largest remainder (decision 11): shares that sum to total, each ≥ 0 and ≤ its net.
    public static IReadOnlyList<decimal> Allocate(decimal total, IReadOnlyList<decimal> nets, int decimals);
}
// SalesLine gains, last: [Label("en", "Discount %"), Label("et", "Allahindlus %"), Scale(2)] decimal? DiscountPercent = null
// PostSalesInvoice gains, last: [Label("en", "Invoice discount %"), Label("et", "Arve allahindlus %"), Scale(2)]
//     decimal? InvoiceDiscountPercent = null
// PostedSalesLine gains, last: decimal? DiscountPercent = null, decimal? DiscountAmount = null,
//     decimal? InvoiceDiscountAmount = null
// SalesInvoicePosted gains: decimal? InvoiceDiscountPercent = null, decimal? InvoiceDiscountAmount = null
// SalesCreditMemoPosted gains: decimal? InvoiceDiscountAmount = null (the sum of its lines' shares)
// SalesDocumentLineView gains DiscountPercent, DiscountAmount, InvoiceDiscountAmount.

// Orders
// SalesOrderLineInput gains, last: [Label("en", "Discount %"), Label("et", "Allahindlus %"), Scale(2)] decimal? DiscountPercent = null
// SalesOrderLine gains: public decimal? DiscountPercent { get; init; }  public decimal? DiscountAmount { get; init; }
// SalesOrderLineView, SalesOrderVersionLineView gain DiscountPercent, DiscountAmount.
// SalesShipmentPostedLine gains, last: decimal? DiscountPercent = null (the order line's when shipped)
// ShippedNotInvoicedRow gains DiscountPercent.

// Crm
// QuotedLine gains, last: decimal? DiscountPercent = null, decimal? DiscountAmount = null
```

- **Where the arithmetic runs.** `SalesLineChecks.Check` (invoices, standalone credit memos, quotes), the sales order
  handler, and `OrderPolicyFacts` (so `netTotal` stays equal to `NetTotal`). Stored line: `Amount` = N,
  `DiscountAmount` = L, `DiscountPercent` = r; both null when r is null or 0.
- **Carried on.** A shipment line copies the order line's discount; the *Invoice* prefill puts it on the `SalesLine`;
  the invoice of an accepted quote copies the quoted line's. Project and contract billing send none.
- **Partial credit memos** take `DiscountAmount` and `InvoiceDiscountAmount` by the same take rule as `Amount` and
  `TaxAmount`, with the last take the rest, and copy `DiscountPercent`.
- **Invoice discount (PL-13).** The handler computes every line's N, then the shares with `InvoiceDiscounts.Allocate`,
  then each line's tax on N − share through `SalesLineChecks.Check`. Posted line: `Amount` = N − share,
  `InvoiceDiscountAmount` = share. `Net`, `Tax` and `Total` are summed from the lines as today. A percent of 0 or none
  leaves every new member null. Accounting-currency shares (`AccountingShares`) work on `Amount`, unchanged.

### Documents (Documents)

- `DocumentLine` gains `DiscountPercent`, `DiscountAmount`, `InvoiceDiscountAmount` (null when none). Its `Amount`
  stays the posted amount.
- `DocumentTotals` gains `InvoiceDiscountPercent` and `InvoiceDiscountAmount` (null when none).
- **Line table.** A *Discount %* column between *Unit price* and *Tax rate* only when a line of the document has a
  discount. The line amount shown is `Amount + InvoiceDiscountAmount` (the line's net before the invoice discount).
- **Totals.** With an invoice discount, *Subtotal* (Σ shown line amounts) and *Invoice discount {r} %* (−I) come
  before today's rows. A document without discounts renders exactly as today.

### E-invoices (EInvoicing, Localization.EU, Localization.EE)

- `EInvoiceLine` gains, last, `IReadOnlyList<EInvoiceLineAllowance>? Allowances = null`;
  `EInvoiceLineAllowance(decimal Amount, decimal? BaseAmount, decimal? Percent, string ReasonCode, string Reason)`
  (BG-27: BT-136, BT-137, BT-138, BT-140, BT-139). The readers leave it null.
- **Builder.** A line with a discount: allowance (L, base G, percent r, `95`, "Discount"), G being `Amount` +
  `DiscountAmount` + `InvoiceDiscountAmount` (round(q × p) on a whole line). A line with an invoice discount share:
  allowance (share, no base, no percent, `95`, "Invoice discount"). `NetPrice` stays the unit price and
  `NetAmount` the posted amount. Totals as today: line net total = Σ `NetAmount`, allowance total 0.
- **Rules.** `EInvoiceRules` gains BR-41 (a line allowance has an amount) and BR-42 (a reason or a reason code).
- **PEPPOL BIS** writes each allowance as `cac:AllowanceCharge` on the line (`ChargeIndicator` false,
  `AllowanceChargeReasonCode`, `AllowanceChargeReason`, `MultiplierFactorNumeric` and `BaseAmount` when set, `Amount`).
- **e-arve** writes `ItemSum` = `NetAmount` + Σ allowance amounts (the line before discounts) and each allowance as
  `Addition addCode="DSC"` with `AddContent` (reason), `AddRate` (percent, when set) and `AddSum`. `VAT/SumBeforeVAT`
  is `NetAmount`, so the item VAT (round(net × rate)) equals the posted tax. `InvoiceSum` stays the line net total
  (the EN binding's BT-106, which our reader accepts, channel-seams decision 44). Element details: *Not verified*.
- Without discounts, every file is byte for byte today's.

### Web and agents

- **Generated forms.** `discountPercent` is a column of the lines of the sales order, invoice, standalone credit memo
  and quote forms; the simulated line amount (F25) shows the net. The order lines' `discountPercent` has a
  `defaultFrom` hint (`lines[].discountPercent` of the simulated event, as vat-from-item T31), so a discount the rule
  gives shows as its placeholder next to the price rule's price. The invoice form gains *Invoice discount %*.
- **Change form (decision 8).** A line with a stored `priceRule` shows its unit price and discount empty, with the
  stored values as placeholders and the marker.
- **Record views.** Order, shipment, invoice, credit memo and quote lines show *Discount %* and *Discount amount*;
  invoices and credit memos show *Invoice discount*.
- **System page.** `projects.time-price` is listed with Projects. `sales.price`, `purchase.price` and
  `projects.time-price` each list the provider `pricing.price-list`.
- **Skills.** `src/NewDay.Modules.Pricing/skill.md` (decision 15). The Orders skill gains: "Leave `discountPercent` out
  to take the discount with the rule's price; give it only when the person or a source document states it."

### Errors

New codes; existing codes reused where named. Rule names are the error's `rule`.

| Code | Field | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- |
| `price-group.code-invalid` | `code` | `code-format` | — | — |
| `price-group.name-required` | `name` | `name-required` | — | — |
| `price-group.exists` | `code` | `code-unique` | `code` | `price-group.update` |
| `price-group.not-found` | `code` or `priceGroup` | `price-group-exists` | `code` | `price-group.create` |
| `price-group.version-conflict` | `expectedVersion` | `expected-version` | — | — |
| `customer.not-found` (Sales) | `customerId` | existing | existing | `customer.create` |
| `customer-pricing.discount-invalid` | `discountPercent` | `discount-percent-range` | `value` | — |
| `customer-pricing.version-conflict` | `expectedVersion` | `expected-version` | — | — |
| `price-list.code-invalid` | `code` | `code-format` | — | — |
| `price-list.name-required` | `name` | `name-required` | — | — |
| `price-list.exists` | `code` | `code-unique` | `code` | `price-list.update` |
| `price-list.not-found` | `code` or `listCode` | `price-list-exists` | `code` | `price-list.create` |
| `price-list.assignment-invalid` | the missing or extra member | `assignment-complete` | `assignTo` | — |
| `vendor.not-found` (Purchasing) | `vendorId` | existing | existing | `vendor.create` |
| `currency.not-found` (Finance) | `currency` | existing | existing | `currency.create` |
| `price-list.dates-invalid` | `endDate` | `end-on-or-after-start` | — | — |
| `price-list.version-conflict` | `expectedVersion` | `expected-version` | — | — |
| `price-list.lines-required` | `lines` | `prices-given` | — | — |
| `price-list.too-many-lines` | `lines` or `remove` | `at-most-500` | — | — |
| `price-list.target-invalid` | `lines[i]` or `remove[i]` | `one-target` | — | — |
| `price-list.target-twice` | `remove[i]` | `target-set-or-removed` | `item` or `resource` | — |
| `item.not-found` (Inventory) | `lines[i].itemNo` | existing | existing | `item.create` |
| `resource.not-found` (Projects) | `lines[i].resourceId` | existing | existing | `resource.create` |
| `price-list.resource-not-allowed` | `lines[i].resourceId` | `resources-on-sales-lists` | — | — |
| `price-list.resource-price-invalid` | `lines[i]` | `resource-price-plain` | — | — |
| `price-list.unit-price-invalid` | `lines[i].unitPrice` | `unit-price-range` | `value` | — |
| `price-list.minimum-quantity-invalid` | `lines[i].minimumQuantity` | `minimum-quantity-range` | `value` | — |
| `price-list.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `price-list.price-dates-invalid` | `lines[i].endDate` | `end-on-or-after-start` | — | — |
| `price-list.prices-overlap` | `lines[j]` (the later line) | `one-price-per-quantity-and-day` | `item` or `resource`, `minimumQuantity` | — |
| `price-list.restore-not-allowed` | `record` | `bookkeeping-not-restored` | — | — |
| `sales.order-discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `invoice.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `credit-memo.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `quote.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `invoice.invoice-discount-invalid` | `invoiceDiscountPercent` | `discount-percent-range` | `value` | — |
| `kernel.rule-result-invalid` (existing) | — | `rule-result-valid` | `slot`, `provider`, `problem` | `rule-binding.set` with `built-in` |

Ranges: a discount is 0–100 with at most 2 decimals; a unit price is 0 or more, at most 6 decimals, below the amount
limit of invoice lines; a minimum quantity is 0 or more with at most 6 decimals. A version conflict is an
`expectedVersion` other than the record's (0 when absent).

### Labels (en / et)

| Key | en | et |
| --- | --- | --- |
| module `pricing` | Pricing | Hinnastamine |
| price list, price lists | Price list, Price lists | Hinnakiri, Hinnakirjad |
| price group, price groups | Price group, Price groups | Hinnagrupp, Hinnagrupid |
| assignment | Assign to: Customer, Price group, All customers, Vendor | Kehtib: Klient, Hinnagrupp, Kõik kliendid, Hankija |
| `minimumQuantity` | Minimum quantity | Miinimumkogus |
| `discountPercent` | Discount % | Allahindlus % |
| `discountAmount` | Discount amount | Allahindluse summa |
| customer `discountPercent` | Standard discount % | Püsiallahindlus % |
| `invoiceDiscountPercent`, `invoiceDiscountAmount` | Invoice discount %, Invoice discount | Arve allahindlus %, Arve allahindlus |
| document subtotal | Subtotal | Vahesumma |
| actions | Set prices; Set pricing; Remove | Määra hinnad; Määra hinnatingimused; Eemalda |
| customer related list | Pricing | Hinnatingimused |
| unbound notice | These prices are not used yet: the company's {rule} rule is not bound to Price lists. | Neid hindu veel ei kasutata: ettevõtte reegel {rule} pole hinnakirjadega seotud. |
| `projects.time-price` | Time price | Tunnihind |
| … description | The unit price of an hour of a resource on a project. Built-in: the project's price for the resource, else the resource's price on the day. | Ressursi ühe tunni hind projektil. Sisseehitatud reegel: projekti hind ressursile, muul juhul ressursi selle päeva hind. |
| `pricing.price-list` | Price lists | Hinnakirjad |
| … on `sales.price` | The customer's price lists: its own, then its price group's, then those for all customers; the lowest price at the first level that has one, with the price's discount or the customer's standard discount. Otherwise the built-in rule. | Kliendi hinnakirjad: kliendi enda, siis tema hinnagrupi, siis kõigi klientide omad; esimese hinda andva taseme madalaim hind koos hinna allahindluse või kliendi püsiallahindlusega. Muul juhul sisseehitatud reegel. |
| … on `purchase.price` | The vendor's price lists: the lowest price after the price's discount. Otherwise the built-in rule. | Hankija hinnakirjad: madalaim hind pärast hinna allahindlust. Muul juhul sisseehitatud reegel. |
| … on `projects.time-price` | The project's own price first; otherwise the customer's price lists in the base currency; otherwise the built-in rule. | Esmalt projekti enda hind; muul juhul kliendi hinnakirjad põhivaluutas; muul juhul sisseehitatud reegel. |
| `*.discount-invalid` | The discount must be from 0 to 100 percent with at most 2 decimals; got {value}. | Allahindlus peab olema 0–100 protsenti ja kuni 2 komakohaga; sisestati {value}. |
| `invoice.invoice-discount-invalid` | The invoice discount must be from 0 to 100 percent with at most 2 decimals; got {value}. | Arve allahindlus peab olema 0–100 protsenti ja kuni 2 komakohaga; sisestati {value}. |
| `price-list.prices-overlap` | Two prices from quantity {minimumQuantity} overlap in their dates. | Kaks hinda alates kogusest {minimumQuantity} kattuvad kuupäevade poolest. |
| `price-list.assignment-invalid` | Name exactly whom the price list is for: a customer, a price group, all customers or a vendor. | Märgi täpselt, kellele hinnakiri kehtib: klient, hinnagrupp, kõik kliendid või hankija. |
| `price-list.resource-not-allowed` | A vendor's price list has item prices only. | Hankija hinnakirjas on ainult kaupade hinnad. |
| `price-list.resource-price-invalid` | A resource price has no minimum quantity and no discount. | Ressursi hinnal pole miinimumkogust ega allahindlust. |
| `price-list.restore-not-allowed` | The system keeps this record; it is not set back. | Seda kirjet peab süsteem ja seda ei taastata. |

The other codes follow the wording of their existing namesakes (`project.code-invalid`, `customer.version-conflict`,
and so on).

## Givens

- **G-PL.** The price-rules givens G-PRICE (Demo OÜ, base EUR with 2 decimals, items W `WIDGET` and K `KNOB`, locations
  MAIN and SHOP, vendors V1 (EUR) and V2, customers C1 and C2, USD rates 0.900000 from 10 Nov and 0.920000 from 20 Nov,
  W/MAIN 15 at 190.50, K/MAIN 4 at 30.00), the orders posting givens (receivables 1200, sales 3000, output VAT 2410 at
  24 %), and:
  - item **B** `BOLT` (no stock, on no list); customers **C3** and **C4**;
  - price groups `RETAIL` "Retail" and `DEALER` "Dealers";
  - customer pricing: C1 group DEALER; C2 group RETAIL, standard discount 5.00; C4 group DEALER, standard discount
    3.00; C3 none;
  - price lists, created 1 Nov, EUR unless stated, prices as (minimum quantity, dates, unit price, discount):

    | List | Assigned to | Prices |
    | --- | --- | --- |
    | `GENERAL` | all customers | W (0, to 30 Nov, 20.00), W (0, from 1 Dec, 21.00), W (10, —, 19.00), W (100, —, 17.50); K (0, —, 8.40) |
    | `DEALER` | group DEALER | W (0, —, 18.00); K (0, —, 8.00, discount 0) |
    | `C1-SPECIAL` | customer C1 | W (0, 15–30 Nov, 16.80); K (0, —, 9.00) |
    | `PROMO` | all customers, list dates 10–20 Nov | W (0, —, 21.00, discount 10.00) |
    | `GENERAL-USD` | all customers, USD | W (0, —, 23.00) |
    | `V1-LIST` | vendor V1 | W (0, —, 12.00, discount 5.00), W (50, —, 11.50, discount 5.00) |

  - resources R1 (unit cost 30.00, price 80.00) and R2 (25.50, 65.00) as in the slice-3/services givens; project **P1** for C1,
    time and materials, resource price R2 60.00; resource prices GENERAL R1 (75.00) and C1-SPECIAL R1 (from 15 Nov,
    72.00);
  - no binding record, unless a scenario binds: **bound sales** is P's `rule-binding.set` `sales.price`
    `pricing.price-list`; **bound purchase** and **bound time** likewise for `purchase.price` and `projects.time-price`.
- **G-PL-EMPTY.** G-PRICE with Pricing and no pricing records.
- **G-CO.** As rule-bindings: person P with `setup.admin`; companies A (Demo OÜ, G-PL) and B (G-PRICE only).
- **G-TOY-TIME.** A test provider `toy.time-negative` on `projects.time-price` answers −1.

## Scenarios

### PL-1. Price groups and customer pricing

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL1 | G-PL-EMPTY | `price-group.create` RETAIL "Retail" | Record `price-group/{A}:RETAIL` version 1 (RETAIL, Retail). The simulation returns it and writes nothing |
| PL2 | PL1 | `price-group.create` with code `retail`, `""` and 21 characters; name blank; RETAIL again | `price-group.code-invalid` (`code`) three times; `price-group.name-required` (`name`); `price-group.exists` (`code`, suggestion `price-group.update`) |
| PL3 | PL1 | `price-group.update` RETAIL "Retail customers"; then with `expectedVersion` 1; then code NOPE; then the same name again | Version 2; `price-group.version-conflict` (`expectedVersion`); `price-group.not-found` (`code`, suggestion `price-group.create`); the last saves nothing |
| PL4 | PL1 | `customer-pricing.set` C2, group RETAIL, discount 5.00 | `customer-pricing/{A}:{C2}` version 1 (C2, RETAIL, 5.00). The customer record's *Pricing* list shows "Retail, 5.00 %" |
| PL5 | PL4 | `customer-pricing.set` for an unknown customer; group NOPE; discounts 100.01, −1 and 5.555; `expectedVersion` 0 | `customer.not-found` (`customerId`, suggestion `customer.create`); `price-group.not-found` (`priceGroup`); `customer-pricing.discount-invalid` (`discountPercent`) three times; `customer-pricing.version-conflict` |
| PL6 | PL4 | `customer-pricing.set` C2 with no group and no discount; then the same again | Version 2 (C2, null, null); the second saves nothing |
| PL7 | PL6 | `record.versions` of `customer-pricing/{A}:{C2}`; `record.restore-version` version 1 | Versions 1 and 2 with actor and time; version 3 equals version 1's state |
| PL8 | PL1 | Agent G, provenance naming an e-mail, sends `customer-pricing.set` C2 group RETAIL | The policy outcome is at most approval-required (consequence class *Price*); `price-group.create` by G is not classed |
| PL9 | Shipped catalog | `GET /system/modules`; the scope catalog | Module `pricing` with its About text; scope `pricing.setup` covers `price-group.*`, `price-list.*`, `customer-pricing.*`; the contracts generator emits the commands' schemas |

### PL-2. Price lists

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL20 | G-PL-EMPTY, groups as G-PL | `price-list.create` GENERAL "General" `AllCustomers`, no currency | `price-list/{A}:GENERAL` version 1 (AllCustomers, EUR, no dates, not blocked) and `price-list-index/{A}:all-customers` version 1 [GENERAL] |
| PL21 | PL20 | Create PROMO (`AllCustomers`, 10–20 Nov) and GENERAL-USD (`AllCustomers`, USD) | The index is [GENERAL, GENERAL-USD, PROMO] (ordinal), version 3 |
| PL22 | PL20 | Create DEALER (`PriceGroup` DEALER), C1-SPECIAL (`Customer` C1), V1-LIST (`Vendor` V1) | Index records `price-group:DEALER` [DEALER], `customer:{C1}` [C1-SPECIAL], `vendor:{V1}` [V1-LIST] |
| PL23 | PL20 | `Customer` without `customerId`; `Customer` with `customerId` and `priceGroup`; `AllCustomers` with `vendorId`; `Vendor` without `vendorId`; unknown customer, group and vendor | `price-list.assignment-invalid` on `customerId`, `priceGroup`, `vendorId`, `vendorId`; `customer.not-found`, `price-group.not-found`, `vendor.not-found` (`vendorId`, suggestion `vendor.create`) |
| PL24 | PL20 | Code `general`; GENERAL again; name blank; currency SEK (not set up); end 1 Nov before start 2 Nov | `price-list.code-invalid`; `price-list.exists` (suggestion `price-list.update`); `price-list.name-required`; `currency.not-found` (`currency`, suggestion `currency.create`); `price-list.dates-invalid` (`endDate`) |
| PL25 | PL21 | `price-list.update` PROMO end 22 Nov; then `blocked` true; then name blank; `expectedVersion` 1; code NOPE; PROMO with nothing changed | Versions 2 and 3; `price-list.name-required`; `price-list.version-conflict`; `price-list.not-found` (`code`, suggestion `price-list.create`); the last saves nothing. The index is unchanged throughout |
| PL26 | PL25 | `record.restore-version` PROMO version 1; then `price-list-index/{A}:all-customers` version 1 | PROMO version 4 equals version 1 (end 20 Nov, not blocked); `price-list.restore-not-allowed` (`record`) |
| PL27 | G-PL | `pricing.party-price-lists` for C1; for C3; for V1 | C1: C1-SPECIAL (Customer), DEALER (PriceGroup), GENERAL, GENERAL-USD, PROMO (AllCustomers). C3: the three all-customer lists. V1: V1-LIST |
| PL28 | G-PL | `pricing.price-lists` with `assignTo` AllCustomers; with `blocked` true | GENERAL, GENERAL-USD, PROMO; none |
| PL29 | G-PL | Read record `price-list` GENERAL; P binds `sales.price` to `pricing.price-list`; read again; read V1-LIST | `ruleBound` false and the notice naming *Sales price*; then true; V1-LIST false (follows `purchase.price`) |

### PL-3. Prices

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL40 | PL20 | `price-list.set-prices` GENERAL with G-PL's W and K lines | `price-list-prices/{A}:GENERAL:item:WIDGET` version 1: (0, to 30 Nov, 20.00), (0, from 1 Dec, 21.00), (10, —, 19.00), (100, —, 17.50) in that order; `…:item:KNOB` version 1 |
| PL41 | PL40 | `price-list.set-prices` GENERAL with only W (0, 20.50) | W version 2 holds that one price; K unchanged |
| PL42 | PL40 | `price-list.set-prices` GENERAL, no lines, remove [K] | K version 2 with no prices |
| PL43 | PL40 | Lines with neither or both of item and resource; item `NOPE`; prices −0.01 and 1.0000001; minimum quantities −1 and 0.0000001; discount 100.01; end before start; 501 lines; no lines and no remove; W in lines and in remove; list `NOPE` | `price-list.target-invalid` (`lines[0]`) twice; `item.not-found` (`lines[0].itemNo`, suggestion `item.create`); `price-list.unit-price-invalid` twice; `price-list.minimum-quantity-invalid` twice; `price-list.discount-invalid`; `price-list.price-dates-invalid` (`lines[0].endDate`); `price-list.too-many-lines` (`lines`); `price-list.lines-required` (`lines`); `price-list.target-twice` (`remove[0]`, arg `item` WIDGET); `price-list.not-found` (`listCode`) |
| PL44 | PL20 | W (0, from 1 Nov, 20.00) with W (0, 15 Nov–31 Dec, 19.00); then W (0, to 14 Nov) with W (0, from 15 Nov); then W (0) with W (10), no dates | First: `price-list.prices-overlap` (`lines[1]`, args `item` WIDGET, `minimumQuantity` 0). The other two are saved |
| PL45 | G-PL | GENERAL R1 75.00; V1-LIST R1 75.00; GENERAL R1 with minimum quantity 1; with discount 5; an unknown resource | Saved as `…:GENERAL:resource:{R1}`; `price-list.resource-not-allowed` (`lines[0].resourceId`); `price-list.resource-price-invalid` (`lines[0]`) twice; `resource.not-found` (suggestion `resource.create`) |
| PL46 | PL40, PROMO blocked | `price-list.set-prices` PROMO W (0, 21.00, 10.00) | Saved: a blocked list keeps its prices |
| PL47 | PL41 | `record.restore-version` of W's prices version 1 | Version 3 equals version 1 |
| PL48 | G-PL | `pricing.prices` with `itemNo` WIDGET | Ten rows (GENERAL 4, DEALER, C1-SPECIAL, PROMO, GENERAL-USD, V1-LIST 2), each with its list and currency |
| PL49 | PL40 | The same command again | Saves nothing; no version |
| PL50 | PL40 | Agent G, provenance naming a file (a vendor's price list PDF), sends `price-list.set-prices` V1-LIST | At most approval-required (consequence class *Price*) |

### PL-4. Line discounts on invoices, credit memos and quotes

Customer C3, posting date 25 Nov, EUR, product group as the orders givens (VAT 24 %), unless stated.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL60 | G-PL | `sales.post-invoice`: "Widget" 7 × 19.99, discount 7.50 | Line: G 139.93, `discountAmount` 10.49 (139.93 × 7.5 % = 10.49475), `amount` 129.44, VAT 31.07. Invoice net 129.44, tax 31.07, total 160.51. Journal: 1200 Dr 160.51; 3000 Cr 129.44; 2410 Cr 31.07 |
| PL61 | G-PL | "Widget" 8 × 20.00 discount 12.50; "Knob" 3 × 8.40 | Line 1: 160.00 − 20.00 = 140.00, VAT 33.60. Line 2: 25.20, VAT 6.05, discount null. Net 165.20, tax 39.65, total 204.85 |
| PL62 | G-PL | "Knob" 1 × 0.10, discount 5.00 | Discount 0.01 (0.005 rounds away from zero), amount 0.09, VAT 0.02, total 0.11 |
| PL63 | G-PL | Two lines, one with discount 100; then both with 100 | The first posts with that line's amount 0.00 and VAT 0.00; the second is refused `invoice.nothing-to-post` |
| PL64 | G-PL | A line with discount 0; the same line without a discount | Equal posted lines: `discountPercent` and `discountAmount` null, amounts as today |
| PL65 | G-PL | Discounts 100.01, −0.01 and 12.345 on an invoice, a standalone credit memo and a quote | `invoice.discount-invalid`, `credit-memo.discount-invalid`, `quote.discount-invalid`, each on `lines[0].discountPercent`, with arg `value` |
| PL66 | G-PL | `sales.post-standalone-credit-memo`: "Widget" 2 × 20.00, discount 12.50 | Amount 35.00, discount 5.00, VAT 8.40, total 43.40 |
| PL67 | G-PL | `sales.create-quote` with PL61's lines; issue and accept it; `sales.post-invoice` with no lines and its `quoteId` (crm R37) | Quoted lines as PL61 (`discountAmount` 20.00, amount 140.00, tax 33.60). The invoice's lines, filled from the quote, carry discount 12.50 on line 1 and post PL61's amounts |
| PL68 | PL61 posted | `sales.post-credit-memo` of line 1, quantity 2; then the remaining 6 | First: amount 35.00, discount 5.00, VAT 8.40, `discountPercent` 12.50; total 43.40. Second: 105.00, 15.00, 25.20 |
| PL69 | G-PL | Every scenario of the sales, CRM, project billing and contract billing suites | Unchanged: no line carries a discount, every new member is null, events are equal as records |

### PL-5. Line discounts on sales orders

Unbound unless stated; C3, MAIN, order date 25 Nov.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL80 | G-PL | `sales.create-order` W 8 × 20.00, discount 12.50 | Line `amount` 140.00, `discountAmount` 20.00; `NetTotal` 140.00 |
| PL81 | G-PL | Discounts 100.01, −1, 12.345 | `sales.order-discount-invalid` (`lines[0].discountPercent`) |
| PL82 | PL80, a policy rule on `derived.netTotal` > 150.00 | The same order | The facts give `netTotal` 140.00 and `netTotalBase` 140.00; the rule does not hold |
| PL83 | PL80 | `sales.post-shipment` 3; then the *Invoice* prefill and post | Shipment line: unit price 20.000000, discount 12.50. Prefill: the line 3 × 20.000000, discount 12.50. Invoice: 60.00 − 7.50 = 52.50, VAT 12.60, total 65.10 |
| PL84 | SO-1 = OR100 (C1, W 8 × 20.00) | `sales.change-order` line 1: quantity 9, no price, discount 10; then quantity 10, no price, no discount; then quantity 10, no price, discount 0 | First: 20.000000 kept (case a), 180.00 − 18.00 = 162.00. Second: the stored discount kept, 200.00 − 20.00 = 180.00. Third: no discount, 200.00 |
| PL85 | PL83 | `sales.shipped-not-invoiced`; the order record; its version lines | The row shows discount 12.50; the order and version lines show 12.50 and 20.00 |
| PL86 | G-PL | Every scenario of the orders suite and of price-rules | Unchanged |

### PL-6. Discounts on printed documents

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL100 | PL61 posted | Render the invoice (en) | Columns No, Description, Quantity, Unit price, Discount %, Tax rate, Amount. Line 1: 8, 20.00, 12.5 % (formatted as the tax rate), 24 %, 140.00. Line 2: 3, 8.40, empty, 24 %, 25.20. Totals as today: taxable 165.20, VAT 39.65, total 204.85 |
| PL101 | Any invoice or credit memo without discounts | Render | Identical to today for every existing fixture; `SalesDocumentLineColumnTests` (#503) pass unchanged |
| PL102 | PL68's first credit memo | Render | Discount column 12.5 %, line amount 35.00 |
| PL103 | PL100 | Render in Estonian | *Allahindlus %* |

### PL-7. Line discounts in e-invoices

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL110 | PL61 posted | Build the e-invoice | Line 1: `NetPrice` 20.00, `NetAmount` 140.00, allowance (20.00, base 160.00, 12.50, `95`, "Discount"). Line 2: no allowances. Totals: line net 165.20, allowances 0, without VAT 165.20, VAT 39.65, payable 204.85. `EInvoiceRules`: no problem |
| PL111 | PL110 | Write PEPPOL BIS | Line 1 has `cac:AllowanceCharge` with `ChargeIndicator` false, reason code 95, reason "Discount", `MultiplierFactorNumeric` 12.5, `Amount` 20.00, `BaseAmount` 160.00; `LineExtensionAmount` 140.00; `PriceAmount` 20.00. The schema and rule checks of the EU tests pass |
| PL112 | PL110 | Write e-arve | Item 1: `ItemPrice` 20.00, `ItemSum` 160.00, `Addition addCode="DSC"` (reason, rate 12.50, sum 20.00), `SumBeforeVAT` 140.00, `VATSum` 33.60, `ItemTotal` 173.60. The schema checks of the EE tests pass. Reading the file back gives line nets 140.00 and 25.20, the same totals and no problem |
| PL113 | An invoice without discounts | Build and write both formats | Byte for byte today's files |
| PL114 | PL68's first credit memo | Build and write | Line allowance 5.00, base 40.00, 12.50; line net 35.00; signs as the writers sign that credit memo's amounts |
| PL115 | A canonical line with an allowance without an amount, or with neither reason nor code | `EInvoiceRules` | BR-41, BR-42 |

### PL-8. `sales.price` answers a discount

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL120 | Shipped catalog | Run the contracts generator | `sales.price-result` has `unitPrice` and `discountPercent` |
| PL121 | price-rules G-TOY-PRICE plus `toy.discounted` (answers 20.00 with 10.00), `toy.discount-only` (no price, 10.00), `toy.discount-101` (20.00 with 101) | Bind each; `sales.create-order` W 8 without a price | `toy.discounted`: 20.000000, discount 10.00, 160.00 − 16.00 = 144.00, `priceRule` toy.discounted. `toy.discount-only`: `kernel.rule-result-invalid` (problem "A discount needs a unit price."). `toy.discount-101`: problem "The discount must be from 0 to 100 percent." |
| PL122 | `toy.discounted` bound | W 8 without a price, discount 2.00; then W 8 × 19.00 without a discount | First: 20.000000 with 2.00 (the given discount wins), 156.80. Second: not asked, no discount, 152.00 |
| PL123 | price-rules PR18 and PR19 | PR18's change (line 1 quantity 9, no price; a new line W 2); then PR19 | Line 1 is asked again (no price, its marker is set and its quantity changed): 9 × 21.000000, `priceRule` toy.list-price. Line 2 21.000000. The provider ran twice. PR19 sends the stored price, now 21.00, in place of 20.00, and keeps the marker (case a); its second step is unchanged. **This replaces PR18's expected result and PR19's first input** |
| PL124 | SO-n from PR10 (line 1 W 8 × 20.000000, `priceRule` toy.list-price), list now 21.00 | Change line 1, quantity 8, no price, discount 5 | Case (a): 20.000000 kept with its marker, discount 5.00, 152.00. Not asked |
| PL125 | `toy.discounted` bound; SO with line 1 W 8 rule-priced | Open the change form | Line 1's unit price and discount are empty with placeholders 20.00 and 10.00 and the marker; saving without typing sends neither |
| PL126 | No binding | price-rules PR3–PR9 and PR100's property | Unchanged |

### PL-9. Price lists price sales lines

G-PL, bound sales, EUR, MAIN, lines without a price. Read sets list only the pricing streams.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL130 | — | C3, 25 Nov, W 8 | GENERAL: 20.000000, no discount, 160.00, `priceRule` pricing.price-list. Read set: `customer-pricing/{A}:{C3}@0`, `price-list-index/{A}:customer:{C3}@0`, `price-list-index/{A}:all-customers`, the headers GENERAL, GENERAL-USD, PROMO, and `price-list-prices/{A}:GENERAL:item:WIDGET` only |
| PL131 | — | C3, 12 Nov, W 8 | PROMO (net 18.90 beats GENERAL's 20.00): 21.000000 with 10.00; 168.00 − 16.80 = 151.20 |
| PL132 | — | C3, 12 Nov, W 10; W 100 | W 10: PROMO 18.90 beats GENERAL's 19.00 break: 210.00 − 21.00 = 189.00. W 100: GENERAL's 17.50 beats 18.90: 1,750.00 |
| PL133 | — | C3, 25 Nov: W 9, 9.5, 10, 99, 100 | 20.00 (180.00), 20.00 (190.00), 19.00 (190.00), 19.00 (1,881.00), 17.50 (1,750.00) |
| PL134 | — | C3, 1 Dec: W 8; W 10 | 21.00 (168.00): the price dated from 1 Dec; 19.00 (190.00): the undated break |
| PL135 | — | C1, 12 Nov, W 8; C1, 16 Nov, W 8 | 12 Nov: C1-SPECIAL has no W price that day, so DEALER: 18.00, 144.00 (all-customer lists not read). 16 Nov: C1-SPECIAL 16.80, 134.40 (DEALER and all-customer lists not read) |
| PL136 | — | C1, 12 Nov, K 2 | C1-SPECIAL 9.00, 18.00: the customer's list wins over DEALER's 8.00 and GENERAL's 8.40 |
| PL137 | — | C4, 12 Nov: W 2; K 2 | W: DEALER 18.00 with C4's standard 3.00: 36.00 − 1.08 = 34.92. K: DEALER 8.00 with discount 0: no discount, 16.00 |
| PL138 | — | C2, 25 Nov: W 8; K 3. C2, 12 Nov: W 8 | 25 Nov: GENERAL with C2's 5.00: 160.00 − 8.00 = 152.00; 25.20 − 1.26 = 23.94. 12 Nov: PROMO with its own 10.00 (net 18.90 beats 19.00): 151.20 |
| PL139 | Plus list ALT (all customers, W (0, 25.00, 20.00)) | C3, 25 Nov, W 8 | Net 20.00 in ALT and GENERAL; ALT has the lower code: 25.000000 with 20.00, 200.00 − 40.00 = 160.00 |
| PL140 | PROMO blocked | C3, 12 Nov, W 8; unblock; again | GENERAL 160.00; then PROMO 151.20 |
| PL141 | — | C3, 12 Nov, USD, W 8 | GENERAL-USD 23.000000, 184.00 USD: the order currency's list goes first, though GENERAL (22.222222) and PROMO (net 21.00) convert lower |
| PL142 | — | C3, USD, K 3 on 12 Nov; on 21 Nov | 9.333333 (8.40 ÷ 0.900000), 28.00 USD; 9.130435 (8.40 ÷ 0.920000), 27.39 USD. The read sets hold the USD rate |
| PL143 | — | C2, 21 Nov, USD, K 3 | 9.130435 with 5.00: 27.39 − 1.37 = 26.02 USD |
| PL144 | — | C3, 5 Nov, USD, K 3 (no rate yet) | No USD price and no usable EUR list: refused `sales.order-unit-price-required` (`lines[0].unitPrice`, args `item` KNOB, `rule` pricing.price-list) |
| PL145 | — | C3, 25 Nov, B 5 | Refused `sales.order-unit-price-required` (args `item` BOLT, `rule` pricing.price-list) |
| PL146 | — | C2, 25 Nov, W 8 × 20.00 | Not asked; no discount (the standard discount comes only with a rule price): 160.00. No pricing stream in the read set |
| PL147 | — | C2, 25 Nov, W 8 without a price, discount 2.00 | 20.000000 from GENERAL, 2.00 given: 156.80 |
| PL148 | SO-x = PL138's C2 25 Nov W 8 (20.00, 5.00) | Change line 1 to quantity 10, no price; then quantity 10, no price, discount 0; then quantity 12 × 19.00 | 19.000000 with 5.00: 180.50. Then case (a): 19.000000, no discount, 190.00. Then the explicit stored price: case (a), no discount, 228.00 |
| PL149 | SO-y: C3 25 Nov W 8 × 20.00 typed | Change line 1 to quantity 100, no price | Case (a): 20.000000 kept (no marker), 2,000.00 |
| PL150 | PL130 decided, not committed | `price-list.set-prices` GENERAL W (0, to 30 Nov, 20.50) commits first | The order conflicts on `price-list-prices/{A}:GENERAL:item:WIDGET` and reruns: 20.500000, 164.00 |
| PL151 | G-PL, no binding | C3, 25 Nov, W 8 without a price | Refused `sales.order-unit-price-required` without `rule`; no pricing stream read |
| PL152 | G-CO, both bound | The same order in B | Refused `sales.order-unit-price-required` (`rule` pricing.price-list); no record of A is read |
| PL153 | PL130 | Simulate, then execute | The same decided command (`unitPrice` 20.000000, `priceRule` pricing.price-list), events and read set; the simulation writes nothing |

### PL-10. Price lists price purchase lines

G-PL, bound purchase, V1, MAIN, order date 12 Nov, lines without a price.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL160 | — | W 5 | 11.400000 (12.00 less 5.00 %), 57.00, `priceRule` pricing.price-list. Read set: `price-list-index/{A}:vendor:{V1}`, `price-list/{A}:V1-LIST`, `price-list-prices/{A}:V1-LIST:item:WIDGET` |
| PL161 | — | W 50 | 10.925000, 546.25 |
| PL162 | — | K 2 | V1-LIST has no K: the built-in 7.500000, 15.00, `priceRule` pricing.price-list |
| PL163 | — | V2, USD, W 5 | V2 has no list: 14.111111 (the built-in), 70.56 USD |
| PL164 | — | V1, USD, W 5 | V1-LIST converted: 13.333333, less 5.00 %: 12.666666; 63.33 USD |
| PL165 | — | W 5 × 12.00 | Not asked; 12.000000 |
| PL166 | Bound sales and purchase | PL130's sales order; a purchase order V1 MAIN K 2 | The sales order reads no `vendor:` index (160.00 from GENERAL). The purchase order reads V1's index only and takes the built-in 7.500000, never GENERAL's 8.40 |

### PL-11. The time price rule

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL170 | Shipped catalog | `GET /system/modules`; the contracts generator | `projects.time-price` (module projects, provider `built-in`); schemas `projects.time-price-request` and `-result` |
| PL171 | G-PL, no binding | `project-entry.record-time` P1, R1 8 h on 12 Nov; R2 8 h | R1: unit price 80.00, value 640.00, cost 240.00. R2: 60.00, 480.00, cost 204.00. `priceRule` null. Read sets gain `rule-binding/{A}:projects.time-price@0`; everything else as today |
| PL172 | G-TOY-TIME bound | R1 8 h | `kernel.rule-result-invalid` (slot `projects.time-price`, problem "The unit price must be 0 or more."); nothing written |
| PL173 | No binding | Every scenario of the services suite | Unchanged, except for the read set member of PL171 |

### PL-12. Price lists price hours

G-PL, bound time, project P1 (customer C1).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL180 | — | R1 8 h on 12 Nov; on 16 Nov | 12 Nov: C1-SPECIAL's R1 price starts 15 Nov, DEALER has none, GENERAL 75.00: value 600.00, cost 240.00, `priceRule` pricing.price-list. 16 Nov: C1-SPECIAL 72.00, 576.00 |
| PL181 | — | R2 8 h on 16 Nov | The project's 60.00: 480.00, `priceRule` pricing.price-list. No pricing record is read |
| PL182 | GENERAL-USD has R1 (0, 90.00) | R1 8 h on 12 Nov | GENERAL 75.00: a list in another currency never prices time |
| PL183 | Project P3 for C3, no resource prices | R1 8 h on 12 Nov | GENERAL 75.00, 600.00 |
| PL184 | PL180's 12 Nov entry approved | `project.invoice-time-and-expenses` P1 (as services J32) | The invoice line takes 75.00 and 600.00 from the entry, as today |

### PL-13. Invoice discount

C3, 25 Nov, EUR.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL190 | G-PL | PL61's lines with `invoiceDiscountPercent` 3.00 | B = 165.20; I = 4.96. Shares 4.20 and 0.76 (exact 4.2034 and 0.7566; the unit left goes to line 2's larger remainder). Line 1: `amount` 135.80, `discountAmount` 20.00, `invoiceDiscountAmount` 4.20, VAT 32.59. Line 2: 24.44, 0.76, VAT 5.87. Net 160.24, tax 38.46, total 198.70; event `invoiceDiscountPercent` 3.00, `invoiceDiscountAmount` 4.96. Journal: 1200 Dr 198.70; 3000 Cr 160.24; 2410 Cr 38.46 |
| PL191 | G-PL | Eight lines "Item n" 1 × 1.00, `invoiceDiscountPercent` 0.75 | I = 0.06; exact shares 0.0075 each. Lines 1–6 get 0.01, lines 7–8 none (equal remainders, line order). Net 7.94, tax 1.92, total 9.86. No share is negative |
| PL192 | G-PL | `invoiceDiscountPercent` 100.01, −1, 2.555 | `invoice.invoice-discount-invalid` (`invoiceDiscountPercent`) |
| PL193 | G-PL | `invoiceDiscountPercent` 100 | `invoice.nothing-to-post` |
| PL194 | PL190 posted | `sales.post-credit-memo` line 1 quantity 2; then the remaining 6 | First: amount 33.95, VAT 8.15, discount 5.00, invoice discount 1.05; total 42.10; event `invoiceDiscountAmount` 1.05. Second: 101.85, 24.44, 15.00, 3.15 |
| PL195 | G-PL | `invoiceDiscountPercent` 0 | As without it: every new member null |
| PL196 | PL83's shipment | *Invoice* prefill | No invoice discount is prefilled; one typed applies as PL190 |

### PL-14. Invoice discount on documents and e-invoices

| # | Given | When | Then |
| --- | --- | --- | --- |
| PL210 | PL190 posted | Render | Line amounts 140.00 and 25.20; rows *Subtotal* 165.20 and *Invoice discount 3 %* −4.96 before today's rows: taxable 160.24, VAT 38.46, total 198.70 |
| PL211 | PL190 posted | Build the e-invoice | Line 1: allowances (20.00, base 160.00, 12.50, "Discount") and (4.20, "Invoice discount"); `NetAmount` 135.80. Line 2: (0.76, "Invoice discount"); 24.44. Line net total 160.24; VAT breakdown S 24 %: 160.24 and 38.46; payable 198.70; no problem |
| PL212 | PL211 | Write PEPPOL BIS; write e-arve | PEPPOL: two `cac:AllowanceCharge` on line 1, one on line 2. e-arve: item 1 `ItemSum` 160.00, two `DSC` additions (20.00 with rate 12.50; 4.20), `SumBeforeVAT` 135.80, `VATSum` 32.59, `ItemTotal` 168.39; item 2 `ItemSum` 25.20, `DSC` 0.76, 24.44, 5.87, 30.31; `InvoiceSum` 160.24, `TotalSum` 160.24, `TotalVATSum` 38.46, `TotalToPay` 198.70. Read back: the same nets and totals, no problem |

## Invariants (property-tested)

Over random G-PL-like states (lists at every level, in base and foreign currencies, with random dates, breaks,
discounts and blocks; customers with and without groups and standard discounts; rates with gaps), random order,
invoice, credit memo, quote and time commands, random bindings, and currencies with 0, 2 and 3 decimals:

| # | Property |
| --- | --- |
| PL300 | **No binding, no change.** With no binding, every order, invoice, credit memo, quote and time entry whose lines carry no discount decides exactly as today: prices, amounts, events as records (new members null), refusals. Read sets differ only by `rule-binding/{company}:projects.time-price@0` on time entries |
| PL301 | **Line arithmetic.** Every sales line has `amount` + `invoiceDiscountAmount` = round(q × p) − `discountAmount`, `discountAmount` = round(round(q × p) × r ÷ 100), 0 ≤ `discountAmount` ≤ round(q × p); null discount members exactly when r is null or 0 |
| PL302 | **Explicit wins.** A line with a `unitPrice` never asks a provider (PR101); a line with a `discountPercent` commits with it whatever the rule answers |
| PL303 | **Resolution.** `pricing.price-list`'s sales answer equals a brute-force model of decision 5 (levels, usability, breaks, dates, currency order, lowest net, code ties, conversion); its purchase and time answers equal the models of decisions 9 and 10 |
| PL304 | **Only reached levels are read.** No record of a level after the answering one is in the read set; every record the provider read is |
| PL305 | **Allocation.** Σ shares = I = round(B × r ÷ 100); 0 ≤ share ≤ line net; each share is within one currency unit of its exact share |
| PL306 | **Invoice totals.** Net = Σ `amount` = B − I; tax = Σ line tax on `amount`; the journal balances; accounting-currency postings equal Σ of the lines' converted shares as today |
| PL307 | **Credit memos.** Any sequence of partial credits of an invoice ends with credited `amount`, `taxAmount`, `discountAmount` and `invoiceDiscountAmount` equal to the invoice's, to the unit |
| PL308 | **Order totals.** `NetTotal` = Σ line amounts = the facts' `netTotal` (POT-P1 with discounts) |
| PL309 | **Simulate is execute; replay is stable.** For every Pricing command and every priced order or time entry. Replaying a decided order command keeps prices and discounts (only `priceRule` may clear, PR104) |
| PL310 | **Companies are independent.** No record of company A changes a price, discount or refusal in company B |
| PL311 | **Versions.** Every change of a Pricing record adds exactly one version; restoring version v gives v's state; a list's assignment and currency are the same in all its versions; index records are never restored and only grow |
| PL312 | **E-invoices agree with the posting.** For every posted invoice and credit memo: BR-CO-10, BR-CO-13, BR-x-08 and BR-41/42 hold; Σ `NetAmount` = Net; VAT breakdown = the posted tax lines; files without discounts are today's |
| PL313 | **Purchase.** A line priced by `pricing.price-list` has round6(p′ × (100 − d) ÷ 100) of a usable price of the vendor, or the built-in answer |
| PL314 | **Time.** With a project price for the resource, the time price is that price whatever the lists |

## Increments

Each is one PR of one to three hours, with its scenarios, its part of the invariants, the generated contracts and its
`docs/system` pages.

| # | Increment | Projects | Scenarios | Depends on | Hours |
| --- | --- | --- | --- | --- | --- |
| PL-1 | Pricing module, price groups, customer pricing (records, commands, errors, restore, customer extension, views, scope `pricing.setup`, skill stub) | Pricing (new), Host, Architecture.Tests | PL1–PL9, PL311 | — | 2–3 |
| PL-2 | Price list headers and index records, restore guard, list reads and views, the unbound notice | Pricing | PL20–PL29 | PL-1 | 2–3 |
| PL-3 | Prices: `price-list.set-prices`, overlaps, resources, prices reads, item and resource related lists | Pricing | PL40–PL50 | PL-2 | 2–3 |
| PL-4 | Line discount on invoices, standalone credit memos and quotes; `SalesLineAmounts`; credit memo shares; the quote's invoice | Sales, Crm | PL60–PL69, PL301, PL307 | — | 2–3 |
| PL-5 | Line discount on sales orders: the discount follows the price and the decided command carries it (decision 8), facts, shipment lines, the *Invoice* prefill | Orders | PL80–PL86, PL308 | PL-4 | 2–3 |
| PL-6 | Discount column on documents | Documents | PL100–PL103 | PL-4 | 1–2 |
| PL-7 | Line allowances in e-invoices: canonical model, builder, BR-41/42, PEPPOL and e-arve writers | EInvoicing, Localization.EU, Localization.EE | PL110–PL115 | PL-6 | 2–3 |
| PL-8 | `sales.price` answers a discount; case (a) amended; the change form and the discount placeholder | Orders, web | PL120–PL126 | PL-5 | 2–3 |
| PL-9 | `pricing.price-list` on `sales.price` | Pricing | PL130–PL153, PL303, PL304 | PL-3, PL-8 | 2–3 |
| PL-10 | `pricing.price-list` on `purchase.price` | Pricing | PL160–PL166, PL313 | PL-3 | 1–2 |
| PL-11 | `projects.time-price` slot and the time entry marker | Projects | PL170–PL173 | — | 1–2 |
| PL-12 | `pricing.price-list` on `projects.time-price` | Pricing | PL180–PL184, PL314 | PL-3, PL-11 | 1–2 |
| PL-13 | Invoice discount: command member, allocation, tax, posting, credit memo shares (Q1) | Sales | PL190–PL196, PL305, PL306 | PL-4 | 2–3 |
| PL-14 | Invoice discount on documents and e-invoices (Q1) | Documents, EInvoicing, Localization.EU, Localization.EE | PL210–PL212, PL312 | PL-7, PL-13 | 2–3 |

PL-1, PL-4 and PL-11 can start in parallel. PL300, PL302, PL309 and PL310 grow with each increment that touches them.

**Approved tests that change** (process.md, *Approved tests*; the implementing PR needs `villem-approved`):
- PL-1: `tests/NewDay.Architecture.Tests/CountryNeutralityTests.cs` (`CoreAssemblies` gains Pricing) and, if Pricing
  opens a read context, `CompanyArchiveArchitectureTests.cs` (`pricing.read`, reads only).
- PL-8: price-rules PR18 and PR19 (PL123).
- PL-11: the System page catalog lists (price-rules PR1, rule-bindings §6) gain `projects.time-price`, and PL-9, PL-10
  and PL-12 add `pricing.price-list` to three slots. Time entry tests that compare read sets exactly gain the binding
  stream.

## Changes to other specs

- **price-rules.md.** Decision 4, case (a) for sales gains "and, for a line that gives no price and whose stored line
  has a `priceRule`, its quantity is unchanged" (decision 8). `SalesPriceAnswer` gains `DiscountPercent`; *Checks* gain three problems. PR18's expected
  result and PR19's first input become PL123's. *Known limits* "No units of measure, discounts or price notes" becomes "No units of measure
  or price notes"; *Not in this spec*'s price-list module and line discounts point here.
- **orders.md.** Sales order lines (O2) gain `discountPercent` and `discountAmount`; `amount` is net of the discount;
  shipment lines and the *Invoice* prefill carry the discount; *Errors* gain `sales.order-discount-invalid`. "Also not
  included: … discounts on order lines" and decision 13's price-list note point here.
- **policy-order-totals.md.** `netTotal` is the sum of the line amounts after line discounts (`SalesLineAmounts`).
- **slice-3/services.md.** Decision 6 ("Prices fixed at recording") stands; the price comes from `projects.time-price`.
  "Not in this slice: price lists" points here.
- **slice-2/crm.md.** Quote lines gain `discountPercent`; the invoice of an accepted quote carries it;
  `quote.discount-invalid`.
- **slice-2/documents.md** and **slice-3/e-invoicing.md.** The discount column and totals rows; line allowances.
- **sales-invoice-drafts.md.** Drafts store `SalesLine`, so their lines carry `discountPercent`; a draft also keeps
  `invoiceDiscountPercent` (with PL-13).
- **rule-bindings.md §6.** The catalog gains `projects.time-price` and lists `pricing.price-list` on three slots.
- **docs/system.** New `components/Modules.Pricing.md`; updates to `Modules.Orders.md`, `Modules.Sales.md`,
  `Modules.Crm.md`, `Modules.Projects.md`, `Modules.Documents.md`, `Modules.EInvoicing.md`, `Localization.EU.md`,
  `Localization.EE.md`, `Host.md` (scope), `Web.md`, and the generated reference.

## Known limits

- **Lists need a binding.** A company that creates lists but binds nothing gets no prices from them; the list page says
  so (PL29).
- **A typed price gets no standard discount** (PL146): the rule is not asked for a line with a price (PR101).
- **On a quantity change a rule-priced line takes the rule's discount again,** unless the change gives one; a discount
  typed on such a line is lost when its quantity changes and the person does not type it again.
- **Quantity breaks look at one line's quantity,** not the order's total of the item. A purchase line keeps its price on
  a change (price-rules purchase case a), so purchase breaks apply when a line is entered.
- **Validity is by order date** (time entries: the day worked), not the requested or shipment date.
- **The most specific level wins** even when a less specific list is cheaper (decision 5).
- **Currency.** A list in a third currency never applies; a base-currency list needs a rate on the order date.
- **The marker names the provider, not the list.** The read set of the audit record names the list and its version.
- **E-invoices show the invoice discount per line** (decision 14), not as one document allowance.
- **Partial credit lines** can differ by a cent between quantity × price − allowances and the line net, as today without
  discounts.

## Not in this spec

- Units of measure, item variants, prices including VAT (retail lists for consumers).
- Prices by resource role (rate cards); contract line prices and indexation; project fixed prices.
- Cumulative or mixed-item quantity breaks, volume rebates, campaigns as their own records (a dated list does it).
- Discounts on purchase lines and purchase invoices (decision 9); payment (cash) discounts (settlements).
- A rule for the invoice discount (`sales.invoice-discount`, for example a customer's discount over an amount);
  invoice discounts on orders, quotes, standalone credit memos and project or contract invoices.
- Separate discount accounts (decision 12).
- Repricing existing lines when a list changes; bulk changes ("all prices +5 %") and copying a list as commands (an
  agent reads and sends `price-list.set-prices`); file import.
- A read that previews a price without a command (price-rules decision 10).
- The customer's own currency (#60) and price lists in the demo company.

## Not verified

- **e-arve 1.2:** the names, order and required members of `Addition` (`AddContent`, `AddRate`, `AddSum`), the sign of
  `AddSum` on credit notes, and the language of `AddContent`. Check against the schema in
  `tests/NewDay.Localization.EE.Tests` and the operator's validator before PL-7.
- **PEPPOL BIS 3:** the position of `cac:AllowanceCharge` in `cac:InvoiceLine` and `cac:CreditNoteLine`, the rule that
  the amount equals base × percent ÷ 100 when both are given, and the rounding tolerance of the line net rule (R120).
- **EN 16931:** BR-41 and BR-42 as the line allowance rules; reason code 95 (UNCL 5189) as "Discount".
- **Law:** VAT Directive Art. 79(b) and Art. 226(8) as cited in decision 7 (KMS §37(7) is Verified in design doc part 2).
