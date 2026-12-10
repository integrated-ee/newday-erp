# Slice 1 — sales invoice end to end

**Goal.** The first thing Villem can run and click: sign in, set up a company, create a customer,
post a sales invoice with VAT, see the journal lines, simulate before committing, correct by
reversal, explain any number, and do the same from Claude through MCP. Thin, but on the real
kernel, so every later feature lands on a working app.

**Status.** Draft by the orchestrator, 5 Nov 2026. Villem chose to let agents build from it
immediately and review it afterwards; changes after review become follow-up issues.

**Issues in the slice** (milestone "Slice 1"): #23 #157 #52 #166 (foundation), #24 #25 #26 #27
#28 #29 #30 (kernel), #31 #107 (contracts, MCP), #33 (audit and explain), #46 #47 (identity),
#57 #58 #60 #160 #165 #64 (finance setup, customers, tax, country pack), #65 (sales invoices),
#54 #114 #115 #118 #119 #120 (UI). Each issue builds only what this spec needs; the rest of the
issue stays open for later.

Notation: **Given** state or events · **When** command · **Then** events, journal lines or a typed
error (`code`, field). Amounts in EUR unless stated. "Simulate" means the same command run as a
dry run.

## 1. Kernel

| # | Given | When | Then |
| --- | --- | --- | --- |
| K1 | Empty tenant | Any command | Runs through one pipeline: validation, pure handler, phase-2 commit; result has events, journal lines, numbers drawn |
| K2 | A command already committed with id X | The same command with id X again | Returns the original result; nothing new is written (idempotent) |
| K3 | Any valid command | Simulate it, then execute it | Simulate returns exactly the events, journal lines and number preview that execute writes; simulate writes nothing |
| K4 | A handler that would produce lines summing to 0.01 | Execute | Refused `kernel.unbalanced-entry`; nothing written |
| K5 | A posted journal entry | Any attempt to update or delete ledger rows | Refused by the database |
| K6 | Two writers posting invoices in series SI concurrently, with retries and injected failures | 200 invoices | Numbers SI-1…SI-200, no gaps, no duplicates. Every number is drawn from the series `numbering.series` answers; the built-in answer is today's series (#549, [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md)) |
| K7 | A command read row R in phase 1; R changed before phase 2 | Commit | The command reruns from phase 1; the result reflects the new R |
| K8 | Period October closed | Post with posting date in October | Refused `period.closed` with the suggested command `period.reopen` or a date in the first open period |
| K9 | Any command fails validation | Execute | Typed error with stable code, field, rule and suggested next command |
| K10 | A replayed event store | Rebuild projections | Identical state |

## 2. Identity (local dev)

| # | Given | When | Then |
| --- | --- | --- | --- |
| I1 | Local run with seeded dev users `admin@dev` and `accountant@dev` | Sign in on the web app | Token from our token service (OpenIddict), scoped to tenant `dev` and its companies |
| I2 | No token | Call the API | 401 |
| I3 | `accountant@dev` without the setup scope | `company.create` | Refused `auth.missing-scope` naming the scope |
| I4 | An MCP client registered as an agent principal | Lists tools | Sees only the commands its scopes allow, plus `simulate` and `explain` |

## 3. Company and accounting setup

