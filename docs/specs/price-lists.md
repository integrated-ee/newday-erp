# Price lists and line discounts (#62)

**Goal.** Sales and purchase prices for items and resources, kept as data and applied by the price rules that exist
since #549, and a discount percent on sales lines. A company can:
- keep price lists for one customer, a price group, all customers or one vendor, in any currency, with start and end
  dates, quantity breaks and a discount per price;
- give a customer a price group and a standard discount;
- give any sales line a discount percent (orders, invoices, standalone credit memos, quotes), printed on documents and
  sent in e-invoices;
- price project hours from the customer's price lists.

The invoice (document) discount is not part of #62; it is #844.

**Status.** Draft by the orchestrator's spec agent, 22 Dec 2026, for Villem's approval. Revised the same day after the
`code-reviewer` review of PR #830 (nothing blocking; ten major and nine minor findings, all taken in). Builds on
[price-rules](price-rules.md) (the `sales.price` and `purchase.price` slots and their defaulters), [rule-bindings](rule-bindings.md)
and ADR 0041 (replaceable decision rules, #549). Follows the shape of [planning](planning.md)'s sourcing record and of
the sales assistant's data on the customer record ([sales-assistant](sales-assistant.md)).

**Issue.** #62 ("Price lists and discounts", milestone R1 Service business). It depends on #60 (customers and vendors),
whose remaining parts (customer currency, credit limit) are not needed here. Touches a new module
`NewDay.Modules.Pricing` and Orders, Sales, Crm, Projects, Documents, EInvoicing, Localization.EU, Localization.EE and
the web. Amends the specs listed in *Changes to other specs*.

**Design doc.** Part 1, *Releases and build order*, step 3 names price lists among the master data, and part 4,
*Data migration*, step 4 migrates them. Part 1, *Extension model*, makes the unit price a provider slot; ADR 0041 made
it a chained slot with a built-in rule, ordinary refinements and one bound provider. A price list is a named provider
of that slot, which is what price-rules decision 1 planned ("a price-list module depends on Orders and registers a
named provider; it needs nothing else"). The design doc's example, "base €10.00, volume discount −€1.00, result €9.00",
is what a priced line shows: unit price, discount and amount, with the rule's name on the line and the price list
record in the audit's read set. Part 1, *Defaults*, says defaults apply again "when a declared source field changes"
and that "a value the user entered always beats a default"; decision 8 follows both. Part 2 (KMS §37(7), Verified)
requires the invoice to show the price excluding VAT and the discount; the document layout does (PLS-6). Nothing here
changes a design-doc decision. Every rule stays deterministic (design rule 2), simulates on the commit path (design
rule 3), and every record keeps its versions (design rule 4).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, records,
rows or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns exactly what
execute writes and writes nothing. Journals are written debit positive.

## For Villem

**What you get**
- Price lists for a customer, a price group, all customers or a vendor; in any currency; with start and end dates on
  the list and on each price; quantity breaks; an optional discount per price. A customer gets a price group and a
  standard discount.
- A discount % on every sales line: orders, invoices, standalone credit memos and quotes. Shipments and invoices carry
  the order line's discount. Documents print it, e-invoices send it.
- Hourly prices per customer for project resources.
- Every price change is a version and can be set back. A price change or set-back that an agent proposes from a
  document waits for approval (consequence class *Price*).

**What does not change**
- Price lists price nothing until a person binds a price rule to *Price lists* on the System page. Without a binding
  and without discounts, orders, invoices, quotes, credit memos, documents and e-invoices are exactly as today, byte for
  byte. Time entries get today's prices; they also read the binding of the new time-price rule.
- **Only order lines and project hours get list prices.** Invoices entered directly, quotes, standalone credit memos
  and contract invoices keep the prices that people type or that their own records give (a contract's lines), as
  today: their lines name no item to price. A project invoice bills hours at the price their time entry got, which a
  bound price list sets when the hours are recorded.
- Purchase lines get no visible discount: a vendor list's discount is taken into the unit price.
- Discounts reduce revenue. There is no separate discount account.

**What you should know**
- **The most specific level wins:** the customer's own lists, then its price group's, then those for all customers. A
  cheaper general list never overrides a customer's agreed price. Within one level the lowest price wins, so a dated
  campaign list beats the general list without editing it. A company that wants another rule binds another provider.
- A price a person types never gets the customer's standard discount: the rule is not asked for that line.
- **A line that a price rule priced is priced again when its quantity, the order's customer or the order date
  changes,** so quantity breaks, customer prices and dated prices follow the change. This happens only while a
  provider is bound and nothing of the line is shipped; a typed price always stays. It amends price-rules decision 4
  and changes two approved scenarios (PR18, PR19).
- The work is 13 increments of one to three hours (*Increments*). The e-arve part of the e-invoice change (PLS-8)
  waits for the e-arve reader work of #84; until then e-arve files carry the net line amounts only, and the PDF inside
  them shows the discount.

**Please decide.** Nothing: no question in this spec needs you. The invoice discount moved to #844, because #62 names
line discounts only.

## Existing behaviour this builds on (read in the code, 22 Dec 2026)

- **Price rules (#549).** `OrderSlots.SalesPrice` and `OrderSlots.PurchasePrice` (`src/NewDay.Modules.Orders/PriceRules.cs`:
  request and answer records 21–35, checks from 69, `SalesOrderPriceDefaulter` 113–211, `PurchaseOrderPriceDefaulter`
  from 215), declared in `OrdersModule.cs` 138–149 with the titles *Sales price* and *Purchase price*.
  `SalesPriceAnswer(decimal? UnitPrice)` has no discount. The only named provider is `planning.sourcing-price`
  (`src/NewDay.Modules.Planning/PlanningModule.cs` 115). Unbound, a sales line without a price is refused
  `sales.order-unit-price-required`.
- **No sales price data.** `ItemState` (`src/NewDay.Modules.Inventory/InventoryStreams.cs`) has no price;
  `CustomerState` (`src/NewDay.Modules.Sales/Customers.cs`) has no price group or discount. No module holds price lists.
- **Sales order lines.** `SalesOrderLineInput` (`SalesOrderCommands.cs` 51–60) and `SalesOrderLine`
  (`SalesOrderEvents.cs`) have no discount. The handler sets `Amount = OrderRules.Round(quantity × unitPrice,
  decimals)` (`SalesOrderHandlers.cs` 465–486), and `NetTotal` is the sum of the amounts. The policy facts recompute
  Σ round(q × p) (`OrderPolicyFacts.cs` 126–129) and must equal `NetTotal` (policy-order-totals POT-P1).
- **Changing an order.** `sales.change-order` may change the customer and the currency until the first shipment, and
  the order date (`SalesOrderHandlers.cs` 89–110, `SalesOrderCommands.cs` 113–128). The defaulter's case (a) keeps an
  existing line's stored price and marker when the line gives no price or the stored one and its item, its location
  and the order currency are unchanged (`PriceRules.cs` 168–178), so a change of quantity, customer or order date keeps
  the price. A line's state records what was shipped of it (`SalesOrderLineState.Shipped`, `OrderStreams.cs` 316).
- **Shipments and the invoice prefill.** A shipment line copies the order line's `UnitPrice` (`ShipmentHandlers.cs`
  147–163; `SalesShipmentPostedLine`, `SalesOrderEvents.cs` 148–164). The *Invoice* prefill builds `SalesLine`s from
  the shipment lines at that price (`OrderOperationsReads.cs` 500–517).
- **Invoice lines.** `SalesLine` (`src/NewDay.Modules.Sales/SalesDocuments.cs` 34–45) is the line of
  `sales.post-invoice`, `sales.post-standalone-credit-memo`, `sales.create-quote` and `sales.update-quote`. Project
  billing (`Projects/BillingHandlers.cs` 122–123, 204), contract billing (`Contracts/BillingHandlers.cs` 310), the
  invoice of an accepted quote (`Crm/QuoteHandlers.cs` 332) and the shipment prefill build it. One function computes
  its amount and tax: `SalesLineChecks.Check` (`SalesLineChecks.cs` 32–56) rounds q × p half away from zero and asks the
  tax engine per line; invoices, standalone credit memos and quotes call it. `PostedSalesLine` (`SalesDocuments.cs`
  229) carries the amount as `Amount`. Each document checks its own line fields first: quantity > 0, unit price ≥ 0,
  both at most 6 decimals (`InvoiceHandlers.cs` 807–838 with per-document codes; `QuoteHandlers.cs` 569). A partial
  credit memo takes each line's `Amount` and `TaxAmount` by round(v × q / Q), the last take the rest
  (`InvoiceHandlers.cs` 543–546, 591–592).
- **No discount anywhere.** No sales line has a discount. The shipped layouts print No, Description, Quantity, Unit
  price, Tax rate, Amount (`src/NewDay.Modules.Documents/SalesDocumentLayout.cs` 180) from `DocumentLine` and
  `DocumentTotals` (`DocumentModel.cs` 77–87, 106); the layout version is 2 (line 80). A company may define its own
  Liquid templates, checked against the document type's data contract (`documents.define-template`, `Templates.cs`).
  The `percent` filter prints significant decimals only (`24%`, `12.5%`; et `12,5%`; `TemplateEngine.cs` 638).
- **E-invoices.** `EInvoiceLine` (`src/NewDay.Modules.EInvoicing/EInvoice.cs` 111–119) has `NetPrice` = unit price and
  `NetAmount` = amount, and no allowances; its `ItemName` is `[UntrustedText]`. The builder writes allowance and charge
  totals of 0 (`EInvoiceBuilder.cs` 154–155). A credit memo's document model has negative amounts, as printed; its
  canonical e-invoice has positive ones (`EInvoiceBuilder.cs` 55–56). The PEPPOL writer writes `LineExtensionAmount` and
  `PriceAmount` (`src/NewDay.Localization.EU/PeppolBisBilling.cs` 335–347). The e-arve writer writes `ItemSum` and
  `VAT/SumBeforeVAT` as the net amount, the item VAT as round(net × rate), every sum of a credit note negative
  (`src/NewDay.Localization.EE/EstonianEInvoicing.cs` 84, 302–313), and `TotalSum` with VAT (line 120).
  **The e-arve reader takes `ItemSum` as a line's net amount** (line 250). The channel-seams amendment (decisions
  40–49, merged in #818 for #84) makes it read `SumBeforeVAT` first and understand discounts; it is spec only today.
  The XSD and Schematron tests run only where the schemas are configured, so in CI they check nothing yet (#840).
- **Resources and time.** A resource has dated prices in the base currency (`resource.create`, `resource.set-price`,
  `src/NewDay.Modules.Projects/Resources.cs`, consequence class *Price*). A project may override a resource's price
  (`ProjectResourcePrice`, `Projects.cs` 60–65). `project-entry.record-time` fixes the price in the handler: the
  project's price, else `ProjectRules.PriceOn` (`EntryHandlers.cs` 62–80, `ProjectRules.cs` 114–116). There is no
  slot. Projects bill in the base currency only (slice-3/services), and a time line is billed at its entry's unit price
  (`Projects/BillingHandlers.cs` 122).
- **Policy.** `ConsequenceClass.Price` (`src/NewDay.Kernel.Abstractions/Policies.cs`). A command marked with it is at
  most approval-required for an agent or plugin whose provenance names a document ([policy-engine](slice-4/policy-engine.md)
  decision 7); every command with a top-level `unitPrice` carries it (PE38).
- **Versioned records.** `Decision.Save` keeps every version and `record.versions` lists them. `record.restore-version`
  (`Records.cs` 73–74) saves an old state as stored and has no consequence class. Customers and vendors refuse it and
  offer their own command, because a version number kept inside the state would fall behind
  (`CustomerHandlers.cs` 15–35, `VendorHandlers.cs` 18–22); `MasterData.Restore` (`Records.cs` 109) builds such a
  command. `reads.GetWithVersion` (`Reads.cs` 53) gives a record's state with its version.
- **Idempotency.** A command's fingerprint is its canonical JSON, nulls included (`KernelIdempotency.cs` 28–33,
  `KernelJson.cs` 34–58); a retry whose JSON differs is refused `kernel.command-id-reused`. A new member is left out
  while null with `JsonIgnore` (`WhenWritingNull`), as `RunContractBilling.Refused` (`Contracts.cs` 167) and
  sales-invoice-drafts decision 18.
- **Module data on the customer record.** The sales assistant keeps its own record per customer and shows it with
  `ExtendRecord("customer", related, actions)` (`SalesAssistantModule.cs` 73–84).
- **Reads in handlers are point reads.** List indexes (`ListIndexes.cs`) are read-side only, so a provider cannot ask
  "which lists does this customer have". Pricing therefore keeps index records (decision 4).

## Decisions

The orchestrator's decisions under Villem's delegation (5 Nov), each logged on #194 with this spec's PR.

1. **[orchestrator] A new module, `NewDay.Modules.Pricing` (`pricing`).** It owns price groups, customer pricing, price
   lists, their prices and the three named providers. It depends on Finance (currencies, rates), Sales (customers),
   Purchasing (vendors), Inventory (items), Orders (the price slots) and Projects (resources, the time-price slot).
   Nothing depends on it. It is core and country-neutral, so it joins the architecture test's core assemblies. Its
   commands need the new scope `pricing.setup` (`price-group.*`, `price-list.*`, `customer-pricing.*`). Its reads are
   per company and need no new scope, like the item and customer reads; the reads that evaluate bindings (the record
   read's `rules`, `pricing.party-price-lists`) run in the read context `pricing.read`.

2. **[orchestrator] Price lists work through bound rules only.** Pricing registers the provider `pricing.price-list` on
   `sales.price`, `purchase.price` and the new `projects.time-price` (decision 10). A company turns price lists on per
   rule with `rule-binding.set` (a person with `setup.admin`, rule-bindings decision 9). A company with lists but no
   binding prices nothing from them (PLS151). The price list page says which of its rules are not bound (PLS29).

3. **[orchestrator] A price list is a header and one record per item or resource.**
   - The header has code, name, assignment (`Customer`, `PriceGroup`, `AllCustomers` or `Vendor`), currency, optional
     start and end dates, and blocked.
   - **Assignment and currency are fixed at creation,** as a project's customer is. Another assignment or currency is
     another list, so a set-back never moves a list to other parties.
   - Each item's or resource's prices in a list are one record. A price has a minimum quantity (0 for any), a unit
     price (list currency, net of VAT, at most 6 decimals), an optional discount % (0–100, at most 2 decimals) and
     optional start and end dates.
   - **Why one record per item.** An order reads exactly the prices it uses, so it conflicts only with a change to
     them. Each item's price history is its record's versions. A list of thousands of items is not rewritten in full,
     as every version of a single record would be (ADR 0006).
   - Vendor lists have item prices only. Resource prices have minimum quantity 0 and no discount (decision 10).
   - No state holds a version number; a record's version is its version in the change log (decision 11).

4. **[orchestrator] Index records say which lists can apply.** One record per assignment (`customer:{id}`,
   `price-group:{code}`, `all-customers`, `vendor:{id}`) lists the codes of its **unblocked** lists in ordinal order.
   `price-list.create` adds the code; blocking a list takes it out and unblocking puts it back (`price-list.update`,
   `price-list.restore-version`). Providers read the index, then the headers, then the prices, all by key, so a blocked
   or retired list costs no read. The index is bookkeeping: no command sets it directly and nothing sets it back
   (decision 11).

5. **[orchestrator] How `pricing.price-list` prices a sales line.** For customer C, item I, quantity q, order date d,
   order currency X and base currency B:
   1. **Levels**, in this order: the lists assigned to C; the lists assigned to C's price group, when C has one; the
      lists for all customers. A level's lists are the codes in its index record, taken in code order.
   2. **A list is usable** when its dates contain d and its currency is X, or its currency is B while X is not B and X
      has a rate on d. A list in a third currency is never used.
   3. **A usable list's candidate** is its price for I whose dates contain d and whose minimum quantity is the greatest
      one ≤ q. The overlap rule (PLS44) makes it unique. A list without such a price has no candidate.
   4. **The candidate's discount** is its own `discountPercent` when set, 0 included; else C's standard discount; else
      none.
   5. **The first level with a candidate decides,** and later levels are not read. Within it, when a list in X has a
      candidate, only the candidates of lists in X compete; otherwise those of lists in B. The lowest
      p × (100 − discount) wins, compared exactly in the list currency before any rounding or conversion; on a tie the
      lower list code wins.
   6. **The answer** is the winner's unit price with its discount; when the winner is in B and X is not B, the price is
      converted to round6(p ÷ rate of X on d). With no candidate at any level the answer is `previous` (the built-in: no price).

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
   - **No discount has one form:** a discount of 0 or none is stored as null and left out of the JSON (decision 15),
     so such a line equals today's record byte for byte.
   - VAT is computed on N: price discounts granted at the time of supply are not part of the taxable amount (VAT
     Directive Art. 79(b)). The invoice shows the price and the discount (Art. 226(8); KMS §37(7)).

8. **[orchestrator] The discount follows the price; `sales.price` answers a discount; a rule-priced line follows the
   order's changes.**
   - **The discount follows the price (PLS-5).** The sales order defaulter sets a line's discount by the price-rules
     case of its price: (a) the stored price is kept: the given discount, else the stored one; (b) the rule is asked:
     the given discount, else the answer's; (c) a typed price: the given discount, else none. A given discount always
     wins, and 0 means none.
   - **Replay (PLS-5).** As with the price (price-rules decision 9), the decided command carries the decided discount:
     the defaulter writes the percent when the line has one, and 0 when it has none while its stored line had one.
     Re-simulating the decided command at its read versions gives the same discount (PLS308). Without discounts the
     decided command is today's.
   - **The answer (PLS-9).** `SalesPriceAnswer` gains `DiscountPercent`. The check refuses a discount outside 0–100,
     with more than 2 decimals, or without a unit price.
   - **Case (a) amended (PLS-9).** An existing line that gives no `unitPrice` is asked again (case b) instead of
     keeping its price when all of these hold: its stored line has a `priceRule`; nothing of it is shipped (`Shipped`
     is 0); the company's `sales.price` binding names a provider, not `built-in`; and its quantity, the order's
     customer or the order date changed. A line that sends the stored price, a line without a marker, a line with
     shipments and every line of a company without a bound provider keep their price, as today; a change of item,
     location or currency asks the rule as today.
   - **Why.** Quantity, customer and order date are the declared sources of a list price, and the design doc
     re-defaults a value when its source changes (part 1, *Defaults*). A shipped part was invoiced, or will be, at
     the stored price: repricing the line would make the order disagree with its invoices (PLS154). With no provider
     bound the rule could only refuse the line.
   - **The change form (PLS-9)** shows a line with a stored `priceRule` with its unit price and discount empty and the
     stored values as placeholders, and sends them only when the person types them, so the web behaves as the API.
     The sales order's change view declares this in its view metadata, on top of the change-form prefill of #836.
     Clearing a discount that the form filled in sends 0, because an empty discount means "keep the stored one or take
     the rule's".

9. **[orchestrator] Purchase lists price the vendor's lines; their discount goes into the price.** For vendor V there
   is one level, V's lists, with the usability, candidate and competition rules of decision 5; the discount is the
   price's own (vendors have no standard discount). The answer is round6(p′ × (100 − discount) ÷ 100), p′ being the
   winner's price, or round6(p ÷ rate) for a list in B; with no candidate it is `previous` (the stock cost). Purchase
   lines keep one unit price: receipts, goods received not invoiced and invoice matching work on it.

10. **[orchestrator] Time prices become a rule.**
    - Projects declares `projects.time-price`. Its built-in rule is today's handler logic, computed into the request:
      the project's price for the resource, else the resource's price on the day.
    - `pricing.price-list` answers `previous` when the project has its own price for the resource, without reading
      anything. Otherwise it applies decision 5's levels for the project's customer to the resource's prices, with
      lists in B only (projects bill in it) and no discount: resource prices have none, and the standard discount is a
      line discount of item lines. The lowest price wins, ties by code; without one the answer is `previous`.
    - `ProjectTimeRecorded` gains `priceRule`. An outside app sets the project's resource prices (`project.update`),
      which always win.
    - `project-entry.record-time` gets no `unitPrice`: a top-level `unitPrice` puts a command in consequence class
      *Price* (PE38), so every time entry an agent records from a document, such as a timesheet by e-mail, would wait
      for approval.

11. **[orchestrator] Versions and set-backs (design rule 4).**
    - States hold no version number. `expectedVersion` is compared with the record's version from
      `reads.GetWithVersion` (0 when the record does not exist), and reads show that version.
    - `record.restore-version` saves an old state as stored and has no consequence class, so it would let an agent set
      a price back without the *Price* check. Pricing's validator refuses it for every Pricing record category, as
      customers and vendors do.
    - Pricing's own set-back commands, built on `MasterData.Restore`: `price-group.restore-version`,
      `customer-pricing.restore-version`, `price-list.restore-version` and `price-list.restore-prices-version`. The
      last three carry consequence class *Price*; a price group holds no price, as `price-group.update` does not.
    - `price-list.restore-version` keeps the index in step with the restored version's blocked flag (decision 4).
      Index records have no set-back.

12. **[orchestrator] Discounts reduce revenue.** Revenue is posted net, as IFRS 15 and the Estonian standards measure it.
    Posting discounts to their own accounts is a later posting-setup option (*Not in this spec*).

13. **[orchestrator] Price changes are consequence class *Price*.** `price-list.create`, `price-list.update`,
    `price-list.set-prices`, `customer-pricing.set` and the three price set-backs carry it, so a change an agent
    proposes from a document (a vendor's price list by e-mail) is never auto-run (design doc *Policies*).
    `price-group.*` changes no price and does not carry it.

14. **[orchestrator] E-invoices carry a line discount as a line allowance.**
    - A line allowance (BG-27): amount (BT-136), base (BT-137), percent (BT-138), reason code 95 (BT-140) and reason
      "Discount" (BT-139). The line net amount (BT-131) is the posted `Amount`, so VAT, BT-106 and the VAT breakdown
      equal the posting. No document-level allowance (BG-20) is written.
    - **Signs.** A credit memo's canonical e-invoice has positive amounts and allowances, and PEPPOL credit notes write
      them positive. e-arve credit notes write every sum negative, `AddSum` included, so `ItemSum` − Σ `AddSum` =
      `SumBeforeVAT` holds for both kinds. In a credit memo's document model `Amount` and `DiscountAmount` are negative,
      as printed; `DiscountPercent` is never negative.
    - **The e-arve part waits for #84.** In e-arve, `ItemSum` is the line before its discounts. Today's reader takes it
      as the net (`EstonianEInvoicing.cs` 250), so New Day would misread its own files until channel-seams decision
      40 (the net is `SumBeforeVAT` first) is implemented. PLS-8 therefore depends on #84's implementation of
      decisions 40–49. Until then e-arve files carry the net amounts only; the PDF inside them shows the discount.

15. **[orchestrator] New members are left out of the JSON while null.** Every new nullable member of a command, a line
    input, an event, a record, a rule result, the e-invoice model and the document model carries `JsonIgnore`
    (`WhenWritingNull`), as sales-invoice-drafts decision 18. A command sent before an increment and retried after it
    keeps its fingerprint, so it is not refused `kernel.command-id-reused` and cannot be posted twice under a new id
    (PLS70, PLS88). A line without a discount is stored byte for byte as today.

16. **[orchestrator] Personal data and outside text.**
    - A customer's price list is often named after the customer, who may be a natural person. Its `Name` is personal
      data of that customer (`[PersonalData("customer", nameof(CustomerId))]`), sealed in the record, its versions,
      the audit records and the read rows, so erasing the customer erases it (PLS30). `price-list.update` has a
      server-filled `customerId` (`[ServerFilled]`: no client sends it) that Pricing's defaulter fills from the stored
      list, so the `name` it changes is sealed the same way.
    - The names of group, all-customer and vendor lists are not sealed: they name no customer. A vendor may be a
      natural person, so the name's hint says to name a vendor list by what it holds, not by a person.
    - A list's code is part of record keys and read sets and cannot be sealed. Its hint and the skill say to use a
      neutral code (`C-0042`, not a person's name).
    - `EInvoiceLineAllowance.Reason` is `[UntrustedText]`, as `EInvoiceLine.ItemName`: a reader may fill it from
      another sender's file one day.

17. **[orchestrator] Agents.** Pricing ships a module skill: read prices and lists; propose list changes only from a
    person or a stated source; never invent a price or discount; codes never name a person; binding a rule is a
    person's job, which the agent may suggest. The Orders skill gains the discount rules of decision 8.

## Model

### Records (Pricing)

All public `sealed record`s in `NewDay.Modules.Pricing`, saved with `Decision.Save`, so every change is a version.

| Record | Key | State |
| --- | --- | --- |
| Price group | `price-group/{company:D}:{code}` | `PriceGroupState(string Code, string Name)` |
| Customer pricing | `customer-pricing/{company:D}:{customer:D}` | `CustomerPricingState(Guid CustomerId, string? PriceGroup, decimal? DiscountPercent)` |
| Price list | `price-list/{company:D}:{code}` | `PriceListState(string Code, [PersonalData("customer", nameof(CustomerId))] string Name, PriceListAssignment AssignTo, Guid? CustomerId, string? PriceGroup, Guid? VendorId, string Currency, DateOnly? StartDate, DateOnly? EndDate, bool Blocked)` |
| Prices of one target | `price-list-prices/{company:D}:{list}:item:{itemNo}` or `…:resource:{resource:D}` | `PriceListPricesState(string ListCode, string? ItemNo, Guid? ResourceId, IReadOnlyList<PriceListPrice> Prices)`; `PriceListPrice(decimal MinimumQuantity, decimal UnitPrice, decimal? DiscountPercent, DateOnly? StartDate, DateOnly? EndDate)`, sorted by minimum quantity, then start date (none first) |
| Index | `price-list-index/{company:D}:customer:{id:D}`, `…:price-group:{code}`, `…:all-customers`, `…:vendor:{id:D}` | `PriceListIndexState(IReadOnlyList<string> Lists)`: the codes of the assignment's unblocked lists, ordinal order |

`public enum PriceListAssignment { Customer, PriceGroup, AllCustomers, Vendor }`. Dates are inclusive; null is open.

### Commands (Pricing)

```csharp
[ContractName("price-group.create")]
public sealed record CreatePriceGroup(Guid CommandId, string Code, string Name) : Command(CommandId);

[ContractName("price-group.update")]
public sealed record UpdatePriceGroup(Guid CommandId, string Code, string Name, long? ExpectedVersion = null)
    : Command(CommandId);

[ContractName("price-group.restore-version")]
public sealed record RestorePriceGroupVersion(Guid CommandId, string Code, long Version, long? ExpectedVersion = null)
    : Command(CommandId);

// The customer's whole pricing: null clears a member. Shown on the customer record.
[ContractName("customer-pricing.set"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record SetCustomerPricing(Guid CommandId, Guid CustomerId, string? PriceGroup = null,
    [Scale(2)] decimal? DiscountPercent = null, long? ExpectedVersion = null) : Command(CommandId);

[ContractName("customer-pricing.restore-version"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record RestoreCustomerPricingVersion(Guid CommandId, Guid CustomerId, long Version,
    long? ExpectedVersion = null) : Command(CommandId);

// Currency null: the base currency. Exactly the member of the assignment is given.
[ContractName("price-list.create"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record CreatePriceList(Guid CommandId, string Code,
    [PersonalData("customer", nameof(CustomerId))] string Name, PriceListAssignment AssignTo,
    Guid? CustomerId = null, string? PriceGroup = null, Guid? VendorId = null, string? Currency = null,
    DateOnly? StartDate = null, DateOnly? EndDate = null) : Command(CommandId);

// Left out keeps a member; the dates are cleared by an explicit null. No assignment or currency members.
// CustomerId is server-filled: Pricing's defaulter sets it from the stored list, for the seal; no client sends it.
[ContractName("price-list.update"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record UpdatePriceList(Guid CommandId, string Code,
    [PersonalData("customer", nameof(CustomerId))] string? Name = null,
    Optional<DateOnly?>? StartDate = null, Optional<DateOnly?>? EndDate = null, bool? Blocked = null,
    long? ExpectedVersion = null,
    [ServerFilled][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? CustomerId = null)
    : Command(CommandId);

[ContractName("price-list.restore-version"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record RestorePriceListVersion(Guid CommandId, string Code, long Version, long? ExpectedVersion = null)
    : Command(CommandId);

// Sets every price of one item or resource in one list; no prices removes them all.
[ContractName("price-list.set-prices"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record SetPriceListPrices(Guid CommandId, string ListCode, string? ItemNo, Guid? ResourceId,
    IReadOnlyList<PriceListPriceInput> Prices, long? ExpectedVersion = null) : Command(CommandId);

public sealed record PriceListPriceInput([Scale(6)] decimal UnitPrice, [Scale(6)] decimal MinimumQuantity = 0m,
    [Scale(2)] decimal? DiscountPercent = null, DateOnly? StartDate = null, DateOnly? EndDate = null);

[ContractName("price-list.restore-prices-version"), ConsequenceClass(ConsequenceClass.Price)]
public sealed record RestorePriceListPricesVersion(Guid CommandId, string ListCode, string? ItemNo, Guid? ResourceId,
    long Version, long? ExpectedVersion = null) : Command(CommandId);
```

- **Codes** follow `OrderRules.IsCode`: 1–20 characters, capital letters, digits, `.`, `-`, `_`.
- **`price-list.create`** saves the header (version 1) and the assignment's index record with the code added.
  **`price-list.update`** with `blocked` saves the index without the code (blocked) or with it (unblocked).
- **`price-list.set-prices`** names exactly one item or resource and takes at most 500 prices; an empty list removes
  them all. One command per item keeps each command's reads and conflicts small; an agent that changes many items
  sends one command per item. A command that changes nothing saves nothing; so do the update and set commands.
- **`expectedVersion`** is compared with the version of the record the command changes: the header, the customer
  pricing, the price group, or the item's or resource's prices record (0 when it has none yet).
- **Validation** collects every error, each on its own field (*Errors*). References: the customer, vendor, price group,
  currency, items and resources must exist; blocked parties and items are allowed (their orders are refused anyway).
- **Set-backs** use `MasterData.Restore` on the named record: `record.version-not-found` (`version`) when the version
  does not exist, the record's own not-found error when the record does not exist. Pricing's validator refuses the
  generic `record.restore-version` for `price-group`, `customer-pricing`, `price-list` and `price-list-prices`
  (`pricing.restore-through-pricing-command`, suggesting the matching command) and for `price-list-index`
  (`price-list.index-not-restored`).

### Reads and views (Pricing)

| Read | Rows | Filters |
| --- | --- | --- |
| `pricing.price-groups` | code, name, version | — |
| `pricing.price-lists` | code, name (personal data of a customer list's customer), assignment, customer / group / vendor, currency, dates, blocked, version | `assignTo`, `customerId`, `priceGroup`, `vendorId`, `blocked` |
| `pricing.prices` | list, item or resource, minimum quantity, unit price, discount %, dates, currency, version | `listCode`, `itemNo`, `resourceId` |
| `pricing.party-price-lists` | the unblocked lists that apply to a customer or vendor, in resolution order, with their level | `customerId` or `vendorId` |
| `pricing.customer-pricing` | the customer's price group, standard discount and version, or no row | `customerId` |
| record `price-list` | the header, its version, `rules` and the prices | — |

`rules` lists each slot that can use the list, with `bound` when the company's binding names `pricing.price-list`:
`sales.price` for a customer, group or all-customers list with item prices or none, `projects.time-price` for one
with resource prices, `purchase.price` for a vendor list.

**Views.** The Sales area of the navigation gains *Price lists* (grid, create `price-list.create`) and *Price groups*
(grid, create `price-group.create`). The price list record shows its prices (related list `pricing.prices`, with the
row action *Set prices*, `price-list.set-prices` for that item or resource) and the actions *Change*
(`price-list.update`) and *Set prices*. When a rule of `rules` is not bound it shows "These prices are not used for
{rules} yet: bind the rule to Price lists on the System page." with a link to the System page. Record histories offer
the set-back commands, as customers do. `ExtendRecord` adds related lists: on the customer, *Pricing*
(`pricing.customer-pricing`) and *Price lists* (`pricing.party-price-lists`) with the action *Set pricing*
(`customer-pricing.set`); on the vendor, *Price lists*; on the item and the resource, *Prices* (`pricing.prices`).

### Decision rules (ADR 0041)

| Slot | Owner | Request → result | Built-in | Check | Pricing's provider | An outside app sends |
| --- | --- | --- | --- | --- | --- | --- |
| `sales.price` | Orders | `SalesPriceRequest` → `SalesPriceAnswer(UnitPrice, DiscountPercent)` | no price | price ≥ 0, ≤ 6 decimals; discount 0–100, ≤ 2 decimals; no discount without a price | `pricing.price-list` (decision 5) | `unitPrice`, `discountPercent` on `sales.create-order`, `sales.change-order` |
| `purchase.price` | Orders | `PurchasePriceRequest` → `PurchasePriceAnswer(UnitPrice)` (unchanged) | stock cost in the order currency | unchanged | `pricing.price-list` (decision 9) | `unitPrice` on `purchase.create-order`, `purchase.change-order` |
| `projects.time-price` (new) | Projects | `TimePriceRequest` → `TimePriceAnswer(UnitPrice)` | the project's price, else the resource's price on the day | price ≥ 0, ≤ 6 decimals | `pricing.price-list` (decision 10) | `resourcePrices` on `project.create`, `project.update` |

```csharp
// Orders (additive): the existing record gains a member; existing callers compile unchanged.
public sealed record SalesPriceAnswer(decimal? UnitPrice,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? DiscountPercent = null);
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
// ProjectTimeRecorded gains: [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PriceRule { get; init; }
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

// Every member below is nullable, null when the line has no discount, and carries
// [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] (decision 15).
// SalesLine gains, last: [Label("en", "Discount %"), Label("et", "Allahindlus %"), Scale(2)] decimal? DiscountPercent
// PostedSalesLine gains, last: decimal? DiscountPercent, decimal? DiscountAmount
// SalesLineCheck gains, last: decimal? DiscountAmount; its Amount is the net N. SalesLineChecks.Check keeps its
//     signature: the discount is a member of the line.
// SalesDocumentLineView gains DiscountPercent, DiscountAmount.

// Orders
// SalesOrderLineInput gains, last: [Label("en", "Discount %"), Label("et", "Allahindlus %"), Scale(2)] decimal? DiscountPercent
// SalesOrderLine gains the init members DiscountPercent and DiscountAmount.
// SalesOrderLineView, SalesOrderVersionLineView gain DiscountPercent, DiscountAmount.
// SalesShipmentPostedLine gains, last: decimal? DiscountPercent (the order line's when shipped)
// ShippedNotInvoicedRow gains DiscountPercent.

// Crm
// QuotedLine gains, last: decimal? DiscountPercent, decimal? DiscountAmount
```

- **Where the arithmetic runs.** `SalesLineChecks.Check` (invoices, standalone credit memos, quotes), the sales order
  handler, and `OrderPolicyFacts` (so `netTotal` stays equal to `NetTotal`). Stored line: `Amount` = N,
  `DiscountAmount` = L, `DiscountPercent` = r; both null when r is null or 0.
- **Where the range is checked.** Each document's own line check, with its own code: `InvoiceHandlers.CheckLine`
  through `LineCodes` (`invoice.discount-invalid`, `credit-memo.discount-invalid`), the quote's line check
  (`quote.discount-invalid`) and the sales order handler (`sales.order-discount-invalid`).
- **Carried on.** A shipment line copies the order line's discount; the *Invoice* prefill puts it on the `SalesLine`;
  the invoice of an accepted quote copies the quoted line's (`QuoteHandlers.SourceLines`). Project and contract
  billing send none.
- **Partial credit memos** take `DiscountAmount` by the same take rule as `Amount` and `TaxAmount`, the last take the
  rest, and copy `DiscountPercent`.

### Documents (Documents)

- `DocumentLine` gains `DiscountPercent` and `DiscountAmount` (null when none). Its `Amount` stays the posted amount.
  In a credit memo's model `Amount` and `DiscountAmount` are negative, as printed.
- The template data contract gains `line.discount_percent` and `line.discount_amount`, so company templates may use
  them.
- **Shipped layouts.** A *Discount %* column between *Unit price* and *Tax rate*, only when a line of the document has
  a discount, printed with the `percent` filter like the tax rate (`12.5%`; et `12,5%`). `SalesDocumentLayout.Version`
  goes from 2 to 3. A document without discounts renders the same HTML as today.
- **Company templates.** `documents.define-template` and `documents.activate-template-version` for a sales invoice or
  credit memo template whose body uses neither discount field are accepted with the warning
  `template.discount-not-shown` (field `body`): KMS §37(7) requires an invoice to show its discounts. Nothing is
  refused: a company that grants no discounts needs no change.

### E-invoices (EInvoicing, Localization.EU, Localization.EE)

- `EInvoiceLine` gains, last, `IReadOnlyList<EInvoiceLineAllowance>? Allowances = null` (left out while null);
  `EInvoiceLineAllowance(decimal Amount, decimal? BaseAmount, decimal? Percent, string? ReasonCode,
  [UntrustedText("an e-invoice: as the document states it")] string? Reason)` (BG-27: BT-136, BT-137, BT-138,
  BT-140, BT-139). The readers leave it null.
- **Builder.** A line with a discount gets one allowance: amount `DiscountAmount`, base `Amount` + `DiscountAmount`
  (G), percent r, code `95`, reason "Discount", all positive for credit memos too. `NetPrice` stays the unit price and
  `NetAmount` the posted amount. Totals as today: line net total = Σ `NetAmount`, allowance total 0.
- **Rules.** `EInvoiceRules` gains BR-42: a line allowance has a reason or a reason code. BR-41 (an amount) holds by
  the type.
- **PEPPOL BIS (PLS-7).** Each allowance is a `cac:AllowanceCharge` of the line, before `cac:Item` (after any period,
  order line or document reference), with its children in UBL order: `cbc:ChargeIndicator` false,
  `cbc:AllowanceChargeReasonCode`, `cbc:AllowanceChargeReason`, `cbc:MultiplierFactorNumeric` (2 decimals, when set),
  `cbc:Amount`, `cbc:BaseAmount` (when set). Credit notes write the same, positive.
- **e-arve (PLS-8, after #84).** `ItemSum` is sign × (`NetAmount` + Σ allowance amounts), the line before discounts.
  Each allowance is an `Addition addCode="DSC"` with `AddContent` (the reason), `AddRate` (the percent, 2 decimals,
  when set) and `AddSum` (sign × amount). `VAT/SumBeforeVAT` stays sign × `NetAmount`, so the item VAT
  (round(net × rate)) equals the posted tax. `InvoiceSum` stays the line net total. Element details: *Not verified*.
- Without discounts, every file is byte for byte today's.

### Web and agents

- **Generated forms.** `discountPercent` is a column of the lines of the sales order, invoice, standalone credit memo
  and quote forms; the simulated line amount (form-usability F25) shows the net. The order lines' `discountPercent`
  has a `defaultFrom` hint (`lines[].discountPercent` of the simulated event, as vat-from-item T31), so a discount the
  rule gives shows as its placeholder next to the price rule's price.
- **Change form (decision 8).** On top of #836's change-form prefill, the sales order's change view marks a line's
  `unitPrice` and `discountPercent` as placeholders when the line has a `priceRule`. Clearing a discount the form
  filled in sends 0.
- **Record views.** Order, shipment, invoice, credit memo and quote lines show *Discount %* and *Discount amount*.
- **System page.** `projects.time-price` is listed with Projects. `sales.price`, `purchase.price` and
  `projects.time-price` each list the provider `pricing.price-list`.
- **Skills.** `src/NewDay.Modules.Pricing/skill.md` (decision 17). The Orders skill gains: "Leave `discountPercent` out
  to take the discount with the rule's price; give it only when the person or a source document states it. Send 0 to
  remove a discount."

### Errors

New codes; existing codes reused where named. Rule names are the error's `rule`.

| Code | Field | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- |
| `price-group.code-invalid` | `code` | `code-format` | — | — |
| `price-group.name-required` | `name` | `name-required` | — | — |
| `price-group.exists` | `code` | `code-unique` | `code` | `price-group.update` |
| `price-group.not-found` | `code` or `priceGroup` | `price-group-exists` | `code` | `price-group.create` |
| `price-group.version-conflict` | `expectedVersion` | `expected-version` | `version` | — |
| `customer.not-found` (Sales) | `customerId` | existing | existing | `customer.create` |
| `customer-pricing.discount-invalid` | `discountPercent` | `discount-percent-range` | `value` | — |
| `customer-pricing.not-found` | `customerId` | `customer-pricing-exists` | — | `customer-pricing.set` |
| `customer-pricing.version-conflict` | `expectedVersion` | `expected-version` | `version` | — |
| `price-list.code-invalid` | `code` | `code-format` | — | — |
| `price-list.name-required` | `name` | `name-required` | — | — |
| `price-list.exists` | `code` | `code-unique` | `code` | `price-list.update` |
| `price-list.not-found` | `code` or `listCode` | `price-list-exists` | `code` | `price-list.create` |
| `price-list.assignment-invalid` | the missing or extra member | `assignment-complete` | `assignTo` | — |
| `vendor.not-found` (Purchasing) | `vendorId` | existing | existing | `vendor.create` |
| `currency.not-found` (Finance) | `currency` | existing | existing | `currency.create` |
| `price-list.dates-invalid` | `endDate` | `end-on-or-after-start` | — | — |
| `price-list.version-conflict` | `expectedVersion` | `expected-version` | `version` | — |
| `price-list.target-invalid` | `itemNo` | `one-target` | — | — |
| `price-list.too-many-prices` | `prices` | `at-most-500` | — | — |
| `item.not-found` (Inventory) | `itemNo` | existing | existing | `item.create` |
| `resource.not-found` (Projects) | `resourceId` | existing | existing | `resource.create` |
| `price-list.resource-not-allowed` | `resourceId` | `resources-on-sales-lists` | — | — |
| `price-list.resource-price-invalid` | `prices[i]` | `resource-price-plain` | — | — |
| `price-list.unit-price-invalid` | `prices[i].unitPrice` | `unit-price-range` | `value` | — |
| `price-list.minimum-quantity-invalid` | `prices[i].minimumQuantity` | `minimum-quantity-range` | `value` | — |
| `price-list.discount-invalid` | `prices[i].discountPercent` | `discount-percent-range` | `value` | — |
| `price-list.price-dates-invalid` | `prices[i].endDate` | `end-on-or-after-start` | — | — |
| `price-list.prices-overlap` | `prices[j]` (the later one) | `one-price-per-quantity-and-day` | `minimumQuantity` | — |
| `pricing.restore-through-pricing-command` | `record` | `pricing-restore-command` | `command` | the category's set-back command |
| `price-list.index-not-restored` | `record` | `bookkeeping-not-restored` | — | — |
| `record.version-not-found` (kernel) | `version` | existing | — | — |
| `sales.order-discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `invoice.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `credit-memo.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `quote.discount-invalid` | `lines[i].discountPercent` | `discount-percent-range` | `value` | — |
| `template.discount-not-shown` (warning) | `body` | `invoice-shows-discount` | `documentType` | — |
| `kernel.rule-result-invalid` (existing) | — | `rule-result-valid` | `slot`, `provider`, `problem` | `rule-binding.set` |

Ranges: a discount is 0–100 with at most 2 decimals; a unit price is 0 or more, at most 6 decimals, below the amount
limit of invoice lines; a minimum quantity is 0 or more with at most 6 decimals. A version conflict is an
`expectedVersion` other than the record's version (0 when the record does not exist); its arg `version` is the record's.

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
| list `code` hint | A neutral code such as C-0042; never a person's name. | Neutraalne kood, nt C-0042; mitte kunagi isiku nimi. |
| list `name` hint | What the list holds, such as "Dealer prices 2027". A customer list's name is kept as the customer's personal data. | Mida hinnakiri sisaldab, nt „Edasimüüjate hinnad 2027“. Kliendi hinnakirja nimi on kliendi isikuandmed. |
| actions | Set prices; Set pricing; Set back | Määra hinnad; Määra hinnatingimused; Taasta |
| customer related list | Pricing | Hinnatingimused |
| unbound notice | These prices are not used for {rules} yet: bind the rule to Price lists on the System page. | Neid hindu ei kasutata veel reeglis {rules}: seo reegel süsteemilehel hinnakirjadega. |
| `projects.time-price` | Time price | Tunnihind |
| … description | The unit price of an hour of a resource on a project. Built-in: the project's price for the resource, else the resource's price on the day. | Ressursi ühe tunni hind projektil. Sisseehitatud reegel: projekti hind ressursile, muul juhul ressursi selle päeva hind. |
| `pricing.price-list` | Price lists | Hinnakirjad |
| … on `sales.price` | The customer's price lists: its own, then its price group's, then those for all customers; the lowest price at the first level that has one, with the price's discount or the customer's standard discount. Otherwise the built-in rule. | Kliendi hinnakirjad: kliendi enda, siis tema hinnagrupi, siis kõigi klientide omad; esimese hinda andva taseme madalaim hind koos hinna allahindluse või kliendi püsiallahindlusega. Muul juhul sisseehitatud reegel. |
| … on `purchase.price` | The vendor's price lists: the lowest price after the price's discount. Otherwise the built-in rule. | Hankija hinnakirjad: madalaim hind pärast hinna allahindlust. Muul juhul sisseehitatud reegel. |
| … on `projects.time-price` | The project's own price first; otherwise the customer's price lists in the base currency; otherwise the built-in rule. | Esmalt projekti enda hind; muul juhul kliendi hinnakirjad põhivaluutas; muul juhul sisseehitatud reegel. |
| `*.discount-invalid` | The discount must be from 0 to 100 percent with at most 2 decimals; got {value}. | Allahindlus peab olema 0–100 protsenti ja kuni 2 komakohaga; sisestati {value}. |
| `price-list.prices-overlap` | Two prices from quantity {minimumQuantity} overlap in their dates. | Kaks hinda alates kogusest {minimumQuantity} kattuvad kuupäevade poolest. |
| `price-list.assignment-invalid` | Name exactly whom the price list is for: a customer, a price group, all customers or a vendor. | Märgi täpselt, kellele hinnakiri kehtib: klient, hinnagrupp, kõik kliendid või hankija. |
| `price-list.target-invalid` | Name either an item or a resource. | Märgi kas kaup või ressurss. |
| `price-list.too-many-prices` | An item or resource can have at most 500 prices in a list. | Kaubal või ressursil saab hinnakirjas olla kuni 500 hinda. |
| `price-list.resource-not-allowed` | A vendor's price list has item prices only. | Hankija hinnakirjas on ainult kaupade hinnad. |
| `price-list.resource-price-invalid` | A resource price has no minimum quantity and no discount. | Ressursi hinnal pole miinimumkogust ega allahindlust. |
| `pricing.restore-through-pricing-command` | Pricing records are set back with their own command: {command}. | Hinnastamise kirjeid taastatakse nende oma käsuga: {command}. |
| `price-list.index-not-restored` | The system keeps this record; it is not set back. | Seda kirjet peab süsteem ja seda ei taastata. |
| `template.discount-not-shown` | This template does not show line discounts. An invoice with a discount must show it; use line.discount_percent. | See mall ei näita rea allahindlust. Allahindlusega arve peab seda näitama; kasuta välja line.discount_percent. |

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

  - resources R1 (unit cost 30.00, price 80.00) and R2 (25.50, 65.00) as in the slice-3/services givens; project **P1**
    for C1, time and materials, resource price R2 60.00; resource prices GENERAL R1 (75.00) and C1-SPECIAL R1 (from
    15 Nov, 72.00);
  - no binding record, unless a scenario binds: **bound sales** is P's `rule-binding.set` `sales.price`
    `pricing.price-list`; **bound purchase** and **bound time** likewise for `purchase.price` and `projects.time-price`.
- **G-PL-EMPTY.** G-PRICE with Pricing and no pricing records.
- **G-CO.** As rule-bindings: person P with `setup.admin`; companies A (Demo OÜ, G-PL) and B (G-PRICE only).
- **G-TOY-DISC.** price-rules G-TOY-PRICE plus test providers on `sales.price`: `toy.discounted` (20.00 with 10.00),
  `toy.discount-only` (no price, 10.00), `toy.discount-101` (20.00 with 101) and `toy.by-customer` (C1 20.00, C2 22.00,
  each 1.00 more from 1 Dec).
- **G-TOY-TIME.** A test provider `toy.time-negative` on `projects.time-price` answers −1.

## Scenarios

### PLS-1. Price groups and customer pricing

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS1 | G-PL-EMPTY | `price-group.create` RETAIL "Retail" | Record `price-group/{A}:RETAIL` version 1 (RETAIL, Retail). The simulation returns it and writes nothing |
| PLS2 | PLS1 | `price-group.create` with code `retail`, `""` and 21 characters; name blank; RETAIL again | `price-group.code-invalid` (`code`) three times; `price-group.name-required` (`name`); `price-group.exists` (`code`, suggestion `price-group.update`) |
| PLS3 | PLS1 | `price-group.update` RETAIL "Retail customers"; then with `expectedVersion` 1; then code NOPE; then the same name again | Version 2; `price-group.version-conflict` (`expectedVersion`, arg `version` 2); `price-group.not-found` (`code`, suggestion `price-group.create`); the last saves nothing |
| PLS4 | PLS1 | `customer-pricing.set` C2, group RETAIL, discount 5.00 | `customer-pricing/{A}:{C2}` version 1 (C2, RETAIL, 5.00). The customer record's *Pricing* list shows Retail and 5.00 |
| PLS5 | PLS4 | `customer-pricing.set` for an unknown customer; group NOPE; discounts 100.01, −1 and 5.555; `expectedVersion` 0 | `customer.not-found` (`customerId`, suggestion `customer.create`); `price-group.not-found` (`priceGroup`); `customer-pricing.discount-invalid` (`discountPercent`) three times; `customer-pricing.version-conflict` (arg `version` 1) |
| PLS6 | PLS4 | `customer-pricing.set` C2 with no group and no discount; then the same again | Version 2 (C2, null, null); the second saves nothing |
| PLS7 | PLS6 | `record.versions` of `customer-pricing/{A}:{C2}`; `customer-pricing.restore-version` C2 version 1; then version 9; then version 1 with `expectedVersion` 2; `record.restore-version` of the record to version 1 | Versions 1 and 2 with actor and time; version 3 equals version 1's state (RETAIL, 5.00); `record.version-not-found` (`version`); `customer-pricing.version-conflict` (arg `version` 3); `pricing.restore-through-pricing-command` (`record`, suggestion `customer-pricing.restore-version`), nothing saved |
| PLS8 | PLS3 | `price-group.restore-version` RETAIL version 1; `record.restore-version` of `price-group/{A}:RETAIL` to version 1 | Version 3 (RETAIL, Retail); `pricing.restore-through-pricing-command` (suggestion `price-group.restore-version`) |
| PLS9 | PLS4 | Agent G, provenance naming an e-mail, sends `customer-pricing.set` C2 group DEALER; `customer-pricing.restore-version` C2 version 1; `price-group.create` WHOLESALE | The first two are at most approval-required (consequence class *Price*); the third is not classed |
| PLS10 | Shipped catalog | `GET /system/modules`; the scope catalog; the contracts generator | Module `pricing` with its About text; scope `pricing.setup` covers `price-group.*`, `price-list.*`, `customer-pricing.*`; the commands' schemas |

### PLS-2. Price lists

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS20 | G-PL-EMPTY, groups as G-PL | `price-list.create` GENERAL "General" `AllCustomers`, no currency | `price-list/{A}:GENERAL` version 1 (AllCustomers, EUR, no dates, not blocked) and `price-list-index/{A}:all-customers` version 1 [GENERAL] |
| PLS21 | PLS20 | Create PROMO (`AllCustomers`, 10–20 Nov) and GENERAL-USD (`AllCustomers`, USD) | The index is [GENERAL, GENERAL-USD, PROMO] (ordinal), version 3 |
| PLS22 | PLS20 | Create DEALER (`PriceGroup` DEALER), C1-SPECIAL (`Customer` C1), V1-LIST (`Vendor` V1) | Index records `price-group:DEALER` [DEALER], `customer:{C1}` [C1-SPECIAL], `vendor:{V1}` [V1-LIST] |
| PLS23 | PLS20 | `Customer` without `customerId`; `Customer` with `customerId` and `priceGroup`; `AllCustomers` with `vendorId`; `Vendor` without `vendorId`; unknown customer, group and vendor | `price-list.assignment-invalid` on `customerId`, `priceGroup`, `vendorId`, `vendorId`; `customer.not-found`, `price-group.not-found`, `vendor.not-found` (`vendorId`, suggestion `vendor.create`) |
| PLS24 | PLS20 | Code `general`; GENERAL again; name blank; currency SEK (not set up); end 1 Nov before start 2 Nov | `price-list.code-invalid`; `price-list.exists` (suggestion `price-list.update`); `price-list.name-required`; `currency.not-found` (`currency`, suggestion `currency.create`); `price-list.dates-invalid` (`endDate`) |
| PLS25 | PLS21 | `price-list.update` PROMO end 22 Nov; then `blocked` true; then name blank; `expectedVersion` 1; code NOPE; PROMO `blocked` true again | PROMO version 2, index unchanged; PROMO version 3 and index version 4 [GENERAL, GENERAL-USD]; `price-list.name-required`; `price-list.version-conflict` (arg `version` 3); `price-list.not-found` (`code`, suggestion `price-list.create`); the last saves nothing |
| PLS26 | PLS25 | `price-list.restore-version` PROMO version 1; then version 3; `record.restore-version` of `price-list/{A}:PROMO`; of `price-list-index/{A}:all-customers` | PROMO version 4 equals version 1 (end 20 Nov, not blocked) and the index is version 5 [GENERAL, GENERAL-USD, PROMO]; PROMO version 5 (blocked) and index version 6 [GENERAL, GENERAL-USD]; `pricing.restore-through-pricing-command` (`record`, suggestion `price-list.restore-version`); `price-list.index-not-restored` (`record`) |
| PLS27 | G-PL | `pricing.party-price-lists` for C1; for C3; for V1 | C1: C1-SPECIAL (Customer), DEALER (PriceGroup), GENERAL, GENERAL-USD, PROMO (AllCustomers). C3: the three all-customer lists. V1: V1-LIST |
| PLS28 | G-PL | `pricing.price-lists` with `assignTo` AllCustomers; with `blocked` true | GENERAL, GENERAL-USD, PROMO; none |
| PLS29 | G-PL | Read record `price-list` GENERAL; P binds `sales.price` to `pricing.price-list`; read again; read V1-LIST | `rules`: `sales.price` and `projects.time-price` (GENERAL has item and resource prices), neither bound; the notice names *Sales price* and *Time price*. Then `sales.price` is bound and the notice names *Time price*. V1-LIST: `purchase.price`, not bound |
| PLS30 | G-PL; customer C5, a natural person | `price-list.create` C5-PRICES "Prices for C5" for C5; `price-list.update` C5-PRICES name "C5 prices"; the same update with `customerId` in its payload; then C5's keys are shredded (`person-data.erase`) | Both names are sealed with C5's key in the record, its versions, the two audit records (the update's server-filled `customerId` is C5's, set from the list) and the `pricing.price-lists` row. The payload naming `customerId` is refused `contract.invalid-payload` (`customerId`, rule `server-filled`). After the erasure the names read as the erasure placeholder. The code, the prices and the index are unchanged |

### PLS-3. Prices

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS40 | PLS20 | `price-list.set-prices` GENERAL, item WIDGET, with G-PL's four W prices; then KNOB with its price | `price-list-prices/{A}:GENERAL:item:WIDGET` version 1: (0, to 30 Nov, 20.00), (0, from 1 Dec, 21.00), (10, —, 19.00), (100, —, 17.50) in that order; `…:item:KNOB` version 1 |
| PLS41 | PLS40 | WIDGET with only (0, 20.50), `expectedVersion` 1 | WIDGET version 2 holds that one price; KNOB unchanged |
| PLS42 | PLS40 | KNOB with no prices | KNOB version 2 with no prices |
| PLS43 | PLS40 | Neither, and both, of item and resource; item `NOPE`; prices −0.01 and 1.0000001; minimum quantities −1 and 0.0000001; discount 100.01; end before start; 501 prices; list `NOPE`; WIDGET with `expectedVersion` 0 | `price-list.target-invalid` (`itemNo`) twice; `item.not-found` (`itemNo`, suggestion `item.create`); `price-list.unit-price-invalid` (`prices[0].unitPrice`, `prices[1].unitPrice`); `price-list.minimum-quantity-invalid` twice; `price-list.discount-invalid` (`prices[0].discountPercent`); `price-list.price-dates-invalid` (`prices[0].endDate`); `price-list.too-many-prices` (`prices`); `price-list.not-found` (`listCode`); `price-list.version-conflict` (arg `version` 1) |
| PLS44 | PLS20 | WIDGET with (0, from 1 Nov, 20.00) and (0, 15 Nov–31 Dec, 19.00); then with (0, to 14 Nov) and (0, from 15 Nov); then with (0) and (10), no dates | First: `price-list.prices-overlap` (`prices[1]`, arg `minimumQuantity` 0). The other two are saved |
| PLS45 | G-PL | GENERAL R1 (75.00); V1-LIST R1; GENERAL R1 with minimum quantity 1; with discount 5; an unknown resource | Saved as `…:GENERAL:resource:{R1}`; `price-list.resource-not-allowed` (`resourceId`); `price-list.resource-price-invalid` (`prices[0]`) twice; `resource.not-found` (`resourceId`, suggestion `resource.create`) |
| PLS46 | PLS40, PROMO blocked | `price-list.set-prices` PROMO WIDGET (0, 21.00, 10.00) | Saved: a blocked list keeps its prices |
| PLS47 | PLS41 | `price-list.restore-prices-version` GENERAL WIDGET version 1; `record.restore-version` of `price-list-prices/{A}:GENERAL:item:WIDGET` | Version 3 equals version 1; `pricing.restore-through-pricing-command` (suggestion `price-list.restore-prices-version`) |
| PLS48 | G-PL | `pricing.prices` with `itemNo` WIDGET | Ten rows (GENERAL 4, DEALER, C1-SPECIAL, PROMO, GENERAL-USD, V1-LIST 2), each with its list, currency and version |
| PLS49 | PLS40 | The same WIDGET command again | Saves nothing; no version |
| PLS50 | PLS40 | Agent G, provenance naming a file (a vendor's price list PDF), sends `price-list.set-prices` V1-LIST WIDGET; `price-list.restore-prices-version` | Both at most approval-required (consequence class *Price*) |

### PLS-4. Line discounts on invoices, credit memos and quotes

Customer C3, posting date 25 Nov, EUR, product group as the orders givens (VAT 24 %), unless stated.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS60 | G-PL | `sales.post-invoice`: "Widget" 7 × 19.99, discount 7.50 | Line: G 139.93, `discountAmount` 10.49 (139.93 × 7.5 % = 10.49475), `amount` 129.44, VAT 31.07. Invoice net 129.44, tax 31.07, total 160.51. Journal: 1200 +160.51 (C3), 3000 −129.44, 2410 −31.07 |
| PLS61 | G-PL | "Widget" 8 × 20.00 discount 12.50; "Knob" 3 × 8.40 | Line 1: 160.00 − 20.00 = 140.00, VAT 33.60. Line 2: 25.20, VAT 6.05, no discount members. Net 165.20, tax 39.65, total 204.85 |
| PLS62 | G-PL | "Knob" 1 × 0.10, discount 5.00 | Discount 0.01 (0.005 rounds away from zero), amount 0.09, VAT 0.02, total 0.11 |
| PLS63 | G-PL | Two lines, one with discount 100; then both with 100 | The first posts with that line's amount 0.00 and VAT 0.00; the second is refused `invoice.nothing-to-post` |
| PLS64 | G-PL | A line with discount 0; the same line without a discount | Equal posted lines with no discount members; the event's JSON is byte for byte today's |
| PLS65 | G-PL | Discounts 100.01, −0.01 and 12.345 on an invoice, a standalone credit memo and a quote | `invoice.discount-invalid`, `credit-memo.discount-invalid`, `quote.discount-invalid`, each on `lines[0].discountPercent`, with arg `value` |
| PLS66 | G-PL | `sales.post-standalone-credit-memo` C3, posting 25 Nov, original `2025-0142`: "Widget" 2 × 20.00, discount 12.50 | Amount 35.00, discount 5.00, VAT 8.40, total 43.40. Journal: 1200 −43.40 (C3), 3000 +35.00, 2410 +8.40 |
| PLS67 | G-PL | `sales.create-quote` with PLS61's lines; issue and accept it; `sales.post-invoice` with no lines and its `quoteId` (crm R37) | Quoted lines as PLS61 (`discountAmount` 20.00, amount 140.00, tax 33.60). The invoice's lines, filled from the quote, carry discount 12.50 on line 1 and post PLS61's amounts |
| PLS68 | PLS61 posted | `sales.post-credit-memo` of line 1, quantity 2; then the remaining 6 | First: amount 35.00, discount 5.00, VAT 8.40, `discountPercent` 12.50; total 43.40. Second: 105.00, 15.00, 25.20 |
| PLS69 | G-PL | Every scenario of the sales, CRM, project billing and contract billing suites | Unchanged: no line carries a discount, events and records are equal as records and byte for byte in JSON |
| PLS70 | A `sales.post-invoice`, a `sales.post-standalone-credit-memo` and a `sales.create-quote` committed before PLS-4 | Each sent again after PLS-4 with its command id and body | Retries of the same commands: the first outcome is returned and nothing is written; none is refused `kernel.command-id-reused` (the canonical JSON is unchanged) |

### PLS-5. Line discounts on sales orders

Unbound unless stated; C3, MAIN, order date 25 Nov.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS80 | G-PL | `sales.create-order` W 8 × 20.00, discount 12.50 | Line `amount` 140.00, `discountAmount` 20.00; `NetTotal` 140.00 |
| PLS81 | G-PL | Discounts 100.01, −1, 12.345 | `sales.order-discount-invalid` (`lines[0].discountPercent`) |
| PLS82 | PLS80, a policy rule on `derived.netTotal` > 150.00 | The same order | The facts give `netTotal` 140.00 and `netTotalBase` 140.00; the rule does not hold |
| PLS83 | PLS80 | `sales.post-shipment` 3; then the *Invoice* prefill and post | Shipment line: unit price 20.000000, discount 12.50. Prefill: the line 3 × 20.000000, discount 12.50. Invoice: 60.00 − 7.50 = 52.50, VAT 12.60, total 65.10 |
| PLS84 | SO-1 = OR100 (C1, W 8 × 20.00) | `sales.change-order` line 1: quantity 9, no price, discount 10; then quantity 10, no price, no discount; then quantity 10, no price, discount 0 | First: 20.000000 kept (case a), 180.00 − 18.00 = 162.00. Second: the stored discount kept, 200.00 − 20.00 = 180.00. Third: no discount, 200.00 |
| PLS85 | PLS84's first change (9 × 20.000000, discount 10.00) | Change line 1 to 18.00 without a discount; then to 18.00 with discount 5 | First: case (c), a typed price comes without the stored discount: 162.00. Second: 162.00 − 8.10 = 153.90 |
| PLS86 | PLS83 | `sales.shipped-not-invoiced`; the order record; its version lines | The row shows discount 12.50; the order and version lines show 12.50 and 20.00 |
| PLS87 | PLS84, PLS85 | Re-simulate each decided command at its read versions | The same lines. PLS84's second decided command carries `discountPercent` 10.00 (taken from the stored line); PLS85's first carries 0 (none, while the stored line had 10.00) |
| PLS88 | A `sales.create-order` and a `sales.change-order` committed before PLS-5 | Each sent again after PLS-5 with its command id and body | Retries of the same commands, as PLS70 |
| PLS89 | G-PL | Every scenario of the orders suite and of price-rules | Unchanged, byte for byte |

### PLS-6. Discounts on printed documents

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS100 | PLS61 posted | Render the invoice (en) | Columns No, Description, Quantity, Unit price, Discount %, Tax rate, Amount. Line 1: 8, 20.00, 12.5%, 24%, 140.00. Line 2: 3, 8.40, empty, 24%, 25.20. Totals as today: taxable 165.20, VAT 39.65, total 204.85. Template version 3 |
| PLS101 | Any invoice or credit memo without discounts | Render | The same HTML as today for every existing fixture; `SalesDocumentLineColumnTests` (#503) pass unchanged |
| PLS102 | PLS68's first credit memo | Render | Discount 12.5%, line amount −35.00 (a credit memo's amounts are negative, as printed) |
| PLS103 | PLS100 | Render in Estonian | *Allahindlus %*, 12,5% |
| PLS104 | A company | `documents.define-template` for a sales invoice whose body uses no discount field; one that uses `line.discount_percent`; `documents.activate-template-version` of the first; a body using `line.discount` | Accepted with the warning `template.discount-not-shown` (`body`, arg `documentType`); accepted without it; accepted with the warning; `template.unknown-field` as today |

### PLS-7. Line allowances in e-invoices: canonical model and PEPPOL

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS110 | PLS61 posted | Build the e-invoice | Line 1: `NetPrice` 20.00, `NetAmount` 140.00, allowance (20.00, base 160.00, 12.50, `95`, "Discount"). Line 2: no allowances. Totals: line net 165.20, allowances 0, without VAT 165.20, VAT 39.65, payable 204.85. `EInvoiceRules`: no problem |
| PLS111 | PLS110 | Write PEPPOL BIS | Line 1: `cbc:LineExtensionAmount` 140.00; one `cac:AllowanceCharge` before `cac:Item` with, in this order, `cbc:ChargeIndicator` false, `cbc:AllowanceChargeReasonCode` 95, `cbc:AllowanceChargeReason` Discount, `cbc:MultiplierFactorNumeric` 12.50, `cbc:Amount` 20.00 and `cbc:BaseAmount` 160.00 (`currencyID` EUR); `cac:Price/cbc:PriceAmount` 20.00. The test asserts the XML itself: the XSD and Schematron tests check nothing in CI yet (#840) |
| PLS112 | An invoice and a credit memo without discounts | Build and write both formats | Byte for byte today's files |
| PLS113 | PLS68's first credit memo | Build; write PEPPOL | Canonical credit note: allowance 5.00, base 40.00, 12.50, `NetAmount` 35.00, all positive; the PEPPOL credit note writes them positive |
| PLS114 | A canonical line allowance with neither reason nor reason code | `EInvoiceRules` | BR-42 on `invoice.lines[0].allowances[0]` |
| PLS115 | PLS110's model | `Parse(Serialize(m))` in PEPPOL (N62) | Equal to `m` except `Allowances`, which the reader leaves null; `NetPrice`, `NetAmount` and the totals are equal |

### PLS-8. Line allowances in e-arve (after #84's decisions 40–49)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS116 | PLS110 | Write e-arve | Item 1: `ItemPrice` 20.00, `ItemSum` 160.00, one `Addition addCode="DSC"` (`AddContent` Discount, `AddRate` 12.50, `AddSum` 20.00), `VAT/SumBeforeVAT` 140.00, `VATSum` 33.60, `ItemTotal` 173.60. Item 2 as today. `InvoiceSum` 165.20, `TotalVATSum` 39.65, `TotalSum` 204.85, `TotalToPay` 204.85 |
| PLS117 | PLS113 | Write e-arve | Sums negative: `ItemSum` −40.00, `AddSum` −5.00, `SumBeforeVAT` −35.00, `VATSum` −8.40, `ItemTotal` −43.40; `InvoiceSum` −35.00, `TotalSum` −43.40. `ItemSum` − `AddSum` = `SumBeforeVAT` |
| PLS118 | PLS116, PLS117 | Read both back with #84's reader (N70) | Line nets 140.00 and 25.20, and 35.00 credited; the same totals; no problem. Equal to the models except `Allowances` |

### PLS-9. `sales.price` answers a discount; repricing on change

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS120 | Shipped catalog | Run the contracts generator | `sales.price-result` has `unitPrice` and `discountPercent` |
| PLS121 | G-TOY-DISC | Bind `toy.discounted`, `toy.discount-only`, `toy.discount-101` in turn; `sales.create-order` 12 Nov, C1, W 8 without a price | `toy.discounted`: 20.000000, discount 10.00, 160.00 − 16.00 = 144.00, `priceRule` toy.discounted. `toy.discount-only`: `kernel.rule-result-invalid` (problem "A discount needs a unit price."). `toy.discount-101`: problem "The discount must be from 0 to 100 percent." |
| PLS122 | `toy.discounted` bound | W 8 without a price, discount 2.00; then W 8 × 19.00 without a discount | First: 20.000000 with 2.00 (the given discount wins), 156.80. Second: not asked, no discount, 152.00 |
| PLS123 | price-rules PR18 and PR19 | PR18's change (line 1 quantity 9, no price; a new line W 2); then PR19 | Line 1 is asked again (bound, unshipped, marker set, quantity changed): 9 × 21.000000 = 189.00, `priceRule` toy.list-price. Line 2 21.000000. The provider ran twice. PR19 sends the stored price, now 21.00, in place of 20.00, and keeps the marker (case a); its second step is unchanged. **This replaces PR18's expected result and PR19's first input** |
| PLS124 | SO-n of PR10 (line 1 W 8 × 20.000000, `priceRule` toy.list-price), list now 21.00 | Change line 1, quantity 8, no price, discount 5 | Case (a): nothing that prices the line changed. 20.000000 kept with its marker, discount 5.00, 152.00. Not asked |
| PLS125 | `toy.discounted` bound; an order with line 1 W 8 rule-priced and line 2 K 2 × 9.00 discount 5 | Open the change form; save without typing; clear line 2's discount and save | Line 1's unit price and discount are empty with placeholders 20.00 and 10.00 and the marker; line 2 shows 9.00 and 5 as values. The first save sends neither for line 1 and both for line 2. The second sends line 2 with `discountPercent` 0, and line 2 has no discount |
| PLS126 | SO-n of PR10, released, 3 shipped; then `toy-price/{A}:WIDGET` = 21.00 | Change line 1 to quantity 10, no price; the same on a copy of SO-n with nothing shipped | Shipped: case (a), 20.000000 kept with its marker, 200.00, not asked. Unshipped: asked, 21.000000, 210.00 |
| PLS127 | G-TOY-DISC, `toy.by-customer` bound | `sales.create-order` 25 Nov, C1, W 8 without a price; change the customer to C2; change the order date to 1 Dec; change only the requested date | 20.000000 (160.00); asked again: 22.000000 (176.00); asked again: 23.000000 (184.00); not asked: 23.000000 kept |
| PLS128 | SO-n of PR10; then P binds `sales.price` to `built-in` | Change line 1 to quantity 9, no price | No provider is bound, so not asked: 20.000000 kept with its marker (case a), 180.00 |
| PLS129 | No binding | price-rules PR3–PR9 and PR100's property | Unchanged |

### PLS-10. Price lists price sales lines

G-PL, bound sales, EUR, MAIN, lines without a price. Read sets list only the pricing streams.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS130 | — | C3, 25 Nov, W 8 | GENERAL: 20.000000, no discount, 160.00, `priceRule` pricing.price-list. Read set: `customer-pricing/{A}:{C3}@0`, `price-list-index/{A}:customer:{C3}@0`, `price-list-index/{A}:all-customers`, the headers GENERAL, GENERAL-USD, PROMO, and `price-list-prices/{A}:GENERAL:item:WIDGET` only |
| PLS131 | — | C3, 12 Nov, W 8 | PROMO (net 18.90 beats GENERAL's 20.00): 21.000000 with 10.00; 168.00 − 16.80 = 151.20 |
| PLS132 | — | C3, 12 Nov, W 10; W 100 | W 10: PROMO 18.90 beats GENERAL's 19.00 break: 210.00 − 21.00 = 189.00. W 100: GENERAL's 17.50 beats 18.90: 1,750.00 |
| PLS133 | — | C3, 25 Nov: W 9, 9.5, 10, 99, 100 | 20.00 (180.00), 20.00 (190.00), 19.00 (190.00), 19.00 (1,881.00), 17.50 (1,750.00) |
| PLS134 | — | C3, 1 Dec: W 8; W 10 | 21.00 (168.00): the price dated from 1 Dec; 19.00 (190.00): the undated break |
| PLS135 | — | C1, 12 Nov, W 8; C1, 16 Nov, W 8 | 12 Nov: C1-SPECIAL has no W price that day, so DEALER: 18.00, 144.00 (all-customer lists not read). 16 Nov: C1-SPECIAL 16.80, 134.40 (DEALER and all-customer lists not read) |
| PLS136 | — | C1, 12 Nov, K 2 | C1-SPECIAL 9.00, 18.00: the customer's list wins over DEALER's 8.00 and GENERAL's 8.40 |
| PLS137 | — | C4, 12 Nov: W 2; K 2 | W: DEALER 18.00 with C4's standard 3.00: 36.00 − 1.08 = 34.92. K: DEALER 8.00 with discount 0: no discount, 16.00 |
| PLS138 | — | C2, 25 Nov: W 8; K 3. C2, 12 Nov: W 8 | 25 Nov: GENERAL with C2's 5.00: 160.00 − 8.00 = 152.00; 25.20 − 1.26 = 23.94. 12 Nov: PROMO with its own 10.00 (net 18.90 beats 19.00): 151.20 |
| PLS139 | Plus list ALT (all customers, W (0, 25.00, 20.00)) | C3, 25 Nov, W 8 | Net 20.00 in ALT and GENERAL; ALT has the lower code: 25.000000 with 20.00, 200.00 − 40.00 = 160.00 |
| PLS140 | PROMO blocked | C3, 12 Nov, W 8; unblock; again | GENERAL 160.00, and PROMO's header is not read (not in the index); then PROMO 151.20 |
| PLS141 | — | C3, 12 Nov, USD, W 8 | GENERAL-USD 23.000000, 184.00 USD: a list in the order currency has a candidate, so only those compete, though GENERAL (22.222222) and PROMO (net 21.00) convert lower |
| PLS142 | — | C3, USD, K 3 on 12 Nov; on 21 Nov | 9.333333 (8.40 ÷ 0.900000), 28.00 USD; 9.130435 (8.40 ÷ 0.920000), 27.39 USD. The read sets hold the USD rate |
| PLS143 | — | C2, 21 Nov, USD, K 3 | 9.130435 with 5.00: 27.39 − 1.37 = 26.02 USD |
| PLS144 | — | C3, 5 Nov, USD, K 3 (no rate yet) | No USD price and no usable EUR list: refused `sales.order-unit-price-required` (`lines[0].unitPrice`, args `item` KNOB, `rule` pricing.price-list) |
| PLS145 | — | C3, 25 Nov, B 5 | Refused `sales.order-unit-price-required` (args `item` BOLT, `rule` pricing.price-list) |
| PLS146 | — | C2, 25 Nov, W 8 × 20.00 | Not asked; no discount (the standard discount comes only with a rule price): 160.00. No pricing stream in the read set |
| PLS147 | — | C2, 25 Nov, W 8 without a price, discount 2.00 | 20.000000 from GENERAL, 2.00 given: 156.80 |
| PLS148 | SO-x = PLS138's C2 25 Nov W 8 (20.00, 5.00) | Change line 1 to quantity 10, no price; then quantity 10, no price, discount 0; then quantity 12 × 19.00 | 19.000000 with 5.00: 180.50. Then case (a): 19.000000, no discount, 190.00. Then the stored price sent: case (a), no discount, 228.00 |
| PLS149 | SO-y: C3 25 Nov W 8 × 20.00 typed | Change line 1 to quantity 100, no price | Case (a): 20.000000 kept (no marker), 2,000.00 |
| PLS150 | PLS130 on PostgreSQL, decided, not committed | `price-list.set-prices` GENERAL WIDGET with (0, to 30 Nov, 20.50) commits first | The order conflicts on `price-list-prices/{A}:GENERAL:item:WIDGET` and reruns: 20.500000, 164.00 |
| PLS151 | G-PL, no binding | C3, 25 Nov, W 8 without a price | Refused `sales.order-unit-price-required` without `rule`; no pricing stream read |
| PLS152 | G-CO, both bound | `sales.create-order` in B: C1, 25 Nov, W 8 without a price | Refused `sales.order-unit-price-required` (`rule` pricing.price-list); no record of A is read |
| PLS153 | PLS130 | Simulate, then execute | The same decided command (`unitPrice` 20.000000, `priceRule` pricing.price-list), events and read set; the simulation writes nothing |
| PLS154 | SO-w: C2, 25 Nov, W 8 (20.000000 with 5.00, 152.00), released | Ship 3 and invoice them from the prefill; change line 1 to quantity 10, no price; ship 7 and invoice them | First invoice: 60.00 − 3.00 = 57.00, VAT 13.68. The change keeps 20.000000 with 5.00 (3 shipped): 200.00 − 10.00 = 190.00. Second invoice: 140.00 − 7.00 = 133.00, VAT 31.92. Invoiced 190.00, the line's amount. Repriced at the 19.00 break, the line would be 180.50 and its invoices 183.35 |
| PLS155 | SO-z: C3, 25 Nov, W 8 (GENERAL 20.000000, 160.00) | Change the customer to C1, lines without a price; then the order date to 1 Dec | Asked again: C1-SPECIAL 16.800000, 134.40. Asked again: C1-SPECIAL has no W price on 1 Dec, so DEALER 18.000000, 144.00 |
| PLS156 | SO-y as created (before PLS149's change) | Change the customer to C1, the line without a price | Case (a): 20.000000 kept (no marker), 160.00 |

### PLS-11. Price lists price purchase lines

G-PL, bound purchase, V1, MAIN, order date 12 Nov, lines without a price.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS160 | — | W 5 | 11.400000 (12.00 less 5.00 %), 57.00, `priceRule` pricing.price-list. Read set: `price-list-index/{A}:vendor:{V1}`, `price-list/{A}:V1-LIST`, `price-list-prices/{A}:V1-LIST:item:WIDGET` |
| PLS161 | — | W 50 | 10.925000, 546.25 |
| PLS162 | — | K 2 | V1-LIST has no K: the built-in 7.500000, 15.00, `priceRule` pricing.price-list |
| PLS163 | — | V2, USD, W 5 | V2 has no list: 14.111111 (the built-in), 70.56 USD |
| PLS164 | — | V1, USD, W 5 | V1-LIST converted: 13.333333, less 5.00 %: 12.666666; 63.33 USD |
| PLS165 | — | W 5 × 12.00 | Not asked; 12.000000 |
| PLS166 | Bound sales and purchase | PLS130's sales order; a purchase order V1 MAIN K 2 | The sales order reads no `vendor:` index (160.00 from GENERAL). The purchase order reads V1's index only and takes the built-in 7.500000, never GENERAL's 8.40 |

### PLS-12. The time price rule

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS170 | Shipped catalog | `GET /system/modules`; the contracts generator | `projects.time-price` (module projects, provider `built-in`); schemas `projects.time-price-request` and `-result` |
| PLS171 | G-PL, no binding | `project-entry.record-time` P1, R1 8 h on 12 Nov; R2 8 h | R1: unit price 80.00, value 640.00, cost 240.00. R2: 60.00, 480.00, cost 204.00. `priceRule` left out (null). Read sets gain `rule-binding/{A}:projects.time-price@0`; everything else as today |
| PLS172 | G-TOY-TIME bound | R1 8 h | `kernel.rule-result-invalid` (slot `projects.time-price`, problem "The unit price must be 0 or more."); nothing written |
| PLS173 | No binding | Every scenario of the services suite | Unchanged, except for the read set member of PLS171 |

### PLS-13. Price lists price hours

G-PL, bound time, project P1 (customer C1).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PLS180 | — | R1 8 h on 12 Nov; on 16 Nov | 12 Nov: C1-SPECIAL's R1 price starts 15 Nov, DEALER has none, GENERAL 75.00: value 600.00, cost 240.00, `priceRule` pricing.price-list. 16 Nov: C1-SPECIAL 72.00, 576.00 |
| PLS181 | — | R2 8 h on 16 Nov | The project's 60.00: 480.00, `priceRule` pricing.price-list. No pricing record is read |
| PLS182 | GENERAL-USD has R1 (0, 90.00) | R1 8 h on 12 Nov | GENERAL 75.00: a list in another currency never prices time |
| PLS183 | Project P3 for C3, no resource prices | R1 8 h on 12 Nov | GENERAL 75.00, 600.00 |
| PLS184 | PLS180's 12 Nov entry approved | `project.invoice-time-and-expenses` P1 (as services J32) | The invoice line takes 8 × 75.00 = 600.00 from the entry, as today |

## Invariants (property-tested)

Over random G-PL-like states (lists at every level, in base and foreign currencies, with random dates, breaks,
discounts and blocks; customers with and without groups and standard discounts; rates with gaps), random order,
invoice, credit memo, quote and time commands, random bindings, and currencies with 0, 2 and 3 decimals:

| # | Property |
| --- | --- |
| PLS300 | **No binding, no change.** With no binding, every order, invoice, credit memo, quote and time entry whose lines carry no discount decides exactly as today: prices, amounts, refusals, and the canonical JSON of commands, events and records byte for byte. Read sets differ only by `rule-binding/{company}:projects.time-price@0` on time entries. A command sent before an increment keeps its fingerprint after it |
| PLS301 | **Line arithmetic.** Every line computed by `SalesLineAmounts` (sales order, invoice, standalone credit memo and quote lines) has G = round(q × p), `discountAmount` = round(G × r ÷ 100), `amount` = G − `discountAmount` and 0 ≤ `discountAmount` ≤ G; its discount members are null exactly when r is null or 0. Lines of a credit memo of an invoice take shares instead (PLS306) |
| PLS302 | **Explicit wins.** A line with a `unitPrice` never asks a provider (PR101); a line with a `discountPercent` commits with it whatever the rule answers |
| PLS303 | **Resolution.** `pricing.price-list`'s sales answer equals a brute-force model of decision 5 (levels, usability, candidates, dates, currency preference, exact comparison, code ties, conversion); its purchase and time answers equal the models of decisions 9 and 10 |
| PLS304 | **Only what is needed is read.** No record of a level after the deciding one is in the read set, nor any blocked list's header or prices; every record the provider read is in it |
| PLS305 | **Repricing.** An existing line that gives no price is asked again exactly when its item, location or the order currency changed, or when it has a marker, nothing of it is shipped, a provider is bound and its quantity, the customer or the order date changed. Otherwise it keeps its price, its marker and, unless one is given, its discount |
| PLS306 | **Credit memos.** Any sequence of partial credits of an invoice ends with credited `amount`, `taxAmount` and `discountAmount` equal to the invoice's, to the unit, and no take is negative |
| PLS307 | **Order totals.** `NetTotal` = Σ line amounts = the facts' `netTotal` (POT-P1 with discounts) |
| PLS308 | **Simulate is execute; replay is stable.** For every Pricing command and every priced order or time entry. Re-simulating a decided order command at its read versions keeps prices and discounts (only `priceRule` may clear, PR104) |
| PLS309 | **Companies are independent.** No record of company A changes a price, discount or refusal in company B |
| PLS310 | **Versions.** Every change of a Pricing record adds exactly one version; a set-back to version v gives v's state; no state holds a version number; a list's assignment and currency are the same in all its versions; the generic `record.restore-version` never changes a Pricing record |
| PLS311 | **Index.** After every command, each index record lists exactly the codes of its assignment's unblocked lists, in ordinal order |
| PLS312 | **E-invoices agree with the posting.** For every posted invoice and credit memo: BR-CO-10, BR-CO-13, BR-x-08 and BR-42 hold; Σ `NetAmount` = Net; the VAT breakdown equals the posted tax lines; files without discounts are today's |
| PLS313 | **E-invoice line arithmetic.** For every e-invoice line from a line computed by `SalesLineAmounts`: `NetAmount` + Σ allowance amounts = round(`Quantity` × `NetPrice`), and a discount allowance's amount = round(base × percent ÷ 100). The written PEPPOL line (`InvoicedQuantity`, `PriceAmount`, allowances, `LineExtensionAmount`) satisfies the same equations |
| PLS314 | **Purchase.** A line priced by `pricing.price-list` has round6(p′ × (100 − d) ÷ 100) of a usable price of the vendor, or the built-in answer |
| PLS315 | **Time.** With a project price for the resource, the time price is that price whatever the lists |

## Increments

Each is one PR of one to three hours, with its scenarios, its part of the invariants, the generated contracts and its
`docs/system` pages.

| # | Increment | Projects | Scenarios | Depends on | Hours |
| --- | --- | --- | --- | --- | --- |
| PLS-1 | Pricing module, price groups, customer pricing: records, commands, set-backs and the generic-restore guard, errors, customer extension, views, scope `pricing.setup`, skill stub | Pricing (new), Host, Architecture.Tests | PLS1–PLS10, PLS310 | — | 2–3 |
| PLS-2 | Price list headers, index records of unblocked lists, set-back, list reads and views, `rules` and the notice, the sealed name | Pricing | PLS20–PLS30, PLS310, PLS311 | PLS-1 | 2–3 |
| PLS-3 | Prices: `price-list.set-prices` per item or resource, overlaps, resources, set-back, prices reads, item and resource related lists | Pricing | PLS40–PLS50, PLS310 | PLS-2 | 2–3 |
| PLS-4 | Line discount on invoices, standalone credit memos and quotes; `SalesLineAmounts`; credit memo shares; the quote's invoice; JSON left out while null | Sales, Crm | PLS60–PLS70, PLS301, PLS306 | — | 2–3 |
| PLS-5 | Line discount on sales orders: the discount follows the price and the decided command carries it, facts, shipment lines, the *Invoice* prefill | Orders | PLS80–PLS89, PLS307 | PLS-4 | 2–3 |
| PLS-6 | Discount column on documents, layout version 3, company template warning | Documents | PLS100–PLS104 | PLS-4 | 1–2 |
| PLS-7 | Line allowances in e-invoices: canonical model, builder, BR-42, PEPPOL writer | EInvoicing, Localization.EU | PLS110–PLS115, PLS312, PLS313 | PLS-6 | 2–3 |
| PLS-8 | Line allowances in the e-arve writer | Localization.EE | PLS116–PLS118 | PLS-7; #84's implementation of channel-seams decisions 40–49 | 1–2 |
| PLS-9 | `sales.price` answers a discount; case (a) amended; the change form and the discount placeholder | Orders, web | PLS120–PLS129, PLS305 | PLS-5; #836 | 2–3 |
| PLS-10 | `pricing.price-list` on `sales.price` | Pricing | PLS130–PLS156, PLS303, PLS304 | PLS-3, PLS-9 | 2–3 |
| PLS-11 | `pricing.price-list` on `purchase.price` | Pricing | PLS160–PLS166, PLS314 | PLS-3 | 1–2 |
| PLS-12 | `projects.time-price` slot and the time entry marker | Projects | PLS170–PLS173 | — | 1–2 |
| PLS-13 | `pricing.price-list` on `projects.time-price` | Pricing | PLS180–PLS184, PLS315 | PLS-3, PLS-12 | 1–2 |

PLS-1, PLS-4 and PLS-12 can start in parallel. PLS300, PLS302, PLS308 and PLS309 grow with each increment that touches
them.

**Approved tests that change** (process.md, *Approved tests*; the implementing PR needs `villem-approved`):
- PLS-1: `tests/NewDay.Architecture.Tests/CountryNeutralityTests.cs` (`CoreAssemblies` gains Pricing).
- PLS-2: `CompanyArchiveArchitectureTests.cs` gains `NewDay.Modules.Pricing:pricing.read` (reads only).
- PLS-7 and PLS-8: the round trips N62 and N70 of slice-3/e-invoicing leave line allowances out of the comparison.
- PLS-9: price-rules PR18 and PR19 (PLS123).
- PLS-12: the System page catalog lists (price-rules PR1, rule-bindings §6) gain `projects.time-price`, and PLS-10,
  PLS-11 and PLS-13 add `pricing.price-list` to three slots. Time entry tests that compare read sets exactly gain the
  binding stream.

## Changes to other specs

- **price-rules.md.**
  - Decision 4, case (a) for sales gains: "and, for a line that gives no price, whose stored line has a `priceRule`,
    of which nothing is shipped, while a provider is bound: its quantity, the customer and the order date are
    unchanged" (decision 8).
  - `SalesPriceAnswer` gains `DiscountPercent`; *Checks* gain three problems. PR18's expected result and PR19's first
    input become PLS123's.
  - *Known limits*: "Prices are fixed when a line is entered" (line 632) gains "except that a bound, rule-priced,
    unshipped line is priced again when its quantity, the customer or the order date changes (price-lists decision 8)";
    "No units of measure, discounts or price notes" becomes "No units of measure or price notes".
  - *Not in this spec*: the price-list module and line discounts point here.
- **orders.md.** Sales order lines (O2) gain `discountPercent` and `discountAmount`; `amount` is net of the discount;
  shipment lines and the *Invoice* prefill carry the discount; *Errors* gain `sales.order-discount-invalid`. "Also not
  included: … discounts on order lines" and decision 13's price-list note point here.
- **policy-order-totals.md.** `netTotal` is the sum of the line amounts after line discounts (`SalesLineAmounts`).
- **slice-3/services.md.** Decision 6 ("Prices fixed at recording") stands; the price comes from `projects.time-price`.
  "Not in this slice: price lists" points here.
- **slice-2/crm.md.** §5 (line 99): a quote line's amount is its net, round(q × p) less round(round(q × p) × r ÷ 100).
  Quote lines gain `discountPercent`; the invoice of an accepted quote carries it; `quote.discount-invalid`.
- **standalone-credit-memos.md.** The sales standalone credit memo's lines (`SalesLine`) carry `discountPercent`; their
  amounts are net of it; `credit-memo.discount-invalid`.
- **slice-2/documents.md.** The discount column, `SalesDocumentLayout.Version` 3, the data contract members and the
  `template.discount-not-shown` warning.
- **slice-3/e-invoicing.md.** Line allowances and BR-42. **Round-trip limits:** N62 (PEPPOL) and N70 (e-arve) hold for
  models with line allowances only on every other field: the readers leave `Allowances` null. N70 with allowances
  needs #84's reader (decision 40 of channel-seams). The e-arve writer's `ItemSum` is the line before discounts
  (PLS-8).
- **sales-invoice-drafts.md.** Drafts store `SalesLine`, so their lines carry `discountPercent`.
- **rule-bindings.md §6.** The catalog gains `projects.time-price` and lists `pricing.price-list` on three slots.
- **docs/system.** New `components/Modules.Pricing.md`; updates to `Modules.Orders.md`, `Modules.Sales.md`
  (`SalesLineAmounts`; `SalesLineCheck.Amount` is the net and `DiscountAmount` is new, while `SalesLineChecks.Check`
  keeps its signature), `Modules.Crm.md`, `Modules.Projects.md`, `Modules.Documents.md`, `Modules.EInvoicing.md`,
  `Localization.EU.md`, `Localization.EE.md`, `Host.md` (scope), `Web.md`, and the generated reference.

## Known limits

- **Lists need a binding.** A company that creates lists but binds nothing gets no prices from them; the list page says
  so (PLS29).
- **Only order lines and project hours get list prices** (*For Villem*). A direct invoice, a quote or a standalone
  credit memo is priced by whoever writes it.
- **A typed price gets no standard discount** (PLS146): the rule is not asked for a line with a price (PR101).
- **Repricing stops at the first shipment.** A partly shipped line keeps its price and discount, even when its
  quantity grows past a break (PLS154).
- **A change can refuse a line.** When the new customer or date has no price for a rule-priced line, the change is
  refused `sales.order-unit-price-required`, and the person gives a price.
- **A discount typed on a rule-priced line** is replaced by the rule's when the line is priced again, unless the change
  gives it again.
- **Quantity breaks look at one line's quantity,** not the order's total of the item. A purchase line keeps its price on
  a change (price-rules purchase case a), so purchase breaks apply when a line is entered.
- **Validity is by order date** (time entries: the day worked), not the requested or shipment date.
- **The most specific level wins** even when a less specific list is cheaper (decision 5).
- **Currency.** A list in a third currency never applies; a base-currency list needs a rate on the order date.
- **The marker names the provider, not the list.** The read set of the audit record names the list and its version.
- **e-arve files show no discount until PLS-8,** which waits for #84; the PDF inside them does.
- **Company templates are warned, not forced,** to show discounts (PLS104).
- **Codes are not sealed.** A list's code is part of keys. Only a customer list's name is sealed; a vendor list named
  after a natural-person vendor is not (decision 16).
- **Partial credit lines** can differ by a cent between quantity × price − allowances and the line net, as today
  without discounts; PLS301 and PLS313 leave them out.

## Not in this spec

- The invoice (document) discount: #844.
- Units of measure, item variants, prices including VAT (retail lists for consumers).
- Prices by resource role (rate cards); contract line prices and indexation; project fixed prices.
- Cumulative or mixed-item quantity breaks, volume rebates, campaigns as their own records (a dated list does it).
- Discounts on purchase lines and purchase invoices (decision 9); payment (cash) discounts (settlements).
- Separate discount accounts (decision 12).
- Repricing existing lines when a list changes; bulk changes ("all prices +5 %"), copying a list and file import as
  commands (an agent reads and sends one `price-list.set-prices` per item).
- A read that previews a price without a command (price-rules decision 10).
- The customer's own currency (#60) and price lists in the demo company.

## Not verified

- **e-arve 1.2:** the names, order and required members of `Addition` (`AddContent`, `AddRate`, `AddSum`) and its place
  in `ItemEntry`; the sign of `AddSum` on credit notes; the language of `AddContent`; and what `InvoiceSum` means when
  lines carry discounts (the sum of the nets, as we write it, or of `ItemSum`). Check against the schema and the
  operator's validator before PLS-8.
- **PEPPOL BIS 3:** the position of `cac:AllowanceCharge` in `cac:InvoiceLine` and `cac:CreditNoteLine`; the rules that
  an allowance's amount equals base × percent ÷ 100 (R040) and that the line net equals quantity × price − allowances
  (R120), with their rounding tolerances; whether `MultiplierFactorNumeric` may carry 2 decimals.
- **EN 16931:** BR-42 as the line allowance reason rule; reason code 95 (UNCL 5189) as "Discount".
- **Law:** VAT Directive Art. 79(b) and Art. 226(8) as cited in decision 7 (KMS §37(7) is Verified in design doc part 2).
