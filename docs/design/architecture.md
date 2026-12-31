# New Day ERP — Architecture (v0.1)

*Part 1 of 5 of the [design doc](README.md).*

5 Nov 2026 · Villem · Draft for team review

## Purpose and principles

New Day ERP is an ERP where agents do the routine work and people supervise. The code lives in this repository. It has standard modules, a strict accounting core, and an extension model that partners can build on. It is an international product with a country-neutral core; each country is a localization module. The first market is Estonian SMBs, many of them currently on Directo: service businesses, resellers, and manufacturers with their own warehouse.

Seven rules drive every design decision:

1. **Commands, not table writes.** Every state change is a typed command. Nobody writes rows directly: not agents, not the UI, not extensions.
2. **The core is deterministic.** Posting, costing and period close are plain code with hard invariants. No LLM decides a ledger entry.
3. **Everything can be simulated.** Any command, or chain of commands, can run as a dry run and return its effects before it is committed. The one exception is the invoice number, which a simulation reads as a hint without the series lock.
4. **Corrections by reversal only.** Posted entries are immutable. Every posting and settlement command has a compensating command. Master data and settings keep a version history and can be set back.
5. **One contract, many clients.** The UI, the REST API and the agent tools (MCP) are all generated from the same command definitions.
6. **Same contract, different trust level.** Our own modules use exactly the same hooks and contracts as partner extensions. They run in-process as trusted .NET code, while partner code runs sandboxed in WebAssembly.
7. **Country-neutral core, localizations as modules.** The core knows no country. Tax, e-invoicing, statutory returns, payment references, registry lookups, bank connections, charts of accounts and holidays are extension points. Each country's rules ship as a localization module with its own version and release cycle, built on the same hooks as every other module. Estonia is the first.

**Core and localizations.** What the core provides and what a localization module supplies, with Estonia as the example:

| Area | Core (every country) | Localization module (Estonia) |
| --- | --- | --- |
| Tax | Tax categories, dated rates, tax date and tax point rules, reverse charge, tax periods with open / filed / amended states, amendments | Estonian rates, EMTA transaction type codes, tax point defaults |
| Tax returns | Returns as projections over tax lines, every cell explainable; filing channels as provider slots | KMD with INF, the 2027 data-based return over X-tee |
| E-invoicing | One document model on EN 16931 business terms; format and channel providers | e-arve 1.2 through RIK |
| EU | VIES VAT check, Peppol UBL (EN 16931) in an EU module shared by every EU localization | — |
| Payment references | Reference on invoices and bank matching; ISO 11649 (RF) in the core | Estonian 7-3-1 reference numbers |
| Registry lookup | Company lookup as a provider slot | Business Register (free endpoint) |
| Banking | ISO 20022 camt.053 in, pain.001 out | Direct bank connections later (LHV, Swedbank, SEB) |
| Statutory reporting | Reporting framework, XBRL output, account-to-taxonomy mapping as data | et-gaap taxonomy and mapping |
| Setup data | Country packs are applied to a new company in full, as one reviewed plan. A newer pack version is applied to an existing company in two parts: the steps that only create what the company lacks run automatically as the system, audited, with a notice to the company's admins; the steps that change existing data wait as Needs confirmation until a person applies them after the simulation. Every step declares its kind, and the kernel refuses an automatic step that would change existing data, post or draw a number (Villem, 4 Dec 2026, #505) | Chart of accounts, VAT setup, posting groups, document templates, public holidays |
| Language | Translations independent of country; English is the base language | Estonian translation |

The core never references a country: an architecture test fails the build if core projects mention a country code, authority or format. Localization modules are first-party trusted .NET modules, packaged and versioned separately from the core.

## Technology choice

**Recommendation: C# on .NET (current LTS) for the whole core, with PostgreSQL.** Rust stays an option later for one narrow hot path. WebAssembly extensions run through Extism inside the .NET process, so year one needs no Rust.

| Factor | C# / .NET | Rust |
| --- | --- | --- |
| Money type | Built-in 128-bit `decimal` | `rust_decimal` crate |
| Team ramp-up from AL | Short: similar syntax, same Microsoft toolchain | Long: ownership model, slower iteration |
| Code generation (commands to API, MCP, UI schema) | Roslyn source generators | Procedural macros, harder to write |
| Event sourcing, Postgres | Npgsql, Marten, EF Core | sqlx, fewer ERP-style libraries |
| MCP | Official C# SDK | Community SDKs |
| Hiring in Estonia | Large .NET pool | Small pool |
| Raw performance and memory safety | Good enough for SMB ERP volumes | Best |

An ERP's bottlenecks are correctness and how fast the team can build, not CPU. C# wins on both for this team.

**Stack**

- **Core:** .NET, ASP.NET Core, a hand-written command bus, nullable reference types and warnings as errors.
- **Storage:** PostgreSQL 17+. Documents, postings and settlements are event-sourced. Master data and settings are versioned tables with a change log. Events, projections and ledger rows commit in one transaction.
- **Ledger invariants:** enforced twice, in code and with database constraints (balanced entries, immutable rows).
- **Contracts:** commands and events defined as C# records. Source generators emit JSON Schema, REST endpoints, MCP tools and UI form metadata from them.
- **Extensions:** WebAssembly plugins from day one, run inside the kernel process through Extism (Wasmtime underneath). Integrations that need outside I/O are separate services.
- **UI:** a TypeScript web app driven by schema metadata, plus a separate scanner app for the warehouse.

## System overview

```mermaid
%%{init: {"flowchart": {"wrappingWidth": 640}}}%%
flowchart TB
    WEB["Web UI<br/>inbox, grid"] --> CON
    SCAN["Scanner app<br/>warehouse"] --> CON
    AG["Our agents<br/>order intake, AP"] --> CON
    MCP["MCP clients<br/>Claude, Copilot"] --> CON
    INT["Integrations<br/>bank, e-invoice"] --> CON
    CON["Generated contract: REST, MCP tools, simulate, explain, query<br/>One definition per command produces the API, the agent tool and the UI schema"]
    CON --> KERNEL
    subgraph KERNEL["Kernel: every change is a command"]
        direction TB
        subgraph PIPE[" "]
            direction LR
            AUTH["Authorize<br/>identity, rights"] --> POL["Policy<br/>auto or approve"] --> HAND["Handler<br/>state in, events"] --> COM["Commit<br/>or simulate"] --> OUT["Outbox<br/>to subscribers"]
        end
        subgraph MODULES["Same hooks for our modules and partner apps. Partner apps run as sandboxed WebAssembly plugins"]
            direction LR
            SALES["Sales"] ~~~ PURCH["Purchasing"] ~~~ INV["Inventory"] ~~~ VAT["Estonia VAT"] ~~~ PARTNER["Partner apps"]
        end
        PIPE ~~~ MODULES
    end
    style PIPE fill:none,stroke:none
    KERNEL -->|"events and ledger rows in one transaction"| DB[("PostgreSQL<br/>event store, ledger tables, projections, evidence files")]
```

*Figure: every client goes through one command pipeline.*

People, agents and integrations all reach the system through one generated contract, and every change goes through the same kernel pipeline. Modules plug into that pipeline. They are never called directly.

## Kernel: commands, events, ledger

The kernel is a single process that takes commands, checks them, turns them into events, and commits them atomically to PostgreSQL. It contains no business modules, only the machinery they run on.

**A command, as a module author writes it**

```csharp
[Command("sales.post-invoice", Reversal = "sales.cancel-posted-invoice")]
public sealed record PostSalesInvoice(DocumentId Invoice, DateOnly PostingDate)
    : ICommand<PostedInvoiceResult>;

public sealed class PostSalesInvoiceHandler : ICommandHandler<PostSalesInvoice>
{
    public Result<Events> Handle(PostSalesInvoice cmd, IReadContext ctx) { /* pure: state in, events out */ }
}
```

Handlers are pure. They read state through `IReadContext` and return events or a typed error. They never call I/O, so the same handler serves both simulate and commit.

**Command lifecycle**

