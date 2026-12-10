# Documents issued elsewhere keep their number; an annex never drops a business party silently (issues #409, #410)

**Goal.** Two defects found while migrating a company's November 2026 into New Day, document by
document:

- **#409.** The sales invoices the earlier accounting system had issued (MA2600040 … MA2600048) became SI-2 … SI-9 in New Day, so KMD
  INF A listed SI-n while the customers had received MA26000xx. A sales invoice or credit memo issued elsewhere
  (migrated or imported) keeps the number it was **issued** under: an optional, unique `issuedNo` on
  `sales.post-invoice` and `sales.post-credit-memo`. The record, the lists, search, the PDF and the tax return annexes
  show it; the series number (SI-n, SC-n) is still drawn and stays the document's key (streams, journal entries,
  explain, links).
- **#410.** Foxtrot Net OÜ had no registry code in the source data; KMD INF A silently left out its invoices (4 774.00
  and 2 604.00, over the 1 000.00 threshold) and the preview said nothing. Now the preview warns, naming the party and
  its documents, when a party that is not known to be a natural person reaches an annex's threshold without the
  identifier the annex lists parties by, and filing is refused until the person corrects the documents or confirms the
  warning. The core stays country-neutral: the localization declares per annex the identifier (the registration
  pattern), the threshold, and that a missing identifier needs confirming.

**Status.** Draft by the test author, 3 Dec 2026, for the orchestrator (decisions logged on #194; Villem reviews
afterwards). Extends `slice-1.md` §5 (sales invoices), `party-snapshot.md`, `slice-3/tax-returns.md` (K…) and
`vat-returns-web.md` (VR…). Approved tests changed by this spec are listed in open question 9.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
values, what the person sees, or a typed error (`code`, field, rule). Ids start at **IN1**. Amounts in EUR. Every
command scenario is also simulated: the simulation returns the same events and errors and writes nothing (design rule
3).

## Test data

- **Sales (IN1–IN19):** the givens of `slice-1.md`: company EE with the Estonian pack (series `SI` prefix `SI-`, `SC`
  prefix `SC-`), customer **C** "Acme OÜ" (10000001, EE100000001), posting date 5 Nov 2026, lines at STANDARD 24 %.
- Numbers are drawn in posting order: a test that leaves F's November out has C's migrated invoice as SI-7, not SI-9.
- **Tax returns (IN20–IN45):** the givens of `slice-3/tax-returns.md` (Demo OÜ 12345678; C, D, N, X; V, W, Z, E; the
  November documents SI-1…SI-6, SC-1, PI-1…PI-5) and:
  - customer **F** "Foxtrot Net OÜ": DOMESTIC, treatment domestic, **no registration number, no VAT number**,
    `naturalPerson` not set;
  - **F's November**: SI-7 to F dated 12 Nov, 1 × 4774.00 SERVICES; SI-8 to F dated 19 Nov, 1 × 2604.00 SERVICES (net
    7378.00, both 24 %);
  - **C's migrated invoice**: SI-9 to C dated 27 Nov, 1 × 600.00 SERVICES, `issuedNo` **MA2600040**;
  - customer **P** "Mari Maasikas": DOMESTIC, domestic, no numbers, `naturalPerson` **true**;
  - vendor **G** "Garage Tools OÜ": DOMESTIC, domestic, no numbers, `naturalPerson` not set.

## Decisions

1. **The name is `issuedNo`** (en *Issued no.*, et *Väljastatud nr*). "External" says where the number lives, not what
   it is; "issued" says it is the number the customer received. On both posting commands, both posted events
   (`sales.invoice-posted`, `sales.credit-memo-posted`), the two record views and the two list rows. Optional and
   nullable everywhere: events and states stored before this change read with `issuedNo` null (party-snapshot
   decision 5).
