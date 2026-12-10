# Slice 3 — tax returns: the return framework, tax periods and amendments, KMD and INF XML

**Goal.** A company files its VAT return from New Day. A return is a deterministic projection over the tax lines of
posted documents: each box is the sum of the tax lines its rules select (or a formula over other boxes), and each box
names the documents it is made of. Filing stores the exact file shown before filing as evidence and moves the tax
period to *filed*; a later change that touches a filed period is reported on the posting and corrected by an amended
return computed as a difference, never by editing what was filed. The core knows returns, periods and filing channels
as extension points; the Estonian VAT return (KMD) with its annex (KMD INF A/B) and its XML (KMD6) live in
`Localization.EE`, filed by hand (download and upload) or through a local fake of the tax authority's channel.

**Status.** Draft by the tax-returns test author, 1 Dec 2026 (Slice 3, wave 2, #194 item 67). Agents build from it;
Villem reviews afterwards. Changed 1 Dec 2026 by #194 item 84 (second opinion): late reverse charge keeps its tax
point (81c: K27a–K27e, open question 2) and INF-only differences are filed (82a: K25, K25a, K25b, K53a, open question
13).
Sources: design doc *Core and localizations* (Tax and Tax returns rows), *Ledger →
Decisions* (VAT date, Correcting a closed period), *Estonian compliance* (KMD return, KMD INF annex, Filing format,
bc4est defects, "What the design must keep ready", Conflicts), *Documents → Reporting* (KMD with INF),
*Integrations → Testing strategy* (localization conformance); decisions #194 items 30, 47, 54, 57, 59, 60, 65, 67;
`docs/specs/vat-from-item.md`; the official KMD XSD (`vatdeclaration.xsd`, read for element names and order; **not
committed**, see open question 9).

**Issues.** #161 (return framework: definitions as data, returns as projections, every cell explainable, filing
channels as providers, filed returns stored as evidence), #79 (tax periods open / filed / amended, `vat.amend-return`,
Estonian exceptions for credit notes and late purchase invoices), #82 (KMD with INF A/B as data, KMD6 XML, golden
files). Each issue builds only what this spec needs; the rest stays open (see *Not in this slice*).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events, values or a
typed error (`code`, field, rule). Amounts in EUR. Every command scenario is also simulated: the simulation returns the
same events and writes nothing (design rule 3) — the simulation of `vat.file-return` *is* the preview of the return and
of the exact file.

## Test data

Company **Demo OÜ** (reg. no 12345678, EUR, country EE, fiscal year from 1 Jan 2026, accounting periods open) with
the Estonian pack (version 7) and the modules finance, sales, purchasing, tax-returns, `Localization.EU`,
`Localization.EE`. Customers: **C** "Acme OÜ" (10000001, EE100000001, domestic), **D** "Beta OÜ" (10000003,
EE100000003, domestic), **N** "Nordic Design AB" (EU, SE556677889901, eu), **X** "Example Inc" (FOREIGN, registration
C-4471901, no VAT number, non-eu). Vendors: **V** "Kontoritarbed OÜ" (10000002, EE100000002, domestic), **W**
"Cloudware Ltd" (EU, IE6388047V, eu), **Z** "Globex LLC" (FOREIGN, no numbers, non-eu), **E** "Väike OÜ" (10000004,
EE100000004, domestic).

**November 2026** (the KMD golden period):

| Doc | Given | Tax lines (tax date) |
| --- | --- | --- |
| SI-1 | C, posted 5 Nov: 3 × 100.00 + 1 × 50.00 SERVICES (default STANDARD) | 24% base 350.00, tax 84.00 |
| SI-2 | C, posted 12 Nov: 1 × 1500.00 SERVICES; 1 × 100.00 SERVICES naming REDUCED-9 | 24% 1500.00 / 360.00; 9% 100.00 / 9.00 |
| SI-3 | D, posted 20 Nov: 1 × 900.00 SERVICES | 24% 900.00 / 216.00 |
| SI-4 | N, posted 10 Nov: 3 × 100.00 SERVICES; 2 × 500.00 GOODS | EU-SERVICES 300.00; EU-GOODS 1000.00 |
| SI-5 | X, posted 18 Nov: 1 × 1000.00 GOODS; 3 × 100.00 SERVICES | EXPORT 1000.00; OUTSIDE-SCOPE 300.00 |
| SI-6 | C, posted 25 Nov: 1 × 200.00 SERVICES naming EXEMPT | EXEMPT 200.00 |
| SC-1 | Credit memo of SI-1, posted 26 Nov | 24% −350.00 / −84.00 |
| PI-1 | V A-1001 dated 3 Nov, posted 5 Nov (purchases P21): 2 × 150.00 to 4000, 1 × 40.00 to 4100, STANDARD | 24% 340.00 / 81.60; total 421.60 |
| PI-2 | V A-1002 dated 16 Nov, posted 17 Nov: 1 × 900.00 to 4000 STANDARD | 24% 900.00 / 216.00; total 1116.00 |
| PI-3 | W IE-77 dated 2 Nov, posted 5 Nov (P27): 1 × 200.00 to 4100 naming RC-PURCHASE | RC 200.00 / self-assessed 48.00 |
| PI-4 | W IE-80 (P28): dispatched 20 Oct, dated 20 Nov, posted 21 Nov: 1 × 1000.00 to 4000 naming RC-EU-GOODS | RC-EU-GOODS 1000.00 / 240.00 (15 Nov) |
| PI-5 | Z G-15 dated 9 Nov, posted 10 Nov: 1 × 100.00 to 4100, product group SERVICES, no category | RC-PURCHASE 100.00 / 24.00, `taxDefault` non-eu |

