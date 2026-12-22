# New Day ERP — the system as built

This folder records how the system is built **today** (#446). It is kept current in every pull request: a change to
`src/NewDay.<X>/` updates `components/<X>.md` in the same PR (local CI and the git pre-push hook check it; see
`CLAUDE.md`). The design doc [*New Day ERP — Architecture*](../design/README.md) stays the source of intent; this folder is the record of
what was built. Where the two differ, the component page says so.

- [Architecture](architecture.md): the kernel, how a command runs, hosting, modules, localizations, plugins, data.
- Components: one page per project in `src/` — see the table below.
- [Reference](reference/README.md): every public command, event and list, generated from `contracts/ui-metadata.json`
  by `python3 tools/system-docs.py generate`. Never edit it by hand.
- Decisions: [specs](../specs/) (approved behaviour, with scenarios), [ADRs](../adr/) (decisions in code), the
  decision log issue #194.

| Component | What it does |
|---|---|
| [Kernel](components/Kernel.md) | Module catalog, pure plan runner, built-in commands, two-phase PostgreSQL commit, audit, explain and history |
| [Kernel.Abstractions](components/Kernel.Abstractions.md) | Public types modules code against: commands, events, decisions, hooks, slots, journal, read surface |
| [Kernel.Testing](components/Kernel.Testing.md) | Test kit: in-memory kernel, scenario DSL, property helpers, PostgreSQL 17 fixture |
| [Contracts](components/Contracts.md) | Generates schemas, OpenAPI, MCP tools and UI metadata; serves the REST and MCP surface |
| [Host](components/Host.md) | ASP.NET host: kernel, token service, access checks, generated surfaces, module routes, platform workers |
| [Plugins](components/Plugins.md) | WebAssembly plugin host on Extism, Ed25519 signed extension packages, install-time checks and hook bridges |
| [Server](components/Server.md) | Composition root: ships modules and country packs, fills channels, seeds demo company, migrate and projection modes |
| [Web](components/Web.md) | React web app rendering forms, lists and records from server UI metadata; en/et |
| [Modules.Finance](components/Modules.Finance.md) | Company, accounts, dimensions, posting and tax setup, tax engine, currencies, calendars, country packs |
| [Modules.Ledger](components/Modules.Ledger.md) | General, reversing and recurring journals, period-end exchange-rate revaluation, ledger close blockers |
| [Modules.Payments](components/Modules.Payments.md) | Open items, payments and refunds, settlements, exchange differences, write-offs, payment references |
| [Modules.Banking](components/Modules.Banking.md) | Bank accounts, statement import and matching, bank postings, payment files, inbox statement imports |
| [Modules.Sales](components/Modules.Sales.md) | Customers, sales invoices, credit memos, standalone credit memos, issued numbers, internal correction marks |
| [Modules.Purchasing](components/Modules.Purchasing.md) | Vendors with four-eyes bank account control, purchase invoices and credit memos, internal correction marks |
| [Modules.EInvoicing](components/Modules.EInvoicing.md) | Sends and receives e-invoices through localization formats and channels; inbound booking, workers, leases |
| [Modules.TaxReturns](components/Modules.TaxReturns.md) | Tax periods; computes, files, settles and amends returns through localization-supplied definitions and channels |
| [Modules.Documents](components/Modules.Documents.md) | Templates, PDF rendering, attachments, content store, document email and the inbox |
| [Modules.Reporting](components/Modules.Reporting.md) | Report definitions, standard statements, G/L detail, aged reports and home key figures |
| [Modules.Crm](components/Modules.Crm.md) | Contacts, interactions, opportunities in a pipeline, and quotes that become invoices |
| [Modules.SalesAssistant](components/Modules.SalesAssistant.md) | Who to contact today and why: a daily list of follow-ups from ERP signals, with feedback by stated rules |
| [Modules.Projects](components/Modules.Projects.md) | Resources, projects, time and expenses, project billing and WIP posting |
| [Modules.Contracts](components/Modules.Contracts.md) | Recurring customer contracts billed per period through sales invoices |
| [Modules.Inventory](components/Modules.Inventory.md) | Items, locations and bins, stock documents without orders, costing by moving average or FIFO |
| [Modules.Orders](components/Modules.Orders.md) | Purchase orders, receipts and invoice matching; sales orders, shipments and invoice matching; returns |
| [Modules.Manufacturing](components/Modules.Manufacturing.md) | Work centers, BOMs and routings, standard cost roll-up, production orders, co-products, subcontracting |
| [Modules.Planning](components/Modules.Planning.md) | Material requirements planning: a computed plan that proposes production and purchase orders |
| [Localization.EE](components/Localization.EE.md) | Estonian pack: chart, VAT, KMD/INF/VD with EMTA fake, annual report `EE-ANNUAL`, e-arve, templates, demo company |
| [Localization.EU](components/Localization.EU.md) | EU rules: ECB rates and TARGET calendar, VAT prefixes, ISO 20022 files, Peppol |
| [DemoData](components/DemoData.md) | Tool (`tools/`): generates a demo company by sending ordinary commands day by day; verifies the result |
| [SearchBench](components/SearchBench.md) | Tool (`tools/`): the global search benchmark, run by hand |

AppHost (Aspire) and ServiceDefaults have no pages of their own; [Server](components/Server.md) describes them.

## Where to read it

These pages, the specs, the ADRs and the process are published privately at **https://docs.newdayerp.com**. Only invited
readers can see them (an Entra sign-in with the `docsreader` role). `tools/publish-docs.sh` builds `docs/` with MkDocs
and deploys it from main after a green full CI; `tools/publish-docs.sh --invite <email>` invites a reader (#461).