2. **Input.** Normalised to Unicode NFC, format characters (category Cf, e.g. U+200B zero-width space, U+2060, U+FEFF)
   removed, then trimmed (#409 review m4); empty or white space means none (null). At most **50** characters after
   that (`sales.issued-no-too-long`, field `issuedNo`, rule `max-length`, arg `max` 50), the vendor invoice number's
   limit. Kept as entered otherwise (case and inner characters, e.g. `2026/40`). The stored value and the uniqueness
   key (decision 3) are both the normalised value (IN2a).
3. **Unique per company** among the issued numbers of the company's **sales invoices that are not credited** and of
   its **sales credit memos** — one namespace, because a source system often numbers both from one series and the
   customer must be able to tell the document apart — compared normalised (decision 2) and case-insensitive:
   `sales.issued-no-duplicate` (field `issuedNo`, rule `issued-no-unique`, args `issuedNo`, `no` = our number of the
   document that has it). A credited invoice frees its issued number (as purchases P26 frees the vendor's number), so a
   migration mistake is corrected by a credit memo and the invoice posted again under the same issued number (IN7,
   IN42). Another company may use the same issued number. Also under concurrency and retries (IN15).
4. **Never a series number.** An issued number that the company's own invoice or credit memo series could draw (every
   member of the SI and SC families, #549, [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md)) — the
   series' prefix (as defined for the company, `number-series.define`) followed by one or more digits only, compared
   case-insensitive — is refused `sales.issued-no-series-number` (field `issuedNo`, rule `issued-no-not-series`, args
   `issuedNo`, `series` = the series code). So an issued number can never collide with a drawn number now or later.
   `SI-5A` or `MA2600040` are not series numbers. A series with an empty prefix makes every all-digit issued number a
   series number (open question 5).
5. **The series number stays the key.** The document still draws SI-n / SC-n (gapless; a refused posting draws none),
   its stream, journal entry `documentNo`, explain, links, box sources and annex `documentNo` use it. The issued number
   is **what is shown to the outside**: the record and list column, search, the PDF's document number, and the annexes'
   **listed number** (`TaxReturnAnnexRow.ListedNo`; the vendor's number for purchases, unchanged).
6. **Credit memos.** `sales.post-credit-memo` takes its own optional `issuedNo` (same rules). Its record shows its own
   issued number and the credited invoice's (`invoiceIssuedNo`, read from the invoice); its PDF prints the credited
   invoice's issued number as the invoice it corrects. A credit memo without `issuedNo` is issued under SC-n even when
   the invoice had one.
7. **A party not known to be a natural person.** The party snapshot (party-snapshot decision 1) gains `naturalPerson`:
   the party record's value as set at posting (true, false, or null when not set — the personal-data derivation "no
   numbers means a natural person" is **not** applied). A tax return line carries it (`TaxReturnParty.NaturalPerson`).
   Only `true` counts as a natural person for the annex warning. Cautious on purpose: Foxtrot Net OÜ had no numbers at
   all, so the derivation would have called it a natural person and the warning would have missed it (open question 1).
8. **Which annexes warn.** `TaxReturnAnnexDefinition.MissingIdentifier`: `ignore` (default; the core test definition
   TEST and its K9 are unchanged) or `confirm`. `Localization.EE` declares `confirm` on **INF-A and INF-B** (pattern
   `^[0-9]{8}$`, threshold 1000.00, both unchanged); VD (per party) has its own refusals. The core names no country.
9. **The warning.** For an annex with `confirm`, a **partner** (the annex's grouping: registration number when the
   party has one, else the party record) whose covered documents in the period have net amounts summing to at least
   the threshold, whose registration number is missing or does not match the pattern, and whose party is not a natural
   person (decision 7) gets one **`vat.annex-identifier-missing`** in `preview.warnings` (field `annexes`, rule
   `annex-identifier`; args `annex`, `partyKind`, `partyId` and `partyNumber` of the party of the partner's latest
   document (document date, then number; the number read from the party record, left out when it has none; amended by
   `command-warnings.md` #324: warnings are stored and name no party, so there is no `party` name arg),
   `amount` = the net sum, `threshold`, `documents` = our numbers joined by `, ` in document date then number order,
   `confirmKey` = the partner key the annex groups by (#409 review m2). For a group with a registration number it is
   `{annex}:r:{party kind}:{party id}`, where the id is the **lowest partner id** (ordinal string order) among the
   partners of the group's documents, whatever the document order (IN46a); e.g. F alone with `1234567` gives
   `INF-A:r:customer:00000000-0000-4000-8000-0000000c4001`. That id can belong to a different party than the
   warning's `partyId`, which is the party of the group's latest document (IN46a). Two registration groups whose lowest
   party id is the same (e.g. one party with two non-matching numbers in the period) **share one `r:` key**: both
   warnings still show in the preview, one confirmation covers both, and `confirmedWarnings` records it once (IN47a;
   orchestrator, 3 Dec, logged on #194). A partner without a registration number keeps
   `{annex}:p:{party kind}:{party id}`. **No registration number, nor a hash of one, is ever in a key** (IN36, the
   property of IN30–IN38). **Why:** the key is stored in `confirmedWarnings` of `vat.return-filed` and
   `vat.return-amended`, which outlive the erasure of the documents' sealed party fields; an unsalted hash of an
   8-digit registry code or a personal ID code is reversible by trying every code, so it would be pseudonymised, not
   private. A party id identifies nobody once the party's fields are erased. **Consequence (fail-safe):** if a partner
   with a lower id joins the group later (another document in the period), the key changes and the warning must be
   confirmed again; the earlier key no longer confirms it (IN46a) (orchestrator, 3 Dec, logged on #194). The group
   is the registration number as the grouping uses it (its compact form for INF-A and INF-B, `registration-normalisation.md`). So two parties
   with the same non-matching
   registration number are one partner with one key (IN46); a party whose snapshots differ within the period is one
   partner per snapshot grouping, and a snapshot without a registration number (`p:`) and one with (`r:`) have
   different keys (IN47), while two snapshots with different non-matching numbers share the `r:` key (IN47a)). Order: by annex in definition
   order, then by the partner's first document. They come before the reconciliation warnings. The annex rows, boxes,
   file, `errors` and `next` are what they were: the party stays out of the annex, the file is the one filing writes.
10. **Filing needs it confirmed.** `vat.file-return` and `vat.amend-return` gain optional `confirmedWarnings`
    (strings). Filing (and its simulation: same code) is refused **`vat.annex-identifier-unconfirmed`** — one error per
    confirm key that is not in `confirmedWarnings`, in the warnings' order (field `confirmedWarnings`, rule
    `annex-identifier-confirmed`, args `annex`, `partyKind`, `partyId`, `partyNumber`, `confirmKey` of the first warning with that key; suggesting
    the same command; two warnings sharing a key give one error, IN47a; orchestrator, 3 Dec, logged on #194) — and writes
    nothing. With every key confirmed it commits: `vat.return-filed` / `vat.return-amended` record `confirmedWarnings` =
    the keys it needed, in the warnings' order, each once (null when none was needed; keys no warning has, and repeats,
    are ignored and not recorded), and the result's warnings carry the confirmed `vat.annex-identifier-missing` warnings. Each filing
    confirms on its own: an amendment that still leaves the party out needs it confirmed again.
11. **How it is fixed instead.** Posted documents are immutable and the annex reads the party as posted, so adding the
    registration number to the customer does not change posted invoices. The fix is a credit memo of each document and
    the invoice posted again (with the same issued number, decision 3): the credited pair nets to zero for the old
    partner and the new invoice is listed under the registration number (IN42). The warning's next step says so.
12. **The web.** The invoice and credit memo lists get a column *Issued no.* / *Väljastatud nr* after *Number*; search
    finds a document by its issued number; the records show *Issued no.* ("—" when none). The VAT period page shows each
    `vat.annex-identifier-missing` warning's localized text, preceded in bold by the party's current name from the
    period read's `preview.warningParties` (`[{ confirmKey, partyKind, partyId, name }]`, read now, never stored;
    amended by `command-warnings.md`), and when any warning has a `confirmKey` a checkbox *File
    without these parties in the annex* / *Esita ilma nende osapoolteta lisas*: *File return* / *File amended return* is
    disabled until it is ticked, and then simulates and executes with `confirmedWarnings` = every warning's
    `confirmKey`. Without such warnings the payload has no `confirmedWarnings`.

## 1. Issued numbers on sales documents

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN1 | C | `sales.post-invoice` (V1's lines) with `issuedNo` `MA2600040` | `sales.invoice-posted` SI-1 with `issuedNo` `MA2600040`, in the event and the invoice's state; the journal entry's document number is SI-1; everything else as V1 |
| IN2 | C | `issuedNo` ` MA2600040 ` (spaces); then `"   "` | `MA2600040`; then null (issued under SI-2) |
| IN2a | C | `issuedNo` `MA` + U+0308 + `2600040` (decomposed Ä), then `MÄ2600040` (composed); `MA2600040` + U+200B (also U+200B in front or inside, U+FEFF / U+2060 around); only U+200B, U+2060 and spaces; 50 decomposed Ä (100 UTF-16 units) and 51; a credit memo with `MA2600050` + U+200B | The first is stored composed `MÄ2600040` and the second is `sales.issued-no-duplicate` naming SI-1 (also lower case); the zero-width forms are stored `MA2600040` and collide with it; the third is null; 50 posts (stored as 50 composed Ä), 51 is `sales.issued-no-too-long`; the credit memo is stored `MA2600050` and holds it |
| IN3 | C | `issuedNo` of 51 characters; of 50 | `sales.issued-no-too-long` (`issuedNo`, rule `max-length`, `max` 50), no number drawn; 50 posts |
| IN4 | SI-1 with `MA2600040` | Post with `MA2600040`; with `ma2600040`; then without | `sales.issued-no-duplicate` (`issuedNo`, rule `issued-no-unique`, `issuedNo`, `no` SI-1) twice, nothing written, no number drawn; the invoice without posts as **SI-2** |
| IN5 | SC-1 (credit memo of SI-1) with `issuedNo` `MA2600050` | An invoice with `MA2600050`; then a credit memo of SI-2 with `MA2600050` | Both `sales.issued-no-duplicate` naming SC-1. An invoice with `MA2600040` while SI-3 (`MA2600040`) is not credited: refused naming SI-3 |
| IN6 | C | `issuedNo` `SI-5`; `si-12`; `SC-3`; `SI-5A`; `SI-` | `sales.issued-no-series-number` (`issuedNo`, rule `issued-no-not-series`, `series` SI, SI, SC); `SI-5A` and `SI-` post (no digits after the prefix, or not only digits) |
| IN7 | SI-1 `MA2600040`, credited by SC-1 (no issued number) | Post with `MA2600040` | Posts as SI-2 with `MA2600040` (a credited invoice frees it); posting `MA2600040` once more is refused naming SI-2 |
| IN7a | SI-1 `MA2600040` | `sales.post-credit-memo` of SI-1 with `issuedNo` `MA2600040`; with `ma2600040` (simulated and executed); then without | Both `sales.issued-no-duplicate` (`issuedNo`, rule `issued-no-unique`, `no` SI-1), nothing written, no number drawn (open question 10); without one it posts as SC-1 and frees `MA2600040` |
| IN8 | Company A has SI-1 `MA2600040` | Company B posts with `MA2600040` | Posts (uniqueness is per company) |
| IN9 | C | Simulate an invoice with `MA2600040`; then execute another with `MA2600040` | The simulation shows `issuedNo` `MA2600040` and SI-1, writes nothing and reserves nothing: the execute posts SI-1 with it |
| IN10 | SI-1 posted with `MA2600040` (command id K) | Run command K again | The kernel's duplicate: the stored result (SI-1, `MA2600040`), nothing new; not refused as a duplicate issued number |
| IN11 | SI-1 `MA2600040` | `sales.post-credit-memo` SI-1 with `issuedNo` `MA2600050`; another invoice SI-2 `MA2600041` credited without one | SC-1 `issuedNo` `MA2600050`; SC-2 `issuedNo` null |
| IN12 | IN11 | Read records `sales-invoice/SI-1`, `sales-credit-memo/SC-1`, `sales-credit-memo/SC-2`, an invoice without | Invoice `issuedNo` `MA2600040`; SC-1 `issuedNo` `MA2600050`, `invoiceIssuedNo` `MA2600040`; SC-2 `issuedNo` null, `invoiceIssuedNo` `MA2600041`; the invoice without: null |
| IN13 | SI-1 `MA2600040`, SI-2 `MA2600041`, SI-3 none; SC-1 of SI-3 `MA2600050` | `sales.invoice-list` rows; search `MA2600041`, `ma26000`, `SI-3`; `sales.credit-memo-list` search `MA2600050`; the invoice picker (lookup `sales-invoice`) for `MA2600041` | Rows carry `issuedNo` (null for SI-3); `MA2600041` finds SI-2 only; `ma26000` finds SI-1 and SI-2; `SI-3` still finds SI-3; the credit memo list finds SC-1; the picker offers SI-2 |
| IN14 | SI-1 `MA2600040`; SC-1 of it with no issued number | Build the document models (PDF) | The invoice's number is `MA2600040`; the credit memo's number is SC-1 and the invoice it corrects is `MA2600040` |
| IN15 | PostgreSQL | 8 writers post invoices concurrently, half of them with the same issued number `MA2600040`, each retried once with the same command id; the others with distinct issued numbers | Exactly one invoice has `MA2600040`; every other `MA2600040` posting is refused `sales.issued-no-duplicate`; every distinct one posts; the numbers drawn are SI-1…SI-k with no gap; retries are duplicates (one event per command id) |
| IN16 | Any sequence of IN1–IN13 postings and credit memos | Replay the log | Identical states; after replay a duplicate issued number is still refused and a credited one is still free |
| IN17 | `sales.invoice-posted` and its state stored before this change (no `issuedNo`) | Read; open the record and the list | `issuedNo` null, every other field unchanged; the record shows "—" |
| IN18 | The shipped views | `GET /views` | `sales.invoice-list` columns `number`, `issuedNo`, `customerName`, `postingDate`, `dueDate`, `total`, `status`; `sales.credit-memo-list` `number`, `issuedNo`, `invoiceNo`, `customerName`, `postingDate`, `total` |
| IN19 | The sales form views | — | `sales.invoice` and `sales.credit-memo` forms do not show `issuedNo` (it is for migration and import; the generated command form and MCP carry it) |

## 2. The annexes list the issued number (#409)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN20 | November test data and SI-9 (`MA2600040`) | `vat.file-return` KMD November | INF-A has a row with `documentNo` SI-9, `listedNo` `MA2600040`, date 2026-11-27, net 600.00, rate 24, base 600.00, tax 144.00; box 1's sources name SI-9 (our number); every other row as K47 |
| IN21 | IN20 | The file | A `saleLine` with `buyerRegCode` 10000001, `invoiceNumber` `MA2600040`, `invoiceDate` 2026-11-27, `invoiceSum` 600.00, `taxRate` 24, `sumForRateInPeriod` 600.00; no `saleLine` has `invoiceNumber` SI-9 |
| IN22 | IN20, then SC-2 crediting SI-9 dated 28 Nov with `issuedNo` `MA2600050`; and the same without an issued number | File KMD November | The credit memo's row lists `MA2600050` (`invoiceSum` −600.00); without one it lists SC-2 |
| IN23 | November test data without issued numbers | File KMD November | The golden file of K47, byte for byte (nothing changes for documents without an issued number) |
| IN24 | KMD November filed (K46); then SI-10 to C dated 28 Nov with `issuedNo` `MA2600041`, posted 10 Dec | `vat.amend-return` KMD November | The difference's INF-A row added lists `MA2600041` (`documentNo` SI-10) |
| IN25 | Test definition TEST, SI-9 to C with `MA2600040` | File TEST November | TEST-A's row of SI-9 has `listedNo` `MA2600040` (the core rule, not the format's) |

## 2a. Documents issued elsewhere are not e-invoiced (#409 review M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN26 | E-invoicing set up with `autoSend` on | `sales.post-invoice` with `issuedNo` `MA2600040`; `sales.post-credit-memo` with `issuedNo` `MA2600050` | Both post; no `e-invoice.auto-send-requested`, in the execute, the simulation or the log. Control: the same without an issued number is marked |
| IN27 | SI-1 posted with `issuedNo` `MA2600040`; SC-1 with `MA2600050` | `e-invoice.send` of SI-1; of SC-1 (simulated and executed) | Refused **`e-invoice.issued-elsewhere`** (field `documentNo`; suggesting nothing or the document's record), nothing written, no attempt. Control: an invoice without one is requested |
| IN28 | SI-1 `MA2600040` (5 Nov); SC-1 of it without an issued number | `e-invoice.send` of SC-1; posting SC-1 with `autoSend` on | Requested: the credit note's number is SC-1 and its preceding invoice (BG-3) is `MA2600040`, 2026-11-05; with `autoSend` the posting is marked (only the document's own issued number keeps it from being sent) |

## 2b. Standalone credit memos keep their issued number (#423)

`sales.post-standalone-credit-memo` (`docs/specs/standalone-credit-memos.md`, #405) gains the optional `issuedNo` of
`sales.post-credit-memo`, so a credit memo the old system issued for an invoice that is not in New Day keeps the number
the customer received. Givens: those of section 1 and of standalone-credit-memos SCM40 (C; posting 20 Nov, original
`2025-0142` dated 15 Oct 2025, 1 × 100.00 SERVICES at STANDARD 24 %).

**Decisions (#423, test author for the orchestrator, 3 Dec 2026):**

- **S1. Same member, same rules.** `issuedNo` (optional, en *Issued no.*, et *Väljastatud nr*) on
  `sales.post-standalone-credit-memo`, normalised and validated exactly as on `sales.post-credit-memo` (decisions 2–4):
  `sales.issued-no-too-long`, `sales.issued-no-series-number`, `sales.issued-no-duplicate`, with the same fields, rules
  and args. No new error code. The duplicate's next step (`sales.post-credit-memo`, "credit it first") is offered
  only when the holder is an invoice; when any credit memo holds the number (standalone or of an invoice, which also
  changes IN5) the refusal suggests nothing, as a credit memo cannot be credited (IN-SCM20). The value is stored on the existing `sales.credit-memo-posted` member `issuedNo` and in
  the credit memo's state. A refusal writes nothing and draws no SC number. The designed form
  `sales.standalone-credit-memo` does not show it (as IN19; the generated command form and MCP carry it).
- **S2. One namespace.** A standalone credit memo's issued number joins the company's namespace of decision 3: it
  collides with invoices that are not credited, with credit memos of invoices and with other standalone credit memos,
  and they with it (case-insensitive, normalised), also under concurrency and retries.
- **S3. A reversal does not free it.** #409's rule is that only a *credited invoice* frees its issued number; a credit
  memo holds its number for good (decision 3 names "its sales credit memos" without exception). A reversed standalone
  credit memo is still a credit memo the customer received under that number, and the reversal is listed under it
  (S5), so `sales.reverse-credit-memo` leaves the number on the reversed document and does **not** free it: a later
  invoice, credit memo or standalone credit memo with it is refused `sales.issued-no-duplicate` naming the reversed
  credit memo. (This differs on purpose from the vendor's credit memo number, which a purchase reversal frees,
  standalone-credit-memos SCM23: that number is the vendor's, not one the company issued.) The reversal command takes
  no `issuedNo`.
- **S4. The reversal carries it.** `sales.credit-memo-reversed` gains an optional nullable `issuedNo`: the reversed
  credit memo's issued number (null when it has none, and for events stored before this change). The record keeps
  showing it after the reversal.
- **S5. Annexes.** A standalone credit memo with an issued number is listed by it (`listedNo`; KMD INF A
  `invoiceNumber`), as IN22; its reversal (tax document `sales-credit-memo-reversal`) is listed under the same issued
  number (its return line's party document number). Our number stays the row's `documentNo` and the box sources'.
- **S6. Not e-invoiced.** A standalone credit memo is never e-invoiced (standalone-credit-memos SCM45); with an issued
  number, `e-invoice.send` is refused with the single error **`e-invoice.issued-elsewhere`** (field `documentNo`), posted
  or reversed: the document's own issued number is the lasting reason, and it stays when standalone credit memos are
  issued in a later change (standalone-credit-memos open question 8). Without an issued number the refusal stays
  `e-invoice.credit-memo-not-issued`. `documents.request-render` is unchanged (`document.credit-memo-not-issued`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN-SCM1 | C | SCM40 with `issuedNo` `MA2600060` | `sales.credit-memo-posted` SC-1 with `issuedNo` `MA2600060`, in the event and the credit memo's state; journal entry SC-1; everything else as SCM40. The simulation shows the same and writes nothing |
| IN-SCM2 | C | `issuedNo` ` MA2600060 `; `"   "`; `MA2600060` + U+200B; 51 characters; 50 characters | `MA2600060`; null; `MA2600060`; `sales.issued-no-too-long` (`issuedNo`, rule `max-length`, `max` 50), no number drawn; 50 posts |
| IN-SCM3 | C | `issuedNo` `SC-3`; `si-12`; `SC-3A` | `sales.issued-no-series-number` (`issuedNo`, rule `issued-no-not-series`, `series` SC; SI); `SC-3A` posts |
| IN-SCM4 | SI-1 `MA2600040` (not credited); SI-2 credited by SC-1 with `MA2600050` | Standalone credit memos with `ma2600040`; with `MA2600050` | `sales.issued-no-duplicate` (`issuedNo`, rule `issued-no-unique`, `issuedNo` as entered trimmed, `no` SI-1; SC-1), nothing written, no number drawn |
| IN-SCM5 | Standalone SC-1 `MA2600060` | `sales.post-invoice` with `MA2600060`; `sales.post-credit-memo` of an open invoice with `ma2600060`; another standalone credit memo with ` MA2600060` | All three `sales.issued-no-duplicate` naming SC-1; nothing written |
| IN-SCM6 | SI-1 `MA2600040` credited by SC-1 (no issued number) | Standalone credit memo with `MA2600040` | Posts as SC-2 with `MA2600040` (a credited invoice frees it, IN7); an invoice with it is then refused naming SC-2 |
| IN-SCM7 | Company A has standalone SC-1 `MA2600060` | Company B posts a standalone credit memo with `MA2600060` | Posts (per company) |
| IN-SCM8 | Standalone SC-1 `MA2600060` (command id K) | Run K again; a new command id with the same content | The kernel's duplicate (the stored result, SC-1 with `MA2600060`, nothing new); the new id is refused `sales.issued-no-duplicate` naming SC-1 |
| IN-SCM9 | Standalone SC-1 `MA2600060` | `sales.reverse-credit-memo` SC-1 on 25 Nov | `sales.credit-memo-reversed` with `issuedNo` `MA2600060`; the state keeps `issuedNo` `MA2600060` with `reversedOn` 25 Nov; the record shows `issuedNo` `MA2600060`, status reversed |
| IN-SCM10 | IN-SCM9 | An invoice with `MA2600060`; a credit memo of an invoice with it; a standalone credit memo with it | Each `sales.issued-no-duplicate` naming SC-1 (a reversal does not free it, S3); also after replaying the log |
| IN-SCM11 | Standalone SC-1 `MA2600060`; SI-1 `MA2600040`; standalone SC-2 without | Record `sales-credit-memo/SC-1`, SC-2; `sales.credit-memo-list` rows; search `MA2600060`, `ma26000` | SC-1: `issuedNo` `MA2600060`, `invoiceIssuedNo` null, `originalInvoiceNo` `2025-0142`; SC-2: `issuedNo` null. Rows carry it; `MA2600060` and `ma26000` find SC-1 only (the invoice is on the other list) |
| IN-SCM12 | PostgreSQL; SI-1 and SI-2 open | 8 writers at once, each retried once with the same command id: 2 invoices, 1 credit memo of SI-1 and 3 standalone credit memos all with `MA2600060` (case and spaces varied), 2 standalone credit memos with distinct numbers | Exactly one document holds `MA2600060`, whichever kind; every other `MA2600060` posting and retry is refused `sales.issued-no-duplicate` naming it; the distinct ones post; SI and SC are gapless; one event per command id |
| IN-SCM13 | Any sequence of invoices, credit memos, standalone credit memos (some with issued numbers from a small pool) and reversals | Replay; check the log | No two of {invoices not credited, all credit memos, reversed or not} share an issued number; every refusal names a holder; SI and SC gapless; replay rebuilds identical states and the same refusals |
| IN-SCM14 | E-invoicing set up with `autoSend` on | Standalone credit memo with `MA2600060`; then `e-invoice.send` SC-1 (simulated and executed); again after reversing it | Posts with no `e-invoice.auto-send-requested`; the send is refused with the single error `e-invoice.issued-elsewhere` (`documentNo`), nothing written. Control: a standalone credit memo without one is refused `e-invoice.credit-memo-not-issued` (SCM45) |
| IN-SCM15 | November test data (section 2) and a standalone credit memo to C dated 20 Nov, 1 × 200.00 SERVICES, `issuedNo` `MA2600060` | `vat.file-return` KMD November | INF-A row of the credit memo: `documentNo` our SC number, `listedNo` `MA2600060`, base −200.00; the file has a `saleLine` `invoiceNumber` `MA2600060`, `invoiceSum` −200.00 and none with our number; box 1's sources name our number. Without an issued number it is listed under our number (SCM54) |
| IN-SCM16 | IN-SCM15, the credit memo reversed on 25 Nov | `TaxReturnLines.From` of the reversal; file KMD November | The reversal's line has party document number `MA2600060`; INF-A lists both rows of our SC number under `MA2600060` (−200.00 and +200.00) |
| IN-SCM17 | Test definition TEST; a standalone credit memo with `MA2600060` | File TEST November | TEST-A's row of it lists `MA2600060` (the core rule) |
| IN-SCM18 | The distribution | Generate contracts | `sales.post-standalone-credit-memo` has an optional `issuedNo` (string or null), labelled en *Issued no.* / et *Väljastatud nr*, in the UI metadata and the tool schema (SCM61's property list gains `issuedNo`; required unchanged); `sales.credit-memo-reversed` has an optional nullable `issuedNo`; the form `sales.standalone-credit-memo` does not show it |
| IN-SCM19 | `sales.credit-memo-reversed` stored before this change (no `issuedNo`) | Read | `issuedNo` null, every other member unchanged |
| IN-SCM20 | SI-1 `MA2600040`; standalone SC-1 `MA2600060`; SC-2 crediting SI-2 with `MA2600050` | A standalone credit memo with `MA2600040`; an invoice with `MA2600060`; an invoice with `MA2600050` | `sales.issued-no-duplicate` suggesting `sales.post-credit-memo` when SI-1 holds the number; no suggestion when SC-1 or SC-2 holds it |

**Approved tests changed by this section:** `StandaloneCreditMemoContractTests.SCM61_the_sales_tool_requires_the_customer_the_original_invoice_and_lines`
(the sales tool's properties gain `issuedNo`, IN-SCM18).

## 3. A party left out of an annex (#410)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN30 | November test data and F's November | Read KMD November (`PeriodAsync`) | INF-A has no row of F; `preview.warnings` = [`vat.annex-identifier-missing` (field `annexes`, rule `annex-identifier`, `annex` INF-A, `partyKind` customer, `partyId` F's id, `partyNumber` F's number, `amount` 7378.00, `threshold` 1000.00, `documents` "SI-7, SI-8", `confirmKey` `INF-A:p:customer:{F's id}`)], no `party` arg; `preview.warningParties` [{ the key, customer, F's id, "Foxtrot Net OÜ" }] (amended, command-warnings CW56); `errors` empty; `next` `file`; the file is present, box 1 includes F's 7378.00 |
| IN31 | IN30 | `vat.file-return` KMD November without `confirmedWarnings` (simulated and executed) | `vat.annex-identifier-unconfirmed` (field `confirmedWarnings`, rule `annex-identifier-confirmed`, `annex` INF-A, `partyKind` customer, `partyId` F's id, `partyNumber` F's number, `confirmKey` as IN30; suggesting `vat.file-return`); nothing written, the period stays open |
| IN32 | IN30 | `vat.file-return` with `confirmedWarnings` [the key] and `expectedHash` = the preview's hash | Commits: `vat.return-filed` with `confirmedWarnings` [the key], the preview's file (no row of F); the result's warnings hold IN30's warning |
| IN33 | F's November is 1 × 999.99 only | Read; file without confirmation | No warning; files |
| IN34 | P (natural person) with 1 × 4774.00 in November | Read; file without confirmation | No warning, no row of P; files |
| IN35 | F with `naturalPerson` false explicitly | Read | The same warning as IN30 |
| IN36 | F with registration number `1234567` (seven digits) | Read; file without confirmation; then confirming its key | The warning (pattern not matched) with `confirmKey` `INF-A:r:customer:00000000-0000-4000-8000-0000000c4001` (the `r:` form, F's id); refused as IN31; confirmed, it files and no key in the filed event contains `1234567` |
| IN37 | G (vendor, no numbers): purchase invoice GT-1 dated 10 Nov, 1 × 1500.00 to 4000 STANDARD | Read KMD November | `vat.annex-identifier-missing` for `annex` INF-B, `partyKind` vendor, `partyId` G's id, `partyNumber` G's number, `amount` 1500.00, `documents` our PI number, `confirmKey` `INF-B:p:vendor:{G's id}` |
| IN38 | IN30 and IN37 | File confirming only F's key | Refused with one `vat.annex-identifier-unconfirmed`, for G (INF-B); confirming both commits with `confirmedWarnings` [F's key, G's key] |
| IN39 | November test data (nothing missing) | File with `confirmedWarnings` [`INF-A:customer:00000000-0000-4000-8000-000000000000`] | Commits; `confirmedWarnings` null (an unneeded key is ignored and not recorded) |
| IN40 | Test definition TEST (`ignore`) with K9's X | Read TEST November; file without confirmation | No warning; files (K9 unchanged) |
| IN41 | KMD November filed confirming F (IN32); then SI-11 to F dated 29 Nov, 1 × 100.00, posted 10 Dec | `vat.amend-return` November without confirmation; then with F's key | Refused `vat.annex-identifier-unconfirmed` (suggesting `vat.amend-return`); then `vat.return-amended` with `confirmedWarnings` [F's key] and no INF-A change for F |
| IN42 | IN30; then F gets registration number 10000005 (`customer.update`), SI-7 and SI-8 are credited (SC-2, SC-3, dated 30 Nov) and posted again to F dated 30 Nov with `issuedNo` `MA2600040` and `MA2600041` | Read KMD November; file without confirmation | No warning (the old partner nets to 0.00); INF-A lists F under 10000005 with rows `MA2600040` 4774.00 and `MA2600041` 2604.00; files |
| IN43 | The pack | `KmdReturn.Definition` | INF-A and INF-B have `missingIdentifier` `confirm`; VD-BUYERS `ignore` |
| IN44 | C created with `naturalPerson` unset; P with true; a customer with false | Post an invoice to each | The snapshot's `naturalPerson` is null, true, false; the tax return line's party carries the same |
| IN45 | IN32 committed | Replay the log | Identical period state; the filed event's `confirmedWarnings` as filed |
| IN46 | F and F2 "Foxtrot Holding OÜ", both with registration number `1234567`; SI-7 to F (12 Nov) and SI-8 to F2 (19 Nov), 1 × 600.00 each | Read KMD November; file confirming F's party key; confirming `INF-A:r:customer:00000000-0000-4000-8000-0000000c4001` | One warning: `partyId` F2's id (the latest document's party), `amount` 1200.00, `documents` "SI-7, SI-8", `confirmKey` `INF-A:r:customer:00000000-0000-4000-8000-0000000c4001` (F's id is lower than F2's); F's party key does not confirm it; the registration key does, for both parties, and is recorded once |
| IN46a | F (`…c4001`) and F0 "Foxtrot Holding OÜ" (`…c4000`), both registered `1234567`, 1 × 600.00 each; F0's document first, and in a second run last | Read; file confirming F's `r:` key; then confirming F0's | One warning with `confirmKey` `INF-A:r:customer:00000000-0000-4000-8000-0000000c4000` (the lowest id) in both orders; F's `r:` key does not confirm it (as when F0 joins the group later: the key changes, confirm again); F0's does, recorded once |
| IN47 | F without numbers: SI-7 (12 Nov, 4774.00); then `customer.update` F registration `1234567`; SI-8 (19 Nov, 2604.00) | Read; file confirming only F's party key (twice); then confirming both keys with repeats | Two warnings in first-document order: `INF-A:p:customer:{F}` (4774.00, SI-7) and `INF-A:r:customer:{F}` (2604.00, SI-8); refused for the registration key only; then `confirmedWarnings` [`INF-A:p:customer:{F}`, `INF-A:r:customer:{F}`], each once |
| IN47a | F registered `1234567`: SI-7 (12 Nov, 1 × 1200.00); then `customer.update` F registration `C-1`; SI-8 (19 Nov, 1 × 1200.00) | Read; file without confirmation; file confirming `INF-A:r:customer:{F}` | Two warnings (1200.00, SI-7; 1200.00, SI-8), both with `confirmKey` `INF-A:r:customer:{F}`; without it refused with a single `vat.annex-identifier-unconfirmed` naming that key (one per unconfirmed key, decision 10); with it, commits and `confirmedWarnings` [`INF-A:r:customer:{F}`] once |

## 4. Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN60 | The distribution | Generate contracts | `sales.post-invoice` and `sales.post-credit-memo` have an optional `issuedNo` (string or null), labelled en *Issued no.* / et *Väljastatud nr*; `sales.invoice-posted` and `sales.credit-memo-posted` an optional nullable `issuedNo` |
| IN61 | Same | — | `vat.file-return` and `vat.amend-return` have an optional `confirmedWarnings` (array of strings, or null) labelled en/et; `vat.return-filed` and `vat.return-amended` an optional nullable `confirmedWarnings` |
| IN62 | Same | — | The records `sales-invoice` and `sales-credit-memo` list `issuedNo` (optional, en/et labels), the credit memo also `invoiceIssuedNo`; `sales.invoice-list` searches `number`, `customerName`, `issuedNo`; `sales.credit-memo-list` `number`, `invoiceNo`, `customerName`, `issuedNo` |
| IN63 | Same | — | The party snapshot of the four posted-document events has an optional `naturalPerson` (boolean or null) |
| IN64 | The error catalog | — | `sales.issued-no-duplicate`, `sales.issued-no-series-number`, `sales.issued-no-too-long`, `vat.annex-identifier-missing`, `vat.annex-identifier-unconfirmed` have en and et texts; the two `vat.*` and the duplicate have next steps; `amount` and `threshold` are typed `{…:amount}` |

## 5. The pages (web)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN50 | The invoice list with SI-1 `MA2600040`, SI-2 none | Open the list (en, et) | A column *Issued no.* / *Väljastatud nr* after *Number*; SI-1's cell `MA2600040`, SI-2's empty |
| IN51 | SI-1 `MA2600040`; SI-2 none | Open each record | *Issued no.* `MA2600040`; "—" |
| IN52 | IN30's detail | Open `/vat-returns/KMD/2026-11-01` | **Foxtrot Net OÜ** (from `warningParties`) and the warning's text (*A party ({F's number}) reaches the INF-A threshold with 7,378.00, but has no registration number the annex can list, so its documents SI-7, SI-8 are left out.*; amended, command-warnings CW58); a checkbox *File without these parties in the annex*, not ticked; *File return* disabled |
| IN53 | IN52 | Tick the checkbox; *File return*; *File* | `simulate` and `execute` of `vat.file-return` with `confirmedWarnings` [`INF-A:p:customer:…`] and the preview's hash |
| IN54 | IN52 in Estonian | Open | **Foxtrot Net OÜ** and *Osapool ({F's number}) ületab lisa INF-A piirmäära (7 378,00), …*; checkbox *Esita ilma nende osapoolteta lisas* |
| IN55 | VR10's detail (no such warning) | *File return* | No checkbox; the payload has no `confirmedWarnings` |
| IN56 | IN52, ticked; filing refused, the period read again with a different `confirmKey` (`INF-A:r:customer:00000000-0000-4000-8000-0000000c4001`) | — | The checkbox is unticked and *File return* disabled; ticked again, it confirms the new key only. With the same keys it may stay ticked (#409 review m1) |

## Invariants touched (property-tested)

- **Issued numbers are unique per company** (IN4–IN8, IN15): for random sequences of invoices and credit memos with
  issued numbers drawn from a small pool (case and spaces varied), credits, retries and simulations, no two documents
  that are not credited invoices share an issued number (trimmed, case-insensitive), every refusal is
  `sales.issued-no-duplicate` naming a document that has it, series numbers stay gapless, and replay rebuilds the same
  states; on PostgreSQL under concurrency (IN15). Standalone credit memos and their reversals take part (IN-SCM12,
  IN-SCM13): a standalone credit memo holds its issued number, reversed or not.
- **No business party is dropped silently** (IN30–IN38): for random parties (with and without a matching registration
  number, natural person or not) and random November sales and purchases, every partner whose net reaches the threshold
  is either listed in its annex or named by exactly one `vat.annex-identifier-missing` warning, unless it is a natural
  person; and filing commits exactly when every warning's key is confirmed.
- **Simulate equals commit** and **replay gives the same state** for the changed commands (IN9, IN16, IN45).

## New texts (en / et)

| Code / label | en | et |
| --- | --- | --- |
| `sales.issued-no-duplicate` | The issued number {issuedNo} is already used, by {no}. | Väljastatud number {issuedNo} on juba kasutusel, dokumendil {no}. |
| next step (invoice holder only) | If {no} is wrong, credit it first; otherwise this document is already entered. | Kui {no} on vale, tee sellele kõigepealt kreeditarve; muidu on see dokument juba sisestatud. |
| `sales.issued-no-series-number` | {issuedNo} is a number of the company's own series {series}, so it cannot be an issued number. | {issuedNo} on ettevõtte enda numbriseeria {series} number, seega ei saa see olla väljastatud number. |
| `sales.issued-no-too-long` | The issued number can be at most {max} characters long. | Väljastatud number võib olla kuni {max} märki pikk. |
| `vat.annex-identifier-missing` (amended by command-warnings) | A party[ ({partyNumber})] reaches the {annex} threshold with {amount:amount}, but has no registration number the annex can list, so its documents {documents} are left out. | Osapool[ ({partyNumber})] ületab lisa {annex} piirmäära ({amount:amount}), kuid tal pole registrikoodi, mida lisas näidata, seega jäävad tema dokumendid {documents} lisast välja. |
| next step | Add the party's registration number and correct its documents with a credit memo and a new invoice, or confirm that the annex leaves them out. | Lisa osapoole registrikood ja paranda tema dokumendid kreeditarve ja uue arvega või kinnita, et lisa jätab need välja. |
| `vat.annex-identifier-unconfirmed` (amended by command-warnings) | The return leaves a party[ ({partyNumber})] out of {annex}; confirm it or correct the party's documents first. | Deklaratsioon jätab osapoole[ ({partyNumber})] lisast {annex} välja; kinnita see või paranda enne osapoole dokumendid. |
| next step | Confirm the listed parties on the VAT return and file again. | Kinnita loetletud osapooled käibedeklaratsioonil ja esita uuesti. |
| checkbox | File without these parties in the annex | Esita ilma nende osapoolteta lisas |

## Not in this change

- E-invoices (#84) of documents issued elsewhere: they are never sent from New Day (IN26–IN28); payment matching by
  the issued number (a customer pays "MA2600040") comes later.
- Changing a posted document's issued number (posted documents are immutable; credit and post again).
- Purchases: the vendor's number already is the listed number (INF B, K7).
- Resolving a missing registration number from the party's current record when the annex is computed (open question
  2), and the INF A rule for buyers that are not VAT registered (open question 3).

## Open questions (decided 3 Dec 2026 by the orchestrator as proposed; logged on #194)

1. **Who counts as a natural person.** Chosen: only a party whose record says `naturalPerson` true (decision 7); a
   party with nothing set warns, also a consumer without numbers who bought for 1 000 € or more in a month, which the
   person confirms. Alternative: apply the personal-data derivation (no numbers means a natural person) — fewer
   confirmations, but it would have missed Foxtrot Net OÜ if it had no VAT number either.
2. **Fix by correction, not by lookup.** Chosen: the annex reads the party as posted (party-snapshot), so the fix is a
   credit memo and a new invoice (decision 11, IN42). Alternative: when a posted snapshot has no registration number,
   take the party record's current one at filing (a recorded read; changes the file without a new document).
3. **INF A partners — decided: follow the KMD INF rules as they are.** INF A lists every buyer with a registry code
   whose documents reach the threshold, VAT registered or not, as `Localization.EE` does today; this change does not
   touch it.
4. **A registration number that does not match** (e.g. a foreign one) also warns (IN36): it is left out just the same,
   and a typo in an Estonian code must not pass silently. A genuinely foreign party with domestic-rated sales over the
   threshold is confirmed.
5. **Series with an empty prefix**: every all-digit issued number is then a series number (decision 4). Alternative:
   compare with the numbers actually drawn only (but a later draw could then collide).
6. **Credited invoices free their issued number** (decision 3), as purchases P26. Alternative: unique for ever, and a
   correction posts the new invoice without an issued number (the customer then gets a new number).
7. **One namespace** for invoice and credit memo issued numbers (decision 3). Alternative: separate per document type.
8. **Confirmation by key, per filing** (decision 10): a key per partner keeps a newly dropped partner (whose omission
   does not change the file, so `expectedHash` cannot catch it) from slipping through an old confirmation.
9. **Approved tests changed by this spec**: list-usability LU1 (`ListUsabilityContractTests`: the two sales lists now
   search `issuedNo`), ui-polish U10 (`UiPolishSalesTests`: the credit memo list's columns), party-snapshot S21
   (`PartySnapshotContractTests`: the snapshot's optional `naturalPerson`), tax-returns K61 (`TaxReturnContractTests`:
   the MCP tools `vat_file_return` and `vat_amend_return` also have the optional `confirmedWarnings`, IN61), the web's
   real-contracts test of `sales.post-credit-memo` (`web/src/api/realContracts.test.ts`: its fields include the optional
   `issuedNo`, IN60), and two
   property tests whose random sales reach the INF threshold for a party without a matching registry code (e.g. X,
   C-4471901), so filing them is now refused until confirmed (IN31, IN36): the vat-returns-web invariant preview =
   simulate = commit (`VatReturnsPropertyTests`: it simulates and files confirming exactly the preview's `confirmKey`s
   and checks the filed event records them; its random filings confirm every party of the sequence, unneeded keys being
   ignored, IN39) and the vat-settlement invariants (`SettlementPropertyTests`: a filing or amendment confirms exactly
   the keys its simulation is refused for, the refusal naming nothing else, and the filed event records them). Each
   property's original claim is unchanged. They are edited with this spec and need Villem's label with it (orchestrator,
   3 Dec, logged on #194).
10. **A credit memo and its own invoice's issued number** (decided 3 Dec by the orchestrator, logged on #194): the
    invoice still holds its issued number when its credit memo posts, so a credit memo that gives the same issued number
    is refused `sales.issued-no-duplicate` naming that invoice. A credit memo has its own issued number or none.
11. **`vat.annex-identifier-missing` texts** stay without `{threshold}` (the arg is still there for agents and the web).
12. **Confirmation keys compare exactly** (ordinal, case-sensitive): `confirmedWarnings` must hold the preview's
    `confirmKey` as the server wrote it.
13. **`vat.annex-identifier-unconfirmed` next step**: en *Confirm the listed parties on the VAT return and file again.*,
    et *Kinnita loetletud osapooled käibedeklaratsioonil ja esita uuesti.*
14. **Review of #409 (orchestrator, 3 Dec, logged on #194)**: M1 documents issued elsewhere are not e-invoiced
    (IN26–IN28, `e-invoice.issued-elsewhere`); m2 the confirm key is the partner key (decision 9, IN46, IN47; the old
    form `{annex}:{party kind}:{party id}` no longer confirms); m3 open question 10 pinned (IN7a); m4 normalisation
    (decision 2, IN2a); m1 the web unticks the confirmation when the keys change (IN56). The `r:` key names the group's
    lowest partner id, never the registration number nor a hash of it (decision 9).
15. **Decided (orchestrator, 3 Dec, #419): yes, see `registration-normalisation.md`** (input normalised by the
    localization's rule, the annex groups by the compact form; IN46b is its RG20). The question as it was raised:
    **does the annex grouping normalise the registration number?** Today it does not: the customer master
    stores the code as entered (`" 1234567"`, `"1234 567"`), and a party whose snapshots carry `" 1234567"` and then
    `"1234567"` is two partners with two warnings and two keys. Proposed IN46b (test ready, not committed): F
    registered as `" 1234567"` (or `"1234 567"`), SI-7 (12 Nov, 4774.00), `customer.update` F to `1234567`, SI-8
    (19 Nov, 2604.00) gives one warning (7378.00, "SI-7, SI-8") with `confirmKey` `INF-A:r:customer:{F}`, filed
    and recorded once. Adopting it changes how the INF rows group as well (one row, not two), so it needs a decision on
    the normalisation (trim only, or also inner spaces) and on whether `customer.create`/`update` normalise instead.
