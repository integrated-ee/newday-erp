# VAT returns in the web — tax periods, preview with explain, file, download, amend; the VD EU sales list; returns tied to the VAT accounts

**Goal.** A bookkeeper opens *VAT returns*, sees every tax period the company must file with its due date and where it
stands (open, overdue, filed, amended, waiting for the authority's answer, amendment due), opens a period and reads
every box and annex row of the return as it would be filed now, clicks any amount to see the documents it is made of,
downloads the XML (as previewed, or exactly as filed), files it (simulated first, so only what was seen is filed),
amends a filed period when late documents arrived, and sees the authority's answer. The Estonian EU sales list VD
(*ühendusesisese käibe aruanne*) is a second return definition in `Localization.EE`, previewed and filed the same way.
The preview ties the KMD boxes to the VAT accounts and warns when a box or an account does not reconcile. The first KMD
filed from New Day (December 2026) is due on 20 January 2027.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry your choices (the orchestrator decides and logs
them on #194; those marked **Villem** are legal or EMTA format questions). Extends `docs/specs/slice-3/tax-returns.md`
(the return framework, its test data and ids K…) and `docs/specs/slice-4/vat-settlement.md` (ids V…); follows
`docs/specs/reports-and-navigation-ui.md` (#365: page views, the Finance section, page patterns) and the explain
pattern of `docs/specs/slice-4/reporting.md`. Replaces the tax-returns spec's "Not in this slice" items *the period
list, the KMD shown as the form with click-to-explain, a download button* and its open question 6 (*a preview for
agents is a follow-up*): the preview is a read now. Amends tax-returns K45 (the pack offers `[KMD, VD]`) and
period-close PC40–PC42 (closing November also warns that VD November is not filed, VR29a); the approved tests of
both are changed with this spec.

**Issues.** #373. Touches #312 (the page shows the authority's answer as recorded; recording it durably stays on #312)
and the tax-returns open question 4 (OUTSIDE-SCOPE in box 3, #130: unchanged here, see open question 12).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
values, what the person sees, or a typed error (`code`, field, rule). Ids start at **VR1**. Amounts in EUR. Labels are
given en / et; every new label exists in both. Every command scenario is also simulated (design rule 3). "Today" is
the company's today (`ReadScope.Today`, company-time-zone spec); in the examples it is **21 January 2027** unless a
scenario says otherwise.

## Test data

The test data of `slice-3/tax-returns.md` (Demo OÜ 12345678, EE, EUR, fiscal year from 1 Jan 2026; customers C, D, N, X;
vendors V, W, Z, E; the November 2026 documents SI-1…SI-6, SC-1, PI-1…PI-5) with the Estonian pack as on `main`
(settlement accounts of vat-settlement: 1310, 2410, 2411, 1350, rounding 4900). New:

- Customer **M** "Müller GmbH" (EU posting group, VAT number `DE123456789`, treatment eu, no registration number).
- Customer **N2** "Nordic Design AB (Malmö)" (EU posting group, VAT number entered as `se 556677889901`, treatment eu):
  a second customer record of the same taxable person as N.
- **December 2026 EU sales** (VD December): SI-a to M dated 3 Dec: 2 × 400.00 GOODS (EU-GOODS) and 1 × 250.00 SERVICES
  (EU-SERVICES); SI-b to N dated 10 Dec: 1 × 150.00 SERVICES; SC-b, the full credit memo of SI-b, dated 15 Dec; SI-c
  to N2 dated 20 Dec: 1 × 200.00 SERVICES.
- A **stray tax posting** (VR32): an entry that is not a document, posted on 20 Nov: 2410 −50.00, 1000 +50.00 (no tax
  date). General journals refuse VAT accounts (month-end decision 4), so in the tests a test module posts it; in real
  books it stands for any posting on a VAT account that no posted document's tax line carries.

## Model

### Tax periods and due dates (core, country-neutral)

- **Due date as data.** `TaxReturnDefinition` gains `Due` (`TaxReturnDueRule(MonthsAfterPeriodEnd, Day)`: the period's
  last day plus that many months, on that day of the month, the month's last day when shorter) and
  `NilReturnRequired` (true by default: a period without anything to declare must still be filed, tax-returns K16).
  A definition without `Due` has no due date (never overdue).
- **Which periods are listed.** For every definition offered to the company (`tax-returns.definitions`), the periods
  from the **first period that has a posted tax line or a filing** of that return up to the later of the period that
  contains today and the last period with a tax line or a filing; every period in between is listed, also when it
  has nothing to declare (a nil KMD must be filed). With no tax line and no filing: only the period that contains
  today. Never a period before the return's first period, nor before the company's effective first period of that
  return unless the period has a filing (amended by `vat-returns-history.md` decisions 1, 2 and 13: a return may have
  several definition versions, each period uses its own). A period of a definition whose nil returns are not
  required (VD) that has no counting filing and nothing to declare is **not required** and not listed.
- **Status of a period** (`TaxPeriodSummary`, `TaxPeriodDetail`): `status` open / filed / amended (the period's state,
  as now); `overdue` = no counting filing and today is after the due date (the due date itself is not overdue);
  `filingPending` = a filing waits for the channel's answer; `lateDocuments` (amendment due); `lastFiling` (number,
  kind, channel, status, reference) or null; `required`; `ended` = today is after the period's last day.
- **Order**: by period start, newest first; within a start, by return code (ordinal).

### The period page (preview)

- **`TaxReturnReader`** (module `tax-returns`; `new TaxReturnReader(catalog, readScope)`): `PeriodsAsync()` lists the
  periods; `PeriodAsync(returnCode, periodStart)` reads one period, also one that was never filed. It asks the
  providers on the read side (`ReadSideProviders`), writes nothing and needs no person: an agent may read it too.
  Refusals are `TaxReturnReadException` with the filing's own codes: `vat.return-unknown` (`returnCode`),
  `vat.period-start-invalid` (`periodStart`), `vat.period-before-definition` (`periodStart`).
- **`TaxPeriodDetail`**: the summary's members; `filings` (every `TaxReturnFiling` as filed: number, kind, channel,
  status, reference, **problems**, the return and the **file** as filed, an amendment's difference and covered late
  documents); `lateDocuments`; `layout` (the definition's boxes in form order with labels, a formula box's terms and
  clamp; annexes with labels, grouping and columns) and `preview`.
- **`TaxReturnPreview`**, computed now, by the **same code** as `vat.file-return` (open period) or `vat.amend-return`
  (filed period): `return` (every box with its sources: the documents and their signed contributions; every annex
  with its rows); `file` (the file as it would be filed now, or null when it cannot be written); `errors` (what the
  filing would be refused with that comes from the books, not from the person or the command: the format's errors,
  e.g. `localization.ee.kmd-registration-code-required`, and the settlement's: `vat.settlement-difference`,
  `account.not-found`, `account.blocked`, `vat.settlement-no-open-period`); `next` — `file` (no counting filing,
  nothing pending, required), `amend` (a counting filing, nothing pending, and a difference or late documents), else
  `none`; `difference` (against the counting filing; null when there is none); `reconciliation` and `warnings`
  (below); `channels` (the channels that carry the definition's format, `manual` first).
- **Preview equals simulate equals commit.** The preview's file (name, content, hash) and return are exactly what
  simulating `vat.file-return` / `vat.amend-return` returns now, and filing with `expectedHash` = the preview's hash
  commits exactly that (tax-returns K11, K12 guard the rest).
- **Routes** (hosted module routes, like `/reports/…`; scope **`reporting.read`** for both, the same read access check
  as `GET /records/…`): `GET /vat/periods` → `TaxPeriodSummary[]`; `GET /vat/periods/{returnCode}/{periodStart}` →
  `TaxPeriodDetail`; `vat.return-unknown` → 404, the other refusals → 400, with the typed error. JSON as the server
  writes it (`ContractJson`: camelCase, enums kebab-case — `open`, `filed-by-hand`, `per-party`, `file`; dates
  `yyyy-MM-dd`; amounts as numbers). Filing and amending stay the commands `vat.file-return` / `vat.amend-return`
  (scope `vat.file`).

### Navigation and pages (web)

- **Page view** `tax-returns.vat-returns` (#365's `kind: "page"`): `page` `vat-returns`, title *VAT returns* /
  *Käibemaksudeklaratsioonid*, section `finance` (*Finance* / *Finants*, `order` 30), **`navOrder` 45** (after
  *Reports* 40, before *Currencies* 50), scope `reporting.read`, keywords en *vat, vat return, tax return*, et
  *käibemaks, käibedeklaratsioon, maksudeklaratsioon* (the core names no country's return, design rule 8). The
  Estonian pack adds en *kmd, vd, eu sales list* and et *kmd, vd, ühendusesisene käive* to the same view as served
  (`GET /views`): still one navigation entry; how a localization contributes keywords is the implementer's (review m1).
- **Pages**: `/vat-returns` (the periods) and `/vat-returns/{returnCode}/{periodStart}` (one period). The session's
  client is also a **`VatReturnsClient`** (`web/src/api/vatReturns.ts`): `listTaxPeriods(companyId, signal?)` and
  `getTaxPeriod(returnCode, periodStart, companyId, signal?)`, implemented by `HttpApiClient` on the routes above
  (company header, token, `parseJsonExact`). A 400, 403 or 404 rejects with `VatReturnsRequestError` (status, the
  server's errors). Adapters `adaptTaxPeriodList` / `adaptTaxPeriodDetail` keep amounts as exact decimal text.
- **The page computes no amount** (ADR 0004 §4): every amount, total and difference shown is the server's; explain
  lists the sources the server sent (no request); a payable shown before filing is the simulated settlement event's.
- **Download** builds a file from the server's text exactly (`Blob` of `content`, type `mediaType`, name `fileName`).
- **Filing**: *File return* simulates `vat.file-return` with `{ returnCode, periodStart, channel, expectedHash: the
  preview's file hash }`; a dialog shows the simulated file's name and, when the simulation has `vat.return-settled`,
  its payable; *File* executes the same payload; then the period is read again. *File amended return* does the same
  with `vat.amend-return`. A refusal shows the localized error (contract messages) and reads the period again.

### VD — the EU sales list (`Localization.EE`)

- **Definition `VD`** (`VdReturn`): labels *EU sales list (VD)* / *Ühendusesisese käibe aruanne (VD)*; monthly; from
  1 Jan 2024 (the first period New Day files KMD for; was 1 Jul 2025 until `vat-returns-history.md` decision 9); format **`vd-xml`**; due the 20th of the next month (KMS
  §27¹); **nil returns not required** (only a period with supplies to list needs a VD, open question 3). Offered with
  KMD to a company in EE (`[KMD, VD]`), to no other country.
- **Boxes** (totals, form order): `GOODS` *Intra-Community supply of goods* / *Kauba ühendusesisene käive* (sales base
  of EU-GOODS); `TRIANGULAR` *Triangular transactions* / *Kolmnurktehingud* (no rule in this change: no pack category
  yet, open question 4); `SERVICES` *Services supplied to taxable persons of other member states* / *Teise
  liikmesriigi maksukohustuslasele osutatud teenused* (sales base of EU-SERVICES).
- **Annex `VD-BUYERS`** *Buyers* / *Ostjad*: the framework's new **per-party** grouping
  (`TaxReturnAnnexGrouping.PerParty`, columns `TaxReturnAnnexColumn`): one row per buyer **VAT number as posted**,
  normalized (spaces removed, upper case), across customer records; columns `GOODS`, `TRIANGULAR`, `SERVICES` with
  the same rules as the boxes; each amount carries its sources (documents and signed contributions, credit memos
  negative, in their own period as in KMD); no threshold. The row's name is the party name of the row's latest
  document (document date, then number, ordinal). A row whose amounts are all 0.00 is left out. A line of a party
  without a VAT number forms a row with `vatNumber` null. Rows are ordered by VAT number (ordinal), null first.
  Party rows are `TaxReturnPartyRow(VatNumber, PartyName, Amounts)`, each amount `TaxReturnPartyAmount(Column,
  Amount, Sources)`, one per column in column order; they live in `TaxReturnAnnex.PartyRows` (per-document annexes
  keep `Rows`). An amendment's difference lists per-party rows added and removed (`PartyAdded`, `PartyRemoved`; a
  changed row is the old row removed and the new one added). Party rows are compared by VAT number and amounts only:
  a different name or different sources with the same amounts is no change (the file is the same).
- **Format `vd-xml`** (`VdXmlFormat`; provisional until EMTA's format is checked, open question 1): root
  `vdDeclaration` without namespace; children in order `taxPayerRegCode`, `year`, `month`, then one `salesLine` per
  row with `buyerVatNumber` (with its country prefix), `goodsSum`, `triangularSum`, `servicesSum`, each sum only when
  not 0.00, two decimals with a dot. UTF-8 without BOM, LF, two-space indent, XML declaration as in KMD6; name
  `VD-{registration code}-{yyyy-MM}.xml`, `application/xml`. A company without a registration number:
  `localization.ee.kmd-registration-code-required` (as KMD). A row without a VAT number:
  **`localization.ee.vd-buyer-vat-number-required`** (field `annexes`, rule `buyer-vat-number`, args `documentNo` =
  the row's first document), no file. A VAT number that does not start with a two-letter member state prefix, or
  starts with `EE`: **`localization.ee.vd-buyer-vat-number-invalid`** (field `annexes`, rule `buyer-vat-number`, args
  `documentNo`, `vatNumber` as posted), no file (review m7).
- **Channel**: `emta` carries `kmd6` and `vd-xml`; the local fake (`LocalEmtaFilingChannel`) accepts a VD file
  (`vdDeclaration`) of the company and the period with reference `LOCAL-` + 12 hex digits of the hash, and rejects it
  with `tax-payer-code`, `period` or `not-a-declaration` as for KMD.
- **No settlement**: the settlement slot answers nothing for VD (VD declares no tax).
- **Late documents**: a posted document raises `vat.amendment-due` for a filed period only when the definition
  **selects** at least one of its lines there (a box rule or an annex rule matches). For VD a late domestic invoice
  raises nothing; for KMD nothing changes for sales lines (every sales line is in a box) and purchase lines that no
  KMD rule selects (zero-rated, exempt or outside-scope purchases) no longer raise an amendment that would always be
  *not needed* (open question 9).

### Tying the return to the VAT accounts (reconciliation)

- **Rules as data.** `TaxSettlementSetup` gains `Reconciliation` (`TaxReconciliationRule(Code, Labels, Boxes,
  Accounts, AccountSign)`): the declared side is the sum of `Boxes` (box × factor); the booked side is the tax the
  period's tax lines booked on `Accounts`, times `AccountSign` (−1 for accounts with a credit balance). `Localization.EE`
  for KMD: **`output-vat`** *Output VAT (box 4)* / *Käibemaks (lahter 4)*: box 4 ↔ 2410 and 2411, sign −1;
  **`input-vat`** *Input VAT (box 5)* / *Sisendkäibemaks (lahter 5)*: box 5 ↔ 1310, sign +1.
- **Each check** (`TaxReconciliationCheck`) shows `declared`, `booked` (from the same tax-line rows the return and
  its settlement use), **`ledger`** (the journal lines on the accounts whose tax date — the posting date when the line
  has none — is in the period, times the sign, **leaving out the entries the tax returns module posted**: settlements
  and their reversals of any period), the rounding `allowance` (as the settlement guard: 0.01 per taxed document line
  behind the booked amounts, 0.02 for a document in another currency) and `reconciles` (|declared − booked| ≤
  allowance and ledger = booked).
- **Warnings** (typed errors in `preview.warnings`, never refusals; filing is not blocked by them):
  **`vat.reconciliation-box-differs`** (field `reconciliation[i]`, rule `declared-equals-booked`, args `check`,
  `declared`, `booked`, `difference` = declared − booked) and **`vat.reconciliation-ledger-differs`** (field
  `reconciliation[i]`, rule `booked-equals-ledger`, args `check`, `booked`, `ledger`, `difference` = ledger − booked).
  A return without a settlement setup (or without rules) has no checks and no warnings.
- **Soft** (review M1): when the ledger cannot be read (a read over its cap, `ReadLimitExceededException`), the period
  still loads with its boxes, preview, file and errors; `warnings` has **`vat.reconciliation-unavailable`** (field
  `reconciliation`, rule `ledger-readable`) instead of any ledger or box warning, and filing is unaffected.

## 1. Tax periods (server)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VR1 | November test data; KMD November filed (`manual`); today 21 Jan 2027 | `PeriodsAsync()` | Four rows, in order: KMD 2027-01-01–2027-01-31 open, due 2027-02-20, not overdue, not ended; KMD 2026-12 open, due 2027-01-20, **overdue**, ended; KMD 2026-11 **filed**, due 2026-12-20, not overdue, last filing 1 original `manual` `filed-by-hand`; VD 2026-11 open, due 2026-12-20, overdue (N's EU sales). No VD row for December or January (nothing to list: not required). Each row carries the return's en/et labels |
| VR2 | November test data, nothing filed | Today 20 Jan 2027; 21 Jan 2027 | KMD December not overdue on its due date; overdue the day after. KMD November overdue on both days; a filed period is never overdue |
| VR3 | No document ever posted, today 15 Dec 2026; then only SI to D 1 × 100.00 dated 5 Oct 2026, today 5 Jan 2027 | `PeriodsAsync()` | First: one row, KMD 2026-12 open, due 2027-01-20, not overdue, not ended. Then: KMD 2027-01, 2026-12, 2026-11, 2026-10 (November and December have nothing to declare and are listed: a nil KMD must be filed); overdue 2026-11 and 2026-10, not 2026-12; no row before October |
| VR4 | November test data; KMD November filed via `emta` (pending) | List; then SI-9 to C dated 28 Nov posted 10 Dec; then the fake channel rejects (`period-closed`) | KMD November filed, `filingPending` true, last filing `pending`; then `lateDocuments` 1; after the rejection: status open, not pending, last filing `rejected`, overdue (today 21 Jan 2027) |
| VR5 | November test data | `PeriodsAsync()` for another company id | Empty: another company's periods are never listed |

## 2. The period and its preview (server)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VR10 | November test data, KMD November **never filed** | `PeriodAsync("KMD", 2026-11-01)` | Status open, overdue, ended, due 2026-12-20, no filings, no late documents; `layout` the 28 boxes in form order with en/et labels (box 4's formula 1 × 0.24, 1¹ × 0.20, 1² × 0.22, 2 × 0.09, 2¹ × 0.05, 2² × 0.13; 12 and 13 clamped) and annexes INF-A, INF-B (`per-document`); `preview.next` `file`; the boxes of K46; the file `KMD-12345678-2026-11.xml` equal to the golden file of K47; no errors; difference null; channels `manual`, `emta`. Nothing is written (log and state unchanged) |
| VR11 | VR10 | Read box 1's and box 4's sources; INF-A | Box 1 3700.00 from purchase-invoice PI-3 200.00, PI-4 1000.00, PI-5 100.00, sales-credit-memo SC-1 −350.00, sales-invoice SI-1 350.00, SI-2 1500.00, SI-3 900.00 (kind, then number; they sum to the box); box 4 has no sources (a formula box explains by its terms); INF-A has K47's four rows of C |
| VR12 | VR10 | Simulate `vat.file-return` KMD November `manual`; then execute it with `expectedHash` = the preview's hash; read again | The simulated return and file equal the preview's (same JSON, same hash); execute commits; the period is filed, its filing 1's file is the previewed file; `preview.next` `none`, difference with no boxes and no annex changes, the preview's file hash equals the filed one |
| VR13 | KMD November filed; SI-9 to C dated 28 Nov posted 10 Dec (1 × 500.00) | Read; then `vat.amend-return` with the preview's hash | Status filed, late documents [SI-9], `next` `amend`; difference: box 1 3700.00 → 4200.00 (+500.00), 4 897.00 → 1017.00 (+120.00), 12 287.40 → 407.40 (+120.00), nothing else; INF-A added SI-9 24 % 500.00, none removed. The amendment commits with exactly that difference |
| VR14 | KMD November filed; then SI-10 to D and its full credit memo SC-2, both dated in November, posted in December (K25) | Read | `next` `amend` (late documents [SI-10, SC-2] to clear) and a difference with no boxes and no annex changes |
| VR15 | — | `PeriodAsync` for `NOPE`; KMD 2026-11-15; KMD 2025-06-01 | `TaxReturnReadException` `vat.return-unknown` (`returnCode`); `vat.period-start-invalid` (`periodStart`); `vat.period-before-definition` (`periodStart`) |
| VR16 | November test data; a company without a registration number (K51) | Read KMD November | Boxes computed (box 1 3700.00); no file; errors [`localization.ee.kmd-registration-code-required`]; `next` `file` |
| VR17 | KMD November via `emta` | Read while pending; after the worker records accepted; after rejected (`period-closed`) | Pending: `filingPending` true, `next` `none`, filing 1 `pending`. Accepted: filing 1 `accepted` with reference `LOCAL-` + 12 hex digits, status filed. Rejected: filing 1 `rejected` with problems [`period-closed`], status open, `next` `file`, the preview present again |
| VR18 | Test definition TEST with a settlement setup whose payable is PAYABLE − REFUND (vat-settlement V32) | Read TEST November | `preview.errors` has `vat.settlement-difference` (rule `declared-equals-booked`): the preview tells what filing would be refused with |
| VR19 | November test data, today 21 Jan 2027 | Read KMD January 2027 | `ended` false; status open; `next` `file` (filing an unfinished period is the person's call, tax-returns open question 8); the web says so (VR57) |

## 3. VD — the EU sales list (Localization.EE)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VR20 | The pack | `VdReturn.Definition`; the definitions slot for EE and LV; `KmdReturn.Definition` | VD as in *Model* (code, labels, monthly, 2025-07-01, `vd-xml`, due 1 month / day 20, nil returns not required; boxes `GOODS`, `TRIANGULAR`, `SERVICES` with en/et labels; annex `VD-BUYERS` per party with columns `GOODS`, `TRIANGULAR`, `SERVICES`). EE: `[KMD, VD]`; LV: none. KMD due 1 month / day 20, nil returns required |
| VR21 | November test data | Read VD November | Boxes GOODS 1000.00, TRIANGULAR 0.00, SERVICES 300.00; one buyer row `SE556677889901` *Nordic Design AB*: GOODS 1000.00 (SI-4 1000.00), TRIANGULAR 0.00 (no sources), SERVICES 300.00 (SI-4 300.00); domestic, export and outside-scope sales are not in it; no settlement setup, no checks |
| VR22 | December EU sales | Read VD December | Rows `DE123456789` *Müller GmbH* GOODS 800.00 (SI-a), SERVICES 250.00 (SI-a); `SE556677889901` *Nordic Design AB (Malmö)* (SI-c is the latest document) SERVICES 200.00 from SC-b −150.00, SI-b 150.00, SI-c 200.00 (N and N2 merged under one normalized VAT number); boxes GOODS 800.00, SERVICES 450.00 |
| VR23 | Only SI-b and its full credit memo SC-b in December | Read VD December | No buyer row (its amounts are all 0.00); boxes 0.00; not required, so not listed (VR1) |
| VR24 | December: SI to X (no VAT number) 1 × 300.00 SERVICES naming EU-SERVICES | Read VD December; `vat.file-return` VD December | A row with no VAT number (SERVICES 300.00); no file; errors [`localization.ee.vd-buyer-vat-number-required` (field `annexes`, rule `buyer-vat-number`, `documentNo` the invoice)]; filing is refused with it and writes nothing |
| VR25 | November test data | `vat.file-return` VD November `manual` | `vat.return-filed` with the file `VD-12345678-2026-11.xml` (`application/xml`) equal byte for byte to the golden file `Golden/vd/vd-2026-11.xml`: root `vdDeclaration` (no namespace) with `taxPayerRegCode` 12345678, `year` 2026, `month` 11, one `salesLine` (`buyerVatNumber` SE556677889901, `goodsSum` 1000.00, `servicesSum` 300.00, no `triangularSum`); UTF-8 without BOM, LF; the same input gives the same bytes; no `vat.return-settled`, no journal entry |
| VR26 | VR25 via `emta`; the filing worker with the local fake | Worker; the fake given the VD file with another `taxPayerRegCode`, another month, or a non-declaration | Accepted with `LOCAL-` + 12 hex digits of the hash; rejected `tax-payer-code`; `period`; `not-a-declaration`. The `emta` channel info carries `kmd6` and `vd-xml` |
| VR27 | VD November filed | SI to N dated 28 Nov posted 10 Dec, 1 × 100.00 SERVICES; `vat.amend-return` VD November | The posting has `vat.amendment-due` (VD, 2026-11-01); the amendment's difference: SERVICES 300.00 → 400.00 (+100.00); buyer row SE556677889901 removed with SERVICES 300.00 and added with 400.00; the file is the whole new list |
| VR24a | December: an EU customer whose VAT number is `123456789`; C (`EE100000001`) on a line naming EU-SERVICES | Read VD December; file it | No file; errors [`localization.ee.vd-buyer-vat-number-invalid` (field `annexes`, rule `buyer-vat-number`, `documentNo`, `vatNumber`)]; filing refused with it |
| VR28 | VD November filed, KMD November not filed | SI-9 to C (domestic) dated 28 Nov posted 10 Dec | No `vat.amendment-due` for VD (no VD rule selects its lines); VD November has no late documents |
| VR28a | KMD October and November filed (lines keep their tax point, K28) | V's purchase dated 25 Oct posted 10 Nov, 1 × 300.00 to 4100 naming EXEMPT; naming ZERO; STANDARD | No `vat.amendment-due` for EXEMPT or ZERO (no KMD rule selects them; open question 9, review m3); STANDARD raises it for October |
| VR29a | November test data, KMD November filed | `period.close` October, then November | October: no VD warning (nothing to list); November: `vat.period-not-filed` for VD 2026-11-01 only. With nothing filed, November warns KMD, TEST (core tests), VD in that order (PC40–PC42 amended) |
| VR29 | Random EU, domestic and export sales and their credit memos over October–December | Compare VD and KMD per month | VD GOODS = KMD 3.1.1; VD GOODS + SERVICES = KMD 3.1; each buyer amount equals the sum of its sources; the boxes equal the sums of the buyer rows (property) |

## 4. The return tied to the VAT accounts

| # | Given | When | Then |
| --- | --- | --- | --- |
| VR30 | November test data | Read KMD November | Checks `output-vat` (box 4 ↔ 2410, 2411): declared 897.00, booked 897.00, ledger 897.00, reconciles; `input-vat` (box 5 ↔ 1310): 609.60, 609.60, 609.60, reconciles; no warnings; each with en/et labels |
| VR31 | November only: three sales to D of 1 × 0.10 (vat-settlement V4) | Read KMD November | `output-vat` declared 0.07, booked 0.06, allowance 0.03, reconciles, no warning |
| VR32 | November test data and the stray tax posting (2410 −50.00 on 20 Nov) | Read KMD November; file it | `output-vat` ledger 947.00, booked 897.00, does not reconcile; warning `vat.reconciliation-ledger-differs` (rule `booked-equals-ledger`, check `output-vat`, booked 897.00, ledger 947.00, difference 50.00); box 4 still 897.00; filing commits (warnings never block) |
| VR33 | KMD November filed and settled (V1) | Read KMD November | `output-vat` ledger 897.00 and `input-vat` 609.60: the settlement entry is left out; reconciles |
| VR34 | The stray tax posting dated 5 Dec instead | Read November; December | November reconciles; December's `output-vat` ledger differs by 50.00 |
| VR35 | Test definition TSET with its setup and rules `out-2410` (OUT ↔ 2410 only, sign −1) and `in` (IN ↔ 1310) | Read TSET November | `out-2410` declared 897.00, booked 585.00: `vat.reconciliation-box-differs` (rule `declared-equals-booked`, check `out-2410`, difference 312.00); `in` reconciles. TEST without a setup: no checks, no warnings |
| VR37 | November test data; the ledger read fails as a read over its cap | Read KMD November; file it with the preview's hash | Status open, `next` `file`, box 1 3700.00, the golden file, no errors; warnings [`vat.reconciliation-unavailable` (field `reconciliation`, rule `ledger-readable`)] and no ledger or box warning; filing commits |
| VR36 | KMD October filed; PI-7 (V's A-1007 dated 25 Oct, posted 10 Nov, 1 × 1200.00 STANDARD; reported in November, K27) | Read KMD November and October | November `input-vat` booked 288.00 and ledger 288.00: the ledger counts the line by the tax date the posting reported; October reconciles too |

## 5. Contracts and surface

| # | Given | When | Then |
| --- | --- | --- | --- |
| VR40 | The core modules; then with the Estonian pack | Read the views | Core: the page view `tax-returns.vat-returns` exactly as in *Navigation*, keywords without any return code. With the pack: still one view with `page` `vat-returns`, whose keywords also hold *kmd, vd, eu sales list* / *kmd, vd, ühendusesisene käive* |
| VR41 | Host with the demo company and SI-1 posted; the accountant with `reporting.read` | `GET /vat/periods`; `GET /vat/periods/KMD/2026-11-01`; without a token; without `reporting.read`; `GET /vat/periods/NOPE/2026-11-01`; `…/KMD/2026-11-15` | 200 arrays and objects in the server's JSON (camelCase, `"status": "open"`, `"next": "file"`, `preview.file.fileName` `KMD-…-2026-11.xml`); 401; 403 `auth.missing-scope` naming `reporting.read`; 404 `vat.return-unknown`; 400 `vat.period-start-invalid` |
| VR41a | VR41 with the admin (`reporting.read`, `vat.file`) | `GET /vat/periods/KMD/2026-11-01`, then `POST /commands/vat.file-return` with `expectedHash` = its `preview.file.hash` | Commits; `vat.return-filed` carries that hash; the period reads back `filed` with filing 1's file hash (review m4) |
| VR42 | VR10, VR21 | Serialize the details with `ContractJson` | Members `returnCode`, `dueDate`, `overdue`, `filingPending`, `lateDocuments`, `layout.boxes[].formula`, `layout.annexes[].grouping` (`per-document` / `per-party`), `preview.next`, `preview.return.annexes[].partyRows[].vatNumber`, `…amounts[].column`, `preview.reconciliation[].reconciles`: what the web fixtures use |
| VR43 | The catalog | Error codes | `vat.reconciliation-box-differs`, `vat.reconciliation-ledger-differs`, `vat.reconciliation-unavailable`, `localization.ee.vd-buyer-vat-number-required` and `localization.ee.vd-buyer-vat-number-invalid` have en/et texts (below) and next steps; every amount placeholder is typed `{name:amount}`, so it is formatted for the language (et `947,00`; review m10) |

## 6. The pages (web)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VR50 | VR1's list, plus VD November amended and KMD October filed via `emta` and pending; a person with `reporting.read` | Open `/vat-returns` | One request `listTaxPeriods("demo")`. Heading *VAT returns* / *Käibemaksudeklaratsioonid*; a table named by it with columns *Return* / *Deklaratsioon*, *Period* / *Periood*, *Due date* / *Tähtaeg*, *Status* / *Olek*; rows in the server's order. The return cell shows the code (KMD, VD); the period cell `2026-12-01 – 2026-12-31` (et `01.12.2026 – 31.12.2026`) links to `/vat-returns/KMD/2026-12-01`. The due date is formatted like other dates (en `2027-01-20`, et `20.01.2027`). Status texts: *Open* / *Esitamata*, *Overdue* / *Tähtaeg möödas* (shown with *Open*), *Filed* / *Esitatud*, *Amended* / *Parandatud*, *Waiting for the tax authority's answer* / *Ootab maksuameti vastust* (with *Filed*), *Amendment due* / *Vajab parandamist* (with *Filed* or *Amended*) |
| VR51 | A person without `reporting.read` | Open `/vat-returns` or a period | No request; *You do not have permission to read VAT returns.* / *Sul pole õigust käibemaksudeklaratsioone vaadata.* A 403 from the server shows the same text |
| VR52 | VR10's detail | Open `/vat-returns/KMD/2026-11-01` | One request `getTaxPeriod("KMD", "2026-11-01", "demo")`. Heading the return's name; *Period* 2026-11-01 – 2026-11-30; *Due date* 2026-12-20; *Open*, *Overdue*. A table *Boxes* / *Lahtrid* (columns *Box* / *Lahter*, *Description* / *Nimetus*, *Amount* / *Summa*), one row per box in form order, the code as on the form (`1^1` shows *1¹*) as the row header, every amount (0.00 too) as the server sent it, formatted (en `3,700.00`, et `3 700,00`) |
| VR53 | VR52 | Click box 1's amount (a button named *Explain Box 1: 3,700.00* / *Selgita – Lahter 1: 3 700,00*); then box 4's | Box 1: a dialog named *Box 1* listing each source in the server's order: the document type as its record type's label in the contracts (*Purchase invoice* / *Ostuarve*, *Credit memo* / *Kreeditarve*, *Sales invoice* / *Müügiarve*) as the row header, the number as a link to its record (`/records/purchase-invoice/PI-3`, …), the amount; *Total* / *Kokku* 3,700.00; no request to the server. Box 4: *Computed from* / *Arvutatud*: rows *Box 1 × 0.24* with box 1's amount, *Box 2 × 0.09* 100.00, …. A lines box without sources (3.2.1) is not a button; a formula box always is. Escape closes and returns the focus to the amount |
| VR54 | VR52; VD November (VR21) | Read the annexes | A per-document annex is a table named by its label (*KMD INF part A: sales invoices*) with columns *Registry code* / *Registrikood*, *Name* / *Nimi*, *Document* / *Dokument* (the listed number as a link to our document's record), *Date* / *Kuupäev*, *Net* / *Neto*, *Rate* / *Määr*, *Base* / *Maksustatav summa*, *Tax* / *Maks*, *Codes* / *Koodid*: C's four rows of K47. A per-party annex: a table *Buyers* / *Ostjad* with columns *VAT number* / *KMKR number*, *Name* / *Nimi*, then the annex's column labels; row SE556677889901 *Nordic Design AB* 1,000.00, 0.00, 300.00; the amounts with sources are buttons opening the source dialog |
| VR55 | VR52 | Press *Download XML (preview)* / *Laadi alla XML (eelvaade)* | A file `KMD-12345678-2026-11.xml`, type `application/xml`, whose text is exactly the preview's content |
| VR56 | VR52; the person may run `vat.file-return` | Pick *Channel* / *Esitamise viis* (a select of the preview's channels: *By hand* / *Käsitsi* = `manual`, the default; others by their code, `emta`); press *File return* / *Esita deklaratsioon* | `simulate("vat.file-return", { returnCode: "KMD", periodStart: "2026-11-01", channel: "manual", expectedHash: <preview hash> })`; a dialog *File the VAT return?* / *Kas esitada deklaratsioon?* with the simulated file's name and *VAT payable* / *Tasumisele kuuluv käibemaks* 287.40 (from `vat.return-settled`); *File* / *Esita* executes the same payload; the period is read again (2 requests) and shows *Filed*. *Cancel* / *Loobu* executes nothing |
| VR57 | VR56 | The execute is refused `vat.return-changed`; or the simulation is refused `vat.person-required` | The localized message (*The return differs from the one previewed.* / *Deklaratsioon erineb eelvaates nähtust.*) in an alert (`role="alert"`); after a refused execute the period is read again; a refused simulation opens no dialog. An unfinished period (VR19) shows *The period has not ended yet; the return may still change.* / *Periood pole veel lõppenud; deklaratsioon võib veel muutuda.* |
| VR58 | VR16's detail (errors) | Open it | The error's localized text in an alert; *File return* disabled; no *Download XML (preview)*. A person who may not run `vat.file-return` sees no *File return* |
| VR59 | VR13's detail (the late invoice is SI-7 in the web fixture) | Open it | A table *Filings* / *Esitamised* with columns *No.* / *Nr*, *Kind* / *Liik*, *Channel* / *Esitamise viis*, *Status* / *Olek*, *Authority's answer* / *Maksuameti vastus*, *File* / *Fail*: row 1 *Original* / *Esialgne*, *By hand* / *Käsitsi*, *Filed by hand* / *Esitatud käsitsi*, a button *Download KMD-12345678-2026-11.xml* / *Laadi alla KMD-12345678-2026-11.xml* saving the filed content exactly. A region *Documents posted after filing* / *Pärast esitamist kirjendatud dokumendid*: SI-7 linking to `/records/sales-invoice/SI-7`. A region and table *Changes since the last filing* / *Muudatused võrreldes viimase esitamisega* with columns *Box* / *Lahter*, *Filed* / *Esitatud*, *Now* / *Praegu*, *Change* / *Muutus*: box 1 3,700.00 4,200.00 +500.00, box 4, box 12; the INF-A row added (SI-7). *File amended return* / *Esita parandusdeklaratsioon* simulates `vat.amend-return` with the preview's hash |
| VR60 | VR17's details | Open them | Pending: *Waiting for the tax authority's answer*, no file or amend button. Accepted: *Accepted* / *Vastu võetud* and the reference. Rejected: *Rejected* / *Tagasi lükatud* and the problems (`period-closed`), status *Open*, *File return* offered |
| VR61 | VR32's detail | Read *Reconciliation with the books* / *Võrdlus raamatupidamisega* | A table with columns *Check* / *Kontroll*, *Declared* / *Deklareeritud*, *Booked* / *Kirjendatud dokumentidega*, *Ledger* / *Pearaamat*; rows *Output VAT (box 4)* 897.00 897.00 947.00 and *Input VAT (box 5)*; the warning's localized text in a status region; a check that reconciles shows no warning |
| VR61a | VR32's detail, Estonian | Read the warning | *Pearaamatus on perioodi kontodel (output-vat) 947,00, kuid dokumendid kirjendasid 897,00 (vahe 50,00).*: amounts with the decimal comma, never `947.00` (review m10) |
| VR62 | VD December with nothing to list (not required) | Open `/vat-returns/VD/2026-12-01` | *Nothing to declare: no return is due for this period.* / *Deklareerida pole midagi: selle perioodi kohta deklaratsiooni esitama ei pea.* (the web app names no return); no *File return* |
| VR63 | VR14's detail (late SI-8 and SC-2 net to nothing) | Press *File amended return*; the simulation has only `vat.amendment-not-needed` | The dialog says *Nothing will be filed: the late documents change no box and no annex row. Confirming clears them from the list.* / *Midagi ei esitata: hilinenud dokumendid ei muuda ühtegi lahtrit ega lisa rida. Kinnitamine eemaldab need loetelust.*; no file name and no payable (review m5) |
| VR64 | VR56; the execute's answer is lost (a network error) | Press *File* again (in the dialog, or *File return* then *File*) | The second execute carries the **same command id** as the first (a UUID) and the same `expectedHash`, so the kernel answers the first filing as a duplicate instead of filing twice; an alert says the answer did not arrive (review m6). A new command id only after the period is read again following a commit or a refusal |

## Invariants touched (property-tested)

- **Preview equals simulate equals commit** (VR12, VR13): for random postings, filings and late documents over
  October–December, the preview's return and file equal what simulating the next command (`file` or `amend`)
  returns, and executing that command with `expectedHash` = the preview's hash commits (review m4).
- **Amendments are sound** (review m3): a filed period whose preview differs from its counting filing lists at least
  one late document; a filed, settled period whose `next` is `none` has an empty difference.
- **The preview writes nothing** (VR10): the log and every state are unchanged by any read.
- **VD equals the KMD EU boxes** (VR29).
- **The books reconcile** (VR30, VR32, VR33): with postings only from documents (any mix, credit memos, late purchase
  invoices, filings and settlements), every KMD check of every period reconciles; adding one stray amount on 2410 in a
  month makes exactly that month's `output-vat` ledger differ by it.
- **Gapless and listed**: the periods listed are consecutive from the first period with a tax line or filing to the
  current one (VR3), never another company's (VR5).

## New texts (en / et)

| Code | en | et |
| --- | --- | --- |
| `vat.reconciliation-box-differs` | The {check} boxes declare {declared:amount}, but the documents booked {booked:amount} on the accounts (difference {difference:amount}). | Lahtrid ({check}) deklareerivad {declared:amount}, kuid dokumendid kirjendasid kontodele {booked:amount} (vahe {difference:amount}). |
| next step | Check that every tax category is in the right box. | Kontrolli, et iga maksukategooria oleks õiges lahtris. |
| `vat.reconciliation-ledger-differs` | The ledger has {ledger:amount} on the {check} accounts for this period, but the documents booked {booked:amount} (difference {difference:amount}). | Pearaamatus on perioodi kontodel ({check}) {ledger:amount}, kuid dokumendid kirjendasid {booked:amount} (vahe {difference:amount}). |
| next step | Find the entries on these accounts that are not from documents. | Leia nendel kontodel kanded, mis ei ole dokumentidest. |
| `vat.reconciliation-unavailable` | The ledger could not be read for this period, so the return is not checked against the accounts. | Pearaamatut ei saanud selle perioodi kohta lugeda, seega deklaratsiooni kontodega ei võrreldud. |
| next step | File as usual; check the VAT accounts in the G/L detail. | Esita nagu tavaliselt; kontrolli käibemaksukontosid pearaamatu kannetes. |
| `localization.ee.vd-buyer-vat-number-invalid` | The EU sales list needs the buyer's VAT number with another member state's prefix; {vatNumber} on document {documentNo} has none. | Ühendusesisese käibe aruanne vajab ostja teise liikmesriigi tähisega KMKR numbrit; dokumendi {documentNo} number {vatNumber} seda ei ole. |
| next step | Correct the customer's VAT number, or the document's VAT category. | Paranda kliendi KMKR number või dokumendi käibemaksukategooria. |
| `localization.ee.vd-buyer-vat-number-required` | The EU sales list needs the buyer's VAT number (document {documentNo}). | Ühendusesisese käibe aruanne vajab ostja KMKR numbrit (dokument {documentNo}). |
| next step | Add the customer's VAT number, then correct the document. | Lisa kliendi KMKR number ja paranda dokument. |

## Not in this change

- Recording the authority's answer durably and never resubmitting after a restart (#312); the page shows the answer as
  recorded.
- The real EMTA channel (X-tee), the 2027 data-based return, EMTA's VD XML schema (the `vd-xml` format is
  provisional, open question 1) and KMD/VD cross-checks EMTA runs on its side.
- OUTSIDE-SCOPE in KMD box 3 (tax-returns open question 4, #130): unchanged.
- Triangular trade (no pack category yet; the column exists and is 0.00), call-off stock and the VD's goods-moved
  rows, VD corrections of earlier periods reported in a later period (credit memos count in their own period, open
  question 5).
- MCP tools for the new reads (hosted routes are not generated yet, #365 open question 9); agents use the REST routes.
- Paying the authority; a KMD/VAT reconciliation report across periods (the checks are per period, in the preview);
  a manual "filed outside New Day" marker for periods before go-live (open question 2).
- The `tax-period` record read (K64) is unchanged: it still answers only periods with a filing; the page uses the new
  route.

## Open questions (with the test author's choices)

1. **Villem — VD file format.** EMTA's VD upload format is not in the repo and was not checked. Chosen: a provisional
   XML (`vd-xml`, root `vdDeclaration`) that carries what Council Directive 2006/112/EC art. 264 requires of a
   recapitulative statement (the buyer's VAT number with its country prefix; totals per buyer for goods, triangular
   transactions and services) in KMD6's conventions, so the preview rows can be typed into e-MTA's VD form by hand
   until the format is confirmed. Alternatives: EMTA's VD XML or CSV import format once Villem checks it; then only
   `VdXmlFormat` and its tests change.
2. **Which periods are listed.** Chosen: from the first period with a tax line or a filing, so months before go-live
   (filed outside New Day) are not shown as overdue. Alternative: a company setting "file from period".
3. **Villem — VD only when there is something to list.** Chosen: no VD is required for a period without intra-Community
   supplies (KMS §27¹ as read: the report is filed by a taxable person who had such supplies); such periods are not
   listed and the page says no return is due. Alternative: list every month and allow nil VDs.
4. **Villem — triangular transactions.** VD has a triangular column (directive art. 264(1)(e)); no pack category marks
   them. Chosen: the column and box exist with no rule (0.00). Alternative: a pack category `EU-TRIANGULAR` (changes
   the pack and vat-from-item).
5. **Villem — credit memos in VD.** Chosen: as in KMD, a credit memo counts in its own period, negative (a buyer row
   can be negative). Alternative: correct the original period's VD.
6. **Villem — due date on a weekend or holiday.** Chosen: the statutory day (the 20th), never moved; filing by then is
   always in time. Alternative: the next working day of the company calendar.
7. **Read scope.** Chosen: `reporting.read` (the accountant reads returns like reports; no new scope and no dev-seed
   change). Filing keeps `vat.file`. Alternative: a new `vat.read`.
8. **Warnings never block.** The settlement guard (`vat.settlement-difference`) already refuses a return whose payable
   does not match the booked tax beyond rounding; the reconciliation checks explain where, and a ledger difference
   (an entry not from a document) is the bookkeeper's to correct, not a reason to miss the due date.
9. **Late documents raise an amendment only where the definition selects their lines** (needed so that a late
   domestic invoice does not flag VD). For KMD it changes only purchase lines that no KMD rule selects (zero-rated,
   exempt, outside-scope purchases), whose amendment was always *not needed*; tax-returns K20–K29 are unchanged.
10. **Page, not record view.** Chosen: a page view with its own routes (like #365's reports): a period that was never
    filed has no stream, the preview is computed, and box explain lists documents rather than journal lines. The
    `tax-period` record read stays for history and agents.
11. **Navigation order.** Chosen: Finance `navOrder` 45 (between Reports 40 and Currencies 50), so #365's places stay.
    This change's web code needs #365's page views (`kind: "page"`); it merges after #365.
12. **OUTSIDE-SCOPE in box 3** is not decided here (tax-returns open question 4, #130).
13. **The ledger side leaves out what the tax returns module posted** (settlements and reversals of every period), so
    a filed and settled period still reconciles (VR33); everything else on the accounts counts by its tax date.
    *Known limit* (review m8): until settlement entries carry a marker of their own, they are recognised by their
    document number (`{return code}-{yyyy-MM}-{filing no}`, e.g. `KMD-2026-11-1`); another entry given such a number
    on a tax account would be left out of the ledger side too.
14. **Approved tests changed by this spec**: tax-returns K45 (`[KMD]` → `[KMD, VD]`) and period-close PC40–PC42 (a VD
    November warning is added). They are edited in the same change and need Villem's label with the spec. When #365
    merges first, its navigation contract test (RN60's table of Finance entries) gains `tax-returns.vat-returns` at
    `navOrder` 45.
