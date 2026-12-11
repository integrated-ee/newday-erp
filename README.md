# New Day ERP

New Day is an ERP built so that AI agents can do the routine work while people supervise. Every
change is a typed command, posting is deterministic, and any command can be simulated before it
commits, so a person or an agent sees what will happen before it happens. People work in a web
app; agents use the same commands through MCP and REST, under the same rules.

**Status:** in active development, not ready for production use. It runs end to end on a laptop
with a demo company. The country packs so far are Estonia and the EU.

| Home | Sales invoice with simulation |
| --- | --- |
| ![Home: key figures, VAT due and what is waiting](docs/design/screenshots/readme-home.png) | ![A new sales invoice: the simulation shows the number, totals and journal lines before anything is saved](docs/design/screenshots/readme-invoice-simulate.png) |
| **VAT return (KMD)** | **What the AI agent did, and why** |
| ![The Estonian VAT return (KMD) with annex INF](docs/design/screenshots/readme-vat-return.png) | ![The activity log filtered to the AI agent: each command with the person it acted for, the record, its reason and its sources](docs/design/screenshots/readme-agent-reasons.png) |

Screenshots from the generated demo company (`tools/NewDay.DemoData`); every name and number in them is made up.

## Run it locally

You need:

- the .NET 10 SDK
- Docker, running
- Node.js 22.15 or newer

Ports 5173, 5180, 15180, 19180 and 20180 must be free. No cloud account and no configuration is needed.

```
git clone https://github.com/integrated-ee/newday-erp.git
cd newday-erp
dotnet run --project src/NewDay.AppHost
```

With the Aspire CLI installed, `aspire run` does the same. The first start takes a few minutes:
it pulls the container images, installs the web app's packages and creates the database.