## How it fits together

- **Module `tax-returns`** (`NewDay.Modules.TaxReturns`, core, country-neutral; contract names `vat.*`, the prefix the
  design doc and the scope catalog already use). It references finance, sales and purchasing (it reads their posted
  events) and nothing references it but localizations.
- **Tax lines.** A *return line* (`TaxReturnLine`) is one posted tax line of a posted document (`sales.invoice-posted`,
  `sales.credit-memo-posted`, `purchase.invoice-posted`, `purchase.credit-memo-posted`), with the document's kind,
  number, date, party (from the document's party snapshot) and totals, in the accounting currency
  (`baseAccounting`, `amountAccounting`); credit memo lines carry negative amounts. Standalone credit memos (#405) are
  lines of the same credit memo kinds; their reversals (`sales.credit-memo-reversed`, `purchase.credit-memo-reversed`)
  are lines of the kinds `sales-credit-memo-reversal` / `purchase-credit-memo-reversal`, positive, at the reversal's
  tax date (`docs/specs/standalone-credit-memos.md` §5). `TaxReturnLines.From(stream,
  event)` is the pure extraction. A line belongs to the period that contains its **tax date** (the VAT date the
  posting recorded). How the module finds the lines of a period is its own business (e.g. a synchronous projection per
  company and tax month; a document whose lines fall in two months must reach both — this may need a multi-key sync
  projection in the kernel, ADR if so); what is specified is that the return of a period contains exactly its lines,
  that a filing and a concurrent posting never lose a line (K30), and that replay rebuilds the same return (K60).
- **Return definitions are data** (`TaxReturnDefinition`): code, labels, period length in months, the first period it
  applies to, the output format, boxes and annexes. A box is either a *lines box* (rules: direction, and optionally
  treatments, categories, rate, party treatments, excluded party treatments; measure base or tax) or a *formula box*
  (terms: box × factor, rounded half away from zero to the currency's precision, optionally clamped to its positive
  or negative part). An annex lists documents (rules as for boxes, a threshold per partner per period on the documents'
  amounts excluding tax, a registration-number pattern, one row per rate or per document, a code for mixed documents).
  Localizations offer definitions through the chained slot `tax-returns.definitions` (asked with the company and its
  country); the core ships none.
- **The party's treatment** for rules is the treatment the posted line recorded (`taxDefault.treatment`) or else the
  chained slot `tax-returns.party-treatment` (asked with the company's country and the snapshot's VAT and registration
  numbers); `Localization.EU` answers it from the VAT number's prefix (the company's own country → domestic, another
  member state → eu, any other prefix → non-eu); otherwise none.
- **Formats** (`ITaxReturnFormat`, pure, chained slot `tax-returns.format` by code) turn a computed return into a file
  (`TaxReturnFile`: name, media type, text content, `sha256:` hash of the UTF-8 bytes).
- **Channels.** The chained slot `tax-returns.channels` describes the channels a company may file through
  (`TaxFilingChannelInfo`: code, electronic or not, formats carried). The core always offers **`manual`** (the person
  downloads the file and uploads it to the authority themselves; filing records that they did). An **electronic**
  channel's I/O (`ITaxFilingChannel.SubmitAsync`) runs only in the **filing worker** (`TaxFilingWorker`, given the kernel,
  the state store, the channel implementations and the tenant) after the filing committed, which records the authority's answer with `vat.record-filing-result` (system actor, no scope).
  Before it submits, the worker asks the channel what the authority knows of the submission
  (`ITaxFilingChannel.FindAsync`, given the whole submission, matching only on its submission id or exact file hash:
  `Unknown`, `InProgress` or `Answered`) and records an answer instead of submitting again; a failed submission is
  classified `NotReceived` or `Unknown`, and only `NotReceived` is recorded as failed
  (`docs/specs/durable-filing-answer.md` §2, #312).
  `Localization.EE` describes channel `emta` and ships only a **local fake** of it (`LocalEmtaFilingChannel`, no
  network), which the server registers in Development and Testing or when `TaxFiling:UseLocalAuthority` is true.
- **Tax periods** (stream `tax-returns.period/{company}:{return code}:{period start}`, state `TaxPeriodState`) are
  open, filed or amended (design doc *Core and localizations*, compliance tab). A filing that is pending, filed by
  hand or accepted counts; a rejected or failed one does not (it is void).
- **Late postings.** A contributor on `sales.post-invoice`, `sales.post-credit-memo`, `purchase.post-invoice` and
  `purchase.post-credit-memo` (and, since #405, the standalone credit memo commands and their reversals) emits `vat.amendment-due` into every period that has a counting filing and receives a
  line of the posted document: the posting "raises `vat.amend-return`" (design doc, *Correcting a closed period*); it
  is never refused for it. Postings into **closed accounting periods** stay refused by the kernel (`period.closed`).
- **Where a late line is reported** is the finance tax engine's chained slot `finance.tax-reporting-date` (new): it
  gets the tax point, the line's facts (now including the posting date) and whether the line is a credit memo's, and
  returns the date that decides the period; the rate stays the one of the tax point. The core keeps the tax point.
  `Localization.EE` moves every **purchase invoice** line **except reverse charge** whose tax point falls in a KMD
  period that is filed to its posting date when that date's KMD period is not filed (KMS §31(9) is about input VAT;
  zero-rated, exempt and outside-scope lines carry neither input VAT nor self-assessment, so they follow the invoice
  and a mixed invoice raises no false amendment, K27e). A **reverse-charge** line (EU acquisitions of goods and
  services, services from outside the EU) never moves: its self-assessed VAT is due at the §11 tax point whether or
  not the invoice has arrived, so a late one raises `vat.amendment-due` for its filed period (K27a–K27d; #194 item 84,
  81c). A line whose category is unknown keeps its tax point (cautious). Credit memos already take their own
  dates (§29(7), `sales/purchase.post-credit-memo`), so they need nothing more.

## 1. Return definitions and the calculation (core, test definition)

The core scenarios use a test definition **TEST** (monthly, from 1 Jan 2026, format `test-json`) with lines boxes
`S-STD` (sales, treatment normal, base), `S-TAX` (sales, normal, tax), `S-ZERO` (sales, zero-rated / reverse charge /
outside scope, base), `S-EXEMPT` (sales, exempt, base), `P-TAX` (purchase, normal and reverse charge, tax), `P-RC`
(purchase, reverse charge, base), `P-RC-EU` (purchase, reverse charge, party treatment eu, base), formula boxes
`CHECK` = 0.24 × `S-STD`, `CHECK9` = 0.09 × `S-STD`, `PAYABLE` = positive part of (`S-TAX` − `P-TAX`), `REFUND` = negative part of the same, and
annexes `TEST-A` (sales, normal, threshold 1000, registration `^[0-9]{8}$`, one row per rate, mixed code `M`) and
`TEST-B` (purchase, normal, tax, threshold 1000, same pattern, one row per document). A test module offers it, the
format `test-json` and the electronic channel `fake`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| K1 | November test data | `vat.file-return` TEST, period 2026-11-01, channel `manual` | `vat.return-filed` in the period's stream: filing 1, original, channel `manual`, status `filed-by-hand`, period 1–30 Nov, the boxes of K1a, the file of format `test-json` (`TEST-2026-11.json`); the period is **filed** |
| K1a | Same | Same | `S-STD` 2500.00 (the 24% and 9% sales bases, SC-1 negative); `S-TAX` 585.00; `S-ZERO` 2600.00; `S-EXEMPT` 200.00; `P-TAX` 609.60; `P-RC` 1300.00; `P-RC-EU` 1200.00 (PI-3 by W's IE prefix, PI-4); `CHECK` 600.00; `CHECK9` 225.00; `PAYABLE` 0.00; `REFUND` 24.60 |
| K2 | Same | Same | Every lines box names its sources: one per document with its signed contribution, ordered by document kind then number (ordinal), summing to the box (e.g. `S-TAX`: sales-credit-memo SC-1 −84.00, sales-invoice SI-1 84.00, SI-2 369.00, SI-3 216.00); a formula box has no sources |
| K3 | A document with lines in two periods (a purchase invoice like PI-4, alone in the books, with a second line: 1 × 300.00 to 4100 naming RC-PURCHASE, supply 20 Oct ⇒ tax date 20 Oct) | File October, then November | October's `P-RC` has 300.00 from it, November's 1000.00 from it; neither return contains the other's line |
| K4 | A USD invoice to C: 100.00 USD at 0.92 (sales V7) | File | `S-STD` 92.00 and `S-TAX` 22.08: the accounting currency, never the document currency |
| K5 | A sale of 0.50 at REDUCED-9 only | File | `S-TAX` 0.05; a formula box 0.09 × 0.50 = 0.045 gives 0.05 (half away from zero, never 0.04) |
| K6 | Lines selected by tax date, not posting date: SI-7 to C posted 2 Dec, document date 30 Nov (tax date 30 Nov) | File November; file December | SI-7 is in November's return only |
| K7 | An annex: TEST-A with C's SI-1, SI-2, SC-1 (net 1600.00) and D's SI-3 (900.00); TEST-B with V's PI-1, PI-2 (net 1240.00, incl. tax 1537.60) | File | TEST-A rows only for C (D is under the threshold): SI-1 24% 350.00; SI-2 24% 1500.00 and SI-2 9% 100.00, both with code `M` (two rates); SC-1 24% −350.00; document net and date on each row; TEST-B rows A-1001 (vendor's number, 3 Nov, total 421.60, tax 81.60) and A-1002 |
| K8 | TEST-B for vendor E with one invoice of net 900.00 + 216.00 tax; V with net 1000.00 exactly; D sales 1000.00, C 999.99 | File | No row for E: the threshold is on amounts **excluding** tax (bc4est defect 4); V and D are listed (at least the threshold), C is not |
| K9 | A party with registration C-4471901 (X) and a Normal line of 2000.00 | File | No annex row for X: its registration number does not match the pattern |
| K10 | `TaxReturnCalculator.Calculate` with hand-made lines | — | A line counts once per box even if two rules of the box match; a box with no lines is 0.00; party treatment `eu` from the line's `taxDefault` wins over the slot |

## 2. Filing

| # | Given | When | Then |
| --- | --- | --- | --- |
| K11 | November test data | Simulate K1, then execute it with `expectedHash` = the simulated file's hash | The simulation returns exactly the event execute writes (boxes, sources, file and hash) and writes nothing; execute succeeds |
| K12 | K11's preview; then SI-8 posted in November | Execute with the old `expectedHash` | `vat.return-changed` (`expectedHash`, rule `filed-as-previewed`) suggesting `vat.file-return` (simulate again); nothing written |
| K13 | November filed | `vat.file-return` November again (new command id) | `vat.return-already-filed` (`periodStart`) suggesting `vat.amend-return`; the same command id again returns the stored result as a duplicate |
| K14 | — | Unknown return code; period start 2026-11-15; period start 2025-12-01 (before TEST applies); channel `nope`; channel `fake` for a definition whose format it does not carry | `vat.return-unknown` (`returnCode`); `vat.period-start-invalid` (`periodStart`); `vat.period-before-definition` (`periodStart`); `vat.channel-unknown` (`channel`) twice |
| K15 | — | `vat.file-return` by an agent acting for a person; by the system | `vat.person-required` (rule `file-by-person`): an agent may prepare, only a signed-in person files or amends |
| K16 | No postings in December | File December | Allowed (a nil return must be filed): every box 0.00, no annex rows |
| K17 | November filed | Read the period | `TaxPeriodState`: status filed, one filing (number 1, original, channel `manual`, status `filed-by-hand`, the return and file as filed), no late documents |

## 3. Late postings, the Estonian exceptions and amended returns

| # | Given | When | Then |
| --- | --- | --- | --- |
| K20 | TEST November filed | SI-9 to C posted 10 Dec with document date 28 Nov (tax date 28 Nov) | Posted; the result also has `vat.amendment-due` (TEST, 2026-11-01, sales-invoice SI-9) in November's stream; November's late documents [SI-9]; nothing refused |
| K21 | TEST November filed (core only, no EE rule for TEST) | A purchase invoice dated 20 Nov posted 3 Dec | Its tax date stays 20 Nov; `vat.amendment-due` for November |
| K22 | November not filed | Any posting into November | No `vat.amendment-due` |
| K23 | K20 | `vat.amend-return` TEST November, channel `manual` | `vat.return-amended`: filing 2, amends filing 1, the whole new return (with SI-9), the **difference** (boxes whose value changed: before, after, change — `S-STD` +X, `S-TAX` +0.24X, …; annex rows added and removed), the late documents it covers [SI-9], the file; status **amended**; late documents empty; filing 1 kept as it was |
| K24 | K23 | `vat.amend-return` again (new command id); the same command id again | Nothing emitted, state unchanged (amending twice by the same difference changes nothing); the duplicate returns the stored result |
| K25 | November filed, then SI-10 to **D** and its full credit memo SC-2, both dated in November, posted in December (D stays below the TEST-A threshold: 900.00 + 400.00 − 400.00) | `vat.amend-return` November | No difference in any box or annex row: `vat.amendment-not-needed` (documents SI-10, SC-2) clears the late documents; no filing 2; status stays filed (changed by #194 item 84, 82a: the partner was C, who is listed) |
| K25a | The same, but SI-10 (400.00 at 24%) and SC-2 to **C**, who is listed in TEST-A anyway (1600.00) | `vat.amend-return` November | No box changes, but the annex does: `vat.return-amended`, filing 2 amends 1, the difference has no boxes and TEST-A rows added SI-10 24% 400.00 and SC-2 24% −400.00 (none removed), covering [SI-10, SC-2]; every box as filed before; status **amended**; amending again emits nothing (#194 item 84, 82a: the annex is part of the return, KMS §27(1²)) |
| K25b | KMD October filed with C's SI-1 and SI-2 (600.00 each; C listed in INF A at 1200.00) | SI-2's full credit memo dated 28 Oct and an invoice to D dated 28 Oct of 1 × 600.00 SERVICES, both posted 10 Nov; then `vat.amend-return` KMD October | Box 1 stays 1200.00, but C drops below the threshold (600.00) and D stays below it (600.00): `vat.return-amended` (filing 2, covering both) with no box changes and INF A rows SI-1 and SI-2 **removed**, none added; the file has `noSales` true and no `salesAnnex` (#194 item 84, 82a) |
| K26 | November not filed | `vat.amend-return` November | `vat.return-not-filed` (`periodStart`) suggesting `vat.file-return` |
| K27 | KMD October filed (EE) | PI-7: V's invoice A-1007 dated 25 Oct, posted 10 Nov, 1 × 1200.00 to 4000 STANDARD | Its tax lines' tax date is 10 Nov (KMS §31(9): deducted when it arrives), rate 24 (the tax point's); no `vat.amendment-due`; November's KMD box 5 is 288.00 and its INF B row is A-1007 with `invoiceDate` 2026-10-25, total 1488.00, VAT 288.00 |
| K27a | KMD October filed (EE), nil | W's invoice IE-90 dated 25 Oct, posted 10 Nov, 1 × 500.00 to 4100 naming RC-PURCHASE | Its tax line keeps the tax point 25 Oct (self-assessed VAT is due at the §11 tax point whether or not the invoice has arrived; §31(9) moves only input VAT on a normal invoice; #194 item 84, 81c); the posting has `vat.amendment-due` (KMD, 2026-10-01, the invoice); October lists it; November's KMD has every box 0.00; `vat.amend-return` October: boxes 1 +500.00, 4 +120.00, 5 +120.00, 6 +500.00 (12 and 13 stay 0.00), no annex change |
| K27b | Same | Z's invoice G-20 dated 25 Oct, posted 10 Nov, 1 × 100.00 SERVICES to 4100, no category (RC-PURCHASE, non-eu) | As K27a: tax date 25 Oct, October's amendment due; amended October boxes 1 +100.00, 4 +24.00, 5 +24.00, 7 +100.00 |
| K27c | Same | W's invoice IE-91, dispatched 20 Sep, dated 20 Oct, posted 10 Nov, 1 × 1000.00 to 4000 naming RC-EU-GOODS | Tax date 15 Oct (the 15th of the month after dispatch); October's amendment due; amended October boxes 1, 6, 6.1 +1000.00, 4 and 5 +240.00 |
| K27d | Same | V's invoice A-1011 dated 25 Oct, posted 10 Nov: 1 × 1200.00 to 4000 STANDARD and 1 × 200.00 to 4100 naming RC-PURCHASE | Per line: the STANDARD line's tax date is 10 Nov, the RC-PURCHASE line's 25 Oct (the invoice's VAT date); one `vat.amendment-due` for October; November's KMD box 5 is 288.00, box 1 and 7 0.00, its INF B row A-1011 deducts 288.00; amended October boxes 1 +200.00, 4 +48.00, 5 +48.00, 7 +200.00 |
| K27e | Same | V's invoice A-1013 dated 25 Oct, posted 10 Nov: 1 × 1000.00 to 4000 STANDARD and 1 × 100.00 to 4100 naming EXEMPT (insurance) | Both lines' tax date 10 Nov (every line except reverse charge moves; orchestrator after review of #295); no `vat.amendment-due`; October lists nothing; November's KMD box 5 is 240.00 |
| K28 | KMD October and November filed (EE) | A purchase invoice dated 25 Oct posted 10 Nov | Both periods filed: the tax date stays 25 Oct and October gets `vat.amendment-due` (the safe route of the compliance tab) |
| K29 | KMD October filed (EE) with SI-20 (C, posted 15 Oct, 1 × 1000.00 SERVICES) and a purchase invoice of V posted 5 Oct | SI-11 to C posted 10 Nov, document date 28 Oct, 1 × 500.00 SERVICES; the credit memo of SI-20 posted 12 Nov; the purchase credit memo dated 28 Oct posted 5 Nov | SI-11 keeps 28 Oct and raises `vat.amendment-due` for October; the sales credit memo's lines are in November (its own date, KMS §29(7)) and raise nothing; the purchase credit memo keeps its own date 28 Oct (only invoices move, `creditMemo` true) and raises `vat.amendment-due`; October lists SI-11 and the purchase credit memo |
| K30 | PostgreSQL: TEST November open; 6 writers post November invoices and purchase invoices while a person files November, with retries | All commit | Every posted November tax line is either in filing 1's sources or its document is in November's late documents (and its posting carried `vat.amendment-due`); then `vat.amend-return` yields exactly the current return |
| K31 | Accounting period October closed, KMD October open | Post a sales invoice on 20 Oct | `period.closed` (kernel), whatever the tax period's state |
| K32 | The finance tax engine with a reporting-date provider that moves purchase lines to the posting date | Calculate a purchase line with tax point 25 Oct, posting date 10 Nov, the standard rate changed on 1 Nov | Tax date 10 Nov; rate and rate-valid-from of 25 Oct; a credit memo line (`creditMemo` true) is asked with `CreditMemo` true |

## 4. Filing channels and the worker

| # | Given | When | Then |
| --- | --- | --- | --- |
| K35 | TEST November, channel `fake` (electronic) | `vat.file-return` | `vat.return-filed` with filing status **pending**; the period counts as filed (a posting into it raises `vat.amendment-due`) |
| K36 | K35 committed; the fake channel accepts with reference R-1 | `TaxFilingWorker.HandleAsync` of the event | The worker submits the stored file exactly (same content and hash) and runs `vat.record-filing-result` as the system actor `tax-returns.filing` with a command id derived from the event: `vat.filing-result-recorded` (filing 1, accepted, R-1); filing status accepted, period filed |
| K37 | Same, the worker runs twice for the same event | — | The second run sees the filing is no longer pending: it submits nothing and records nothing (one submission, one result event); a retried record command is a kernel duplicate (derived id) |
| K38 | The fake channel rejects with problems ["period-closed"] | Worker | `vat.filing-result-recorded` rejected with the problems; the filing is void, the period **open** again, its late documents cleared; `vat.file-return` November may run again (filing 2, original) |
| K39 | No implementation of the channel is registered; or the channel throws | Worker | Recorded as **failed** with problem `channel-unavailable` / `channel-error`; void as K38 |
| K40 | An amendment (filing 2) pending, then rejected | Worker | Status back to **filed** (filing 1 counts), the late documents filing 2 covered listed again |
| K41 | A filing pending | `vat.amend-return`; `vat.file-return` | `vat.filing-pending` (`periodStart`); `vat.return-already-filed` |
| K42 | — | `vat.record-filing-result` by a person; for an unknown filing; for a filing that already has a result | `vat.filing-result-system-only` (rule `channel-receipts-only`); `vat.filing-not-found` (`filingNo`); `vat.filing-not-pending` (`filingNo`) |
| K43 | A manual filing | Worker | Nothing submitted, nothing recorded (the person filed by hand) |

## 5. Estonia: KMD with INF A/B (Localization.EE)

The KMD definition (code `KMD`, monthly, from 1 Jul 2025, format `kmd6`) has the 28 rows of the form (1, 1¹, 1², 2, 2¹,
2², 3, 3.1, 3.1.1, 3.2, 3.2.1, 4, 4¹, 5, 5.1–5.4, 6, 6.1, 7, 7.1, 8, 9, 10, 11, 12, 13; codes `1`, `1^1`, `1^2`, …)
with English and Estonian labels, and the annexes `INF-A` and `INF-B`. Box rules (pack categories, tax lines as
posted):

| Box | XML element | Rule |
| --- | --- | --- |
| 1 / 1¹ / 1² | `transactions24` / `transactions20` / `transactions22` | base of normal sales and of reverse-charged purchases at 24 / 20 / 22 % (self-assessed acquisitions are in box 1, compliance tab) |
| 2 / 2¹ / 2² | `transactions9` / `transactions5` / `transactions13` | the same at 9 / 5 / 13 % |
| 3 | `transactionsZeroVat` | base of sales zero-rated, reverse charge (EU-SERVICES) and outside the scope (OUTSIDE-SCOPE; open question 4) |
| 3.1 / 3.1.1 / 3.2 | `euSupplyInclGoodsAndServicesZeroVat` / `euSupplyGoodsZeroVat` / `exportZeroVat` | EU-GOODS and EU-SERVICES / EU-GOODS / EXPORT |
| 4 | — (EMTA computes it) | formula 24% × 1 + 20% × 1¹ + 22% × 1² + 9% × 2 + 5% × 2¹ + 13% × 2² |
| 5 | `inputVatTotal` | tax of purchases, normal and reverse charge (all deducted in this slice) |
| 6 / 6.1 | `euAcquisitionsGoodsAndServicesTotal` / `euAcquisitionsGoods` | base of RC-EU-GOODS and of RC-PURCHASE from an eu party / RC-EU-GOODS |
| 7 | `acquisitionOtherGoodsAndServicesTotal` | base of RC-PURCHASE from a party that is not eu (none known counts as not eu) |
| 8 | `supplyExemptFromTax` | base of exempt sales |
| 12 / 13 | — | positive / negative part of 4 + 10 − 5 − 11 |
| 3.2.1, 4¹, 5.1–5.4, 7.1, 9, 10, 11 | (4¹ has no element: EMTA derives it) | no rules in this slice (0.00) |

INF A: sales lines of normal treatment, partner registration `^[0-9]{8}$` (an Estonian registry code), threshold
1000.00 per partner per period on the documents' net amounts, one row per document and rate, code `03` for a document
that also has other lines or two rates. INF B: purchase lines of normal treatment, the same pattern and threshold
(excluding tax), one row per document with the vendor's number and date, the document total including tax and the tax
deducted in the period.

| # | Given | When | Then |
| --- | --- | --- | --- |
| K45 | The pack | Definitions slot for a company in EE; in another country | `KMD` with 28 boxes in form order and the two annexes; nothing for another country |
| K46 | November test data | `vat.file-return` KMD November, channel `manual` | Boxes 1 3700.00, 2 100.00, 3 2600.00, 3.1 1300.00, 3.1.1 1000.00, 3.2 1000.00, 4 897.00, 5 609.60, 6 1200.00, 6.1 1000.00, 7 100.00, 8 200.00, 12 287.40, 13 0.00, every other 0.00; box 4 equals the VAT booked on 2410 and 2411 for November (585.00 + 312.00) |
| K47 | Same | Same | The file `KMD-12345678-2026-11.xml`, `application/xml`, equals the golden file `Golden/kmd/kmd-2026-11.xml` byte for byte: root `vatDeclaration` without namespace; `taxPayerRegCode` 12345678, `year` 2026, `month` 11, `declarationType` 1, `version` KMD6; body flags `noSales`/`noPurchases` false, `sumPerPartnerSales`/`sumPerPartnerPurchases` false; a box element only when not 0.00, in the XSD's order; `salesAnnex` with C's four rows (SI-1; SI-2 at 24 and 9 with `comments` 03; SC-1 negative); `purchasesAnnex` with V's two rows; UTF-8 without BOM, LF, two-space indent |
| K48 | December with no postings | File December | Golden `kmd-2026-12-nil.xml`: `noSales` and `noPurchases` true, no box elements, no annexes |
| K48a | November with only D's sale of 900.00 and V's purchase of 500.00 (both below the threshold); then with V's purchase at 1500.00 | File KMD November | `noSales` and `noPurchases` true with box 1 900.00 and box 5 120.00 and no `salesAnnex` / `purchasesAnnex`; then `noSales` true without `salesAnnex`, `noPurchases` false with V's row (open question 14) |
| K49 | The bc4est defects | November | The INF code element is `comments`, never `specialCode` (2); box 8 is `supplyExemptFromTax`, box 9 `supplySpecialArrangements`, 3.2.1 `salePassengersWithReturnVat`, nothing for 4¹ (3, 11); the INF B threshold excludes VAT (4); §41¹ code 12 is out of this slice (5); code 03 for two rates (6); selection by VAT date: SI-7 (K6) in November with `invoiceDate` 2026-11-30 (7); version KMD6 for every period from 07.2025 (1) |
| K50 | — | `vat.file-return` KMD for 2023-12-01 | `vat.period-before-definition` (`periodStart`). Amended by `vat-returns-history.md` (#495): KMD4 (2024) and KMD5 (01–06.2025) are offered, so 2025-06-01 files KMD5 (VH21) and the refusal starts before 2024-01-01 (VH50) |
| K51 | A company without a registration number | File KMD | `localization.ee.kmd-registration-code-required` (rule `tax-payer-code`); no suggested command until company master data can be changed (#282) |
| K52 | A partner name with `&` and `<` | File | Escaped in the XML; the file still parses |
| K53 | K29's October filing and late SI-11 | `vat.amend-return` KMD October | Filing 2; the amended file is the whole new declaration for October (KMD has no amendment element: EMTA replaces the period); the difference: box 1 1000.00 → 1500.00, 4 240.00 → 360.00, 12 240.00 → 360.00 (nothing else) and the INF A row SI-11 24% 500.00 added |
| K53a | KMD October filed with C's SI-1 (1000.00, posted 15 Oct) | SI-2 to C dated 27 Oct (1 × 400.00 SERVICES) and its full credit memo dated 28 Oct, both posted 10 Nov; then `vat.amend-return` KMD October | No KMD box changes, but INF A does: `vat.return-amended` (filing 2) with no box changes and INF A rows SI-2 24% 400.00 and SC-1 24% −400.00 added; the file is the whole October declaration (box 1 1000.00) with `salesAnnex` rows SI-1, SI-2, SC-1; status amended (#194 item 84, 82a) |
| K54 | The local fake EMTA channel | Submit K47's file; a file whose `version` is KMD5 for November; a file whose `taxPayerRegCode` is not the company's; not XML | Accepted with reference `LOCAL-` + the first 12 hex digits of the file hash; rejected with problem `version`; rejected `tax-payer-code`; rejected `not-a-declaration`; never any network |
| K55 | KMD November via channel `emta` | File, then the worker with the local fake | `vat.filing-result-recorded` accepted with the `LOCAL-…` reference |
| K56 | The server | `Distribution.TaxFilingChannels` in Development; Production; Production with `TaxFiling:UseLocalAuthority` true | [local EMTA]; []; [local EMTA] |
| K57 | Party treatment slot (Localization.EU) | VAT numbers `IE6388047V`, `ee100000001 `, `EL123456789` for a company in GR, `GB123456789`, `NO123`, none | eu; domestic; domestic; non-eu; non-eu; none |

## 6. Contracts, scopes, reads, replay

| # | Given | When | Then |
| --- | --- | --- | --- |
| K60 | Any sequence of postings, filings, amendments and filing results | Replay the event log | Identical state of every stream (periods included), and simulating a filing on the replayed kernel gives the same event |
| K61 | The shipped distribution | Generate contracts | `vat.file-return` (returnCode, periodStart, channel, optional expectedHash) and `vat.amend-return` (the same) are commands with English and Estonian labels on the command and every field, and MCP tools; `vat.record-filing-result` is not offered to people or agents: no scope, so its UI metadata has no `scopes` key (#221) |
| K62 | Scope catalog | — | New scope `vat.file` covers `vat.file-return` and `vat.amend-return`; `vat.record-filing-result` has no scope; `setup.admin` no longer covers `vat.*` |
| K63 | The distribution | — | Lists `TaxReturnsModule` after purchasing; the architecture test's core list includes it and the country scan passes (no KMD, EMTA, EE in core) |
| K64 | November filed | Read record `tax-period` id `KMD:2026-11-01` | The period's status, its filings (number, kind, channel, status, reference, file name, hash, **file content** to download), the boxes of the last counting filing and the late documents; another company's id answers null |

## Invariants (property-tested)

- **The return equals the sum of the tax lines per box.** For random postings (sales and purchases, categories and
  treatments of the pack, credit memos, currencies, dates over three months), each lines box of a filed period equals
  the sum of the matching posted tax lines whose tax date is in the period, computed independently from the event log,
  and equals the sum of its sources; formula boxes equal their terms rounded; `PAYABLE − REFUND = S-TAX − P-TAX`.
- **Replay gives the same return** (K60), on the in-memory and the PostgreSQL kernel.
- **Amending twice by the same difference changes nothing** (K24, K25): for random late postings after a filing,
  the first amendment's return equals the live return, boxes and annex rows (K25a), and a second amendment emits
  nothing.
- **Every line except reverse charge moves** (K27–K27e): for random purchase invoices (normal, zero-rated, exempt,
  outside-scope and reverse-charge lines) dated in a filed KMD period and posted in an open one, every line except
  reverse charge is reported on its posting date, every reverse-charge line keeps its tax point, and the filed
  period's late documents are exactly the invoices with a reverse-charge line.
- **No line is lost** (K30): every tax line of a period is in the counting filing or listed as a late document.
- **Simulate equals commit** for every new command (the scenario DSL checks it on each scenario).

## Not in this slice

- The close-workbench screen: the KMD shown as the form with click-to-explain, the period list, a download button
  (the record read of K64 carries the file; the generated command forms and their simulation are the UI for now).
- The 2027 data-based return over X-tee (format and channel), the real `emta` channel (X-tee through a hosted security
  server, `submitterPersonCode`), and EMTA's receipts beyond accepted/rejected.
- KMD4 and KMD5 (periods before 07.2025; added by `vat-returns-history.md`), VAT groups (`groupMemberRegCode`), bankruptcy periods (`declarationType` 2),
  cash accounting (INF columns 8 and 7), boxes 3.2.1, 4¹, 5.1 (import VAT), 5.2 (fixed assets), 5.3/5.4 (cars and their
  number), 7.1 and 9 (§41¹), 10 and 11 (adjustments), INF codes 01, 02, 11, 12, professional secrecy, notaries' and
  bailiffs' personal codes, non-resident codes in INF B, partial deduction.
- Quarterly or yearly periods in a pack (the model supports them; no pack uses them), and paying the VAT.
- `vat_type` (EMTA KMDTYYP codes) on every line, the 2027 identifier categories, and the VAT reconciliation report.
- The dev Accountant's permission to file (open question 7); Estonian texts and next steps for the new error codes
  come with #272's attributes when it lands.
- One customer's filed declarations as golden files (needs consent, design doc *Testing*).

## Open questions (decided here for building; Villem may change them)

1. **A filed period does not refuse postings.** The orchestrator's brief says "closed tax periods refuse postings as
   the design doc says"; the design doc says a change touching a filed VAT period *raises* `vat.amend-return` (KMS
   §27(5)), and only accounting periods refuse (`period.closed`). Chosen: postings are never refused for the tax
   period; the posting carries `vat.amendment-due` and the period lists the document. Refusing would block the
   corrections the law requires. Alternative: refuse unless the command names an explicit reason.
2. **Late purchase invoices go to the period they arrive in** (design doc Ledger table, #79, compliance tab KMS §31(9)),
   judged by the actual filing state (a filed period, even before the 20th). The compliance tab's *To check* answer
   says the opposite ("goes in through an amended return for that period") — the doc contradicts itself; we follow the
   Ledger decision and use the amendment only when the arrival period is filed too (K28). Confirmed by the second
   opinion (#194 item 84, 81a/81c), narrowed: §31(9) is about input VAT, and self-assessed VAT on reverse-charge
   lines is due at the §11 tax point, so reverse-charge lines keep their tax point and raise an amendment
   (K27a–K27d). Every other line moves with the invoice (orchestrator after review of #295): zero-rated, exempt and
   outside-scope lines carry no input VAT and no self-assessment, and leaving them behind would only raise a false
   `vat.amendment-due` for a mixed invoice (K27e). A line of an unknown category keeps its tax point (cautious).
3. **"By difference"** is read as: an amendment files the whole new declaration (EMTA replaces the period; the 2027
   rules say the same) and its event records the difference against the last counting filing; nothing filed is ever
   edited. A zero difference files nothing (K24, K25).
4. **OUTSIDE-SCOPE in KMD box 3** (services whose place of supply is outside Estonia, KMS §10): VAT law for Villem to
   confirm; the alternative is to report it nowhere.
5. **Box 6 vs 7 for RC-PURCHASE** follows the party's treatment as posted (`taxDefault`) or the VAT-number prefix
   (Localization.EU); a party with neither counts as not eu (box 7). The cleaner alternative, a separate pack category
   for services bought outside the EU, changes vat-from-item's approved T22 and pack v7.
6. **Only a person files** (K15), like #194 item 60. Agents can see the return only through the record read once
   filed; a preview for agents (a read-only "prepare" query) is a follow-up.
7. **Scope `vat.file`** is new; the dev Admin has it, the dev Accountant does not until the approved dev-seed test
   (`DevSeedCommandTests`) is changed — orchestrator's call.
8. **No "period has ended" check**: handlers have no clock; filing early is the person's error and later postings
   raise amendments. Alternative: require the accounting period to be soft-closed first.
9. **The official XSD is not committed**: the file carries no licence statement. The golden files follow the XSD read
   on 1 Dec 2026 (element names and order); an optional test validates against a local copy when
   `NEWDAY_KMD_XSD` points to one. Ask EMTA (or check its site terms) before committing it.
10. **The file is stored in the event** (text, with its hash), not in a content store: a KMD is small, the event log
    is the evidence store for posted facts, and simulate shows it. Alternative: the documents content store.
11. **INF threshold measure**: the sum of the partner's documents' net amounts (credit memos negative) over documents
    with at least one covered line in the period, `≥ 1000.00`, keyed by registration number. "Listing below the
    threshold is optional"; we never list below it. Rows are ordered by registration number (none first), document
    date, document number (ordinal), then rate descending.
12. **Test definition boxes**: `CHECK9` (0.09 × `S-STD`) exists only to prove half-away-from-zero rounding of formula
    boxes (0.045 → 0.05), which 24 % can never hit on amounts with two decimals.
13. **Annex rows alone are filed as an amendment** (#194 item 84, 82a; replaces the implementer's choice of 1 Dec
    2026). The INF annex is part of the return (KMS §27(1²)), so an amended return is due when any box **or any annex
    row** differs from the last counting filing. Late documents that net to nothing in the boxes (an invoice and its
    full credit memo) still add annex rows when their partner is listed (K25a, K53a), or remove rows when a partner
    drops below the threshold (K25b), and are filed; only when neither
    a box nor an annex row changes (K25: the partner stays below the threshold) is the amendment `not needed`. The
    earlier choice (annex-only differences not filed until a later amendment) is withdrawn.
14. **KMD `noSales` / `noPurchases`** (implementer's proposal changed by the coordinator, 1 Dec 2026): they follow
    the official XSD text: `noSales` is true when INF A is empty (no partner above the threshold), whatever the boxes
    hold; `noPurchases` likewise for INF B (K48, K48a). The implementer had proposed "every sales/purchase box 0.00 and
    the annex empty", which would file `noSales` false without a `salesAnnex` for a company whose sales are all below
    the threshold.
15. **How a filing finds its lines** (implementer): one synchronous projection row per company, month and document
    kind, folded in the posting's commit; a document whose lines fall in two months reaches both rows (ADR 0018). A
    filing reads the rows of its period's months, so a concurrent posting either conflicts with it or is seen (K30).
16. **Late purchase rule needs the tax returns module** (implementer): `Localization.EE` asks the period's status
    through the new chained slot `tax-returns.period-status` (starts *open*), so without the tax returns module no line
    moves.
