# Documents, reporting and migration

*Part 4 of 5 of the [design doc](README.md).*

## Document output

Documents are rendered once, when they become final, from a versioned Liquid template and a typed data contract. The output is a PDF/A-3b stored by content hash, and the e-invoice XML is built from the same data. Reprints return the stored bytes; nothing is rendered again.

**Document types.** All share one pipeline; only the data contract and the default template differ.

| Document | Release | Becomes final when | Number | Channel |
| --- | --- | --- | --- | --- |
| Sales invoice | 1 | `sales.post-invoice` commits | Gapless series, assigned at commit | E-invoice through RIK if the customer is in the receiver register, otherwise email |
| Credit memo | 1 | Posting commits | Its own gapless series | Same as invoice |
| Quote | 1 | `sales.issue-quote` commits (no ledger effect) | Series plus revision (Q-1001/2) | Email |
| Order confirmation | 1 (template); 2 (with sales orders) | Order is released | Order number | Email |
| Customer statement | 1 | Sent; the snapshot is stored | None, identified by customer and as-of date | Email |
| Payment reminder | 1 | `collections.send-reminder` commits | Non-gapless series | Email |
| Purchase order | 1 (non-posting); 2 (with receipts) | `purchase.issue-order` commits | Series | Email |
| Later | 2–3 | Delivery note, pick list, prepayment invoice, balance confirmation, production papers. Labels use ZPL, not HTML |  |  |

**Data contract.** Each document type has a C# record, such as `SalesInvoiceDocument`, and the source generators emit its JSON Schema as they do for commands. The contract holds raw typed values: company, party, lines, the VAT breakdown, totals, the payment reference (7-3-1 check digit), bank accounts and labels. Formatting is done by template filters using the template's culture. Contracts are semantically versioned, and each template declares the contract version it targets.

**Templates as data.** A template is a versioned record: a Liquid body, header and footer partials, CSS, and asset references (fonts) stored as blobs by hash. The logo is not part of a template: it belongs to the company, is stored as a blob by hash, and every template can print it.

- Variants are chosen in this order: customer-specific, then company and language, then the company's default language, then our system default.
- We ship system defaults in Estonian and English, carrying what bc4est's layouts carry: registry code, VAT number, bank details and payment reference.
- Changes are commands: `documents.define-template`, `documents.activate-template-version`, `documents.set-template-for-party`. Each is versioned and reversible.
- When a template is saved, every variable path is checked against the data contract. An unknown field is an error, not an empty string.
- Fonts are embedded open fonts covering õ, ä, ö, ü, š and ž, because PDF/A requires embedded fonts.

**Preview through simulate.** Simulating `documents.define-template` renders the last five real documents of that type plus fixed edge cases: 60 lines, long names, a foreign currency, reverse charge, a negative credit memo. It returns the PDFs, Liquid errors, contract mismatches and page overflow warnings.

**Rendering pipeline**

1. A posting event commits, for example `InvoicePosted`.
2. An async reactor in the documents module builds the contract from projections at that event's position, so the output matches the committed state.
3. Fluid renders HTML with limits on steps, recursion, output size and time. Only the contract model is registered, with no file provider beyond the template's own partials.
4. Gotenberg's Chromium route converts the HTML with `pdfa=PDF/A-3b`. Gotenberg applies PDF/A in a LibreOffice second pass, and its docs warn that writing metadata breaks PDF/A ([Gotenberg docs](https://gotenberg.dev/docs/convert-with-chromium/convert-html-to-pdf)), so we set no metadata after conversion.
5. The PDF is stored by SHA-256. A `DocumentRendered` event records the hash and the template, contract and renderer versions.
6. For invoices and credit memos, the e-arve XML embeds that PDF, as the RIK interface expects.

Gotenberg runs as an internal container with no outbound network, so a template cannot fetch URLs. Chromium output is not byte-for-byte reproducible, which is why the stored PDF is the legal copy. veraPDF validates every template fixture in CI and a nightly sample in production. Month-end batches go through a queue with a concurrency limit, because the PDF/A pass is slow.

**Numbering and finality.** Drafts and previews carry a "MUSTAND / DRAFT" watermark and show the next number only as a hint. A posted document never changes: a correction is a credit memo, and a template change never alters PDFs already issued.

**Email**