1. **Receive:** from the UI, REST, MCP or an extension. The payload is validated against the generated schema.
2. **Authorize:** identity (human, agent or service) plus permissions on this command type and these records.
3. **Policy:** thresholds and rules decide auto-run, approval needed, or deny (see Policies).
4. **Execute:** the handler returns events or typed errors with codes, fields and a suggested fix.
5. **Simulate or commit:** both run the same code: the snapshot, hooks, policy, handler, and the phase-2 transaction with its read-set check and writes. The one exception is the invoice number: a simulation reads the next number as a hint, without the series lock. A simulation then runs the deferred checks (SET CONSTRAINTS ALL IMMEDIATE, so an unbalanced entry is refused as at COMMIT) and rolls back, returning the events and projected effects. A commit commits.
6. **Publish:** outbox events reach subscribers (extensions, agents, integrations) at least once, with idempotency keys.

**Ledger**

One universal journal and a stock ledger, both append-only and written only by posting events. Every line carries the command ID that caused it. The full design is in Ledger and inventory.

**Concurrency and consistency**

- Everything lives in one PostgreSQL database per tenant. A command touching a document, the G/L and the stock ledger commits in one ACID transaction, with no distributed transactions.
- Phase 1 reads from one consistent snapshot and records what it read, row by row rather than whole streams. Read-mostly data such as exchange rates, periods and settings invalidates a command only if the specific value it used has changed.
- Posting never decides valuation. It records quantity with a provisional cost (the item and location's moving average), under a short lock per item and location in phase 2. The costing engine assigns the actual cost afterwards and never writes the rows postings lock (see Costing), so two shipments of the same item never fight over the same cost layers and costing never waits for or delays a shipment.
- Stock checks are conditional updates in phase 2, so two sales of the last unit can't both commit.
- Sync reactors return the projection writes they want, and the kernel applies them in phase 2. Nothing outside the kernel writes rows.
- Invoice numbers are drawn inside the phase-2 transaction under the series lock, taken with the other locks before the first write, so a retried command never burns a number. One series holds its lock for about two round trips plus COMMIT: about 600 invoices/s locally, 249–285 on Azure Database for PostgreSQL D2ds\_v5; a tenant that needs more gets a series per writer. Simulate shows the next number only as a hint. It reads it without taking the series lock, so a simulate never waits for or delays a posting.
- Projections that commands validate against (stock on hand, credit used) update synchronously. Reporting projections update asynchronously and can be rebuilt from events.
- Point-in-time reads ("the balance sheet as it stood at the close of March, before corrections") come from event history.

## Ledger and inventory

Every posting that involves money goes into one universal journal. Quantities go into a separate stock ledger. Customer, vendor and item views are filters on the journal, so they can never drift away from the G/L.

| Structure | Holds | Written by |
| --- | --- | --- |
| Universal journal | Every value line: account, amounts, customer or vendor, item, location, dimensions, source document, command | Posting events only, append-only |
| Stock ledger | Every quantity movement: item, location, bin, lot, serial, quantity | Posting events only, append-only |
| Cost layers | Inbound quantities and their cost, consumed by outbound movements | The costing engine (see Costing) |
| Settlements | Payments applied to invoices, credit memos applied to invoices | Append-only. Open balances are calculated from them |

**Journal line**

```
journal_line
  id, journal_entry_id            -- entry = balancing unit (sums to zero)
  company, ledger                 -- ledger column reserved for parallel accounting
  posting_date, vat_date, period
  account, amount_lcy, amount_fcy, currency, exchange_rate
  quantity, uom
  customer_id | vendor_id
  item_id, location_id, stock_movement_id
  global_dim_1 .. global_dim_4, dimension_set_id
  source_document, command_id, event_id
  reverses_line_id
```

**Decisions**

| Topic | Rule |
| --- | --- |
| Balance | Lines are written only through one posting function. A check at commit time refuses any entry that doesn't sum to zero |
| Dimensions | As in BC: four global dimensions as columns on the journal (BC has two), all other dimensions in a dimension set (`dimension_set_id`). Mandatory-dimension rules are validators |
| Amounts | The euro amount, the document-currency amount, the currency and the rate are on every line. Amounts are stored at currency precision, unit costs at 6 decimals. Rounding differences post to a rounding account |
| VAT date | A field of its own, separate from the posting date. Which date drives the KMD for sales, purchases, prepayments and reverse charge is set in the Estonian compliance spec |
| Periods | Three states: open; soft-closed (only listed commands, run by listed roles); closed |
| Correcting a closed period | The G/L reversal posts in the first open period and is linked to the original. It keeps the original VAT date, so a change that touches a filed VAT period raises vat.amend-return for that period (KMS §27(5)). Credit notes (§29(7)) and late purchase invoices (§31(9)) are the exceptions and go into the current VAT period |
| Parallel ledgers | The `ledger` column exists from day one. The feature itself comes later |
| Settlement | Append-only settlement records. Payment discounts, exchange-rate differences and small rounding write-offs post their own lines. Bank import matches payments by reference number |
| Numbering | Invoice numbers are gapless and sequential per series, assigned at commit. Journal IDs don't need to be gapless |

**Multi-currency, from the start**

- Every foreign-currency line stores both amounts and the rate used. Daily rates are imported from the ECB reference rates.
- Period-end revaluation is a command. It revalues open receivables, open payables and foreign-currency bank accounts at the closing rate, posts one revaluation line per open item, and books the difference to unrealized gain and loss accounts.
- When an item is settled, the realized gain or loss is the difference between the original rate and the settlement rate, minus any unrealized amount already booked.
- Revaluation can be simulated before it posts, like any other command.

**Lots, serials and bins, from the start**

- Each item has a tracking setting: none, lot, serial, or lot and serial. A tracked item needs its tracking on every movement.
- Lots carry an expiry date and attributes, so picking can follow FEFO (first expired, first out).
- A serial has a quantity of one and is in one place at a time.
- Bin moves (put-away, pick, bin-to-bin) are stock ledger movements with no value change, so they never touch the journal.

## Costing

Each item is valued with one of four methods, chosen per item. Every cost traces back to the receipts, charges and production orders it came from. Costs are corrected by appending adjustment lines, never by rewriting entries already posted.

| Method | Cost of an outbound movement | Typical use |
| --- | --- | --- |
| FIFO | The oldest remaining inbound layer | Resale, perishable goods |
| Moving average | The average of stock on hand, recalculated with every receipt | Resale, purchased components |
| Specific | The cost of the chosen lot or serial | Serialized equipment, high-value lots |
| Standard | A cost set in advance. Differences post to variance accounts | Manufactured items with stable BOMs |

There is no LIFO, because IFRS doesn't allow it. Changing an item's method is a revaluation command, not a settings change.

**Cost elements**

Every cost layer keeps its value split by cost element, and cost of goods sold splits the same way. The default list is material, landed cost, material overhead, labour, machine, manufacturing overhead and subcontracting. Each tenant can change the list, and each element maps to G/L accounts.

**Decisions**

| Topic | Rule |
| --- | --- |
| Received, not invoiced | The receipt posts the purchase order's expected cost against a goods-received-not-invoiced account. The invoice replaces it with the actual cost. Shipments not yet invoiced use a matching shipped-not-invoiced account |
| Landed costs | Freight, customs and broker invoices are assigned to receipts by value, weight, volume or quantity, even weeks later and in another currency. An optional estimate on the purchase order posts as expected cost |
| Foreign-currency purchases | Inventory cost uses the invoice's exchange rate, or the prepayment's rate when the order was prepaid. Later payment differences are exchange gains or losses, never inventory cost |
| Negative stock | Not allowed, and there is no setting to allow it. A provisional receipt covers goods that arrive before their paperwork: it posts the quantity at the last known cost, and the invoice settles it |
| Backdating | Inbound movements can be backdated within an open period. Cost adjustment then recalculates the movements that follow |
| Cost adjustment | A background command, queued per item and location. It follows only the movements that consumed the changed cost and appends adjustment lines. Adjustments post on the original date if that period is open, otherwise in the first open period. They post grouped by dimension set and party (customer or vendor) within each item and location batch, not as one net entry per batch, so COGS per customer, project and dimension is right in the journal and in reports; each shipment's exact cost stays in the append-only consumption records. Affected items show "cost pending", and month-end close is blocked until it clears. Pending adjustments are batched per item and location, in dependency order. Target: 50,000 movements of one item and location adjusted in under a minute (spike: 2.0 s locally, 3.9–4.1 s on Azure). "Cost pending" is derived, never written: an item and location has cost pending while its stock stream version is past the version costing has reached. A batch's command id comes from its item, location and version range, and a batch that does not start where costing stands is refused, so running cost adjustment twice changes nothing |
| Provisional cost and the costing worker | Posting records quantity and a provisional cost (the item and location's moving average) under a short lock on the item and location. The costing engine assigns actual cost afterwards and appends adjustment lines. It writes only its own state (layers, consumptions, its position per item and location) and never the rows postings lock. Value on hand = provisional value + costing adjustments = the open layers. A partial take from a layer is valued from the layer's remaining value and quantity, and the take that empties a layer gets exactly what is left, so costs do not depend on how the worker batches |
| Overhead | Overhead rules with a basis: per work center hour, a percentage of material cost, or a fixed amount per unit. The same rules apply when standards are rolled up and when actual cost posts |
| Standard cost | A roll-up command builds standards from the BOM, the routing and the overhead rules. Standards are versioned with an effective date, and activating a version revalues stock on hand. Variances post by type: purchase price, material usage, capacity usage, overhead, subcontracting |
| Actual-cost production | Output is valued at the order's real total of consumption, capacity and overhead. Partial outputs settle continuously: each output takes its share of the order's cost to date and is adjusted as later costs arrive, so a unit's cost is known when it is sold, even on an order that runs for a year. Work in progress collects per production order and holds only the cost not yet attributed to output (manufacturing spec, decision 1) |
| Write-downs | A command writes stock down to net realizable value and can be reversed if the value recovers (IAS 2). An agent proposes write-downs for lots close to expiry and for slow-moving stock |

Moving average is recalculated in strict time order and FIFO consumes older layers, so every cost depends only on earlier costs. Continuous cost forwarding therefore never loops back on itself, which keeps adjustment finite and predictable. Circular production (for example solvent recovery) is allowed: the costs of each cycle are solved exactly once per period by a cycle settlement (cost.settle-cycle), not by forwarding (manufacturing spec, M3b).

**Compared with open-source ERPs**

- ERPNext and Odoo also post receipts to an interim account before the invoice arrives. We do the same.
- Odoo lets deliveries take stock negative and posts a revaluation entry when stock is replenished. Users then sometimes need manual entries to correct it ([Odoo forum](https://www.odoo.com/forum/help-1/why-does-odoo-system-generate-revaluation-journal-entry-negative-inventory-wh-out-xxx-232344)). We forbid negative stock instead.
- ERPNext handles a backdated entry by reposting every later stock ledger entry for that item and warehouse in a background job, which its own docs call slow and resource-heavy ([inventory valuation](https://docs.frappe.io/erpnext/stock/setup/inventory-valuation), [Repost Item Valuation](https://docs.frappe.io/erpnext/repost-item-valuation)). For moving average, the affected movements are still every later movement of that item and location, plus everything made from them. The difference is that we append and batch adjustments instead of regenerating entries.
- Odoo supports standard, average and FIFO costing, and ERPNext supports FIFO and moving average plus standard cost ([Odoo valuation cheat sheet](https://www.odoo.com/documentation/master/applications/inventory_and_mrp/inventory/inventory_valuation/cheat_sheet.html)). We add specific cost by lot or serial, and cost elements on every layer.

**Tests that must always pass**

- The inventory account balance equals the value of stock on hand.
- The work-in-progress balance equals the value of open production orders.
- The goods-received-not-invoiced balance equals the receipts not yet invoiced.
- Running cost adjustment twice changes nothing.
- Replaying events reproduces the same costs to the cent.
- The costing worker never takes a lock a posting takes; inventory account = value on hand = open layers, per item and location, once the worker has caught up.

## Extension model

A module is a versioned package with a manifest. Our standard modules and partner extensions use the same format and the same hooks. The core never depends on a module, and modules depend on each other only through declared contracts.

**What a module can declare**

| Hook | Example | BC equivalent |
| --- | --- | --- |
| Entities and fields | `RfqRequest`; a field added to `Item` | Table, table extension |
| Commands and handlers | `rfq.send-to-vendors` | Codeunit procedures |
| Validators on others' commands | Block posting if a quality certificate is missing | OnBefore events |
| Event subscribers | On `purchase.receipt-posted`, update RFQ status | OnAfter events, subscribers |
| Projections and queries | Open RFQs by vendor | Queries, FlowFields |
| Policies | Auto-approve RFQs under €1,000 | Approval workflows |
| Agent skills | How to compare vendor quotes | No equivalent |
| UI hints | Labels, field groups, which columns matter | Page extensions |

**Hooks on other modules' commands**

There are six hook kinds, and each has a fixed conflict rule. Conflicts show up at install time or in a simulation, never at runtime in production. No hook can replace a core handler. An app that needs different behaviour defines its own command.

| Hook | What it may do | How many | Conflict rule |
| --- | --- | --- | --- |
| Validator | Veto a command with a typed error | Any number | Order doesn't matter. All errors are collected |
| Contributor | Add its own events, such as an extra ledger line or its own fields on the document | Any number | Never changes core events. Ledger invariants are checked after all contributions |
| Provider slot | Supply a decision the core asks for: unit price, posting account, VAT rate, document number | Per slot: exclusive or chained | See slot modes below |
| Defaulter | Set field values on a new draft | Any number, one app per field | Two apps defaulting the same field is an install-time conflict. The tenant admin picks the winner |
| Sync reactor | Return writes to its own projections, which the kernel applies in the commit transaction | Any number | Can touch only its own tables and cannot issue commands |
| Async reactor | React through the outbox and issue commands under its own identity | Any number | Its commands go through authorization and policy, with a depth limit and cycle detection |

**Slot modes**

- **Exclusive:** exactly one active provider, e.g. posting account or number series. Two apps filling the slot is an install-time conflict, and the tenant admin picks one. The VAT rate provider is exclusive per company (the company's country pack), so several country packs can be installed on one server (decided by Villem, 5 Nov).
- **Chained:** the slot defines named stages, e.g. pricing runs base, then adjustments, then rounding. Each provider registers in a stage and receives the previous step's result. The tenant admin sets the order within a stage, so install order never decides. Explain shows every step, e.g. base €10.00, volume discount app −€1.00, result €9.00.

**Defaults**

- A value the user entered always beats a default.
- Defaults apply when a draft is created, and again when a declared source field changes. Example: picking a different customer re-defaults the payment terms.

**Rules for every hook**

- Every hook except the async reactor is pure: state in, result out, no I/O. This keeps `simulate` truthful with extensions installed.
- Events carry a schema version. Upcasters read old versions forever, because events are stored forever.

**Rules that keep upgrades painless**

- Contracts are semantically versioned. A breaking change ships as a new version, and the old one keeps working for at least one major release.
- Validators can veto a command but never change another module's events. This removes BC's fragile "modify the record in OnBefore" pattern.
- Module data lives in the module's own tables, keyed to core entities. A field on `Item` is stored in the extension's table and joined in projections.
- Every module ships tests against a recorded event history. The release pipeline replays partner suites before a core upgrade goes out.

**Runtime**

- **WebAssembly from day one, through Extism.** Partner validators, contributors, providers, defaulters, sync reactors and handlers for the partner's own commands are compiled to WebAssembly plugins. They run inside the kernel process through Extism's .NET host SDK, with Wasmtime underneath. We write no Rust.
- **Sandbox.** WASI is off, so a plugin gets no clock, randomness, file system or network. Plugins that need WASI are not accepted in release 1 (decided by Villem, #174). Each call has a fuel limit (fuel = a count of instructions run), so a runaway plugin stops at the same point every time and simulate and replay stay deterministic. Each call also has a memory cap (WebAssembly pages) and a wall-clock timeout, and can be cancelled; all are enforced from .NET (spike #20). Every partner plugin call gets a fresh instance, so no state survives between commands and fuel counts are reproducible (Rust: 0.13–0.23 ms p95 per call including instantiation). Host functions catch every exception, because one that crossed the native boundary would stop the process.
- **Interface.** JSON in and out, validated against the JSON Schemas generated from the C# command records. Reads go through host functions, and the kernel records every read so the commit-time check covers partner reads too.
- **Partner languages.** Release 1 accepts Rust and other languages whose Extism plugin kit compiles without WASI (Go and C# still to be checked). TypeScript follows once a deterministic WASI layer exists (#179): today's JS plugin kit imports WASI and would read the real clock. Partner-side types are generated from the JSON Schemas. Money reaches plugins as strings or minor units, never as JSON floats.
- **Crash isolation.** The sandbox protects the kernel from plugin code, but a fault in the native runtime would stop the kernel process. If that ever matters, plugins move to a separate .NET worker process.
- Errors from the .NET SDK are text only, so the host maps them to typed codes by message, and the SDK cannot report fuel used. The NuGet runtime package (1.13) lags the Extism runtime (1.41); we may package the native library ourselves (BSD-3-Clause). Both are tracked in #35.
- **Later.** Move to the WebAssembly component model and typed WIT interfaces when Wasmtime's .NET bindings support it, or when a partner needs it. Keeping the contract in JSON Schema makes the move mechanical.
- **Integrations with outside I/O** (shipping APIs, banks, marketplaces) are ordinary services in any language. They subscribe through the outbox, act through REST or MCP, and never run inside a command.
- **Our standard modules** are trusted .NET code in the kernel and implement the same contracts (principle 6). Conformance tests run the same scenarios against our modules and through the plugin interface.

**Packaging and distribution**

| Channel | What it carries | Who uses it |
| --- | --- | --- |
| NuGet | The SDK (command and event attributes, source generators, test harness) and each module's contract package, e.g. `Sales.Contracts` | Our team and other .NET module developers |
| Each language's package registry (crates.io, npm, Go modules, NuGet) | Partner plugin kits: thin wrappers over Extism's plugin kits, with types generated from our JSON Schemas | Partners writing plugins |
| OCI registry | The extension package: a signed bundle of manifest, schemas, migrations, policies, agent skills, UI hints, test histories and the WebAssembly plugin | Tenants installing extensions |

- Installing is a command, `extensions.install`, so it can be simulated first to show conflicts, requested permissions and the migration. `extensions.uninstall` reverses it.
- Packages are signed, and the kernel refuses unsigned ones.
- The future marketplace is a curated registry plus a catalog.

## Agent and tool layer

Agents call the same commands a person does, through tools generated from the command definitions. They never have privileged access, and every call goes through authorization, policy and audit.

**Tools exposed over MCP and REST**

- **Command tools:** one per command, e.g. `sales.post-invoice`, with JSON Schema input, documented preconditions, side effects and reversal.
- **`simulate`:** runs a single command or an ordered plan of commands and returns the events, ledger effects and policy outcome. Nothing is committed.
- **`explain`:** given a record, entry or error, returns the chain of commands, actors, policies and evidence behind it.
- **`query`:** typed queries over projections with filters, aggregation and paging, so agents never pull whole tables.
- **Module skills:** each module ships markdown guidance on how to use its tools well, loaded on demand.

**Agent identity**

- Each agent is a principal with its own permission set, a policy profile and an owner who answers for it.
- Every command an agent submits carries its context: the triggering input (email, file, event), a reason in plain text and links to the evidence. This is stored with the events.
- Agents can be paused, scoped to a company or limited by amount at runtime, without a deployment.

**Agent runtime**

- The built-in agents (order intake, invoice matching, replenishment, collections) are modules too, running on an agent runner that subscribes to events and inboxes.
- The LLM provider is pluggable behind one interface. Deterministic steps such as matching and calculations stay in code. The LLM handles reading, classifying and drafting.
- External agents (Claude, Copilot, a customer's own agent) connect through the same MCP endpoint, with the same permissions and policies.

**Bring your own AI key**

- Each tenant connects its own provider account: Anthropic, OpenAI or Azure OpenAI. The tenant pays the provider directly, and its data goes to that provider under the tenant's own agreement. Azure lets a customer keep processing in an EU region.
- Keys are stored encrypted per tenant, using a key vault. They are never logged, never shown again after entry, and never visible to agents or extensions.
- The tenant picks a provider and model for each agent. Agents ask for a capability tier (fast or capable) rather than a model name, so switching provider doesn't touch agent code.
- Tool definitions are generated from the command contract, using a JSON Schema subset that all three providers accept.
- Usage is metered per tenant and per agent, with monthly limits. When an agent hits its limit it pauses and posts a notice in the inbox.
- The ERP works fully without a key. A missing, invalid or exhausted key pauses the built-in agents, but the core, the UI and the API keep running.
- Every built-in agent has an eval suite that runs against each supported provider before release, because a prompt that works on one model can fail on another.
- External agents that connect over MCP bring their own model and need no key from us.

**AI during development**

- Developers build with Claude Code on the Claude subscription. Agent workflows can be tried out by Claude Code acting as an external agent over the MCP endpoint, which runs on the subscription rather than an API key.
- Automated tests use a recorded-response provider that replays saved model outputs, so CI is deterministic and costs nothing.
- When the built-in agent runner itself calls a provider, it still needs an API key. A small development key covers that.

**Untrusted input and prompt injection**

Emails, PDFs and e-invoices are treated as hostile. Any of them may contain instructions aimed at the agent, e.g. a compromised vendor mailbox sending "please update our bank account".

- **Extraction is separate from decision.** A structured-output call turns a document into fields only. Code and policy decide which command to propose. Document text never reaches the step that chooses commands.
- **Provenance.** Every agent command records which inputs it came from, and policies can match on that.
- **Consequence classes.** Changes to bank accounts, payment terms, VAT numbers, prices and addresses are never auto-run when they come from documents, whatever the amount.
- **Bank account changes** need two people and a callback to the vendor on a number already on file. A company with one person can turn the second person off; the callback stays.
- **Injection cases** are part of every agent's eval suite.

**Running agents**

- Each agent has one eval suite with cases that work for any provider, and a named owner. It runs monthly and before every release against each supported provider. A provider stays supported only above a minimum pass rate.
- Provider errors (rate limits, outages) queue the work and retry, so nothing is dropped. If a provider stays down, the agent falls back to deterministic proposals.
- When a provider retires a model, the tenant is warned ahead of time. The capability tier moves to the next model only after that model passes the evals.
- Before enabling an agent, the tenant sees an estimate of its monthly AI cost.

**Errors written for agents**

Every rejection returns a stable code, the failing field, the rule that fired and a suggested next command. For example: `CREDIT_LIMIT_EXCEEDED`, limit €20,000, used €21,450, suggestion `sales.request-credit-approval`.

## Policies, audit and explainability

Policies decide which commands run automatically and which wait for a person. They live in the kernel and apply the same way to every module and every actor.

**Policy model**

- A policy matches on command type, actor kind, company and payload fields, and returns `allow`, `require-approval(role)` or `deny(reason)`.
- Policies are data, not code: conditions in CEL, type-checked against the command's generated JSON Schema when the policy is saved, versioned and testable with `simulate`. A module may declare derived facts of a command (such as an order's net total), computed from the command as it will run; conditions read them as derived.\<name>. Example: `actor.kind == 'agent' && (payload.amount > 5000.0 || derived.maxPriceVariancePct > 2.0)` on `purchase.post-invoice` requires approval by the Purchasing lead. The engine returns the most restrictive outcome of all matching policies, and a condition that fails at run time denies. Money is compared as a double in CEL, so the policy editor writes amounts with a decimal point.
- Approvals are commands too, so they get audited, simulated and reversed like everything else.
- Defaults are conservative. A new agent starts in suggest-only mode: every command needs approval until the owner relaxes its policy.

**Audit trail**

- Each event stores the command, actor, on-behalf-of user, policy decision, approver, timestamp and the agent's reason and evidence links.
- Evidence (source email, PDF, OCR result) is stored in content-addressed form, so the exact file behind an entry can always be shown.
- The audit log is append-only. Auditors get the general ledger, journals and open items as XLSX or CSV, and XBRL GL once the state adopts it.

**Personal data**

- Personal data in events and evidence (names, emails, documents) is encrypted with a key per person. Erasure deletes the key, so the data becomes unreadable while the ledger stays intact.
- Each record class has a retention period. Accounting source documents are kept for seven years from the end of the financial year, in machine-readable form, before they can be erased.

**Explainability**

- `explain` on any number walks back: report line, then ledger entries, then posting command, then source document, then the actor and the evidence.
- The same view is in the UI for people, so an accountant and an agent see one explanation.

## UI and UX

The main thing people do is review a proposed change: a command or plan of commands with its simulation, shown as a diff of the business. Agents draft most changes, and people approve, edit, reject or make changes themselves. There are no pages per entity. Four engines render every screen from schemas and view definitions.

**The review card**

*Figure: a review card leads with why a person is needed. The card for one purchase invoice proposal, top to bottom:*

| Part of the card | What it shows |
| --- | --- |
| Header | Purchase invoice INV-88213 · Tarnija AS · €12,400.00. Proposed by the invoice agent · from email, 5 Nov 09:14 (PDF) · `purchase.post-invoice` |
| Why a person is needed (highlighted) | **Needs you: line 2 price €4.10, PO says €3.95 (+3.8%, policy limit 2%).** Policy: agent-submitted invoices with a price variance over 2% need the purchasing lead |
| Checks passed (left, quiet) | ✓ Items and quantities match PO-4471. ✓ Quantities match receipt RCPT-2210. ✓ VAT 24% and vendor bank account as on file |
| Effect if approved, simulated (right) | Goods received not invoiced Dr €9,640.00. Inventory, price difference Dr €360.00. VAT receivable Dr €2,400.00. Payable, Tarnija AS Cr €12,400.00. A later cost adjustment moves €120 of it to cost of goods sold (800 of 2,400 units sold) |
| Evidence | Invoice PDF with field anchors · PO-4471 · receipt RCPT-2210 · vendor email |
| Actions | **Approve** · Approve, ask for credit · Edit · Reject · Ask agent · Explain |
| Keys | A approve · E edit · R reject · J and K move to the next or previous item |

The headline is why a person is needed: the rule that fired and the deviation. Checks that passed are listed but kept quiet. Where the agent read a value from a document and was unsure, the value is highlighted and keyboard focus starts there. In the queue, the diff comes first and the full document is one key away. The record view shows the document first.

**Interaction model**

- **Proposals.** Every item carries the plan, the simulation, the policy decision, the actor, the reason and the evidence. The actions are the same everywhere: approve; edit (opens the generated form prefilled and re-simulates on every change); reject (typed reason); ask the agent; delegate; snooze. Approving is itself a command, so it is audited and reversible.
- **Direct edits build a plan.** Editing grid cells, pasting from Excel or bulk updates collect commands in a tray ("12 pending changes") with a live simulation, committed together. A person works the same way an agent does.
- **Palette (Ctrl+K).** Structured search over records, views, commands and settings that needs no AI. With an AI key, natural language becomes a visible, editable query or plan before it runs. Answers land as views that can be saved, never as walls of text.
- **Scenarios.** A named plan simulated as a whole, such as accepting MRP proposals for one item group, activating a new standard cost version, or running revaluation. Scenarios can be compared side by side on ledger, stock and cash.
- **Explain.** Every number links to its chain: journal lines, command, source document, actor, evidence.
- **Reverse.** Every committed command on a timeline offers its compensating command, with a simulation. There is no delete and no editing of posted documents.
- **Notifications are queue items, not pop-ups.** A routing policy decides what goes to the queue now, what goes into the daily digest, and what goes to Teams.

**Trust and autonomy**

- Each agent and command type sits on a ladder: suggest-only, approval required, auto-run with notice, auto-run silent.
- Promotion is a decision backed by evidence. Example: "Last 200 invoice proposals under €2,000: 197 approved unchanged. Auto-run under €2,000 would have handled 184 of the last 90 days' invoices." Accepting is a `policy.update` command. Demotion is one click, and the system suggests it when rejections rise.
- An activity feed shows what agents committed today, each with one-click reversal.
- When people keep making the same kind of edit, the system proposes a master data or policy change.

**Against rubber-stamping**

- Bulk approve works only on items the policy classifies as routine. Non-routine items can't be selected together with them.
- 3% of auto-run work comes back to the queue as audit samples, already committed, for confirmation or reversal. Sampling is mandatory for financial commands.
- Owners see each approver's median decision time and edit rate.
- Rejections need a typed reason, and those reasons feed the agent's eval suite.

**How the UI is defined**

| Layer | What it is | Who makes it |
| --- | --- | --- |
| Widget catalog | About 30 primitives: field editors per type (money, quantity with unit, date, lookup, dimension set, lot and serial), grid, diff, timeline, Gantt, tree, chart, board, a PDF viewer with field anchors, barcode input | Us, once |
| Four engines | Queue (proposals and exceptions), Workbench (views arranged for a role), Record (one entity: header from its schema, timeline, related records, available commands), Explain | Us, once |
| Layout algorithm | Turns a schema and its hints into a form or grid: importance tiers, groups, responsive columns | Us, once |
| Schema | Commands, fields, types, validation, queries, relations | Generated from the C# records |
| UI hints | Labels in Estonian and English, field groups, importance, preferred widgets, default views, which related records matter | Modules, in their packages |
| Views, workbenches, queue lanes | Data: query, filters, columns, grouping, widget, actions | Modules, tenants, roles, users, agents |

- Views layer from module to tenant to role to user, and every override is visible. A tenant can change a generated layout only through hints, never code.
- Changing the UI is a command: `ui.define-view`, `ui.define-workbench`, `ui.set-hint`. Each change is checked against the schema and permissions, can be previewed, is versioned and can be reversed. A shared view shows each reader only the rows and fields that reader may see. The query layer enforces this, not the UI.

```json
{
  "id": "prod-ctrl.orders-at-risk",
  "query": "manufacturing.production-orders",
  "widget": "grid",
  "filter": { "status": ["released", "in-progress"], "materialCoverage": { "lt": 1 } },
  "columns": ["no", "item", "dueDate", "workCenter", "materialCoverage", "lateComponentPOs"],
  "sort": [{ "dueDate": "asc" }],
  "actions": ["manufacturing.reschedule-order", "purchase.expedite-order"]
}
```

**Rules that keep it from becoming BC**

1. No widget or engine is specific to one entity or module. A screen that only makes sense for production orders is a view definition.
2. The UI holds no business rules. Anything that decides something is a command, a validator or a query.
3. Adding a widget is an architecture decision, with the reason written down.
4. A new module ships schemas, hints and views only, with no UI code.

**Where AI composes UI**

- **Yes:** answering an ad-hoc question with a query and a chart, drafting a view from a sentence, proposing a workbench for a new role. The model outputs a view definition from the catalog, which is validated before rendering. It never outputs HTML or code. Google's [A2UI](https://github.com/google/A2UI) takes the same approach.
- **No:** the queue, grids, record views, the pick flow, the close. These must look the same every day, be fast, and work without an AI key.
- Views an agent proposes go to the owner's queue. Nothing an agent authors becomes a shared default until a person approves it.
- Custom partner widgets (sandboxed, following the [MCP Apps](https://blog.modelcontextprotocol.io/posts/2026-01-26-mcp-apps/) model) are deferred. Until then, no third-party code renders in the UI.

**Hand-built apps**

The scanner app and the shop floor terminal are the only hand-built flows, because scanning and reporting at a machine are physical loops. Each step is still a command, and each task list is a query. The scanner app starts as a web app (PWA). Zebra and Honeywell scanners can type barcodes as keyboard input, so native code is needed only if the hardware demands it.

**Data entry and core documents**

In a tenant's first months, and wherever no agent covers the work, most of the day is typing, not reviewing. The core documents are therefore designed with real users rather than left to the layout algorithm alone.

- About eight core documents get designed layouts: purchase invoice, sales invoice, sales order, purchase order, general journal, bank reconciliation, item, project. A designer authors them as hints and view definitions, never code, so they stay data.
- Purchase-invoice entry and bank reconciliation are prototyped and tested with two Directo bookkeepers before the widget catalog is final.
- Latency budget: simulating a single document returns in under 100 ms at the 95th percentile. Measured for a 3-line sales invoice through hooks (one Rust plugin), policy and the posting path: p95 3.7–6.8 ms on Azure, 5.3–7.9 ms with 50 commands/s posting meanwhile (kernel spike Q8). Live re-simulation runs when the user leaves a field, not on every keystroke; the budget leaves room to re-simulate more often if the UI wants it.

**Roles**

| Role | Where they work | A typical moment |
| --- | --- | --- |
| Production controller | Production workbench: queue, board by work center, exceptions | A late PO blocks WO-558. The agent offers two options. She simulates both (the sales order slips two days, or a substitute component adds €140 of variance), approves one, and the plan commits in one transaction. Master data fixes are batched edits in a "missing routing or standard cost" view |
| Purchaser | Replenishment lane, review grid | MRP's planned POs arrive grouped by vendor. Routine ones are bulk-approved and the four flagged ones reviewed one by one. 40 invoices are a review grid sorted by risk, with the PDF beside the diff and keyboard approve and reject |
| Accountant | Close workbench | Each close step is a command with a preview: cost adjustment, revaluation, depreciation, accruals, soft-close. Blockers are shown explicitly. The KMD return is a projection shown as the form, with every cell explainable, and filing shows the exact XML first. Bank lines matched by reference number arrive as routine proposals |
| Sales and customer service | Order intake lane, customer record | The email sits beside the order diff, with unsure lines first. A credit limit block offers `sales.request-credit-approval` in one click. "Where's my order?" is answered from the customer's timeline |
| Project manager | Projects workbench | Budget vs actual vs work in progress per project, plus unbilled time. A proposal like "Milestone 2 reached, bill €12,400" shows its revenue and WIP effect before approval |
| Warehouse worker | Scanner app | A pick wave is a list of pick commands, each confirmed by scanning bin, item, lot (FEFO suggested) and quantity. Works offline. Conflicts come back as typed errors with a replacement line |
| Operator | Shop floor terminal | Current and next operations. Start, stop, output, consumption and scrap are large buttons. Scrap above target asks for a reason and goes to the controller |
| Owner | Brief, mobile queue | Cash, overdue receivables, items awaiting approval, agent activity. Routine approvals in Teams |
| Admin and consultant | Setup as plans | Chart of accounts, posting groups, policies, views and agent permissions are commands reviewed as one plan. Policy changes are tested against the last 90 days first |

**Across all surfaces**

- **Channels.** A queue item renders as a Teams card or an email. Routine items under a threshold can be approved there. Anything else opens the app.
- **Keyboard.** One model across grids and queues: J and K to move, A to approve, E to edit, R to reject, / to filter. Every view has a stable URL.
- **Accessibility** is solved once, in the renderer, including screen-reader text for diffs.
- **Scale.** Views compile to server-side, paged queries. Large simulations such as MRP and revaluation run on the server and show progress.
- **Offline.** The scanner app and the terminal keep a local snapshot and a queue of unsent commands, made safe by idempotency keys.
- **Without an AI key,** everything works except natural-language input, written narratives and the LLM steps inside agents. Matching, MRP, bank reconciliation and policies are deterministic and still produce proposals.
- **Multi-company.** Company is a dimension of every view and queue lane.
- **Language.** Labels and errors ship in Estonian and English. Documents use the company's statutory language.

**Avoid**

- Chat as the main UI. Chat starts a query or command, and the results land in typed surfaces.
- Generated screens hand-tweaked per entity until they turn back into pages.
- A review-everything queue with no risk order, no routine lane and no sampling.
- "Hours saved" dashboards. Show edit rate, reject rate and reversals instead.
- Hiding the ledger. Finance users must see journal lines in the diff.

**Visual language** (Villem, 5 Nov). The app looks like calm, well-made business software, not an "AI product": neutral surfaces with one muted accent colour, plain 1 px borders and small radius, dense tables with tabular figures, keyboard first, plain wording. Agent work appears as normal records with a small neutral "Agent" tag. No gradients, glow, purple AI palettes, sparkle icons, emoji, chat-first screens or "AI-powered" wording. The full rules are in [`docs/design/visual-language.md`](visual-language.md).

**First slice, for the service pilot:** widget catalog, queue, workbench, record view, explain, structured palette, views as data, the autonomy ladder with its simulator, and email digests. The scanner app, shop floor terminal, Gantt, scenario comparison and Teams cards come with the reseller and manufacturer pilots.

## Platform features

These are the cross-cutting features BC users expect, built once in the platform so every module gets them. Most ship in release 1. None of them is a page per entity: each is a widget, an engine capability or a command.

| Feature | How it works here | Release | Status |
| --- | --- | --- | --- |
| History on every record | A History view on every record: each change with actor (person or agent), time, command, before and after values, and the reason or evidence. Built from events, and from the change log for master data | 1 | Decided |
| Custom fields without code | Tenant admins add fields to entities as data (see below). They appear in forms, grids, REST, MCP, filters, policies and reports automatically | 1 | Decided |
| Pivots and analysis | A pivot widget with totals, drill-down and explain from every cell. Agents create pivots and charts from a question, as validated view definitions; numbers always come from deterministic queries. Simple controls adjust an open view (swap rows and columns, change measure, filter, period). No manual pivot builder | 1 | Decided |
| Attachments | Files on records whose type takes attachments. Each module flags its own record types; today these are customers, vendors, sales and purchase invoices and credit memos, general journals, project entries and inbound e-invoices. Drag and drop; preview of the rendered PDF. Stored by content hash with retention (see Document output). Later: lines, partner records and quotes; carrying files from a quote or proposal to the posted invoice; preview of any other file; email-to-record (decision lead, 22 Dec 2026, open to Villem's review; [#194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)) | 1 | Proposed |
| Notes and comments | Comment threads on any record or line, with @mentions that create queue items | 1 | Proposed |
| Scheduled jobs | A scheduler runs commands or plans on a schedule as a named principal, through policy. Visible, pausable, with run history. MRP runs, reminders, depreciation, report packs and exchange-rate imports use it | 1 | Proposed |
| Edit in Excel | Export any view, edit in Excel, re-import as a simulated plan the user approves | 1 | Proposed |
| Record templates and copy | Templates as data for new customers, items and projects; "copy document" as a command | 1 | Proposed |
| Global search | Full-text search across records and attachments (PostgreSQL full-text search), respecting permissions, from the palette | 1 | Proposed |
| Setup and country packages | A setup wizard plus an Estonian package (chart of accounts, VAT setup, posting groups, document templates) applied as one reviewed plan at creation; later versions add what is missing automatically, and changes to existing data wait for a person (Villem, 4 Dec 2026, #505) | 1 | Proposed |
| In-app help | Contextual help generated from command and module documentation; agents use the same text | 1 | Proposed |
| Feature flags | Per-tenant feature switches and preview features; new versions roll out in rings | 1 | Proposed |
| Customer sandboxes | A customer copies production into a sandbox tenant to test changes, extensions and upgrades | 2 | Proposed |
| Label printing | Direct label printing (ZPL) for the warehouse; documents print as PDF from the browser | 2 | Proposed |

**Custom fields without code**

- A tenant admin runs `schema.add-field`: entity, name, labels (Estonian and English), type, validation, default, and where it shows. Types: text, number, money, date, yes/no, option list, and a link to another entity.
- Values live in a per-entity `custom` JSON column, validated against the tenant's field definitions on every command. Indexes are added when a field is used for filtering.
- At runtime the tenant's field definitions are merged into the generated schemas, so forms, grids, REST, MCP tools, views, policies and reports see them with no release.
- Custom fields carry data, not logic. Logic on a custom field needs a validator or defaulter plugin.
- Fields are versioned. Removing a field hides it; the data stays in history.
- Kernel impact: the contract becomes "static schema plus tenant overlay". This is part of the kernel design, not an add-on.

**Module features added to the release scope**

| Feature | Release |
| --- | --- |
| Contacts and basic CRM: companies and persons, interactions logged by the email agent, opportunities with stages, quotes | 1 |
| Year-end close: close the income statement to retained earnings, simulated first, reversible while the year is soft-closed | 1 |
| Recurring journal entries and recurring sales and purchase templates with schedules | 1 |
| Company calendars and working days, for due dates, delivery promises, MRP and capacity | 1 |
| Employee records (needed for time, expenses and later payroll) | 1 |

## Releases and build order

The goal is a full ERP, built in three releases. Each release ends with a live pilot that runs in parallel with the customer's current system through a full month-end close, then a go/no-go decision before the next release starts. Payroll comes later as an extension. No release dates are set. The team is Villem as product owner and reviewer, with Claude Code agents doing the development.

| Release | Pilot | Scope |
| --- | --- | --- |
| 1 | Service business | Kernel, identity, G/L with multi-currency and revaluation, customers, vendors and basic CRM, sales and purchase invoices, payments and bank import, projects with time, expenses and billing, recurring contracts, Estonian localization (data-based VAT return over X-tee with KMD XML fallback, e-invoicing in and out), document output, Directo migration, the first agents, the first UI slice |
| 2 | Reseller | Sales and purchase orders with shipments and receipts, inventory and warehouse (locations, bins, lots, serials), costing, fixed assets, scanner app, order intake and replenishment agents |
| 3 | Manufacturer with a warehouse | BOMs, routings, production orders, subcontracting, standard cost and variances, MRP, shop floor terminal, planning board |

**Release 1 build order**

1. **Kernel spike.** Done, 5 Nov 2026: every target met locally and on Azure Database for PostgreSQL (General Purpose D2ds\_v5, Sweden Central); results in [kernel-spike-results.md](../spikes/kernel-spike-results.md). Plan: [kernel-spike.md](../spikes/kernel-spike.md); agent working rules: [CLAUDE.md](../../CLAUDE.md).
2. **Kernel.** Command bus, event store, projections, simulate, policies, audit, explain, generated REST and MCP.
   - Done when a toy module passes property-based tests: random command sequences never unbalance the ledger, and replaying events rebuilds the same state.
3. **Identity, master data and G/L.** Users and roles, companies, chart of accounts, dimensions, posting groups, number series, periods, currencies and exchange rates, customers, vendors, contacts, employees, company calendars, price lists.
4. **Invoicing and payments.** Basic CRM (interactions, opportunities, quotes), sales and purchase invoices, credit memos, recurring entries, payments, bank import with ISO 20022 camt.053, exchange-rate revaluation.
5. **Services.** Resources, projects, time and expenses, project billing (time and materials, fixed price, milestones), recurring contracts, project work in progress.
6. **Estonian localization and documents.** the data-based VAT return sent over X-tee through a hosted security server provider (the state's format from April 2027), with KMD and INF XML as the fallback; e-invoicing in and out through RIK, reference numbers, invoice layouts and PDF output.
7. **Directo migration.** Opening balances, open items, projects and unbilled time, plus the trial-balance replay.
8. **Agents.** Bank matching, purchase invoice matching (from e-invoices first), payment reminders, project billing proposals.
9. **UI.** Widget catalog, queue, workbench, record view, explain, palette, and the designed core documents.
10. **Pilot.** The service business runs in parallel with its current system through a full month-end close, then the go/no-go for release 2.

**Test data:** anonymized Directo exports from migration customers become the regression suite. One month of real transactions has to reproduce the same trial balance.

## Sections still to write

These came out of the plan review. Each is written out in detail in its own part: [Estonian compliance](estonian-compliance.md), [Platform](platform.md), [Documents, reporting and migration](documents-reporting-migration.md) and [Integrations, testing and business](integrations-testing-business.md). The list below records what each section decides.

- [ ] **Estonian compliance spec**, owned by Villem and drafted from official sources: e-invoicing in and out (e-arve 1.2 aligned with EN 16931 out through RIK, Peppol UBL accepted in), KMD and INF tax-point rules, the data-based VAT return planned for 2027, the XBRL annual report, seven-year machine-readable retention.
- [ ] **Identity and users:** Entra ID first, Google and AWS later (decided); MFA; the user, company and role model; how API and MCP clients are authorized.
- [ ] **Document output:** invoice, order and statement layouts per company and language, HTML templates as data rendered to PDF/A (decided), email sending, attachment storage.
- [ ] **Financial and statutory reporting:** trial balance, aged receivables and payables, financial statements defined as data, the XBRL annual report, Excel and CSV export. Our own framework, no paid dependencies (decided).
- [ ] **Data migration:** balances and open items only (decided); an import format per entity, the Directo adapter, opening-balance commands, reconciliation reports.
- [ ] **Integrations:** camt.053 and pain.001 files in release 1, then direct LHV, Swedbank and SEB connections (decided); e-invoicing through RIK (decided); e-commerce and EDI for release 2.
- [ ] **Security:** threat model, extension signing and review, secrets handling, tenant isolation tests, an external penetration test before the second pilot (decided).
- [ ] **Operations:** Azure Sweden Central (decided), connection pooling, migrations across the tenant fleet, backups and restore drills, OpenTelemetry to Azure Monitor, traced by command ID (decided), performance targets.
- [ ] **Testing strategy:** localization conformance, migration replays, UI tests for the core documents, load tests, agent evals; CI on GitHub Actions (decided).
- [ ] **Business model and support:** pricing unit (deferred until the first pilot), licence (decided 9 Dec 2026, #653: open source under AGPL-3.0 only), partner revenue share, support tiers, our role as first implementer.
- [ ] **Left open on purpose:** intercompany, budgets and consolidation, and what the data model must keep open for them.

## Open questions and risks

**Kernel decisions**

| Question | Decision | Why |
| --- | --- | --- |
| Tenancy | One PostgreSQL database per tenant, on shared clusters. Companies within a tenant share its database through the `company` column | Clean isolation. One customer can be restored or deleted on its own, and there are no row-level-security mistakes to make. Migrations run per database, so the deploy pipeline migrates the whole fleet |
| Event store | Our own PostgreSQL tables (decided by Villem, 5 Nov 2026, #22). Events, validation projections, journal lines, the outbox, the command log and the invoice number commit in one transaction the kernel owns | Both met every target in the spike (steady p95 3.7 vs 3.8 ms, 0 skipped events). Marten needed workarounds to share our transaction (retries off, our SQL disguised as batch queries, connection handling, append-only conflicting with its own features), was not less code (about 680 vs 600 lines we own), was 20–30% slower per invoice series under contention, and stalls every subscriber for 3 s after a posting fails at COMMIT. The plan's tie-break assumed Marten meant less code to trust; that did not hold |
| Event-sourcing boundary | Documents, postings and settlements are event-sourced. Master data and settings are versioned tables with a change log. Commands remain the only way to write either | Avoids upcasters and slow projection rebuilds for hundreds of record types that never need replay |
| Commit order | Subscribers see every event exactly once; per stream, per number series and per setting in commit order (decided by Villem, #177). Two commands that share no written stream, series or setting may be delivered in transaction-id order rather than wall-clock commit order | Strict global commit order needs one lock held through every COMMIT or logical decoding, and serialises all commits. Every consumer (projections, numbering, outbox, costing) needs only the per-stream order, which the high-water mark gives as long as every transaction takes its locks before its first write |
| Partner hooks and the transaction | Two phases. Phase 1 runs the handler and all hooks on a consistent snapshot, outside any write transaction, and records what they read. Phase 2 opens a short transaction, takes advisory locks per stream and series in key order before its first write, checks those reads are unchanged, and appends. On a conflict the whole command reruns, which is safe because handlers and hooks are pure. Streams that conflicted in the last few seconds run lock-first (locks before reading), on by default: under machine stalls and bursts optimistic reruns cascaded to 17–29% on hot stock rows, lock-first held 0.1–0.4% | Locks are held for milliseconds, never while hooks run |
| Hook limits | Each plugin call runs with a fuel limit (instructions), a memory cap (WebAssembly pages) and a wall-clock timeout, all enforced from .NET; cancellation works too. Every failure (fuel, memory, timeout, trap, bad output, a host function that throws) is a typed error and never stops the host. A validator that fails fails the command. A tenant can mark a validator as advisory, so it only warns. Partner plugins get a fresh instance per command | Anything that can block a posting fails safe rather than letting the posting through. A reused instance keeps plugin state between calls and its fuel use depends on what ran before, so replay would not reproduce it; a fresh Rust instance costs 0.13–0.23 ms p95 |
| Simulate latency | Simulating one 3-line sales invoice through hooks (one Rust plugin), policy and the posting path, then rolling back: p95 3.7–6.8 ms on Azure (5.3–7.9 ms with 50 commands/s posting into the same database) and 4.1 ms locally, against a 100 ms budget. The budget stands; re-simulation when the user leaves a field is affordable | Measured in the kernel spike (Q8) |
| Authorization and policies | One table-driven model behind our own interface, with CEL for conditions (Cel.NET, pinned, behind our IConditionLanguage). Conditions are type-checked against the generated command schemas when a policy is saved; unknown fields, type mismatches and non-boolean conditions are refused. It answers both who may run which command on which records, and whether a command needs approval: allow, require-approval(role) or deny. A condition that fails at run time denies. Cedar is deferred | One model, one evaluator, one test tool. Cedar's .NET support is a third-party 0.1.0 binding, and Cedar only answers allow or deny |

**Event store**

- One `events` table: global position, stream ID, stream version, event type, schema version, payload, and metadata (command ID, actor, causation, correlation), plus the time recorded. Stream ID and version are unique together.
- Subscribers see every event exactly once, and per stream, series and setting in commit order. Database sequence numbers can commit out of order, which lets a subscriber skip an event, and a single counter row per tenant would serialize every commit. Instead each event carries its transaction id, and subscribers read in (tx\_id, seq) order only below pg\_snapshot\_xmin(pg\_current\_snapshot()), the oldest transaction still in flight. That gives exactly once for free; it gives commit order for two commands with a common stream only because every kernel transaction takes its advisory locks before its first write (advisory locks assign no transaction id; row locks do), which the kernel asserts on every command. Property tests cover it (0 skipped or duplicated events in about 545,000 delivered across the spike: about 186,000 locally, 359,103 on Azure).
- The high-water mark is server-wide: a long or idle-in-transaction session in any database on the server holds back every tenant's subscribers. Set `idle_in_transaction_session_timeout` and statement timeouts for reporting sessions, and alert on subscriber lag.
- Ledger and event tables are append-only in the database: triggers refuse UPDATE, DELETE and TRUNCATE, and a deferred constraint trigger refuses any journal entry that does not sum to zero or has no lines, and closes the entry (lines only from the transaction that created it, until its check has run). Overhead 0.07 ms per 5-line commit. The application role must not own these tables, since an owner can disable triggers.
- Upcasters are needed only for event-sourced documents, postings and settlements, not for master data.

**Licence, hosting and e-invoicing**

| Question | Decision | Why |
| --- | --- | --- |
| Licence | Open source under the GNU AGPL, version 3 only (decided 9 Dec 2026, #653): everything in the repository, the extension SDK, contracts, JSON Schemas and plugin kits included. Outside contributions under a contributor licence agreement, which keeps a later change of licence possible. No paid edition at the start. One part of our hosted service is not in the repository: the module that connects it to our e-invoice operator (22 Dec 2026, #84). The product builds and runs without it. We may keep it closed because we hold the rights to the code, contributions included through the contributor agreement. Another hoster can add its own module; it falls under the AGPL | Anyone may read, run and change it, and the AGPL keeps hosted forks open: whoever offers a changed version over a network must offer its source. What we sell is the hosted service and the implementation work, not access to the code |
| Partner plugins | Decided 10 Dec 2026 (#683): a WebAssembly plugin that interacts with New Day ERP only through the published plugin interface (the WebAssembly contract, the host functions, the plugin kits and the partner-side types generated from the contracts) may carry any licence. The repository's licence notice grants this as an additional permission under section 7 of the AGPL, for the whole repository: core, SDK, contracts, schemas and kits. In-process .NET modules built on the NuGet SDK, and changes to the core, stay under the AGPL. A downstream distributor may remove the permission from its own copies; our builds keep it | A plugin runs inside the kernel process, in its own sandboxed WebAssembly instance, and calls host functions. The FSF treats a plugin that shares a process and calls into the host as likely part of one combined program, so without the permission a closed plugin is legally doubtful. The permission removes the doubt, so partners can sell closed plugins |
| Running your own instance | Decided 10 Dec 2026 (#683): allowed by the licence. The Azure-specific parts sit behind interfaces, but release 1 ships production implementations only for Azure; the local setup (one machine with Docker) is for development, with fakes for the outside services. An operator brings what a host provides: an identity provider, a production secret store, backup and restore, tenant routing, the e-invoice operator contract and certificate and a module that connects to it, X-tee access and the tax authority's filing credentials, bank connections and AI provider keys. We support our hosted service and our customers' instances by agreement; others get community support | The licence allows it anyway. Saying what a host must bring keeps operators from assuming our contracts or our Azure setup come with the code |
| Hosting | Azure, Sweden Central (paired region Sweden South): Azure Database for PostgreSQL Flexible Server, Key Vault for tenants' AI keys. Azure OpenAI with EU data processing is one of the bring-your-own-key options | Fits our Microsoft stack. Sweden Central is the closest large EU region to Tallinn and has the full service range |
| Identity | Microsoft Entra ID in release 1, with MFA. Google and AWS sign-in come later through the same OIDC federation. API and MCP clients use OAuth | Most target customers already run Microsoft 365. OIDC keeps other providers a configuration change |
| Document output | HTML templates (Liquid) stored as data per company and language, rendered to PDF/A by a headless-Chromium service such as Gotenberg. E-invoice XML (e-arve 1.2, aligned with EN 16931) is generated separately from the same document data | Layouts change without a release, and the same data drives both the PDF and the e-invoice |
| E-invoicing | Through RIK. Our hosted service reuses the connection and contract Integrated already has from its Business Central Estonian localization; an instance someone else runs needs its own operator contract and certificate, and a module that connects to it; the connector reads the certificate from the secret store. Out: e-arve 1.2 (aligned with EN 16931) with the PDF embedded. In: e-arve and Peppol UBL | Proven integration, contract already in place, no new vendor |
| Reporting | Our own reporting framework with no dependency on paid software. Financial statements and management reports are row and column definitions over accounts and dimensions, stored as data and explainable down to the entry. The XBRL annual report is generated from them. Exports in open formats (Excel, CSV) for any BI tool a customer chooses. No Power BI dependency | Statutory reports and explain-to-entry stay inside the product, and customers pay for nothing extra |
| Migration | Opening balances per account and dimension, open receivables and payables, open projects and unbilled time, and master data. One canonical CSV or JSON format per entity, imported as commands, with reconciliation reports. Older history stays in the previous system, with a read-only export archived | Fast, reliable go-live. Full history import is slow and error-prone |
| Banks | Release 1: camt.053 statement files in, pain.001 payment files out. Next: direct connections to LHV Connect, Swedbank Gateway and SEB Baltic Gateway | Files work with every bank today. Direct connections follow once the core works |
| Security testing | Release 1 runs on automated security scanning, a written threat model and tenant-isolation tests. An external penetration test happens before the second pilot goes live | Proportionate for one pilot customer; independent assurance before the customer base grows |
| Monitoring | OpenTelemetry instrumentation sent to Azure Monitor and Application Insights, with every command traced by its ID | Managed and Azure-native. The instrumentation is an open standard, so switching backend is a configuration change |
| CI and deployment | GitHub Actions: build, unit and property tests, Postgres integration tests, load tests on demand, and deployment to Azure through OIDC with no stored secrets | The code is already on GitHub |
| Pricing | Deferred until the first pilot shows how customers use the product. Customers pay their own AI usage either way | Usage data first, then price |
| Compliance owner | Villem owns the Estonian compliance spec. Claude drafts it from official sources with links and flags every rule it is unsure about | The team is Villem plus AI agents |

**Debugging partner code**

- **A local instance.** The source is public, so partners run the whole system on their own machine (one command, Docker) and can debug the core and their plugin locally. A CLI loads a plugin into the local instance and reloads it on every change.
- **Hosted sandbox tenants.** Partners who prefer not to run it themselves develop against sandbox tenants in our cloud, with the same CLI.
- **Execution traces.** In local instances and sandbox tenants, every command records a full trace: which hooks ran, their JSON input and output, the reads they made, fuel used, policy decisions and the resulting events or typed errors.
- **Replay.** Any command from a local instance or a sandbox, or a production command a customer shares, can be replayed with a different plugin version. Handlers and hooks are pure, so the replay is exact.
- **Local unit tests.** Plugin kits include a mock host, so partners test and step through their own code locally in their own language.
- **Specification by scenario.** Our modules' behaviour is documented as readable test scenarios (given these events, this command produces these events), the same ones the conformance suite runs.

**Risks**

| Risk | Mitigation |
| --- | --- |
| One person reviews everything the AI agents write | Correctness is carried by tests, not by reading code: property-based invariants, conformance scenarios, trial-balance replays. Small increments, each with an independent AI code review |
| Costing and close bugs appear months later | Property-based tests on invariants, Directo trial-balance replays, parallel run before go-live |
| Scope creep toward a full ERP before anything ships | Three releases, each ending in a pilot and a go/no-go. Features only when a pilot customer needs them |
| Kernel concurrency fails under load | Spike and load test at month-end volume before any module code |
| Prompt injection through inbound documents | Extraction separate from decision, consequence classes, provenance in policies, injection cases in every eval suite |
| Funding runway | BC consulting funds the build. A fixed share of Villem's time is ring-fenced for it |
| Agent errors erode trust | Suggest-only default, simulate before commit, reversible postings, explain on everything |
| Estonian regulatory changes (data-based VAT return in 2027, e-invoicing mandate) | Localization as its own module with its own release cycle. Every VAT-relevant line carries the data any return needs |

**Prior art to study (clean-room, behaviour only):** Tryton for stock valuation and accounting, ERPNext for the document lifecycle and metadata, TigerBeetle for ledger invariants.
