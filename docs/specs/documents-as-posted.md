# Documents print the seller and tax texts as posted (issue #262)

**Goal.** A rendered invoice or credit memo shows the seller (our company: name, registry code, VAT number, address,
contacts, bank accounts) and the tax texts (tax category names and invoice notes) as they were when the document was
posted, not as they are when it is rendered. Rendering an old invoice again, today or in two years, gives the same
document: the same principle as the party snapshot (#247) and explain's "as posted, not today's data".

**Status.** Draft by the test author for the orchestrator, 30 Nov 2026. Choices are in *Open questions*; the
orchestrator logs them on #194. Extends `docs/specs/slice-2/documents.md` (approved) and amends its D19 (see DP2).

**Issues.** #262 (from the #260 review; #194 item 56).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events,
records or a typed error. Givens of `docs/specs/slice-2/documents.md`: company "Demo OÜ" (12345678, EUR, EE), the
Estonian pack, document profile version 1 (default language `et`, address "Narva mnt 5, 10117 Tallinn", VAT number
EE123456780, `arved@demo.ee`, `+372 600 0000`, `demo.ee`, bank account EE382200221020145685 "LHV Pank" LHVBEE22),
customer C, SI-1 = spec V1 (STANDARD 24%, "Standardmäär"), SC-1 credits SI-1 on 6 Nov.

- **"The company moves"** = `documents.set-company-profile` (profile version 2): default language `et`, address
  "Pärnu mnt 22, 10141 Tallinn", VAT number EE777777777, `billing@moved.example`, `+372 611 1111`,
  `moved.example`, bank account GB82WEST12345698765432 "Westbank" WESTGB22.
- **"STANDARD is renamed"** = `tax.update-category` STANDARD, name "Tavamäär (uus)".
- **"The EU-SERVICES note changes"** = `tax.update-category` EU-SERVICES, invoice note "Reverse charge (moved)" (was
  "pöördmaksustamine").

## Decisions

1. **Snapshot at posting, owned by documents.** When `sales.post-invoice` or `sales.post-credit-memo` is decided,
   the documents module adds one event to the same decision (a contributor, `IContributor<TCommand>`):
   `documents.document-issued` on stream `documents.issued/{company}:{type}:{no}` (the key of
   `documents.document/…`). It carries `seller` (`SellerSnapshot`: name and registry code from the company,
   VAT number, address, e-mail, phone, website and bank accounts from the document profile, the company's version and
   the profile's version, null without a profile) and `taxCategories` (`TaxCategoryText`: code, name, invoice note,
   version) for each distinct category of the document's tax lines, in order of first appearance.
2. **Read in the posting's own plan.** The snapshot comes from the company, profile and tax category versions the
   posting reads through its read context, so the reads are recorded: a change of any of them between phase 1 and
   phase 2 reruns the posting (K7), and a change earlier in the same plan is what the document names. Simulate runs
   the same contributor, so a simulated posting shows the snapshot.
3. **Sales events do not change.** (A line's printed text is its display text: `personText.text` unless null or
   `[erased]`, else `description`; invoice-line-person-names decision 9, #508.) `sales.invoice-posted` and `sales.credit-memo-posted` keep their contract; sales
   does not depend on documents.
4. **The worker and preview build the model from the snapshot.** `SalesDocumentModels.Invoice(posted, issued,
   company, paymentReference)` and `.CreditMemo(posted, creditedInvoice, issued, company)` take the seller and the
   tax texts from `issued`; the company is used only for its base currency and precision. A category missing from
   `issued` shows its code as its name and no note (as D13).
5. **A credit memo is its own document:** its snapshot is taken when the credit memo is posted (the seller and tax
   texts at that time). Its buyer stays the invoice's party snapshot (#247).
6. **Template and language selection stay current** (documents spec D24a): a new version uses the template
   selection, party settings and the profile's default language at the time of rendering. Only what the document
   prints about the seller and the tax categories is as posted.
7. **Documents without a snapshot** (posted before this change, or before the documents module was installed) render
   as before: with the company, profile and categories at render time. Posted events are never rewritten.

## 1. The snapshot at posting

| # | Given | When | Then |
| --- | --- | --- | --- |
| DP1 | Profile version 1 | `sales.post-invoice` V1 | Besides `sales.invoice-posted`: `documents.document-issued` (`sales-invoice`, SI-1) on `documents.issued/{company}:sales-invoice:SI-1` with seller (Demo OÜ, 12345678, EE123456780, Narva mnt 5, 10117 Tallinn, `arved@demo.ee`, `+372 600 0000`, `demo.ee`, [EE382200221020145685 LHV Pank LHVBEE22], company version, profile version 1) and tax categories [(STANDARD, Standardmäär, no note, STANDARD's version)] |
| DP2 | Same | Same | No `documents.document` event, no attachment, nothing rendered: D19 now reads "the posting's result has no rendered event and no attachment; its only `documents.*` event is the issue snapshot" |
| DP3 | Same | Simulate DP1 | The simulated decision has the same `documents.document-issued`; nothing written |
| DP4 | Invoice with STANDARD, EU-SERVICES, STANDARD lines | Post | Tax categories [STANDARD, EU-SERVICES] once each, in that order, EU-SERVICES with note "pöördmaksustamine" |
| DP5 | No profile | Post V1 | Seller (Demo OÜ, 12345678, nulls, no bank accounts, profile version null) |
| DP6 | Profile version 1 | One plan: the company moves, then post V1; another plan: post V1, then the company moves | The first invoice names profile version 2's data; the second names version 1's |
| DP7 | SI-1 posted; the company moves; SI-2 | — | Each posting's plan audit lists a read of `documents.company-profile/{company}` at exactly its snapshot's profile version (1, 2) and a read of STANDARD's stream |
| DP8 | SI-1 posted; the company moves | Retry SI-1's command (same id) | Duplicate: the stored result with profile version 1's snapshot; nothing written |
| DP9 | SI-1 posted; the company moves, STANDARD is renamed | `sales.post-credit-memo` SI-1 | `documents.document-issued` (`sales-credit-memo`, SC-1) with profile version 2's data and "Tavamäär (uus)" |
| DP10 | DP1, the company moves, STANDARD is renamed, a credit memo | Replay the log, also through each event's stored JSON | Identical state; the stored SI-1 snapshot still has version 1's data (also on PostgreSQL) |

## 2. The model

| # | Given | When | Then |
| --- | --- | --- | --- |
| DP11 | SI-1 posted; the company moves; STANDARD is renamed | Build SI-1 from its event and its snapshot | Equals the D10 model (the old seller, "Standardmäär"); the profile and categories as they are now are not read |
| DP12 | SC-1 posted; then both changes | Build SC-1 | Equals the D12 model |
| DP13 | A snapshot without EU-SERVICES for a document that has it | Build | EU-SERVICES's name is its code and it has no note |

## 3. Rendering

| # | Given | When | Then |
| --- | --- | --- | --- |
| DP20 | SI-1 posted; the company moves; STANDARD is renamed; then the worker runs for the first time | Worker | The HTML prints Narva mnt 5, 10117 Tallinn, EE123456780, EE382200221020145685, `arved@demo.ee`, `demo.ee` and "Standardmäär"; none of Pärnu mnt 22, EE777777777, GB82WEST12345698765432, `moved.example`, "Tavamäär (uus)" |
| DP21 | SI-1 rendered (version 1); the company moves; STANDARD is renamed | `documents.request-render` SI-1 with reason "Customer asked for a copy"; worker | Version 2 with the same `htmlSha256` as version 1 and the same HTML (the issue's case) |
| DP22 | DP20's changes | Post SI-2; worker | SI-2 prints the new address, VAT number, IBAN and "Tavamäär (uus)", and none of the old ones |
| DP23 | SC-1 posted; both changes; worker | Worker renders SC-1 | The old seller and "Standardmäär" |
| DP24 | SI-1 posted; both changes; then SC-1 | Worker renders SC-1 | The new seller and "Tavamäär (uus)" (DP9); the buyer is still SI-1's snapshot |
| DP25 | An invoice with an EU-SERVICES line posted; the EU-SERVICES note changes; another such invoice | Worker | The first prints "pöördmaksustamine" and not the new note; the second prints "Reverse charge (moved)" |
| DP26 | SI-1 posted; both changes | `PreviewAsync` SI-1 (HTML) | The draft prints the old seller and "Standardmäär" |
| DP27 | SI-1 rendered in `et`; the company moves and sets default language `en` | Request with a reason; worker | Version 2 uses `ee.sales-invoice.en` (selection is current, Decision 6) and prints the old seller |
| DP28 | No profile; SI-1 posted; then a profile is set | Worker | The seller is Demo OÜ and 12345678 only; nothing of the profile set later |
| DP29 | SI-1 stored without a snapshot (before this change); the company has moved | Worker | Renders (no failure) with the profile as it is now, as before this change (Decision 7) |
| DP30 | SI-1 and SC-1 posted, the customer pinned to company templates with the neutral English content; then the company moves, STANDARD is renamed, C moves | Worker | The HTML equals the approved golden files `system.sales-invoice.en.html` / `system.sales-credit-memo.en.html` (D39) unchanged |
| DP31 | PostgreSQL: SI-1 posted; the company moves; STANDARD is renamed | The worker over the PostgreSQL kernel | The stored snapshot and the HTML have version 1's data |

## Invariants (property-tested)

- **A render depends only on the log up to its posting:** for random sequences of postings, credit memos, profile
  changes, tax category renames and note changes and customer moves, every version of every document's HTML (first
  render after everything, and a re-render with a reason) equals the HTML a fresh kernel gives that document when it
  has only the commands up to and including its posting.
- **Simulate equals commit** for the postings (with the contributed snapshot).
- **Replay** rebuilds identical state, including the issue snapshots.

## Not in this increment

- Purchase-side documents: none is rendered (documents spec, *Not in this slice*); purchase events already carry the
  vendor's snapshot (#247).
- A deliberate "render with today's company details" option.
- A logo or other seller assets (no logo exists yet); currency names and precision (read at render time, as before).
- Backfilling snapshots for documents posted before this change, or deriving them from the profile's history.
- Explain facts citing the seller snapshot; e-invoicing reading it (the e-invoicing stream should read
  `documents.document-issued` for the seller rather than the current profile).
- Moving the company's VAT number, address and bank accounts from the documents profile into finance master data
  (open question 5).

## Open questions (choices made)

1. **Where the as-posted data lives.** Options: (a) add `seller` and tax texts to `sales.invoice-posted` and
   `sales.credit-memo-posted` like #247; (b) fold the profile and categories up to the posting's log position at
   render time; (c) a documents-owned snapshot event added to the posting by a contributor. **Choice: (c).** It is
   recorded in the posting's own plan with recorded reads, so "as of posting" is exact under concurrency and simulate
   shows it; replay needs nothing new. (a) would make sales depend on the documents-owned profile (or need a provider
   slot) and change the sales contracts and five approved sales tests that compare whole events, while the e-invoicing
   stream is reading those contracts. (b) needs a new kernel "state as of position" read, and log positions follow
   commit order only for conflicting commands; a profile change and a posting do not conflict, so a later render
   could see a different prefix.
2. **Credit memo seller.** Own posting (the credit memo is issued then) vs the credited invoice's. **Choice:** own
   posting (DP9, DP24). The buyer stays the invoice's snapshot as #247 decided.
3. **Documents without a snapshot.** Render with today's data (as before), print "—", or derive from history.
   **Choice:** today's data, as #260 did. There is no production data from before this change (R1 is not live).
4. **Selection inputs.** The profile's default language is part of the profile but chooses the template, which
   D24a keeps current. **Choice:** selection stays current (DP27); only printed seller facts are as posted.
5. **Who owns the seller's master data.** Tax returns and e-invoicing will also need the company's VAT number and
   address. **Recommendation:** a follow-up to move them into finance company master data (versioned); the snapshot
   then reads them from there with no change to its shape.
6. **Approved test changed.** `RenderWorkerTests.D19_posting_an_invoice_renders_nothing_in_the_posting_transaction`
   asserted no `documents.*` event in the posting; it now allows exactly the issue snapshot (DP2). Needs
   `villem-approved`.
7. **Two scenario readings clarified during implementation** (test commit f9b5f39).
   - DP23/DP24 "the old/new seller" on a credit memo means address, VAT number, e-mail and the tax category name, not
     the bank account: credit memos print no payment block, and the approved golden
     `system.sales-credit-memo.en.html` (D39) has no IBAN. Invoices (DP20, DP22) still check the IBAN.
   - DP10 "identical state": replaying the kernel rebuilds identical state for every stream; the comparison of
     folding again from each event's stored JSON covers the event streams the snapshot touches (issue snapshots,
     invoices, credit memos). The document profile and tax categories are record versions, not log events, so a
     kernel folded from the log alone has none of them to compare.
