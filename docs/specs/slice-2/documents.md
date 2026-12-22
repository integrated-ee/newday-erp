# Slice 2 — documents: invoice PDF and attachments

**Goal.** A posted sales invoice or credit memo becomes a PDF/A-3b after posting, from a versioned Liquid template
and a typed document model built from what was posted: the customer's party snapshot (never its current record)
and the payment reference issued with the invoice. The PDF is stored by its SHA-256 and attached to the document;
a person previews and downloads it from the invoice page. An issued PDF never changes: rendering again makes a
new version. Any record can carry attachments stored the same way. Estonian companies get Estonian and English
templates that carry every field KMS §37(7) asks for.

**Status.** Draft by the documents test author, 6 Nov 2026; updated 10 Nov 2026 for the party snapshot (#247),
payment references (payments), and re-rendering as a new version; the orchestrator's answers to the open questions
and the implementation's decisions recorded 10 Nov 2026 (see *Open questions* and *Implementation decisions*). From the design doc's *Document output* and
*Attachment and evidence storage* (Documents, reporting, migration tab). Agents build from it; Villem reviews
afterwards.

**Issues.** #83 (document output pipeline), #90 (default templates: in this slice only the sales invoice and the
sales credit memo, Estonian and English), #94 (attachments and evidence storage). Email (#93) is not in this slice.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events,
records or a typed error (`code`, field). Company "Demo OÜ" (reg. no 12345678, EUR, country EE) with the Estonian
pack (its payment setup is EE-731) and the modules finance, sales, payments, documents. Customer C "Acme OÜ"
(10000001, EE100000001, "Tartu mnt 1, Tallinn", record version 1). SI-1 = spec V1 (3 × 100.00 + 1 × 50.00 at
24%, posted 5 Nov 2026, due 19 Nov, total 434.00) with C's snapshot of version 1 and payment reference `13`
(payments Y1/Y61). "C moves" = `customer.update` to "Acme Group OÜ", EE199999999, "Narva mnt 5, Tartu"
(version 2), as in `docs/specs/party-snapshot.md`.

## How it fits together

- **Module `documents`** (`NewDay.Modules.Documents`, core, country-neutral). It owns templates, the company's
  document profile, the document model, the template engine (Fluid, MIT), template selection, the render worker
  and attachments. It reads sales, payments and finance state; nothing in those modules depends on it.
- **Templates are versioned records.** `documents.define-template` saves a new version of template `code`
  (record `documents.template/{company}:{code}`); it is never used until a version is activated.
  `documents.activate-template-version` makes that version the company's template for its document type and
  language (record `documents.template-selection/{company}:{type}:{language}`, which keeps a copy of the
  activated content, so a later define never changes what is in use). `documents.set-template-for-party` pins a
  language and optionally a template version for one customer and document type. Every change is a record
  version with its history; the way back is activating the earlier version (or setting the earlier values again).
- **System default templates** are shipped in code, not stored: the core ships neutral English templates for both
  document types (`system.sales-invoice.en`, `system.sales-credit-memo.en`) with no country's legal wording;
  `Localization.EE` ships Estonian and English ones for companies whose country is EE (`ee.sales-invoice.et`,
  `ee.sales-invoice.en`, `ee.sales-credit-memo.et`, `ee.sales-credit-memo.en`), with the Estonian legal labels
  (KMKR, registrikood, viitenumber, käibemaks, kreeditarve). Modules offer them by implementing
  `ISystemTemplateSource`.
- **Document model (data contract 1.0.0).** `SalesInvoiceDocument` and `SalesCreditMemoDocument` hold raw typed
  values built from the posted document's event (`SalesInvoicePosted`, `SalesCreditMemoPosted`), the company
  (`CompanyState` and the `documents.company-profile` record), the payment reference of the invoice's open item
  (`payments.open-item/{company}:{no}`, `OpenItemOpened.PaymentReference`) and the tax categories — never from
  tables, never from the customer's current record. Templates see them as `document.*` in snake_case
  (`document.customer.vat_number`, `document.payment_reference`, `line.unit_price`), plus `render.language`,
  `render.time`, `render.is_draft`, `render.template_code`, `render.template_version`. Formatting is done by
  filters in the template's language.