| # | Given | When | Then |
| --- | --- | --- | --- |
| S1 | Tenant `dev` | `company.create` (name, reg. no, base currency EUR, country EE) | Company exists with periods for the current year open |
| S2 | New company, country EE | `countrypack.apply` (Estonian pack) as a simulated plan, then execute | Chart of accounts, VAT setup (24% standard, 13%, 9%, 0%), posting groups, number series SI and SC created; simulate lists every record it will create, and also `number-series.prefixes/{company}` (RDN74; #549, [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md)) |
| S3 | Pack applied | `account.create` with a duplicate number | Refused `account.duplicate` |
| S4 | The core | Build | No core project mentions Estonia; the pack lives in `Localization.EE` (architecture test) |

## 4. Customers

| # | Given | When | Then |
| --- | --- | --- | --- |
| C1 | Company set up | `customer.create` (name, reg. no, VAT no, address, payment terms 14 days, posting group DOMESTIC) | Customer exists, version 1 |
| C2 | Customer version 1 | `customer.update` name | Version 2; history shows actor, time, command, before and after |
| C3 | — | `customer.create` without a name | Refused `customer.name-required` (field `name`) |
| C4 | Customer version 2 | `customer.restore-version` 1 | Version 3 equal to version 1 (master data set back by command, history kept) |

## 5. Sales invoices

Accounts from the Estonian pack: receivables 1200, revenue 3000, VAT payable 2410.

An invoice without a due date is due by `finance.due-date`, whose built-in rule is the document date plus the customer's
payment terms; the posted events carry `dueDateRule` (#549, [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md)). V1 is unchanged.

| # | Given | When | Then |
| --- | --- | --- | --- |
| V1 | Customer C, posting date 5 Nov 2026 | `sales.post-invoice` with 2 lines: 3 × 100.00 and 1 × 50.00 at 24% | Invoice SI-1, due 19 Nov; lines: 1200 debit 434.00, 3000 credit 350.00, 2410 credit 84.00; VAT date 5 Nov |
| V2 | — | Simulate V1 | Same lines and the number preview SI-1 (not drawn); nothing written; the next real invoice still gets SI-1 |
| V3 | Line VAT rounding: 3 lines of 0.15 at 24% | Post | VAT per line rounded half away from zero, total 0.12 (0.04 × 3), entry balanced |
| V4 | Invoice SI-1 posted | `sales.post-credit-memo` for SI-1 in full | Credit memo SC-1 linked to SI-1; reversing lines; customer balance back to 0. (A credit memo of an invoice not in New Day, with its own lines: `sales.post-standalone-credit-memo`, `docs/specs/standalone-credit-memos.md`, #405.) |
| V5 | — | Invoice with no lines | Refused `invoice.no-lines` |
| V6 | Customer in posting group without a receivables account | Post | Refused `setup.missing-account` with the suggested command to fix the posting group |
| V7 | Invoice in USD at rate 0.92 EUR per USD (rate on the posting date) | Post 100.00 USD | Lines in EUR: 1200 debit 114.08, 3000 credit 92.00, 2410 credit 22.08; amounts in USD kept on the invoice |

## 6. Explain

| # | Given | When | Then |
| --- | --- | --- | --- |
| E1 | SI-1 and SC-1 posted | `explain` the receivables balance of customer C | Lists the entries, each with its command, actor (person or agent), time and source document |
| E2 | SI-1 posted | `explain` the VAT line of SI-1 | Shows the VAT category, rate 24% from the dated rate table and the base |

## 7. Contracts and MCP

| # | Given | When | Then |
| --- | --- | --- | --- |
| M1 | The command records | Build | JSON Schemas, REST endpoints with OpenAPI, MCP tools and UI metadata are generated; CI fails if they drift |
| M2 | Claude connected through MCP with the accountant's scopes | "Simulate an invoice to customer C for 2 hours of consulting at 80 €" | Calls `simulate` for `sales.post-invoice` and returns the journal lines; nothing written |
| M3 | Same | Executes it | Invoice posted; the audit records the agent principal and that it acted for `accountant@dev` |

## 8. UI

| # | Given | When | Then |
| --- | --- | --- | --- |
| U1 | Signed in | Open the app | Home with the command palette; Estonian and English labels; switch company |
| U2 | — | Palette: "new customer" | Customer record form generated from metadata; save runs `customer.create` |
| U3 | A customer | Open the record | Fields, related invoices and a **History** tab (C2) |
| U4 | — | New sales invoice | Designed invoice layout; while typing, a live simulate preview shows totals, VAT and journal lines; Post runs execute |
| U5 | A posted invoice | Click any amount | Explain panel (E1, E2) |
| U6 | A posted invoice | "Credit" action | Credit memo flow with simulate preview (V4) |
| U7 | — | Any refusal | The typed error shown on the field, with its suggested next step |

## 9. Run

| # | Given | When | Then |
| --- | --- | --- | --- |
| R1 | A laptop with Docker | `aspire run` | PostgreSQL, the API, the token service and the web app start; seeded dev tenant, users and an Estonian demo company with 3 customers |
| R2 | Slice merged | Deploy to dev Azure | Reachable at `app.dev.newdayerp.com` with dev users, inside the 100/month budget |

## Not in the slice

Payments and bank import, purchase invoices, projects, KMD, e-invoicing, Directo migration,
agents beyond MCP access, policies and approvals, custom fields, plugins, multi-tenant fleet
operations. Their issues continue after the slice.