- The transport sits behind one interface, `IEmailTransport`. Release 1 implements Azure Communication Services Email and generic SMTP through MailKit (MIT, [repo](https://github.com/jstedfast/MailKit)). Postmark or Amazon SES can be added as adapters.
- Message records, templates, retries and delivery state live in our database; a provider is only a pipe.
- **Bounces.** Provider delivery events become `documents.delivery-status-recorded`: delivered, soft bounce, hard bounce, complaint or suppressed. A hard bounce flags the contact address and creates a queue item. A corrected address is a consequence-class change, so it never auto-runs.
- **Sender domains.** A tenant sends from its own domain after it publishes SPF and DKIM records ([ACS sender authentication](https://learn.microsoft.com/en-us/azure/communication-services/concepts/email/email-domain-and-sender-authentication)). Until then we send from our domain with the tenant's address as Reply-To. Gmail requires SPF or DKIM from every sender, with DKIM keys of at least 1024 bits, and DMARC above 5,000 messages a day ([Gmail sender requirements](https://support.google.com/a/answer/81126)).
- Subject and body are Liquid templates per language. Invoices and reminders are transactional mail, so they need no unsubscribe link.

**Attachment and evidence storage**

- Each tenant has one blob container with content-addressed keys (SHA-256 of the plaintext). A metadata row in the tenant database holds the hash, media type, filename, source, retention class and personal-data key ID.
- Deduplication works within a tenant only.
- Blobs get version-level WORM time-based retention set per blob at write time, by default seven years from the end of the financial year ([Azure immutable storage](https://learn.microsoft.com/en-us/azure/storage/blobs/immutable-storage-overview)).
- Evidence containing personal data is encrypted with the person's key before it is stored. Erasure deletes the key, which works even under WORM.
- The store holds rendered documents, inbound email (.eml), received PDFs and XML, user attachments, report snapshots and the migration archive.

**Agents and templates**

- Agents never edit live templates. A template an agent proposes goes to the owner's queue with its simulate preview.
- The reminder agent picks overdue items with a deterministic query, and policy decides the reminder level. The agent may write only `agent_note`: plain text, at most 600 characters, HTML-encoded on render.
- Amounts, due dates, IBANs and reference numbers come only from the contract. A validator rejects any note containing an IBAN, a URL, or an amount not in the data.
- Sending is `collections.send-reminder`, which starts in suggest-only mode. Customer replies are untrusted input.

**Libraries considered**

| Library | Licence | Use |
| --- | --- | --- |
| Fluid | MIT ([repo](https://github.com/sebastienros/fluid)) | Chosen. Native Liquid with allow-listed members and execution limits. Its docs say it "is not a security sandbox", so we set every limit |
| Scriban | BSD-2-Clause ([repo](https://github.com/scriban/scriban)) | Fallback |
| Gotenberg | MIT ([repo](https://github.com/gotenberg/gotenberg)) | Chosen. Chromium plus LibreOffice for PDF/A-1b, 2b, 3b and 4 |
| veraPDF | GPLv3+ or MPL 2.0 ([repo](https://github.com/veraPDF/veraPDF-library)) | PDF/A validation in CI, used under MPL 2.0 |
| MailKit | MIT | SMTP transport |

## Financial and statutory reporting

One engine runs every financial, statutory and management report from definitions stored as data. It reads balance projections, explains every cell down to the entry, and exports the XBRL annual report, Excel, CSV and Parquet.

**Report definition model.** A definition is versioned master data, changed with `reporting.define-report`.

- **Parameters:** company, period, as-of time, comparison periods and dimension filters.
- **Rows:** a code, labels in Estonian and English, and a type: heading, account selector, total, or formula. An account selector uses ranges, categories or tags; a row can also filter by dimension, flip the sign, hide zeros, or expand by account or dimension value.
- **Columns:** balance at a date, net change, prior year, YTD, variance, or percentage. Each column has its own period expression (CP, CP−1Y, FY), dimension filter and currency.
- **Formulas:** arithmetic on row and column codes only, plus `sum`, `abs` and divide-if-nonzero. The grammar is deliberately not Turing-complete.
- **Coverage check:** a statutory statement must map every balance-sheet and P&L account exactly once, or activation is blocked. A new account raises a queue item: "map account 4120 to statement lines".

Simulating a definition returns its output on current data, the unmapped accounts, and a check that the balance sheet balances.

**Two time axes.** The period axis uses the posting date. The as-of axis uses the time an entry was recorded, so we can show "March as it stood at close, before corrections". An earlier as-of subtracts the journal lines recorded after that event position, which stays cheap because late corrections are few.

**Fast execution**

- The balance projection's grain is company × ledger × account × fiscal month × dimension\_set\_id, holding debit, credit and net in EUR and in currency. The four global dimensions are columns on it.
- A date range that doesn't align to months adds raw journal lines for the partial edges.
- Each definition compiles to one SQL query with grouping sets, run in a repeatable-read snapshot; formulas are evaluated afterwards in C#.
- The projection is asynchronous and rebuildable. Every report states the event position it reflects.
- Targets: trial balance for 12 months over 1 million journal lines in under 1 s; a balance sheet with comparatives in under 500 ms.

**Explain from every cell.** Each cell carries its query: account set, period range, dimension filter and as-of position. A formula cell explains to its operand cells. An amount cell explains to totals per account, then to journal lines, command, source document, actor and evidence. Exports keep an explain link for every cell.

**Standard report set, release 1**

| Report | Built from | Must reconcile to |
| --- | --- | --- |
| Trial balance (per account, optionally per dimension) | Balance projection | Journal sums to zero |
| G/L detail and journal listing | Journal | Trial balance |
| Balance sheet | Definition in the et-gaap form | Assets equal liabilities plus equity |
| Income statement (by nature; by function as an option) | Definition | Year result on the balance sheet |
| Cash flow (indirect) | Balance changes plus a cash-flow class per account | Change in cash accounts |
| Aged receivables and payables | Settlements projection, as-of date, configurable buckets | Control account balances |
| KMD with INF and VAT reconciliation | VAT fields on the journal | VAT accounts |
| Project profitability | Journal with the project dimension, time ledger, WIP | Project WIP accounts |
| Customer and vendor balance confirmation | Settlements; a read and a printable page. The document comes later (*Document types*; decision lead, 22 Dec 2026, open to Villem's review; [#194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)) | Aged report |

The KMD logic stays in the localization module; this framework renders it.

**XBRL annual report**

- **Filing:** the e-Business Register accepts annual report data as an uploaded XBRL file ([RIK](https://www.rik.ee/en/e-business-register/annual-report)), due within six months of the financial year end. Only the Estonian version is signed and submitted.
- **Taxonomy:** et-gaap is published at [xbrl.eesti.ee](https://xbrl.eesti.ee/), built on XBRL 2.1 and Dimensions 1.0. The newest package is et-gaap-2026, effective 1 January 2026. Legal basis: Minister of Finance regulation no. 99 of 13 December 2017, amended in 2025 ([Riigi Teataja](https://www.riigiteataja.ee/akt/111032025007)).
- **Scope:** release 1 generates the primary statements (balance sheet and income statement). Numeric notes and the cash flow statement come in release 2 (Villem, 14 Dec 2026, #89 Q3). Narrative parts are completed in the portal.
- **Coverage:** checked when the report is read, only for accounts with amounts in the year; an unmapped account with an amount blocks the file. No queue item is raised for a new account; a reactor on `account.created` can add one later (Villem, 14 Dec 2026, #89 Q11).
- **Comparatives:** the prior year's figures are entered per statement line (typically from last year's filed report). A comparative-balance import, when built, can fill the same record (Villem, 14 Dec 2026, #89 Q12).
- **Taxonomy package:** the et-gaap package may be committed and shipped; it is listed in the third-party notices with its source and terms as published (Villem, 14 Dec 2026, #89 Q1).
- **Mapping as data:** keyed by taxonomy version, element QName and context dimensions; the source is a report row or an account selector, plus a sign. A new taxonomy year is a new mapping dataset in the localization module, not code.
- **Validation:** the product checks the file's structure in-process before download. Arelle (Apache 2.0, certified validating processor, [repo](https://github.com/Arelle/Arelle)) validates generated files against the taxonomy in tests only; a run-time sidecar is added only if RIK refuses files that pass our tests (Villem, 14 Dec 2026, #89 Q4).
- **Submission:** download the file, then upload it in the portal. We found no documented filing API.

**Excel export.** ClosedXML (MIT, [repo](https://github.com/ClosedXML/ClosedXML)) writes formatted reports with real numbers, euro formats, frozen headers and explain links. Very large G/L detail uses the Open XML SDK (MIT, [repo](https://github.com/dotnet/Open-XML-SDK)) or CSV. EPPlus is excluded, because commercial use requires a paid licence.

**CSV and Parquet for BI.** Every report and view exports RFC 4180 CSV (UTF-8, ISO dates, dot decimals). A scheduled feed writes the journal, dimension sets, accounts, parties and projects as Parquet (Parquet.Net, MIT, [repo](https://github.com/aloneguid/parquet-dotnet)) to storage the customer owns. Power BI, Excel or DuckDB can read it with no dependency on us.

**Scheduling and distribution**

- A schedule is data: report, relative parameters ("last closed month"), format, recipients and channel (inbox, email, blob drop), created with `reporting.schedule-report`.
- Runs use the owner's permissions. External recipients need a policy approval, because email escapes row-level security.
- Each output is stored as a snapshot by hash with its event position, so emailed numbers stay explainable after later corrections.
- A month-end pack runs on the period soft-close event.

**Agents**

- Agents answer through `reporting.run` and `query` with their own permissions. They never total raw lines themselves.
- An agent picks an existing definition or drafts an ad-hoc one; ad-hoc definitions are saved only after a person approves them.
- Narratives such as variance commentary are labelled drafts. A check rejects any number in the text that doesn't match a cell.
- Statistics Estonia's data-based reporting adds monthly submissions from 2027 ([stat.ee](https://www.stat.ee/en/reporting-30)); it will run through the same definitions.

## Data migration

Migration loads an opening position, not history, through the same commands as daily work. Each run is idempotent, reconciled to Directo, and rehearsed in a sandbox tenant before cutover.

**Canonical package**

- A manifest records the source system, extract time, cutover date, company, file hashes, row counts and control totals.
- One JSON Lines or CSV file per entity, each with a JSON Schema generated from its import command. Original documents sit in a folder keyed by hash.
- Imports call the regular commands where they exist, such as `customers.create`. Opening items use `migration.*` commands, allowed only while the company's status is "migrating".
- Every row has a source key (system, entity, source ID). The idempotency key is a hash of tenant, company, entity, source key and payload version.
- Re-importing an unchanged row does nothing. A changed master-data row becomes an update command. A changed opening item must be reversed and imported again.
- Validation runs in four layers: schema, references, business rules (through simulate, so the real validators fire), and control totals. Errors return row, field, code and a suggested fix.
- The whole package simulates before anything commits.

**Directo specifics**

- The Directo REST API ([api\_direct](https://wiki.directo.ee/en/api_direct)) uses an `X-Directo-Key` header, allows about 60 requests a minute, and syncs incrementally by `ts` and a `deleted` log.
- It exposes `accounts`, `transactions`, `objects` (dimensions), `projects`, `customers`, `suppliers`, `invoices`, `receipts`, `purchase_invoices`, `purchase_payments`, `nettings`, `resources` (work and time entries) and `expenses`. Each key's resources are listed in its `openapi.json`. The classic `xmlcore` interface documents only items, customers and stock levels ([xmlcore](https://wiki.directo.ee/en/xmlcore)).
- The adapter is an outside service. It reads the API and writes the canonical package, never our database.
- Mapping tables for accounts, VAT codes, objects to dimensions, payment terms and employees to resources are package data, edited in a review view.
- **Not verified yet** (needs a Directo key): whether invoices carry an open amount (otherwise computed as total minus receipts and nettings at cutover), how object levels map to our dimensions, whether invoice PDFs can be fetched, and which Directo reports export to Excel as reconciliation baselines.

**Order of import**

1. Company, fiscal calendar, periods, currencies and number series. Each series continues from Directo's last number.
2. Chart of accounts, dimensions and values, VAT setup, posting groups, payment terms and bank accounts.
3. Statement definitions, so the reconciliation reports run.
4. Customers, vendors, contacts, resources, service items and price lists. Customer reference numbers carry over unchanged.
5. Projects and recurring contracts.
6. Monthly summary postings for the current fiscal year.
7. Open receivables and payables.
8. Opening balances for all other accounts.
9. Unbilled time, expenses and project WIP.
10. Reconciliation sign-off; the company status changes to live and the `migration.*` commands are locked.

**Opening balances as commands**

- `migration.post-opening-balance` takes an account, dimension set, EUR amount and, for currency accounts, the currency amount. It posts the day before cutover against a migration clearing account.
- Control accounts reject direct postings. Their balances come only from open items, so subledgers equal the G/L by construction.
- After a mid-year cutover, `migration.post-period-summary` posts the net change per account × dimension set into each earlier month of the year, and those periods close at once. YTD reports and the annual report then work without full history.
- The clearing account must reach zero, or go-live is blocked.

**Open items.** Each carries the original number, date, due date, reference number, currency and rate; the original and open amounts plus any unrealized FX already booked, so realized gains compute correctly; and a link to the original PDF. Items whose VAT date is before cutover are flagged `vat_declared` and never appear in our KMD or INF. Payments quoting old reference numbers match normally.

**Projects and unbilled time.** Each open project imports with its customer, status, billing method, contract value, amount invoiced to date and WIP. Unbilled time and expense entries import one by one, so they bill through normal commands. Remaining milestones import with their amounts. The project WIP total must equal the WIP accounts.

**Cleansing with agent help.** An agent scans the package and flags duplicate parties by registry code, invalid registry or VAT numbers, IBAN checksum failures, missing emails, inactive parties with no open items, unused dimension values and dormant accounts. Proposals arrive as one plan in the queue for people to approve, and decisions are saved in the mapping files so re-runs reproduce them. Changes to bank accounts, VAT numbers and addresses never auto-apply. Directo itself is never changed.

**Reconciliation reports**

| Check | Tolerance |
| --- | --- |
| Trial balance at cutover, per account, against Directo | 0.00 |
| Balances per account × dimension | 0.00 |
| Open AR and AP per party and currency, against the Directo aging report and control accounts | 0.00 |
| Unbilled hours and value per project | 0.00 |
| Row counts per entity, minus approved exclusions | Exact |
| Migration clearing account | 0.00 |

**Dry runs.** Each run imports into a fresh sandbox tenant, which one database per tenant makes cheap. There are at least three: first mapping, cleansed data, then a timed rehearsal on a cutover-day extract. The anonymized packages join the regression suite.

**Trial-balance replay**

1. Import the position at the start of month M.
2. Replay all of month M's Directo documents as normal commands, using Directo's exchange rates.
3. Compare the closing trial balance per account and dimension.

The test passes when every account matches to the cent and KMD boxes match the filed return. Each difference is classified as mapping, VAT rounding method, FX or timing.

**Cutover**

- **T−4 weeks:** mapping sign-off.
- **T−2 weeks:** timed rehearsal and user training.
- **T−2 days:** master-data freeze in Directo.
- **Cutover at month end:** opening balances post provisionally. Late Directo postings for the old month follow for about ten days, then `migration.adjust-opening-balance` trues them up.
- **Parallel run:** both systems run through one month-end close, then the go/no-go. Until then Directo stays the system of record, and the tenant can be dropped and imported again.

**What stays in Directo.** Full history stays in Directo: closed documents, payment history and filed KMD returns. An archive extract (API data as Parquet plus document PDFs) goes to WORM blob storage for seven years, readable in a read-only "legacy" view outside the ledger. Prior-year totals per account import as comparative balances, not postings. Corrections to KMD periods before cutover are prepared from the archive.

## To confirm

- [x] **E-invoice format.** RIK's interface (as used in bc4est) sends Estonian e-arve 1.2 XML with the PDF embedded; received invoices may arrive as Peppol UBL. Decided: e-arve 1.2 (aligned with EN 16931) out through RIK, Peppol UBL accepted in.
- [x] **Release 1 scope additions:** quotes (`sales.issue-quote`) are in release 1 as part of basic CRM (decided). Still open: a non-posting purchase order in release 1. Decided (5 Nov): no; purchase orders come with release 2. The order confirmation template goes live with release 2 sales orders.
- [x] **Mid-year cutover:** monthly summary postings for the current year and comparative balances for the prior year, so YTD and the annual report work.
- [x] **Email provider:** Azure Communication Services Email as the default, with SMTP through MailKit. Microsoft's ACS page warns of breaking changes and retirements, so check before committing.
- [x] **PDF/A-3b** with no XML embedded in the PDF; the e-arve XML embeds the PDF instead.
- [x] **Fluid** over Scriban for templates.
- [x] **Projection grain** includes `dimension_set_id`, not only the four global dimensions.
- [x] **XBRL scope** in release 1: primary statements, uploaded by hand; numeric notes and cash flow in release 2 (14 Dec 2026). Ask RIK whether a filing interface exists.
- [x] **Number series** continue from Directo's last numbers.
- [x] **Cutover approach:** provisional opening position, then a true-up about ten days later.
- [x] **Directo access:** keep read-only access at least until the first annual report after cutover; verify open-amount fields, object levels, PDF access and Excel exports with an API key.
