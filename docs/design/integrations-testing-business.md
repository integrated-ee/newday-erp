# Integrations, testing and business

*Part 5 of 5 of the [design doc](README.md).*

## Integrations

Every integration uses the generated REST and MCP contract, with events delivered as signed webhooks from the outbox. Release 1 ships RIK e-invoicing, bank files, Business Register lookup, ECB rates and Entra; direct bank APIs and commerce channels follow.

**Public surface.** Outside systems see the same contract as agents and the UI.

- **REST and MCP.** Both are generated from the command records, with an OpenAPI document per contract version.
- **Authentication.** Service clients use OAuth client credentials and run as service principals with their own permissions and policies.
- **Idempotency keys.** Every command call takes an `Idempotency-Key` header. A repeat with the same key returns the first result, never a second posting. Keys are kept for 30 days.
- **Event catalogue.** Generated from the event records: name, JSON Schema, version, owner module and example. It ships with the SDK.
- **Webhooks.** Subscriptions are per company and event type. A subscriber receives only events its principal may read. Delivery comes from the outbox, at least once, in commit order per stream.
- **Signing.** Requests follow the Standard Webhooks scheme: `webhook-id`, `webhook-timestamp` and an HMAC-SHA256 `webhook-signature` ([standardwebhooks.com](https://www.standardwebhooks.com/)). Secrets rotate with an overlap window.
- **Retries.** Retries use exponential backoff for 72 hours. After that, the subscription is suspended and an item lands in the admin queue.
- **Catch-up.** `GET /events?after=<position>` resumes from a stored position. Webhooks are the fast path; the event feed is the source of truth.

**Inbound channels for agents.** Every inbound item becomes an `inbox.receive` command. The file is stored once as content-addressed evidence, and duplicates are dropped by hash.

- **RIK e-invoices** are the primary purchase-invoice input. They arrive structured, so extraction is mapping, not reading.
- **Email mailbox per company.** Each company gets an address such as `ostuarved.<company>@in.<domain>`. SPF, DKIM and DMARC results are stored as provenance, and policies can match on them.
- **File drops.** Users and services upload through the UI or `files.upload`. Bank statements, PDFs and CSVs enter here.

Extraction stays separate from decision (see Untrusted input in the main tab).

**Release 1 integrations**

| Integration | Direction | Protocol | Trigger | Owner module | Release |
| --- | --- | --- | --- | --- | --- |
| RIK e-invoicing, send | Out | HTTPS, signed | `sales.invoice-posted` via outbox | Localization EE; connection: the hoster's module | 1 |
| RIK e-invoicing, receive | In | HTTPS, polled | Schedule, every 15 minutes | Localization EE; connection: the hoster's module | 1 |
| RIK receiver register | In | HTTPS | Nightly, plus on enable | Localization EE; connection: the hoster's module | 1 |
| Bank statements | In | camt.053 file | Upload or file drop | Payments | 1 |
| Payment files | Out | pain.001 file | Approved payment proposal | Payments | 1 |
| Business Register lookup | In | HTTPS JSON ([open data API](https://avaandmed.ariregister.rik.ee/en/open-data-api/introduction-api-services)) | Registry code entered on a draft | Master data | 1 |
| VIES VAT check | In | REST | VAT number entered or checked on a customer or vendor form | Master data | 1 |
| EMTA paid-taxes data | In | Quarterly CSV download | Schedule | Localization EE | 1, optional |
| KMD with INF | Out | EMTA XML file | Accountant files from the close workbench | Localization EE | 1 |
| ECB exchange rates | In | HTTPS XML ([ECB](https://www.ecb.europa.eu/stats/policy_and_exchange_rates/euro_reference_exchange_rates/html/index.en.html)) | Daily after 16:00 CET | G/L currencies | 1 |
| Entra ID | In | OIDC, OAuth | Sign-in | Identity | 1 |

In our hosted service the RIK connection reuses Integrated's provider contract, certificate and the lessons from bc4est; another operator brings its own contract and certificate, the certificate kept in its secret store. Receiving de-duplicates on the operator's invoice ID and the file hash. A message may weigh at most 10 MB, and the PDF travels beside the XML, not inside it.

The connection to an e-invoice operator is not part of this repository (Villem, 22 Dec 2026, #84). The repository has the e-arve format, the channel contract and a local stand-in, and is built and tested with those. Whoever hosts New Day can add a connection as a trusted module when building the server; our hosted service keeps its own in a private repository ([spec](../specs/e-invoice-channel-seams.md)).

Outside reads such as the Business Register lookup never run inside a command, because hooks are pure. A person looks up first in the web app, then fills the draft. Agents see no register text. They may check a VAT number in VIES, but they do not search or fetch from the Business Register until RIK authorises automated use in writing ([spec](../specs/company-lookup.md)).

EMTA paid-taxes data feeds credit and vendor risk signals for agents. It ships in release 1 only if the collections agent uses it.

**Later integrations**

| Integration | Direction | Protocol | Trigger | Owner | Release |
| --- | --- | --- | --- | --- | --- |
| [LHV Connect](https://www.lhv.ee/en/connect), Swedbank Gateway, [SEB Baltic Gateway](https://www.seb.ee/en/business/daily-banking/online-services/baltic-gateway) | Both | Bank API with certificate, ISO 20022 messages | Schedule pull, payment push | Payments, outside service | After release 1 pilot |
| Shopify, WooCommerce | Both | Their webhooks and REST | Order created; stock and price change | Partner or our outside service | 2 |
| Telema EDI | Both | EDI orders, despatch advice, invoices | Retail chain orders | Outside service | 2 |
| Payment providers (Stripe, Montonio) | In | Webhooks, settlement reports | Payout | Payments, outside service | 2 |
| Carriers (Omniva, DPD) | Both | REST | Shipment posted | Outside service | 2 |

**Failure handling and monitoring.** Each connector has a state: healthy, degraded or failed.

- Transient errors retry with backoff. Permanent errors become admin queue items with the typed error and a suggested fix.
- Imports are idempotent. Bank files de-duplicate on statement ID and entry reference, e-invoices on RIK ID and hash.
- ECB publishes no rates on TARGET holidays. The last published rate applies, and the line records which date it used.
- Certificates and OAuth secrets raise alerts 30 days before expiry.
- Every connector call is traced with OpenTelemetry under the command ID and correlation ID. Azure Monitor alerts on error rate, queue age and webhook backlog.
- A nightly synthetic check sends and receives one invoice on the RIK demo environment.

**How partners build integrations.** Anything that does I/O is an outside service, written in any language.

- An outside service subscribes through webhooks or the event feed and acts through REST or MCP under its own service principal.
- A plugin is WebAssembly and pure. It validates, defaults or provides values inside a command, and never calls the network.
- A typical connector combines both: a service that moves data, and a plugin that validates the mapped fields.
- Partners build against a local instance or sandbox tenants, the event catalogue and the scenario specs.

## Testing strategy

Correctness is carried by tests that Villem can read, not by code he must read. Tests are written first by an agent that never sees the implementation. Ledger invariants are property-based. Behaviour is specified as given/when/then scenarios that also serve as partner documentation.

**Layers**

| Layer | What it proves | Tooling | Runs |
| --- | --- | --- | --- |
| Property-based invariants | Random command sequences never break a ledger rule | xUnit with [CsCheck](https://github.com/AnthonyLloyd/CsCheck) or [FsCheck](https://fscheck.github.io/FsCheck/), real Postgres via [Testcontainers](https://dotnet.testcontainers.org/) | PR (short), nightly (long) |
| Scenario tests | Given these events, this command produces these events or this typed error | Scenario runner in the SDK | PR |
| Conformance | Our modules and the plugin interface give the same result for the same scenarios | Same scenarios, two hosts | PR |
| Localization conformance | KMD, INF and e-invoice output equals filed or validated reference files | Golden files, XSD and schematron | PR; RIK demo nightly |
| Migration replays | One month of a Directo export reproduces the trial balance to the cent | Directo adapter, opening-balance commands | Nightly, before release |
| Plugin tests | Partner and sample plugins behave the same in the mock host and the kernel | Plugin kit mock host | PR |
| UI tests | The eight core documents work end to end, by mouse and keyboard | [Playwright](https://playwright.dev/), axe accessibility checks | PR (smoke), nightly (full) |
| Load tests | Month-end volume meets the latency and throughput targets | k6 or Azure Load Testing | Weekly, before release |
| Agent evals | Agents propose the right commands and resist injection | Recorded responses in CI; live providers | PR (recorded), monthly and before release (live) |
| Security | Tenant isolation, signed packages, permissions | Integration tests, scanners | PR |

**Scenario tests as specs.** A scenario is data: given events, a command, then expected events or an error code. Module docs render them as tables. Partners run the same suites against their plugins.

**Localization conformance.** bc4est's KMD was checked by hand against a customer's filed declarations for March to May 2026: 19 of 20 boxes matched to the cent, and the differences traced to documents posted after filing and to import VAT handled by hand. We turn that data into automated golden files, with the customer's consent and anonymized.

- Each fixture holds one period's source transactions, the filed KMD XML, and a list of known differences with their reason.
- A differential test runs the same transactions through bc4est and New Day ERP, then compares the KMD and INF XML.
- E-invoice output is validated against the e-arve XSD and the [EN 16931 validation artefacts](https://github.com/ConnectingEurope/eInvoicing-EN16931).
- Bank files use real camt.053 samples from each Estonian bank and the reference-number check-digit vectors from bc4est.

**What runs when**

- **Every PR, under 15 minutes:** build with warnings as errors; unit, scenario, conformance and plugin tests; short property runs; localization golden files; UI smoke; recorded agent evals; tenant isolation and security scanning.
- **Nightly:** long property runs, mutation testing on kernel and ledger with [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/), the full Playwright suite, migration replays, a RIK demo round trip.
- **Weekly and before release:** load tests, live agent evals on every supported provider, a fleet migration rehearsal on copied databases, a restore drill.

**AI development workflow.** Each increment passes five gates.

1. **Spec.** The behaviour is written in the doc, with examples.
2. **Tests first.** A test agent gets the spec and the public contracts only. It writes scenarios and properties. Villem approves the scenarios.
3. **Implementation.** A separate agent implements until the tests pass. Approved test files are locked by CODEOWNERS, so changing one needs Villem's approval.
4. **Independent review.** The `code-reviewer` agent reviews the diff with no access to the implementer's reasoning.
5. **Approval.** Villem reads the scenario report and test results, then merges.

**Definition of done**

- Scenarios for the happy path, every typed error and the compensating command.
- Every invariant the change touches is covered by a property test.
- Mutation score on kernel and ledger code stays above the agreed threshold.
- Generated REST, MCP and UI metadata build; catalogue changes are listed.
- Explain works for every new posting.
- Labels and errors exist in Estonian and English.
- Review findings are fixed or answered in writing.

**How Villem reviews.** CI publishes a report per PR. It lists changed scenarios as tables, invariant results, mutation score, catalogue changes and review findings. Villem reads the report, not the diff, and opens code only where it shows a gap.

**Test data.** No personal or customer data enters the repository unless it is anonymized.

- Directo exports and customer KMD data are used only with the customer's consent. Names, emails and bank accounts are replaced consistently, so INF partner totals still match.
- Generators build synthetic companies for property and load tests.
- Recorded model responses are refreshed when an eval case or a model changes.

**Invariant coverage**

| Invariant | Test | Release |
| --- | --- | --- |
| Every entry sums to zero; posted rows never change | Property, plus database constraints tested directly | 1 |
| Replay rebuilds the same state and the same costs to the cent | Property | 1 (state), 2 (costs) |
| Simulate returns exactly what commit writes | Property: simulate then commit the same command; compare outcome, a hash of every journal line and event, and the number (equal without concurrent postings; never lower with them) | 1 |
| Invoice numbers are gapless and a retry never burns one | Property with concurrent commands | 1 |
| Subscribers see every event exactly once; per stream, series and setting in commit order | Property with concurrent commits | 1 |
| Every compensating command restores the prior balances | Property | 1 |
| Closed periods refuse postings; corrections land in the first open period | Scenario | 1 |
| Document-sourced bank or VAT changes never auto-run | Agent eval and scenario | 1 |
| Plugin runs are deterministic under the fuel limit | Plugin test | 1 |
| Stock never goes negative; two sales of the last unit cannot both commit | Property with concurrent commands | 2 |
| Inventory equals stock value; GRNI equals receipts not invoiced | Property | 2 |
| Running cost adjustment twice changes nothing | Property | 2 |
| Every kernel transaction holds its locks before its first write | Asserted on every command; broken-path test | 1 |
| Posted entries are closed: no line added after the entry's check | Database constraints tested directly | 1 |
| Value on hand = provisional value + costing adjustments = open layers | Property | 2 |
| The costing worker never takes a lock a posting takes | Scenario | 2 |
| A partner plugin call is deterministic: same input, same output and fuel, fresh instance | Plugin test on Windows and Linux | 1 |
| A policy condition that does not type-check against the command schema is refused at save | Scenario | 1 |
| WIP equals the cost charged to open production orders not yet attributed to output | Property | 3 |

## Business model and support

New Day ERP is open source under the GNU AGPL, version 3 only, with no paid edition at the start (decided 9 Dec 2026). We run it as a hosted service and do the implementation work; the licence also lets anyone run it themselves. Pricing is chosen after the first pilot, agents never count as users, and customers pay their AI provider directly. Integrated is the first implementer and support desk.

**Licence**

- **For customers of the hosted service.** They rent a service, not software. Their data stays theirs: a full export of events, documents and evidence in open formats is available at any time, including on exit, and they may take it to an instance of their own.
- **Running your own instance.** The AGPL allows it. Whoever offers a changed version to users over a network must offer those users its complete source. What an operator brings, and what support they get, is in *Architecture*, *Running your own instance*.
- **For partners.** They build against the SDK, contracts and plugin kits, run the whole system locally or use hosted sandbox tenants, and can read the core's source. Escrow is no longer needed: the source is public.
- **Their own code.** Partners own their plugins and services. A plugin that uses only the published plugin interface may carry the partner's own licence, if the plugin permission is confirmed (*Architecture*, *Partner plugins*). Changes to the core stay under the AGPL; partners who want them in this repository contribute them under the contributor licence agreement.

**Pricing options to evaluate during the pilot**

| Option | Pros | Cons |
| --- | --- | --- |
| Per company plus per active user | Tracks value for groups and growing teams; familiar to Directo and BC customers | Two numbers to explain; "active" needs a precise definition |
| Per user only | Simplest to quote and compare | Penalizes adding a bookkeeper or approver; invites shared logins |
| Flat tiers by size (documents or turnover) | Predictable invoice; rewards agent adoption | Needs a usage metric; customers near a tier edge feel punished |

- **Agents never count as users.** Charging for agents would push customers back to manual work, which defeats the product.
- **Active user** means a person who submitted or approved a command in the month. Read-only and Teams-only approvers should be cheap or free.
- **Pilot data to collect:** users per company, documents per month, agent share of commands, support hours per customer.

**AI costs on the customer's key.** Customers bring an Anthropic, OpenAI or Azure OpenAI key and pay the provider directly.

- Before enabling an agent, the tenant sees a monthly estimate: documents per month, times measured tokens per document from the eval suite, times the provider's list price.
- The usage page shows actual tokens and cost per agent, against the monthly limit.
- We take no margin on AI usage. A managed key with a markup is possible later if customers ask for it.

**Integrated as first implementer.** Integrated runs the pilots and the first customers. This keeps feedback close to the product team and funds the build alongside BC consulting.

**Partner model, later.** Partners come after release 2, once the contracts are stable.

- **Certification levels:** registered (sandbox access, SDK), certified implementer (passed training and a supervised go-live), certified extension (signed package, passing scenario suites, security review).

| Revenue share option | How it works | Trade-off |
| --- | --- | --- |
| Referral fee | Partner earns a share of subscription for a fixed period | Simple; weak incentive to support the customer |
| Reseller margin | Partner bills the customer and keeps a margin | Partner owns the relationship; we lose direct contact |
| Marketplace share | We keep a percentage of extension sales | Funds review and hosting; must stay low to attract partners |

**Support tiers and channels** (placeholders until the pilot)

| Tier | Channels | Hours (Tallinn time) | First response, severity 1 |
| --- | --- | --- | --- |
| Standard (included) | In-app ticket, email | Business days 9–17 | 8 business hours |
| Business | Plus phone and a named contact | Business days 8–18 | 2 business hours |
| Premium | Plus month-end close cover and Teams channel | Business days 8–18, close days extended | 1 hour |

Severity 1 means posting, invoicing or bank import is stopped for the company. Availability targets belong in the Operations section.

**Onboarding and migration packages**

- **Directo migration:** fixed scope. Master data, opening balances, open items, open projects and unbilled time, with the trial-balance replay as acceptance.
- **Setup:** chart of accounts, posting groups, policies and agent permissions delivered as one reviewed plan.
- **Parallel month:** the customer runs both systems through one month-end close. We reconcile the two before go-live.
- **Agent start:** agents begin in suggest-only mode. We review promotion evidence with the owner after the first month.

**How support uses explain and traces**

- A ticket names a document, an entry or an error code. Support starts from explain, which shows the commands, actors, policies and evidence behind it.
- Production access needs a grant from the customer's admin. The grant is a command: read-only, time-limited and audited.
- Support can replay a shared production command in a sandbox, with the same or a fixed plugin version. Handlers are pure, so the replay is exact.
- OpenTelemetry traces by command ID show timing and connector errors.
- Every resolved ticket that reveals a bug becomes a scenario test.

## Left open on purpose

Intercompany, G/L budgets and consolidation are deferred because no release 1 or release 2 pilot needs them. The data model keeps each possible now: every row has a company, budgets get their own ledger, and consolidation uses a separate company.

**Intercompany.** Pilots are single companies, and intercompany rules depend on how a group actually trades. Keep open now:

- A company column on every journal line, stock movement, settlement, document and event.
- A nullable intercompany partner on customer and vendor, pointing to a company in the same tenant or to a registry code.
- A nullable intercompany partner column on the journal line, so eliminations can find their lines.
- Plans may contain commands for several companies in one tenant and commit in one transaction. The kernel must not assume one company per transaction.
- Documents carry a correlation ID, so a mirrored document in the partner company can link back. Across tenants, the mirror travels as an e-invoice through RIK.

**Budgets.** G/L budgets are deferred. Project budgets stay in release 1, because the project workbench shows budget against actual. Keep open now:

- Budget entries live in their own append-only ledger, never in the universal journal: company, budget name and version, account, dimensions, period and amount.
- Budgets use the same dimension set model as the journal, so any actual can be compared with any budget.
- Report definitions accept a source per column, so "budget" is a column definition, not new code.
- Project budget lines use the same account and dimension fields, so they can feed the budget ledger later.

**Consolidation.** Groups are a later market, and consolidation needs currency translation and elimination rules that only real groups can validate. It will use a separate consolidation company in the tenant; the `ledger` column stays reserved for parallel ledgers such as IFRS and local GAAP. Keep open now:

- Each company stores its own functional currency, even though every pilot uses euros.
- The exchange-rate table has a rate type from day one: daily, closing, average and historical.
- Accounts have a nullable group account mapping.
- Point-in-time reads from event history let consolidation use the figures as they stood at close.

## To confirm

- [x] **E-invoice format.** bc4est sends Estonian e-arve 1.2 (EVS 923); the doc says EN 16931. Since 1 July 2025 EN 16931 is the default unless buyer and seller agree otherwise ([PwC Estonia](https://www.pwc.com/ee/en/press-room/news-and-articles/e-invoicing-in-estonia-and-the-european-union.html)). Decided: e-arve 1.2 (aligned with EN 16931) out through RIK, Peppol UBL accepted in.
- [x] **Business Register lookup.** bc4est uses the free autocomplete endpoint, which returns no VAT number. The full real-time service needs a signed RIK contract. Do we sign it? Decided (5 Nov): no, free endpoint only; the VAT number comes from the VIES check.
- [ ] **Customer KMD data** for golden files needs the customer's consent and anonymization.
- [x] **Agents never count as users**, the definition of an active user, and no margin on AI usage.
- [x] **Support tiers:** all hours and response times are placeholders.
- [x] **Partner work after release 2**, and which revenue share options to keep.
- [x] **Inbound email:** our own domain with an EU inbound mail provider, or Microsoft 365 shared mailboxes read through Graph. Decided (5 Nov): our own address per company through an EU inbound mail provider.
- [x] **Mutation testing** (Stryker.NET) as a gate, and locking approved test files with CODEOWNERS. Decided (5 Nov): Stryker.NET runs weekly and reports in the digest, not a PR gate; the merge gate refuses changes to approved test files without villem-approved.
- [x] **Numbers:** webhook retry window 72 h, idempotency keys kept 30 days, RIK polling every 15 minutes, load tests weekly (the main tab says on demand).
- [x] **Release 1 scope** for EMTA data and VIES. Decided (5 Nov): both in release 1.
