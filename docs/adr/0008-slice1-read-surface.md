# ADR 0008: The read surface for Slice 1, MCP explain, demo data

Status: accepted for Slice 1 (Slice 1 integration; spec sections 6–9 and R1). Date: 2026-11-05.

Slice 1 must run end to end on the real server with no mock. The web app reads companies, records,
lists, lookups, a queue and views that only the mock served (web ADR 0004 item 10). These are the
decisions made to serve them, to wire the MCP `explain` tool, and to seed demo data.

## Read surface

1. **Modules register their reads with the kernel's module builder**, next to their commands:
   `RecordRead(RecordReadDefinition)`, `Query(QueryDefinition)`, `Lookup(LookupDefinition)` and
   `View(json)` (`NewDay.Kernel.Abstractions/ReadSurface.cs`). The catalog checks names are unique.
   A read is a function of a `ReadScope` (tenant, company, the state store, read models, explain):
   it runs outside the command pipeline, may do I/O, and never writes. Handlers keep reading
   through `IReadContext`.
2. **Metadata is generated from C# view and row records** (design rule 5): a record's fields and a
   query's columns are the public properties of its view or row type, with `[Label]` per language
   and UI attributes: `[Reference(entity)]`, `[Money(currencyField)]`, `[Importance]`,
   `[ExplainBalance(partyKind)]`, `[ExplainDocument(numberField)]`, `[Hidden]`, `[Filter]`,
   `[Option(value, language, text)]`. `GET /contracts` gains `queries` and `records` (present only
   when a module registers one) in the shape the web app reads (`QueryMeta`, `RecordMeta`), and the
   checked-in `contracts/ui-metadata.json` covers them. `[Reference]` on a command field adds
   `x-reference` to its schema and `reference` to its UI field, so the UI can offer a lookup for a
   code such as `postingGroup` (#194 item 5 starts here; groups, widgets and keywords stay open).
3. **Current state is read through `IStateStore`**, which both kernels implement over what handlers
   read (the `stream` table on PostgreSQL): one stream or record, or a keyset page of a category by
   key prefix (`{company}:`). Reads are as of the last commit, so a record opened right after a post
   shows it. Small lists (customers, invoices of a company) are read whole and sorted and paged in
   memory (`QueryPaging`), bounded at 5 000 rows per company; a SQL-sorted read is a later change.
4. **Read models where they fit (#28).** Customer balances in the customer list come from the
   asynchronous read model `sales.customer-balances` (posted invoices less credit memos, base
   currency, keyed `{company}:{customerId}`) *(superseded by ADR 0011 item 12: the list reads the ledger)*. The host catches a read model up to the last commit
   before reading it (read your writes); there is no background projector yet. A customer record's
   balance comes from the ledger through explain (the party's balance on every account), so it is
   the number its explain panel lists.
5. **Endpoints** (in the authenticated contract group; errors are `ErrorResponse` with typed errors):

   | Route | Answers | Refusals |
   | --- | --- | --- |
   | `GET /companies` | `CompanyResponse[]` of the tenant the caller may work in (`ICompanyAccess`; identity: the principal's role companies, every company for an all-companies role), by name | 401 |
   | `GET /queue` | `[]` until approvals land | read access (below) |
   | `GET /views` | the modules' views (JSON objects) | 401 |
   | `GET /records/{entity}/{id}` | `{ id, entity, stream, version, values }` | read access; 404 `record.not-found` for an unknown entity, a missing record or another company's |
   | `GET /queries/{name}?{filter}=v&limit=&after=` (and `q`, `sort`, `{range}From`, `{range}To`, see below) | array of rows; header `X-Next-After` when more follow | read access; 404 `query.not-found` (also tenant-wide queries); 400 `query.unknown-filter` (field = the parameter), `query.invalid-paging`, `query.invalid-sort`, `query.invalid-filter` |
   | `GET /lookup/{entity}?q=&limit=` | `[{ id, label, detail }]`, case-insensitive match on id, label or detail | read access; 404 `lookup.not-found`; 400 `query.invalid-paging` |

   *Read access* is identity's read check (`IReadAccessPolicy`, from PR #202): 400
   `auth.company-required` without a company, 403 `auth.not-permitted` for a company the principal
   has no role in. Without a kernel the read endpoints answer 503 `read.not-available`.
   Record ids are what the route takes: a customer's id, a document's number (`SI-1`); the
   company-prefixed stream key (`{company}:SI-1`, as explain's event streams carry it) is accepted
   too, and must name the caller's company.
   *Amended by docs/specs/slice-4/list-usability.md (#245): `/queries` also takes `q` (a search over the query's
   `[Searchable]` columns, word starts as lookups match; refused as `query.unknown-filter` on a list without them), `sort`
   (`{column}` or `-{column}`, one `[Sortable]` column; else 400 `query.invalid-sort`) and, per `[RangeFilter]` date column,
   `{column}From` / `{column}To` (ISO, inclusive). A status filter takes only its options and a range only ISO dates (else
   400 `query.invalid-filter`). The UI metadata of each query lists `search`, `sortable`, `defaultSort`, `filters` and
   `ranges`. A search or a filter the read's partition does not cover is a bounded scan: a page may end early at the scan
   budget with fewer rows (possibly none) and `X-Next-After` to continue. A cursor continues only the query it was made
   for; with another one it is 400 `query.invalid-paging`.*
6. **Entities in Slice 1.** Records `customer`, `sales-invoice`, `sales-credit-memo`; queries
   `customer.list`, `sales.invoice-list` (filter `customerId`), `sales.credit-memo-list` (filters
   `customerId`, `invoiceNo`), and tenant-wide `company.list` behind `/companies`; lookups
   `customer`, `sales-invoice`, `customer-posting-group`, `tax-category`, `product-posting-group`,
   `currency`. Views: the designed sales invoice and credit memo forms and the customer and invoice
   lists, shipped by the sales module as JSON. Their `fieldHints` make codes pickers (posting group,
   product posting group, tax category, invoice number), which `[Reference]` on the command fields now
   also says: until the web adapter reads the generated `reference`, both exist (follow-up: read it and
   drop the hints). *Done in ADR 0009 item 9: the web app reads `reference` and the views keep only the
   money hint.* The invoice's `currency` stays a text field, because the money hint needs it.

   Known limits, accepted for Slice 1: a declared `[Filter]` is applied by the module's read function, not
   generically; lists read a whole category and sort in memory (bounded at 5 000 rows), and the PostgreSQL
   scan orders by `key COLLATE "C"`, which the primary key's collation does not serve (an index on
   `(category, key COLLATE "C")` comes with the kernel's next schema version); the read check does not yet
   compare the token's tenant with the database's single tenant (only one tenant exists until
   multi-tenant hosting).
   *Amended by ADR 0015 (#256): lists and lookups read list indexes a page at a time, and lookups match the start
   of the id or of a label or detail word instead of "contains".*

*Amended by [docs/specs/mcp-parity.md](../specs/mcp-parity.md) (#578) decision 3:* the read surface is no longer REST
only. `GET /companies`, `/queue`, `/queries/{name}`, `/records/{entity}/{id}`, `/lookup/{entity}`, `/principals/{id}`
and `/history/{category}/{key}` are declared once in `ReadRoutes.All` and are also the MCP tools `list_companies`,
`get_queue`, `query`, `get_record`, `lookup`, `get_principal` and `get_history`, which run the same handlers; the read
part of `GET /contracts` is the MCP tool `describe_read`. Item 7 stands. `GET /search` (#122) and
`GET /approvals/{approvalId}` (#116) joined them later.

## MCP explain

7. **The MCP `explain` tool runs the kernel's `IExplainService`**, the same service as `POST /explain`
   (the contracts' own placeholder seam is removed). Its input is a flat record (`McpExplainInput`:
   `kind` = document, balance, entry or line, and that kind's fields), because tool schemas are reduced
   to keywords every LLM provider accepts and a polymorphic target would not survive that. It applies
   the same read access check, and its answer is `POST /explain`'s with reasons and source labels
   always null: on MCP, agents never get free text from outside (design rule 7, #194 item 3).
   *Superseded by [ADR 0042](0042-untrusted-text-for-persons-only.md):* one rule now holds on every surface.

## Demo data (R1)

8. **The demo company gets three customers and a USD rate**, as one more plan after the company and
   pack plan (`EstonianDemoCompany.DemoDataPlan`): Põhja Puit OÜ, Aknad ja Uksed AS and Saare Kala OÜ
   (domestic, with registration and VAT numbers and addresses), and `USD` with 0.92 EUR per USD from
   1 Jan 2026 (spec V7). Its ids derive from the company only, so a restart is a duplicate and changes
   made since are never overwritten.
9. **Where it seeds.** Development and Testing as before (dev tenant seeded); there `Seed:DemoData=false`
   keeps the company but leaves out the customers and the rate. Staging (dev Azure, which must never run
   as Development, #194 item 6) only with `Seed:DemoData=true`; Production never. (Identity still refuses
   to start outside Development and Testing until its hosted keys land, so Staging seeds once that is done.)

## Other

10. **Tax category names do not repeat the rate.** A tax line reads `{number} {category name} {rate}%`
    (ADR 0007 item 6), so the Estonian pack's `REDUCED-9` is now "Vähendatud määr (raamatud, ravimid)"
    and `ZERO` "Nullmääraga käive" (pack version 2); no category name names a rate. Companies that applied version 1 keep the old name until `tax.update-category`.
11. **The token service allows the web app's origins (CORS).** The web app runs on its own origin and
    signs in from the browser: it reads the discovery document and posts the code to `/connect/token`.
    The server allows `GET` and `POST` from exactly the origins of the web client's registered redirect
    URIs (`Identity:WebRedirectUris`, plus the two local defaults), without credentials (no cookie is
    involved). The policy covers the whole server, not only the token service: OpenIddict answers
    discovery in middleware, outside endpoint routing, so an endpoint-only policy would miss it. The API
    itself is called through the web app's same-origin `/api` proxy with a bearer token, so allowing
    those origins on it grants nothing a bearer token does not already grant.
12. **A module can offer a kernel command on the surfaces.** `IModuleBuilder.Surface<TCommand>()` puts
    one of the kernel's built-in commands on REST, MCP and the UI metadata (ADR 0006 item 5 left the
    choice to a surface). Finance offers `period.reopen`, which a `period.closed` refusal suggests (K8);
    its scope is `setup.admin` as before.
13. **Aspire runs the web app against the real server** by default; `Web:UseMock=true` brings the mock
    back for UI work without a server.