| What | Where |
| --- | --- |
| Web app | http://localhost:5173 |
| API, sign-in and MCP | http://localhost:5180 (`/mcp` for MCP clients, `/openapi/v1.json` for the API description) |
| Aspire dashboard: logs, traces, links to every service | the login URL printed at start (http://localhost:15180) |

What starts: PostgreSQL 17, Gotenberg (renders PDFs), Mailpit (catches every email the server
sends, so nothing leaves your machine; open it from the dashboard), the server and the web app.
The e-invoice operator and the tax authority are local stand-ins: nothing is sent to a real one.

### Sign in

Open http://localhost:5173, choose **Sign in** and pick a user. Development users have no passwords.

| User | Can |
| --- | --- |
| `admin@dev` (Dev Admin) | Everything in every company, including setup |
| `accountant@dev` (Dev Accountant) | Work in the demo company |

On first start the server creates the demo company **Demo OÜ**: an Estonian chart of accounts, VAT
rates, posting groups, number series, the current fiscal year, a few customers and USD as a second
currency. Restarting does not create it again. The data lives in the Docker volume `newday-postgres-data`.

### A first walk

1. Press Ctrl+K and type "new customer" (or **Create customer** on the Customers list). Give it a name, the
   posting group DOMESTIC and a VAT treatment, then **Create customer**.
2. On the customer, choose **New sales invoice**. Add a line: a description, a quantity, a unit price and the
   product posting group SERVICES.
3. The simulation beside the form shows the journal lines and the invoice number before anything is saved.
4. **Post sales invoice**, then open the invoice and click the total or the VAT line to see where the number came from.
5. **Credit** the invoice (a credit memo needs a reason). The customer's balance is back to zero, and the
   customer's **History** tab shows who did what.

### Connect an AI agent

Add `http://localhost:5180/mcp` as an MCP server in a client that runs on your machine and sign in as
`accountant@dev`. With Claude Code:

```
claude mcp add --transport http newday http://localhost:5180/mcp
```

The agent gets a tool for each command its sign-in allows, read tools (reports, key figures, lists), and
`simulate` and `explain`. It can do no more than the person it acts for, and less where its own allow-list or
the company's policies for agents say so. An agent must give a reason with every command.

### More demo data

`tools/NewDay.DemoData` generates a consulting company with two years of activity (customers,
vendors, projects, invoices, payments, bank statements, VAT returns) by sending ordinary commands
day by day. See [docs/system/components/DemoData.md](docs/system/components/DemoData.md).

Two more scenarios move stock:

- `trading-company`: a wholesaler with two locations, FIFO cost, purchase and sales orders,
  back orders, returns, lots and stock counts.
- `manufacturing-company`: the same trade plus a plant, with BOMs, routings, weekly MRP, production
  orders at standard cost, variances and WIP.

Stop the server first, so that only the dev tenant is there. `--scale small` takes a few
minutes; `--scale standard` (two years) takes about ten.

```
dotnet run --project tools/NewDay.DemoData -- generate --target local --scenario manufacturing-company --scale small
```

### Start again from nothing

Stop the stack and remove the volume. This deletes all local data.

```
docker volume rm newday-postgres-data
```

## What it does today

| Area | What works |
| --- | --- |
| General ledger | Chart of accounts, dimensions, general, reversing and recurring journals, periods and close, currencies and revaluation |
| Sales | Customers, sales invoices and credit memos, PDF and email |
| Purchasing | Vendors (bank account changes need a second person), purchase invoices and credit memos, an inbox that takes in e-invoices and bank statement files |
| Payments and banking | Open items, payments, refunds, settlements, write-offs, bank statement import and matching, payment files (ISO 20022) |
| VAT returns | Tax periods; compute, settle and amend returns. Estonia: KMD with the INF annexes, and VD. Filing goes to a local stand-in of the tax authority |
| E-invoicing | Write and read e-invoices (Estonian e-invoice, Peppol UBL), book inbound invoices. Sending and receiving go through a local stand-in of the operator |
| Reporting | Trial balance, balance sheet, income statement, your own report definitions, G/L detail, aged receivables and payables, key figures on the home page |
| CRM | Contacts, interactions, opportunities in a pipeline, quotes that become invoices |
| Projects | Resources, projects, time and expenses, project billing, work in progress |
| Contracts | Recurring customer contracts billed per period |
| Inventory | Items, locations and bins, receipts, issues, transfers and counts, costing by moving average or FIFO |
| Orders | Purchase orders, receipts and invoice matching; sales orders, shipments and invoice matching; returns |
| Manufacturing (in progress) | Work centers, BOMs and routings, standard cost, production orders, co-products, subcontracting |
| Planning | Material requirements planning that proposes production and purchase orders |
| Extensions (WebAssembly) | Sandboxed partner hooks (validators, defaulters, contributors, providers, decision rules, sync reactors), full partner modules (own records, migrations, commands, events, queries), metadata-driven UI extensions, Ed25519 signed packages, deterministic WASI for TypeScript/JS, Rust & TS SDKs and local CLI |

Under every area:

- **Simulate.** Any command can be run as a simulation that returns the same result as the real run, without saving.
- **Audit and explain.** Every change records who did it, on whose behalf and when, and why when a reason is given (an agent must give one). Any balance or line can be traced back to its documents and commands.
- **Corrections by reversal.** Posted entries are never edited. Every posting has a command that reverses it, and master data keeps its version history.
- **Policies and approvals.** A company sets how much an agent may do by itself: run silently, run with a notice, wait for approval, or only suggest.
- **One contract.** The REST API, the MCP tools and the web app's forms are generated from the same command definitions.
- **Country packs.** The core knows no country. Tax rules, return formats, e-invoice formats and charts of accounts ship as a pack per country.

Not built yet: real connections to an e-invoice operator, Peppol and the tax authority,
in-product agents with their own evaluation tests (agents today are outside MCP clients),
and a database per tenant. [docs/system/architecture.md](docs/system/architecture.md)
lists the known gaps.

## Extensions and partner modules (WebAssembly)

Partners and customers extend New Day ERP through **WebAssembly plugins** (Rust or TypeScript/JavaScript) running in an Extism / Wasmtime sandbox (`src/NewDay.Plugins`):

- **Extension hooks:** validators (enforcing or advisory warnings), defaulters, contributors, provider slots, replaceable decision rules (ADR 0041) and synchronous reactors on any core or partner command.
- **Full partner modules:** own versioned records with sequential schema migrations, own commands, events, list queries, views and OAuth scopes — automatically surfaced on REST, OpenAPI 3.1, MCP and the generated React UI.
- **UI extensions:** metadata-driven actions, related lists, named/collapsible sections, field ordering, hidden fields, grid columns and filters on generated views (company-scoped via `extensions.set-ui-extension` or declared in a plugin manifest).
- **Security and determinism:** WASI off at runtime, no network/filesystem/wall-clock access, Ed25519-signed bundles, SHA-256 binary digest and import allow-list verification, instruction fuel/memory/timeout limits, least-privilege `readCategories` (protected kernel/identity/person-data streams blocked), and person-only audited installation (`extensions.install`).
- **TypeScript / JavaScript support:** `extism-js` binaries are merged with the embedded deterministic WASI shim (`sdk/wasi/deterministic_wasi.wasm`) so `Date.now()` returns the command-supplied timestamp, `random_get` uses a deterministic per-command PRNG, and zero WASI imports remain at runtime.

Quick partner workflow using `tools/NewDay.PluginCli` (`newday-plugin`):

```bash
# 1. Generate an Ed25519 signing keypair
dotnet run --project tools/NewDay.PluginCli -- keygen --key-id partner-key-1 --out ./keys

# 2. Run local Wasmtime/Extism scenario and replay-determinism tests
dotnet run --project tools/NewDay.PluginCli -- test --wasm plugin.wasm --scenario scenario.json

# 3. Pack, optionally merge deterministic WASI shim (--merge-wasi), verify and sign
dotnet run --project tools/NewDay.PluginCli -- pack \
  --manifest manifest.json --wasm plugin.wasm \
  --key ./keys/partner-key-1.private.b64 --key-id partner-key-1 \
  --out dist/plugin.bundle.json

# 4. Verify offline before installing via extensions.install
dotnet run --project tools/NewDay.PluginCli -- verify \
  --bundle dist/plugin.bundle.json \
  --public-key ./keys/partner-key-1.public.b64 --key-id partner-key-1
```

See the full **[Partner SDK & Developer Guide](docs/partner-sdk/index.md)** (Rust & TypeScript quickstarts, starter templates in `sdk/templates/`, partner modules, UI extensions, CLI reference and AGPL-3.0 + Section 7 Wasm licensing).

## Read more

| Topic | Where |
| --- | --- |
| Why an ERP for agents needs a different architecture | [docs/why-a-new-architecture.md](docs/why-a-new-architecture.md) |
| How the system is built today, per component | [docs/system/](docs/system/README.md) |
| Every command, event and list | [docs/system/reference/](docs/system/reference/README.md) |
| Building, testing and writing a module | [docs/developing.md](docs/developing.md) |
| Partner SDK & WebAssembly extensions | [docs/partner-sdk/index.md](docs/partner-sdk/index.md) |
| Approved behaviour, with scenarios | [docs/specs/](docs/specs/) |
| Decisions made in code | [docs/adr/](docs/adr/) |
| How work is specified, tested, reviewed and merged | [docs/process.md](docs/process.md) |
| Contributing | [CONTRIBUTING.md](CONTRIBUTING.md) |
| Reporting a vulnerability | [SECURITY.md](SECURITY.md) |

The design intent is in the design doc, [*New Day ERP — Architecture*](docs/design/README.md).

## Stack

- C# on .NET 10 (LTS), PostgreSQL 17+, .NET Aspire for local development
- Web app: TypeScript and React, rendered from the server's metadata; English and Estonian
- Partner plugins: WebAssembly through Extism / Wasmtime (Rust & TypeScript/JS with deterministic WASI shim, Ed25519 signed packages)
- Hosting: Azure, EU region, is the deployment target; nothing needs Azure to run

## Licence

New Day ERP is free software under the GNU Affero General Public License, version 3 only (`AGPL-3.0-only`,
[LICENSE](LICENSE)). If you run a
modified version for others over a network, you must offer them its source. There is no paid edition.

The third-party components it ships, and their licences, are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