- **The buyer is the party snapshot.** `document.customer` = the event's `Customer` (`PartySnapshot`: name,
  registration number, VAT number, address, version) with the customer id. A credit memo's is its own event's
  (which copies the invoice's). A document posted before snapshots existed has the posted name (`CustomerName`)
  and null for the rest; the shipped templates print the label with "—" for every missing buyer field.
- **Credit memos print negative amounts** (the design doc's "negative credit memo" edge case): the model negates
  quantities, line amounts, line tax, tax bases and amounts (both currencies) and totals of the posted credit
  memo (whose event keeps them positive); unit prices and rates stay positive.
- **Rendering is not part of posting.** `sales.post-invoice` and `sales.post-credit-memo` commit exactly as before.
  The render worker (`DocumentRenderWorker`, run by the host as a subscriber of the event log) reacts to
  `sales.invoice-posted`, `sales.credit-memo-posted` and `documents.render-requested`: it builds the model,
  selects the template, renders HTML (Fluid, with limits), converts it to PDF/A-3b through `IPdfRenderer`
  (`GotenbergPdfRenderer`: Gotenberg 8's Chromium route with `pdfa=PDF/A-3b`; Gotenberg is the container already
  in the AppHost, not linked code; tests use a fake renderer), stores the bytes in the tenant's content store and
  records the result with `documents.record-rendering`, whose command id is derived from the triggering event. A
  template problem is recorded with `documents.record-render-failure` instead. These two commands have no OAuth
  scope: only the worker, calling the kernel directly as the system actor `documents.render`, can run them.
- **Issued PDFs are immutable; a re-render is a new version.** The first rendering is version 1. A template
  change never touches it. `documents.request-render` (with a reason once a version exists) makes the worker
  render version n + 1 with the template selection current at that time; earlier versions, their attachments and
  their bytes stay. The document's status shows the latest version and lists all.
- **Determinism and the content hash.** Same model, template version and render time give byte-identical HTML.
  `render.time` is the triggering event's commit time (the posting for version 1, the request for later
  versions; a preview passes one in), never the clock. The shipped templates do not print `render.time` (they
  print the invoice's own dates), so rendering the same posted document with the same template version gives the
  same HTML whenever it happens. Its hash, `HtmlSha256` = SHA-256 of `Html + "\0" + (HeaderHtml ?? "") + "\0" +
  (FooterHtml ?? "")` in UTF-8 (`RenderedHtml.ContentSha256`), is recorded on every version. **The PDF bytes are
  not reproducible:** Chromium and the PDF/A pass write CreationDate/ModDate and XMP dates from the container's
  clock and a random document ID, and Gotenberg's metadata writing would break PDF/A conformance, so we do not
  override them. The stored PDF is the legal copy and is identified by its own SHA-256; determinism is asserted
  on `HtmlSha256` (unit and property tests) and on the page count and text of every page of two Gotenberg renders
  (D40a). When a new version's PDF bytes equal an attachment the document already has (only possible with a
  deterministic renderer), the version points at that attachment and no second attachment is added.
- **Fonts** are files shipped with the module and embedded in the PDF. Golden files compare HTML; PDF/A-3b
  validity is checked with veraPDF.
- **Content store.** `ContentStore` puts bytes into `IBlobStore` under the SHA-256 of the bytes, one container per
  tenant (`t-{tenant id, 32 hex}`) and a folder per company (name `c-{company id, 32 hex}/sha256/{first 2 hex}/{64 hex}`),
  so a company never reads another company's content even when it knows the hash. A blob is written once and never replaced
  or deleted by the store; reads verify the hash. `IBlobStore` is chosen by configuration (`Storage:Provider`):
  `Local` (default, `LocalFolderBlobStore` under `Storage:BlobRoot`); any other value stops start-up (open
  question 1: the Azure Blob store is a later, separate issue).
- **Attachments** are events on the stream `documents.attachments/{company}:{record}`, where `{record}` is the
  record's stream (`sales.invoice/{company}:SI-1`, URI-escaped). Each carries hash, length, file name, media
  type, source, retention class and who added it; when comes from the commit. Removing unlinks; the content stays
  (retention). The query `attachment.list` (filter `record`) lists them.

## 1. Templates

| # | Given | When | Then |
| --- | --- | --- | --- |
| D1 | Company set up | `documents.define-template` code `inv-plain`, type `sales-invoice`, language `en`, a body using `document.number` and `document.customer.name` | Record `documents.template/{company}:inv-plain` version 1 with that content and contract version 1.0.0; simulate shows the same record version and writes nothing |
| D2 | `inv-plain` version 1 | Define again with another body; then define again with the same body | Version 2 is saved and version 1 is unchanged; the identical define saves nothing |
| D3 | — | Define with body `{% if document.number %}` (no `endif`) | Refused `template.syntax` (field `body`); the message names the line |
| D4 | — | Define with `{{ document.customer.vat_no }}` (no such field) | Refused `template.unknown-field` (field `body`, rule `document.customer.vat_no`); an unknown field is never an empty string. The same check runs on `header` and `footer` (field `header` / `footer`); loop variables (`{% for line in document.lines %}{{ line.unit_price }}`) and `forloop.*` resolve; `document.payment_reference` and `document.customer.version` are known fields |
| D5 | — | Define with code `Bad Code`, type `purchase-order`, language `xx`, an empty name or body, contract version `2.0.0` | Refused `template.code-invalid` (`code`), `template.unknown-document-type` (`documentType`), `template.language-unsupported` (`language`), `template.name-required` (`name`), `template.body-required` (`body`), `template.contract-version-unsupported` (`contractVersion`) |
| D6 | `inv-plain` versions 1 and 2 | `documents.activate-template-version` `inv-plain` version 1 | Record `documents.template-selection/{company}:sales-invoice:en` points at `inv-plain` version 1 and holds version 1's content; defining version 3 afterwards does not change it. Version 9 is refused `template.version-not-found` (`version`); an unknown code `template.not-found` (`code`) |
| D7 | Customer C, `inv-plain` version 2 | `documents.set-template-for-party` C, `sales-invoice`, language `et`, template `inv-plain` (version omitted) | Record `documents.party-template/{company}:{C}:sales-invoice` with language `et`, `inv-plain` version 2 and its content. An unknown customer is refused `document.unknown-customer` (`customerId`); a template of another document type `template.wrong-document-type` (`templateCode`) |
| D8 | Company set up | `documents.set-company-profile` default language `et`, address, VAT number EE123456780, bank account IBAN EE382200221020145685 | Record `documents.company-profile/{company}` version 1. An IBAN failing the ISO 13616 mod-97 check is refused `document-profile.iban-invalid` (`bankAccounts[0].iban`); an unsupported language `document-profile.language-unsupported` (`defaultLanguage`) |

Supported languages in this slice: `en`, `et`. Contract versions accepted: `1.0.0`.

## 2. Template selection

Language L = the party's language, else the profile's default language, else `en`. D = the profile's default
language (or `en`). First match wins:

| # | Given | When | Then |
| --- | --- | --- | --- |
| D9a | Party C pinned to `inv-c` v1 | Select for an invoice to C | `inv-c` v1, source `Party` |
| D9b | Party C language `et`; company selection for (`sales-invoice`, `et`) | Select | The company's `et` template, source `Company` |
| D9c | No party settings; profile default `en`; company selection only for `en` | Select | The company's `en` template |
| D9d | Party C language `et`, no company `et` template, company `en` template, default `en` | Select | The company's `en` template (step "company default language") |
| D9e | No company templates, company country EE, `Localization.EE` installed | Select, L = `et` | `ee.sales-invoice.et`, source `System` |
| D9f | No company templates, company country LV (no country templates) | Select, L = `et` | `system.sales-invoice.en` (neutral fallback) |

Order: party pin → company (type, L) → company (type, D) → system (type, L, company country) → system (type, L,
neutral) → system (type, D, company country) → system (type, D, neutral) → system (type, `en`, neutral).

## 3. Document model

| # | Given | When | Then |
| --- | --- | --- | --- |
| D10 | SI-1 posted; profile with address, VAT number, one bank account | Build the model of SI-1 (with SI-1's open item's reference) | `SalesInvoiceDocument`: number SI-1, document date and VAT date 5 Nov, due 19 Nov, supply date null, EUR, base EUR, rate 1, payment reference `13`; company "Demo OÜ", 12345678 and the profile's fields; customer = C's snapshot (Acme OÜ, 10000001, EE100000001, Tartu mnt 1, Tallinn, version 1); 2 lines (Consulting 3 × 100.00 = 300.00, tax 72.00; Travel 1 × 50.00 = 50.00, tax 12.00); one tax line STANDARD "Standardmäär" 24%, base 350.00, tax 84.00, 84.00 in EUR; totals 350.00 / 84.00 / 434.00, in EUR 84.00 / 434.00; no notes. Without a profile the seller has name and registry code only |
| D10a | SI-1 posted, then C moves | Build SI-1; post and build SI-2 | SI-1's customer is still version 1's data; SI-2's is version 2's ("Acme Group OÜ", EE199999999, "Narva mnt 5, Tartu", 2). The customer's current record is never read |
| D10b | An invoice event stored before snapshots (`customer` null), C moved since | Build | Customer = (C, "Acme OÜ" as posted, null, null, null, version null) |
| D10c | Customer D "Beta AS" with name only | Post and build | Customer = (D, "Beta AS", null, null, null, 1): nulls, never empty text |
| D11 | USD 0.92, invoice of 100.00 USD at 24% | Build | Currency USD, base EUR, rate 0.92; totals 100.00 / 24.00 / 124.00 USD; tax in EUR 22.08, total in EUR 114.08 (KMS §37(7): VAT in euros) |
| D12 | SI-1 credited by SC-1 on 6 Nov (also after C moved) | Build the model of SC-1 | `SalesCreditMemoDocument` SC-1, credited invoice SI-1 dated 5 Nov, customer = SI-1's snapshot (version 1); lines −3 × 100.00 = −300.00 (tax −72.00) and −1 × 50.00 = −50.00 (tax −12.00); tax line base −350.00, tax −84.00 (−84.00 EUR); totals −350.00 / −84.00 / −434.00. Every amount is the negated posted amount; unit prices and rates stay positive. Without the credited invoice its date is null; a credit memo of an old invoice has no snapshot either |
| D13 | A line in a tax category with an invoice note | Build | `notes` lists each distinct note once, in line order; the tax line carries its note. A category missing from the lookup shows its code as its name and no note |
| D13a | The VAT date differs from the document date | Build | `supply_date` = the VAT date |
| D13b | SI-1 and SI-2 under EE-731; a builder call with a reference or with none | Build | References `13` and `26` (from the open items); the builder takes the reference it is given (`RF82SI1`, or null) and never makes one up. Without the payments module or for a document with no reference, null |

## 4. Template engine

| # | Given | When | Then |
| --- | --- | --- | --- |
| D14 | One model, one template, render time T | Render twice | Byte-identical HTML. Render time T' changes only what prints `render.time` |
| D14a | Every shipped template (neutral en ×2, EE et/en ×2) | Render at T and at T + 400 days | Identical HTML: shipped templates do not print the render time |
| D15 | Language `et` / `en` | Filters `money`, `price`, `number`, `quantity`, `percent`, `date` | et: `1234.5 \| money` → `1 234,50` (U+00A0 between groups), `-1234.5` → `-1 234,50`, `date` → `05.11.2026`, `quantity` 3 → `3`, 1.5 → `1,5`, `percent` 24 → `24%`; en: `1,234.50`, `5 Nov 2026`, `1.5`, `24%`. Fixed tables, not the OS culture data |
| D16 | A description `<script>alert(1)</script> & "x"` | Render | The text is HTML-encoded in the output; no `<script>` element appears |
| D17 | A body `{% for i in (1..10000000) %}x{% endfor %}`; `{% assign r = (1..50000000) %}`; `for … in (1..2000000000) limit: 5`; a range with a non-literal bound | Define or render | `template.limit-exceeded` (field `body`): a range must be two literal numbers spanning at most 10,000; no HTML |
| D17a | Filters `append`, `prepend`, `replace`, `join`, `raw` (and any other outside the allowed set); the `raw` tag | Define or render | `template.filter-not-allowed` (rule = the filter); `template.syntax` (rule `no-raw`) for the tag |
| D17b | Nested loops of 10,000 × 10,000; `contains` over a range in such a loop; sorting a range 10,000 times | Render | `template.limit-exceeded` within about 5 s, never an exception: steps are capped, every comparison operator and filter checks the clock, assigned text spends the output budget, and any failure of a render is `template.limit-exceeded` |
| D17c | The `capture` tag | Define or render | `template.syntax` (rule `no-capture`): captured text would build up in memory before it could be counted |
| D17d | A body or style sheet over 128 KiB, a header or footer over 16 KiB | Define or render | `template.too-large` (field = the part), before anything is parsed |
| D17e | 1,000 or 5,000 nested `if`s, 3,000 nested `for`s, 10,000 `or`s or `and`s | Define or render | `template.limit-exceeded` (nesting deeper than 100); never a stack overflow (templates are parsed, checked and rendered on a thread with a 64 MiB stack; the test runs them in a child process) |
| D18 | Preview (`is_draft` true) | Render a system template | The output carries the draft watermark "MUSTAND / DRAFT"; a final render does not |

Limits: at most 100,000 template steps (the shipped templates need a few thousand for 60 lines), recursion 32,
nesting 100, output 5,000,000 characters (printed and assigned together), 5 s of wall-clock time and 256 MiB of
allocations on the render thread, both checked by every write, assign, filter and comparison, parts of at most 128 KiB (body, style sheet) and 16 KiB (header, footer), no `capture`,
ranges of at most 10,000 literal numbers, and an allow-list of filters
(`money`, `price`, `number`, `quantity`, `percent`, `date` and standard ones whose output is bounded by their input).
Only the model's types are readable; no file provider beyond the template's own parts. The check runs when a
template is defined and again before every render (system templates included).

Every page, header and footer starts with `<meta http-equiv="Content-Security-Policy" content="default-src 'none';
style-src 'unsafe-inline'; font-src file: data:; img-src data:; base-uri 'none'">`, and Gotenberg runs with
`--chromium-disable-javascript=true --chromium-allow-list=^file:///tmp/.*`, so a template's markup can make the
renderer fetch nothing (D40c).

Time limits make the outcome of a template near its limits depend on the machine's load: the same template may
render on a quiet server and fail with `template.limit-exceeded` on a busy one. The shipped templates are far below
every limit; a company template that fails this way is fixed or simplified, and "Render again" recovers the document.

## 5. Rendering pipeline

| # | Given | When | Then |
| --- | --- | --- | --- |
| D19 | Customer C, Estonian pack | `sales.post-invoice` V1 | The posting's result has no `documents.*` event and no attachment (rendering is not part of posting) |
| D20 | SI-1 posted (event committed at T) | The worker handles `sales.invoice-posted` | The PDF bytes are in the content store under their SHA-256; stream `documents.document/{company}:sales-invoice:SI-1` gets `documents.document-rendered` (template `ee.sales-invoice.et` v1 source `System`, language `et`, contract 1.0.0, the renderer version, sha256, length, `application/pdf`, file name `SI-1.pdf`, rendered at T, version 1, `htmlSha256` of the HTML the renderer got, reason null); the invoice's attachments stream gets `attachment.added` (same attachment id, source `Rendered`, retention class `source-document`, added by `documents.render`). The renderer received HTML whose `render.time` is T. Runs as system actor `documents.render`. Other events are ignored |
| D20a | SI-1 posted, then C moves, then the worker runs | Worker | The HTML prints Acme OÜ, Tartu mnt 1, Tallinn, EE100000001 and "Viitenumber 13"; nothing of C's version 2 |
| D21 | D20 done | The same event is delivered again; or a second worker handles it | Outcome `AlreadyRendered`; still one rendered event, one attachment, one blob |
| D22 | The selected company template exceeds the step limit at render time | Worker | `documents.document-render-failed` (code `template.limit-exceeded`, field `body`, the template ref); no blob, no attachment; a redelivery records it once. After a fixed version is activated, `documents.request-render` SI-1 (no reason needed: no version yet) → `documents.render-requested`; the worker renders version 1 with the fixed version |
| D23 | The PDF renderer is unreachable | Worker | Throws `PdfRendererUnavailableException`; nothing is recorded; the next delivery renders |
| D23a | The renderer answers with an error (a 4xx, 500, 503, its conversion timeout) every time; or the render throws for another, unexpected reason | The subscriber delivers the event again, waiting twice as long each time (at most a minute) | After 2 attempts for a renderer error (30 s client timeout each), after 5 (`Documents:MaxAttempts`) for an unexpected one: `documents.document-render-failed` with `renderer.rejected` or `document.render-error`, and the subscriber goes on. A transient failure (the renderer or the database unreachable, a commit conflict, an I/O or socket error, a timeout of the connection) is retried without giving up. An error that the database would give each time is an unexpected reason (#964, [e-invoice-channel-seams](../e-invoice-channel-seams.md) WL21). "Render again" renders the document later |
| D24 | SI-1 rendered (version 1) | A new template version is activated | Version 1's event, bytes and attachment are unchanged; nothing is rendered |
| D24a | D24 | `documents.request-render` SI-1, reason "Corrected layout"; the worker handles `render-requested` | `documents.render-requested` (reason); then version 2: the new template, reason, file name `SI-1 (2).pdf`, rendered at the request's commit time, attachment id derived from the request; version 1 stays in `versions`, its bytes and attachment stay; two rendered attachments; the status shows version 2 |
| D24b | SI-1 rendered, then C moves | Request with a reason, same template | Version 2 has the same `htmlSha256` as version 1 (the snapshot, not C's new data); with the fake renderer the same PDF hash, so version 2 points at version 1's attachment: one attachment, one blob |
| D24c | SI-1 rendered | Request with no reason, `""` or blanks; a second request while one is pending; a number not posted | Refused `document.reason-required` (`reason`); `document.render-pending`; `document.unknown-document` (`documentNo`) |
| D24d | A pending request | The `render-requested` event is delivered twice | One version 2; the second delivery is `AlreadyRendered` |
| D24e | The worker renders SI-1's posting; a request is committed before it records the PDF | Worker handles the posting, then the request | Version 1 (from the posting, `leftRequestPending` true: the request stays pending), then version 2 for the request. A posting's rendering (`fromPosting`) can only be version 1 |
| D25 | SC-1 posted | Worker | Rendered with the credit memo template (`ee.sales-credit-memo.et`), attached to SC-1 as `SC-1.pdf`. A number with unsafe characters gets a safe file name (`2026/A 1` → `2026-A 1.pdf`) |
| D26 | SI-1 posted | `PreviewAsync` SI-1 (PDF or HTML, optionally template `inv-plain`'s current version, a language, a render time) | Returns the bytes with the draft flag set; no command, no event, no blob. A template problem or an unknown document returns its typed error |
| D27 | — | `documents.record-rendering` for an unknown document; for SI-1 twice without a request; after a request; with a hash SI-1 already has attached | Refused `document.unknown-document` (`documentNo`); the second `document.already-rendered`; after a request it is version 2 with the request's reason and a new attachment; with an attached hash it points at that attachment and adds none. Simulate equals commit. Neither it nor `documents.record-render-failure` has a scope: over REST they are refused `auth.unknown-command` (since slice-4/internal-commands IC4 both are internal commands, refused `auth.internal-command`) |

## 6. Attachments and content store

| # | Given | When | Then |
| --- | --- | --- | --- |
| D28 | SI-1; bytes B stored (hash H) | `attachment.add` record `sales.invoice/{company}:SI-1`, H, length, `contract.pdf`, `application/pdf`, source `Upload` | `attachment.added` (attachment id = command id, retention `source-document`, added by the actor); the `attachments` query for that record lists it with the commit time |
| D29 | D28 | Add H to SI-1 again; add H to SI-2 | First refused `attachment.duplicate` (`sha256`); the second is accepted and the content store still holds one blob |
| D30 | — | Add with hash `xyz`, file name `../a.pdf` or empty, media type `pdf`, length 0, a record of another company or not `category/key`, source `Rendered` | Refused `attachment.sha256-invalid`, `attachment.file-name-invalid`, `attachment.media-type-invalid`, `attachment.length-invalid`, `attachment.record-invalid` (`record`), `attachment.source-reserved` (`source`) |
| D31 | D28 | `attachment.remove` it, reason "wrong file" | `attachment.removed`; the list no longer shows it; the blob is still there. Removing a rendered PDF (any version) is refused `attachment.rendered-document`; an unknown id `attachment.not-found` (`attachmentId`). Adding the same content again afterwards is accepted |
| D32 | Bytes B | `ContentStore.PutAsync` twice for tenant A | Same `ContentRef` (lowercase hex SHA-256 of B, length); one blob at `t-{A}/sha256/{hh}/{hash}`; tenant B cannot read it; a blob whose bytes were changed on disk is refused on read (`ContentIntegrityException`) |
| D32a | Bytes stored for company A | Company B of the same tenant reads the hash | Nothing (null): the store is keyed per company |
| D33 | Host configuration | Start with no `Storage:Provider`; with `Local`; with `Nope` | Local folder store; local folder store; start-up fails naming the setting. There is no Azure Blob store in this slice (open question 1) |

## 7. Estonian templates (Localization.EE)

| # | Given | When | Then |
| --- | --- | --- | --- |
| D34 | SI-1, EE company with profile | Render `ee.sales-invoice.et` | The text shows every KMS §37(7) and RPS §7(3) field: "Arve" and SI-1; invoice date 05.11.2026; seller name, address, registry code and KMKR number; buyer (the snapshot) name, address, registry code and VAT number; each line's description, quantity, unit price (100,00) and amount (300,00); taxable amount per rate (350,00) with the rate (24%); VAT (84,00); total (434,00); due date 19.11.2026; the bank account IBAN; the customer's reference; "Viitenumber 13" |
| D34a | Same | No payment reference; an RF reference | No "Viitenumber" label at all; `RF82SI1` printed as issued |
| D34b | An invoice or credit memo without a snapshot | Render et / en | The buyer's name; "Registrikood —", "KMKR —", "Aadress —" (en: "Registry code", "VAT number", "Address" with "—"); none of C's data. A buyer with every field prints no "—" |
| D35 | Same as D34 | Render `ee.sales-invoice.en` | The same facts in English ("Invoice", "VAT", "Due date", "Reference number 13"), numbers in English format (434.00) |
| D36 | SC-1 | Render `ee.sales-credit-memo.et` / `.en` | "Kreeditarve" / "Credit memo", SC-1 and the credited invoice SI-1 with its date (KMS §37(4)); totals and VAT with a minus sign (−434,00 / −84,00, en −434.00), unit prices without one (100,00); no payment reference |
| D37 | A line in EU_SERVICES (reverse charge, note "pöördmaksustamine"); a USD invoice | Render et | The note is printed; for USD the VAT amount in euros (22,08) is printed besides the USD amounts |
| D38 | A supply date different from the invoice date | Render et | "Tarne kuupäev" with that date; absent otherwise |
| D38a | 60 lines with long descriptions; a 150-character buyer name | Render et | Every description and the whole name printed, never cut, lines in order; the column headings are in the lines table's `<thead>` (so Chromium repeats them on every page) |
| D39 | Every template × language (neutral en ×2, EE et/en ×2) | Render the fixed fixture at a fixed time | Equals the checked-in golden HTML file |
| D40 | Docker; Gotenberg 8 | Render SI-1 with `ee.sales-invoice.et` (and the en credit memo) through `GotenbergPdfRenderer` | A PDF whose XMP declares PDF/A part 3 conformance B, with embedded fonts, that veraPDF (flavour 3b) reports compliant |
| D40a | Same | Render the same HTML twice | The same page count and the same text on every page (PdfPig); the bytes may differ (see *Determinism*) |
| D40b | 60 lines and a long buyer name | Render through Gotenberg | Two or more pages; every page with lines shows the "Kogus" heading; line 60 on the last page; veraPDF compliant |
| D40c | A template with `<img>`, `<iframe>`, `<object>`, `<link>`, `<script>`, `@import`, background and font URLs pointing at a server the container can reach | Render through Gotenberg | A PDF; the server receives no request (a `curl` from the same container reaches it, so the network is open) |
| D41 | — | Every shipped system template | Passes the D3/D4 check against its document type's contract. The neutral templates contain no Estonian legal wording |

## 8. API and web

| # | Given | When | Then |
| --- | --- | --- | --- |
| D42 | SI-1 rendered | `GET /documents/sales-invoice/SI-1` | `{ status: "rendered", attachmentId, fileName: "SI-1.pdf", sha256, template, renderedAt, version: 1, htmlSha256, reason: null, versions: [{ version, attachmentId, fileName, sha256, renderedAt, reason }] }` (the top-level fields are the latest version's); before rendering `pending`; after a failure `failed` with the error. Another company's number → 404. The route is declared with the member operation `documents.read` and is the MCP tool `get_document_status` (mcp-parity decision 6, #578) |
| D42a | D42 | `POST /commands/documents.request-render` with a reason | Status version 2 with the reason and the same `htmlSha256`; `versions` 1 and 2; version 1's content still downloads with its original hash |
| D43 | D42 | `GET /attachments/{id}/content` | The stored bytes, `Content-Type: application/pdf` (a media type outside an allow-list is served as `application/octet-stream`), `Content-Disposition` with `SI-1.pdf`, `Content-Security-Policy: sandbox; default-src 'none'`, `X-Content-Type-Options: nosniff`; no token → 401; an attachment of another company, or of a record that no longer exists → 404. The route is declared with the member operation `documents.read` and is the MCP tool `get_attachment_content` (mcp-parity decision 6, #578) |
| D44 | SI-1 | `POST /documents/sales-invoice/SI-1/preview` `{ format: "html" }` | 200 HTML with the draft watermark, sent as a download (`Content-Disposition: attachment`) with `Content-Security-Policy: sandbox; default-src 'none'` and `X-Content-Type-Options: nosniff`; nothing stored. No renderer configured and format pdf → 503 `document.renderer-unavailable`. Needs scope `documents.write` (the route operation `documents.preview`, declared and the MCP tool `preview_document`, mcp-parity decision 6, #578), and `documents.admin` with a `templateCode` (403 `auth.missing-scope`) |
| D45 | — | Scopes | `documents.define-template`, `documents.activate-template-version`, `documents.set-template-for-party`, `documents.set-company-profile` → `documents.admin`; `documents.request-render`, `attachment.add`, `attachment.remove` → `documents.write`; the two record commands → no scope |
| D46 | Invoice page (`meta.document` = `sales-invoice`) with a rendered PDF | Open it | A "PDF" section (region) with the PDF in a viewer titled `SI-1.pdf` and "Download" saving `SI-1.pdf` from `/attachments/{id}/content`; Estonian "Laadi alla". With more than one version: "Version 2" with its reason, the current version in the viewer and a "Download {file name}" button per earlier version; "New version" opens `documents.request-render` prefilled with the document type and number (the reason is asked in the form) |
| D47 | Pending / failed | Open it | "The PDF is being made." (et "PDF on koostamisel.") / the error (code and field) and "Render again", which executes `documents.request-render` with the document type and number and reloads the status |
| D48 | Credit memo page | Open it | Same as D46 with `SC-1.pdf` |
| D49 | A record with `meta.attachments` | Open the Attachments tab (et "Manused") | A table "Attachments" with rows: file name, type, size ("12.3 kB", "800 B"), source ("Rendered", "Upload"), added by, added at; from the `attachment.list` query filtered by the record's stream (a prefix read of the read model keyed `{company}|{record}|{id}`); the file name is a button that downloads the content under that name; "No attachments." (et "Manuseid pole.") when empty. Without `meta.attachments` no tab; without `meta.document` no PDF section |

Record metadata: `RecordReadDefinition` gains `DocumentType` (`document` on the wire) and `Attachments`
(`attachments`); the sales invoice and credit memo set both, the customer sets `Attachments`. The record view
takes an optional `documents` client (`DocumentsClient`: `getDocumentStatus`, `downloadAttachment`).

## Invariants (property tests)

- **Deterministic render:** for random invoices (1–60 lines, random quantities, prices and descriptions) the HTML
  of the same model, template and time is identical, and every line description appears encoded.
- **Same posted document, same content hash:** rendering a random posted invoice, then (after random changes of
  the customer) rendering it again with the same template version gives the same `htmlSha256`, equal to the hash
  of the HTML the renderer got, and none of the customer's later data. `ContentSha256` is the SHA-256 of page,
  header and footer as specified, and changes when any of them changes.
- **Model equals the posting:** model totals equal the event's net, tax and total; the tax lines sum to the tax;
  lines keep their order and amounts (credit memos: the same, negated).
- **Content addressing:** the key is the SHA-256 of the bytes; putting the same bytes twice writes once.
- **Simulate equals commit** for every new command; simulate writes nothing.
- **Replay:** replaying the log rebuilds identical template, profile, document (with all versions) and attachment state.
- **Exactly once:** a redelivered event renders nothing new (D21, D24d).

## Not in this slice

Email (#93) and e-invoice XML (e-arve embeds the PDF; the RIK stream). Purchase documents, quote, order
confirmation, statement, reminder and purchase order templates (#90 continues; the CRM quote has no PDF yet).
Preview through *simulate* of `documents.define-template` rendering the last five real documents and the fixed edge
cases (the design doc's preview; here preview is an API call on one document). Template editing UI, logo and
custom font assets, page-overflow warnings, the month-end render queue with a concurrency limit, the nightly
veraPDF sample. Byte-reproducible PDFs. A QR code or bank payment link with the reference. Attachment upload UI
(drag and drop), preview of attachments other than PDF, carrying attachments from quote to invoice,
email-to-record, copy document. WORM retention, per-person encryption keys and erasure (Azure immutable storage;
the local store just never deletes). Golden *image* tests of PDFs.

## Open questions (choices made)

1. **Azure Blob store vs the architecture test.** The brief asks for an Azure Blob implementation (Azure SDK,
   MIT) selected by configuration, but `NoAzureDependencyTests.No_product_project_references_an_Azure_package`
   (on `main`, #157) fails for any package whose name contains "Azure". Changing that test needs
   `villem-approved`. **Decided (orchestrator, 10 Nov):** no Azure Blob package in this stream. Documents and
   attachments are stored through `IBlobStore` with the local folder implementation (local-first rule); any other
   `Storage:Provider` stops start-up. The Azure implementation is a later, separate issue (recommendation stays: a
   project `NewDay.Platform.Azure`, Azure.Storage.Blobs MIT, referenced only by `NewDay.Server`).
2. **Gotenberg's licence.** Gotenberg is MIT (design doc's choice). Its container bundles Chromium (BSD) and
   LibreOffice (MPL-2.0), which does the PDF/A pass. We run the image as a separate service over HTTP; we do not
   link, modify or ship LibreOffice code. **Decided (orchestrator, 10 Nov):** fine; Gotenberg stays a separate
   container (already in the AppHost). veraPDF (MPL-2.0) runs only in tests, and PdfPig (Apache-2.0) is a test-only package.
3. **Font.** PDF/A needs embedded fonts covering õ ä ö ü š ž. Most open fonts are OFL-1.1, which is not on the
   shipped-licence list. **Decided (orchestrator, 10 Nov):** Roboto 2.138 (Apache-2.0, Latin Extended-A), regular
   and bold, embedded as resources of the documents module with its licence file.
4. **System defaults in code, not in the country pack.** The main tab lists document templates among setup pack
   data, but adding them to the Estonian pack changes its version, which an approved test pins. **Choice:**
   system defaults are code (`ISystemTemplateSource`), the last step of the variant order; a company overrides
   them with its own templates. Moving defaults into the pack later is compatible.
5. **Buyer data (resolved by #247).** The model takes the event's party snapshot, never the customer record (the
   6 Nov draft read the record). An old invoice without a snapshot prints the posted name and "—" for the rest,
   as the party-snapshot spec decided for the record view; deriving the values from the customer's history is
   party-snapshot open question 1 and would apply here too. **Decided (orchestrator, 10 Nov):** old invoices print
   "—" for missing snapshot fields. `supply_date` = the VAT date when it differs from the
   document date (in release 1 the tax date is the supply date).
6. **Seller details.** `CompanyState` has name and registry code only. **Choice:** a documents-owned record
   `documents.company-profile` (address, VAT number, contacts, bank accounts, default language). When bank
   accounts become master data (#68), the profile should read them from there.
7. **Payment reference source.** Payments keeps the reference on the open item, not on `sales.invoice-posted`
   (payments decision 2). **Choice:** the worker reads `OpenItemOpened.PaymentReference` of the invoice's item and
   passes it to the builder; the documents module therefore references the payments module (no cycle: payments
   does not know documents). Without payments installed the reference is null and the templates leave the line
   out. The label is "Viitenumber" / "Reference number" in the Estonian pack's templates and "Payment reference"
   in the neutral ones, whatever the scheme (RF or EE-731). **Decided (orchestrator, 10 Nov):** as chosen; omitted
   without payments.
8. **Credit memo signs.** The Slice 1 event keeps credit memo amounts positive; the design doc lists "a negative
   credit memo" among the template edge cases, and Estonian credit invoices are read as negative. **Choice:** the
   document model negates quantities and amounts (unit prices and rates stay positive) so every template prints
   the same signs; the posted event is unchanged. **Decided (orchestrator, 10 Nov):** credit memos print negative;
   the event stays positive.
9. **Re-render = new version.** **Choice:** `documents.request-render` is allowed on a rendered document with a
   reason and makes version n + 1 (file name `SI-1 (2).pdf`); versions are never removed or replaced; a rendered
   PDF of any version cannot be removed as an attachment. Only one request may be pending. The PDF list on the
   page shows the latest and offers the earlier ones. **Decided (orchestrator, 10 Nov):** as chosen.
10. **`render.time` per version.** The triggering event's commit time (the request's for later versions), so a
    template that prints it shows when that copy was made. The shipped templates do not print it, which keeps
    `htmlSha256` equal across versions (D14a, D24b). **Decided (orchestrator, 10 Nov):** `render.time` = the
    triggering event's commit time.
11. **PDF byte determinism.** Not achievable with Gotenberg's PDF/A output (dates and document ID; metadata
    writing breaks PDF/A). **Choice:** the content hash that must be equal is `htmlSha256`; the PDF is compared by
    page count and text (D40a); the stored bytes are the legal copy. A deterministic renderer would make version
    2 reuse version 1's attachment (D24b).
12. **Preview.** The design doc previews through simulate of `documents.define-template`, rendering PDFs.
    Handlers cannot call Gotenberg, so simulate returns only the template's errors. **Choice:** preview is a
    worker call and an API route on one document (D26, D44); the five-documents preview comes later.
13. **Internal commands.** `documents.record-rendering` and `documents.record-render-failure` must never be run by
    a person or agent (they assert a legal copy). **Choice:** no scope (refused at the gateway); the worker calls
    the kernel directly. They still appear in the generated contracts.
14. **Error codes** follow the Slice 1 style (prefix names the thing, not the module): `template.*`,
    `document.*`, `document-profile.*`, `attachment.*`.
15. **Golden files.** Golden HTML files are created by the implementer once (`NEWDAY_ACCEPT_GOLDEN=1` writes
    `*.received.html` next to the missing file to approve) and reviewed with the PR; CI never writes them. The
    content assertions of D34–D38a are written independently of them.
16. **Attachment target existence** (changed by #407, PR #848). After the record's company and form, the handler of
    `attachment.add` checks two things itself, and refuses with `attachment.record-not-found` (`record`):
    - rule `attachable-record`: the record's category takes attachments (`RecordReadDefinition.Attachments`, which
      each module sets on its own record reads). It is decided before anything is read;
    - rule `record-exists`: the record exists as the plan sees it, through the type-free read `IReadContext.Exists`.

    Before #407 the kernel had no type-free read, so the handler did not check that the record exists, and this
    decision left the check to the upload route.

## Implementation decisions (10 Nov 2026)

1. **Query name `attachment.list`** (orchestrator, review of PR #260). The kernel's dotted query names stay as they
   are; the query is `attachment.list`, and the UI metadata emits `document` and `attachments` as the records declare
   them (no query name is hard-coded).
2. **`price` filter.** Unit prices print with at least 2 and at most 6 decimals (`19,9999`), so a price with more
   than two decimals is never rounded on the document; `money` keeps exactly 2.
3. **One layout, labels per language.** The shipped templates share `SalesDocumentLayout` (core, country-neutral)
   filled with words of one language: the core's neutral English words, and `Localization.EE`'s Estonian and English
   words with the legal labels. The golden files pin the output.
4. **Worker tenant.** The hosted worker (subscriber `documents.render`) takes the tenant of each triggering event
   from its command's audit record, so a PDF is stored in the container of the tenant that posted it. Without a
   renderer configured (`Gotenberg:Url`) the worker does not run and documents stay `pending`.
5. **Preview render time.** Without a render time, a preview uses version 1's render time, else the document date
   at 00:00 UTC (the read side has no commit times; the shipped templates do not print it).
6. **Reusing an attachment** (D24b, D27) matches only *rendered* attachments with the same SHA-256, so a version
   never points at an uploaded file that could later be removed.
7. **Status body.** `GET /documents/...` also returns `requested: true` while a new version is pending.
8. **One render subscriber for all tenants (trade-off).** The worker follows the event log in order as one subscriber,
   under an advisory lock, so two instances never render the same event. The price: while one event is being retried,
   every tenant's documents wait. Retries are therefore bounded (D23a): a renderer error holds the subscriber about a
   minute at most; only failures where nothing could render anyway (renderer or database unreachable) wait longer.
   A subscriber per tenant is the way out when this matters.
9. **Second review of PR #260 (orchestrator, 10 Nov):** part sizes, nesting and the template thread (D17d, D17e);
   timed comparison operators and 100,000 steps (D17b); `capture` refused (D17c); transient failures retried, renderer
   errors given up after 2 attempts (D23a); the preview's file name in `Content-Disposition` with `filename*`; the
   attachments list pages by key (`after`, in the order added) instead of stopping at a fixed number of rows; D40c also
   covers meta refresh, `base`, SVG `image`, `srcset`, `image-set`, preconnect/prefetch/prerender/preload, `poster`,
   `embed`, `iframe srcdoc`, `input type=image` and `audio`.
10. **Review of PR #260 (orchestrator, 10 Nov):** templates are bounded in memory and time (D17–D17b); pages carry a
   Content-Security-Policy and Gotenberg runs without JavaScript and with a `/tmp`-only allow-list (D40c); failures
   other than a lost connection are retried 5 times with backoff, then recorded as `renderer.rejected` /
   `document.render-error` (D23a); a single render subscriber runs at a time (PostgreSQL advisory lock on its name);
   a posting's rendering leaves a pending request pending (D24e); the content store is per company (D32a); previews
   need `documents.write` (`documents.admin` with a template) and are sandboxed downloads (D44); downloads are
   sandboxed, never sniffed, and served only for records that still exist (D43); `money` prints the document
   currency's precision (base-currency amounts use `money: document.base_currency_decimals`); document numbers in
   routes are decoded once from the raw path.
11. **Not done here: `attachment.add` checking that the content exists.** Handlers are pure and cannot see the blob
   store, and no route uploads content in this slice. A company can only ever read content stored for it (D32a), so
   an attachment naming a hash the company never stored downloads as 404. The upload route (with the attachment upload
   UI) stores the bytes and records them, and is where the check belongs.
