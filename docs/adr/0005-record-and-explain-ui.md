# ADR 0005: Record view, explain panel and the explain/history REST surface

Status: accepted (issues #118, #119, #120, Slice 1 part). Date: 2026-11-05.

Decisions made while building the record engine, the explain panel and the designed sales invoice
layout that the design doc and ADRs 0002 (audit and explain) and 0004 (web UI shell) do not spell out.

## Server

1. **Two thin REST routes over the kernel's read side.** `POST /explain` takes the kernel's
   `ExplainRequest` (target kinds `balance`, `entry`, `line`, `document`) and answers
   `ExplanationResponse`; `GET /history/{category}/{key}` answers `HistoryResponse`. They live in the
   same endpoint group as `/commands` (identity protects them together) and are in the OpenAPI document.
   The wire records (`src/NewDay.Contracts/ExplainWire.cs`) are the kernel's records with streams as
   `category/key` text and journal lines flattened like `JournalLineOutcome`; the mapping adds nothing.
2. **Free text only for a person who asks for it.** `includeFreeText` is honoured only when the caller's
   actor is a person. An agent that asks gets reasons and source labels as null; kinds, ids and content
   hashes are always returned. The endpoint passes the reduced flag to the service, so a replacement
   explain service cannot leak free text to an agent either (design rule 7, ADR 0002 audit §9).
3. **No new registration needed.** When no `NewDay.Kernel.IExplainService` / `IRecordHistory` is
   registered, the endpoints build the kernel's `ExplainService` over the registered `IKernel` if it
   implements `IKernelHistory` (the PostgreSQL and in-memory kernels do); otherwise 503
   `explain.not-available`. An unknown entry, line or document is 404 `explain.not-found`; a malformed
   request (also the kernel's `ArgumentException`) is 400 `contract.invalid-payload`.
4. **Reads need a company the caller belongs to.** Commands are authorized per command
   (`ICommandAccessPolicy`); reads have no command, so a new seam `IReadAccessPolicy` decides them.
   Identity's implementation requires a grant in the request's company (400 `auth.company-required`
   without one, 403 `auth.not-permitted` for a company the caller has no role in); the development
   stand-in allows everything only in Development and Testing and otherwise fails closed. Record history
   is per tenant in the kernel, so the history route also answers 404 for a stream that a command of
   another company changed (tenant-level commands and seeds do not decide). There is no
   read scope yet: any member of the company may explain and see history (follow-up with identity).
   Since then what manages access and personal data needs `identity.admin` (spec
   [identity](../specs/slice-2/identity.md) I61).
5. The OpenAPI addition changes the wire-schema fingerprint, so `contracts/*.json` and the toy snapshots
   under `tests/NewDay.Contracts.Tests/Snapshots/toy` are regenerated (the latter needs `villem-approved`).

## Web

6. **Record types are metadata.** `GET /contracts` may carry `records: RecordMeta[]` (entity, label,
   stream category, title/number/status fields, fields with the same `FieldMeta` as commands, related
   lists, actions, history, journal). Like the rest of the UI metadata it should be generated from the
   module's C# state record. A record is read with `GET /records/{entity}/{id}`
   (`{ id, entity, stream, version, values }`) and related rows with `GET /queries/{name}?{column}={value}`.
   *Update (ADR 0008):* the server generates `records` and `queries` from the modules' view records and
   serves both routes; the mock imitates them.
7. **Explain is opened from metadata, not code.** A money field's `hints.explain` names the target:
   `{ kind: 'balance', party }` (the party is the record or row itself, E1) or
   `{ kind: 'document', numberField }`. Records, record headers, related lists and grid views (a
   report cell) all use it. The journal entries of a document (`journal: true`) explain each line.
   So "any amount" in U5 means every amount that has an explanation in the books: totals, balances and
   every journal line. Net and VAT on the invoice are parts of the document, explained through its
   journal lines; invoice-line amounts are not posted on their own and have no explanation. A document
   is explained by its number, so documents of different series that share a number would be listed
   together (numbers are per series and series prefixes keep them apart today).
8. **The source document is found through event streams.** An entry's command lists the streams it
   appended to; the first whose category is a record type's `stream` is the source document's record.
   No document-number index is needed in the browser.
9. **The explain panel is a sheet on the right** (Radix dialog: focus trap, Escape, "Close"), so the
   record stays visible beside it. It keeps a stack of targets: a line amount drills into the line and
   its facts (E2), "Back" returns. Balance and line targets show the amount; document and entry targets
   do not, because a balanced document sums to zero. Paging uses `after` = the last sequence. Fact labels
   are the module's English text: the kernel's `ExplainFact` has no Estonian label yet (follow-up).
10. **History** loads when its tab is first opened. Who: a person by id; an agent as the neutral tag
   "Agent · {id}" plus "for {person}" (visual language: agent work looks like normal work). Changes are
   "{label}: {before} → {after}", formatted like the record's fields; a creation lists the values only.
11. **Actions on a record** are `RecordAction`s: a command plus a prefill map (`$self` → a reference to
    the record, `$today`, or a field name) and an optional `when` (Credit only while status is posted).
    They open `/records/{entity}/{id}/do/{command}` with the command's designed view, prefilled and
    simulated as soon as it opens (`simulateOnOpen`), so the credit memo shows its reversing lines before
    anything is typed (U6, V4). After a commit the result links to the record of the first event whose
    stream belongs to a record type ("Open Sales invoice SI-1").
12. **Preview totals come from the simulate result.** A designed form view may list `totals`
    (`{ label, event, field }`); the preview shows those event members. The browser computes no total
    (ADR 0004 §4).

## Rough edges from the first screenshots

13. **Currency defaults to the company's base currency**: the field named by the money fields'
    `currencyField` starts with it (and is sent); given values win. This is a stand-in for the server's
    defaulter, and an exception to ADR 0004 §4: once the command has a defaulter (e.g. the customer's
    currency), it supplies the default through simulate and this one goes, so a USD customer is never
    invoiced in EUR because the form filled in EUR first.
14. **Pickers look like pickers**: the lookup has a "Show options" button (pointer only, not in the tab
    order; ArrowDown does the same). Posting groups are setup records, so in the mock `postingGroup` is a
    reference to `customer-posting-group`. The real contract needs a reference hint on that string member
    (the adapter only infers references from `<entity>Id` uuids) — follow-up with the contract hints.
15. **A decimal's scale is its precision, not a display width.** Quantities show the decimals they have
    (3, 1.5), money pads to its scale (2). The value sent is exactly what was typed.
16. **Dates follow the UI language**: Estonian 05.11.2026, English ISO 2026-11-05; timestamps add the
    local time on a 24-hour clock. The English date placeholder is yyyy-mm-dd.

## On the real customer and sales contracts (#207)

18. **The forms use the generated contracts.** The mock serves `contracts/ui-metadata.json` unchanged as
    `GET /contracts` and answers those commands with the server's field names, error codes, events
    (`sales.invoice-posted` with `no`, `net`, `tax`, `total`), streams (`sales.invoice/SI-1`), journal
    lines (receivables first, VAT lines described from the pack in the company's language, e.g.
    "SI-1 Standardmäär 24%"; no account names, as on the server) and tax-line facts. What it still adds
    is listed in the README: companies, queue, views, record types and records, lists and lookups.
19. **Two adapter rules for the generated metadata.** In `<entity>.create` the `<entity>Id` member is the
    new record's id, drawn by the client per intent like `commandId`; elsewhere `<entity>Id` stays a
    reference. Arrays inside lines (`lines[].dimensions`) are left out: no Slice 1 widget edits them.
20. **A designed view may add field hints** (`fieldHints`), data like the rest of the view, for what the
    metadata does not say yet: `lookup` makes a text code a picker (posting group, product posting group,
    tax category, invoice no.), `currencyField` shows a decimal as money (unit price). `validateView` checks
    them. When the generated metadata carries reference and money hints, the views drop them.
21. **Optimistic concurrency from the record.** An action may prefill `$version`; Edit sends it as
    `expectedVersion`, so a stale edit is refused `customer.version-conflict`.

## Not in this change

Comments, @mentions and attachments (#118), and the other designed layouts (purchase invoice, payment,
project, vendor, quote, journal; #120) stay open for later slices.
