# Party annexes leave out credit memos marked as internal corrections (issue #435)

**Goal.** A company's November 2026 sales invoices, migrated from another accounting system, were posted without the
numbers the customers received.
As `issued-numbers-and-annex-warnings.md` decision 11 prescribes, each was credited in full (SC-n) and posted
again with its `issuedNo` (MA2600040 … MA2600048). The boxes of the November KMD are right, because each pair nets to
zero, but KMD INF A lists every internal pair next to the real invoice: SI-2 +3 000.00 and SC-1 −3 000.00, then
MA2600040 +3 000.00. The customer never received SI-2 or SC-1, so the tax authority's per-invoice matching against the
buyer's INF B finds rows nobody reported. Two Foxtrot Net OÜ pairs, posted before its registry code was set, also
raised the missing-identifier warning in the migrated data.

**Decision.** A person (or an agent for them) **marks** a credit memo of an invoice as an **internal correction**:
the company corrected its own entry, and neither document was issued to the party. A party annex that declares it
leaves out a marked pair that falls in one return period. Nothing is inferred: an invoice handed over as a downloaded
PDF leaves no signal in New Day, emails are not readable by a handler, and INF A is legally binding, so the person
asserts it, and New Day refuses the mark where its own records prove the document was issued (an issued number, an
e-invoice). Decided by the orchestrator after the spec review and approved by Villem ("Ok", 3 Dec 2026, logged on #194
and #435); it replaces the first draft's inference from the absence of sends. Option (b) of the issue (a command that
replaces a posted invoice's issued number and party) stays rejected: it would be a second way to change a posted
document.

**Status.** Draft by the test author, 3 Dec 2026, second round. Extends `slice-3/tax-returns.md` (annexes, late
documents), `slice-1.md` and `slice-2/purchases.md` (two annotation commands each, on credit memos),
`issued-numbers-and-annex-warnings.md` (decisions 9 and 11: the warning judges a party by its rows after the omission)
and `slice-3/e-invoicing.md` (a marked document is not sent). No approved scenario changes (three pinned command lists gain the new commands, open question 3): an unmarked pair is listed
exactly as today (K47's golden file, K53a and VR11 stay as they are).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
values or a typed error (`code`, field, rule). Amounts in EUR. Every command scenario is also simulated: the simulation
returns the same events and errors and writes nothing (design rule 3).

## Test data

- The givens of `slice-3/tax-returns.md` (Demo OÜ 12345678 with the Estonian pack; customers C "Acme OÜ" 10000001, D
  "Beta OÜ" 10000003; vendors V "Kontoritarbed OÜ" 10000002, E "Väike OÜ" 10000004; the November documents SI-1…SI-6,
  SC-1, PI-1…PI-5 where a scenario says "November test data"), customer **F** "Foxtrot Net OÜ" without numbers and
  customer **P** "Mari Maasikas", a natural person (`issued-numbers-and-annex-warnings.md`).
- **The November case** (a company without the November test data, numbers drawn in this order): **SI-1** to D dated
  2 Nov, 1 × 900.00 SERVICES (D stays below the INF threshold); **SI-2** to C dated 3 Nov, 1 × 3000.00 SERVICES, no
  issued number; **SC-1** credits SI-2, dated 30 Nov, no issued number; **SI-3** to C dated 3 Nov, 1 × 3000.00
  SERVICES, `issuedNo` **MA2600040** (the invoice the customer received); and **`sales.mark-internal-correction` SC-1**.
- **E-invoicing** where a scenario sends: the seller details of `slice-3/e-invoicing.md` (Demo OÜ, EE123456780, bank
  account LHV, Estonian document profile) and `e-invoice.set-up` with channel `ee-operator` and format `e-arve-1.2`
  (`Localization.EE`), `autoSend` as the scenario says.
- **PAIRS** (core scenarios, no localization): the test definition TEST whose annexes PAIRS-A (sales) and PAIRS-B
  (purchases) declare `internalPairs` **omit**; TEST itself lists. Comparing the two on the same books shows exactly
  what the rule leaves out.

## Decisions

1. **Marking is an annotation command, per module.** `sales.mark-internal-correction` /
   `sales.unmark-internal-correction` (`MarkSalesInternalCorrection`, `UnmarkSalesInternalCorrection`: `creditMemoNo`)
   and `purchase.mark-internal-correction` / `purchase.unmark-internal-correction` (`MarkPurchaseInternalCorrection`,
   `UnmarkPurchaseInternalCorrection`). Sales and purchasing had no annotation command; the names follow the modules'
   verb-object form. Both need a reason (`[RequiresReason]`, like the reversals): the mark changes what a legally
   binding annex declares, and the reason is the evidence. They post nothing (no entry, no number, no period check: an
   annotation is not a posting).
2. **The mark lives on the credit memo's stream**, as its own events `sales.internal-correction-marked` /
   `sales.internal-correction-unmarked` (and `purchase.…`): `creditMemoNo`, `invoiceNo`, `version` (1 for the first
   mark, then +1 per mark or unmark, like a versioned master-data record). The tax-returns module reads it from the
   stream it already reads for the credit memo's tax lines. Marking a marked credit memo, or unmarking an unmarked one,
   writes nothing (the same values again save nothing, as `e-invoice.set-up`). Simulate equals execute.
3. **What can be marked (sales).** Refused, nothing written:
   - no posted credit memo with that number: `credit-memo.not-found` (`creditMemoNo`);
   - a standalone credit memo (#405, `invoiceNo` null), partial or not:
     `credit-memo.internal-correction-standalone` (`creditMemoNo`, rule `internal-correction-of-invoice`, arg `no`).
     Only `sales.post-credit-memo` credits an invoice, always in full;
   - the credit memo or its invoice has an `issuedNo`: `credit-memo.internal-correction-issued-elsewhere`
     (`creditMemoNo`, rule `internal-correction-not-issued`, args `document` = our number of the first such document,
     invoice first, and its `issuedNo`);
   - the credit memo or its invoice was e-invoiced: an attempt sent (`e-invoice.sent`) or an attempt requested and not
     ended (no `e-invoice.sent`, no `e-invoice.send-failed`): `e-invoice.internal-correction-e-invoiced`
     (`creditMemoNo`, rule `internal-correction-not-e-invoiced`, arg `document`, invoice first). A validator of the
     e-invoicing module on `sales.mark-internal-correction` checks it, because that module owns the outbound streams
     and sales does not reference it; without the module nothing is e-invoiced. A failed attempt does not block.
   - **A pending automatic send does not block** (review M1, decided by the orchestrator, 3 Dec 2026): the marker
     `e-invoice.auto-send-requested` stays pending forever for a buyer who is not a receiver, a missing setup or a
     non-business refusal, and no person can clear it, so it would make a pair unmarkable. Safety stays with decision
     5: once marked, the worker's `e-invoice.send` is refused, and a send racing the mark conflicts on the streams.
   - **Email is not checked:** the person asserts that the party did not receive the documents (an email from New Day
     is recorded by the worker, outside the handler's reads; a downloaded PDF not at all).
4. **What can be marked (purchases).** Refused: `purchase-credit-memo.not-found`; a standalone purchase credit memo
   (`purchase-credit-memo.internal-correction-standalone`); a credit memo with the vendor's credit memo number
   (`purchase-credit-memo.internal-correction-vendor-credit-memo`, args `no`, `vendorCreditMemoNo`): the vendor issued a
   credit note, so the pair is real. Nothing is inferred from a missing vendor number: an unmarked pair is listed. The
   real case is the migration correction on the purchase side: a vendor invoice entered wrongly is credited and entered
   again under the same vendor number (P26), and INF B would list the number twice.
5. **A marked document is not e-invoiced.** `e-invoice.send` of the credit memo or the invoice of a marked pair is
   refused `e-invoice.internal-correction-marked` (`documentNo`, args `documentNo`, `creditMemoNo`, suggesting
   `sales.unmark-internal-correction`); once unmarked it is sent. So a marked pair stays never e-invoiced.
6. **The annex.** `TaxReturnAnnexDefinition.InternalPairs`: **`list`** (default) or **`omit`**; `Localization.EE`
   declares `omit` on **INF-A and INF-B**; VD's per-party annex and the core's TEST list; per-document annexes only;
   the core names no country. An annex with `omit` leaves out an invoice and a credit memo of its direction when **all**
   hold: the credit memo is marked (its latest mark event is `…-marked`); it is a credit memo of that invoice (in full);
   every tax line of both falls in the return's period. An invoice in October and its credit memo in November are both
   listed whatever the mark (October already listed the invoice). All rows of both documents (every rate) are taken out
   **before** the annex groups partners, applies the threshold and judges a missing identifier. A credit memo of an
   invoice negates it in the accounting currency at the invoice's rate (V4, P45), so the pair nets to zero per rate and
   the partner's threshold measure is unchanged.
7. **What does not change.** The boxes and their sources (SC-1 and SI-2 still explain box 1); the late documents; the
   file lists the remaining rows. The **missing-identifier warning** (#410) judges a partner by its documents after the
   omission: its `amount` and `documents` leave the pairs out; a partner whose only documents are omitted pairs gets no
   warning.
8. **Provenance (`TaxReturnAnnex.Omitted`).** An annex row has no explain today (box sources explain boxes), so the
   computed annex records what it left out: a list of `TaxReturnAnnexOmission` { `rule`, `documents`, `rows` }, generic
   for later rules. For this rule `rule` = `internal-correction` and `documents` = [the invoice, the credit memo].
   `rows` = the rows the two documents would have had, in the annex's row order, **when the annex lists their partner**
   after the omission; **null** when it does not (a natural person, a party without a matching registration number, a
   partner below the threshold): then only document references are kept, never a party's name or number (personal
   data). Ordered by the first document's row order (registration number, document date, number); `Omitted` is null
   when nothing is left out. Part of the preview and of the return stored in `vat.return-filed` / `vat.return-amended`,
   never of the file; the amendment difference compares rows only. Preview warnings are not used: they hold filing back
   or need attention, and an omitted pair needs neither.
9. **Marking after filing.** The four commands join the tax-returns late-posting contributor: when the pair falls in
   one period of a return that has an annex with `omit` and a counting filing, and at least one line of the pair is
   covered by that annex's rules (review m3; an exempt sale or a natural person's pair is not on INF-A), the command
   emits `vat.amendment-due`
   (that return, that period, the credit memo) and the credit memo becomes a late document of the period, so nothing
   goes stale silently. Marking or unmarking a pair that spans two periods raises nothing (it changes no annex). The
   amendment then removes or adds the rows (or is not needed when the partner is not listed).
10. **Reversals.** Only a standalone credit memo can be reversed, and it can never be marked, so a reversal never meets
    a marked pair: a standalone credit memo and its reversal stay listed exactly as today.
11. **The web** is unchanged in this change: the *Mark as internal correction* action on the credit memo's record, the
    mark on the record, and the omissions on the VAT period page are a follow-up.

## 1. Marking

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP7 | The November case without the mark | `sales.mark-internal-correction` SC-1 (simulated and executed); again; `sales.unmark-internal-correction` SC-1; again; mark again | `sales.internal-correction-marked` {SC-1, SI-2, version 1} in SC-1's stream, the simulation the same; nothing written the second time; `sales.internal-correction-unmarked` {SC-1, SI-2, version 2}; nothing; `sales.internal-correction-marked` version 3. No journal entry, no number drawn |
| AP8 | A marked pair (SI-1 credited by SC-1, section 3's givens), e-invoicing set up | `e-invoice.send` SI-1; SC-1; unmark; `e-invoice.send` SC-1 | Both refused `e-invoice.internal-correction-marked` (`documentNo`), nothing written; after unmarking, requested |
| AP9 | — | Mark SC-9 (no such credit memo) | `credit-memo.not-found` (`creditMemoNo`) |
| AP10 | SI-2 posted with `issuedNo` MA2600039, SC-1 credits it | Mark SC-1 (simulated and executed) | `credit-memo.internal-correction-issued-elsewhere` (`creditMemoNo`, rule `internal-correction-not-issued`, `document` SI-2, `issuedNo` MA2600039); nothing written; the pair stays listed |
| AP11 | SC-1 posted with `issuedNo` MA2600050 | Mark SC-1 | The same error with `document` SC-1, `issuedNo` MA2600050 |
| AP12 | E-invoicing with `autoSend` on when SI-2 posts (marked for automatic sending), off when SC-1 posts; the worker has not sent it | Mark SC-1; then the worker's `e-invoice.send` SI-2 (the automatic send) | The mark commits (a pending automatic send does not block) and the pair is omitted; the send is refused `e-invoice.internal-correction-marked` (`documentNo` SI-2, `creditMemoNo` SC-1), nothing written |
| AP13 | E-invoicing, `autoSend` off | `e-invoice.send` SC-1, mark; record the attempt failed, mark; unmark, send again, record it sent, mark | Refused (`document` SC-1: an attempt in progress blocks); commits (a failed attempt does not block); refused (an attempt sent blocks) |
| AP14 | SI-2's PDF rendered and sent by email from New Day (`email.requested`, `email.sent`) | Mark SC-1 | Commits (email is not checked, decision 3); the pair is omitted |
| AP15 | Documents module: `documents.document-issued` for both, both PDFs rendered, nothing sent, nothing marked | Read | The pair is listed (nothing is inferred) |
| AP16 | Instead of SC-1: a standalone credit memo to C naming SI-2, 1 × 1000.00; in a second run 1 × 3000.00 | Mark it | `credit-memo.internal-correction-standalone` (`creditMemoNo`, rule `internal-correction-of-invoice`) in both runs; listed |
| AP17 | A standalone credit memo SC-1 to C (`originalInvoiceNo` OLD-1, 1 × 1500.00) reversed in the same month | Read; mark SC-1 | Listed as today; the mark is refused as AP16 |
| AP18 | No credit memo | Read | Listed (nothing to leave out) |
| AP19 | The November case (marked) | `sales.unmark-internal-correction` SC-1; read | SI-2 and SC-1 listed again; `omitted` null |
| AP36 | E's PI-1 (E-501); PC-1 credits it without a vendor number | `purchase.mark-internal-correction` PC-1 (simulated and executed); unmark | `purchase.internal-correction-marked` {PC-1, PI-1, version 1}; `purchase.internal-correction-unmarked` version 2 |
| AP31 | PC-1 with vendor credit memo number KR-9 | Mark PC-1 | `purchase-credit-memo.internal-correction-vendor-credit-memo` (`creditMemoNo`, `no` PC-1, `vendorCreditMemoNo` KR-9); INF B lists PI-1, PC-1, PI-2 |
| AP32 | A standalone purchase credit memo KR-10 of E naming E-501 | Mark it; mark PC-9 | `purchase-credit-memo.internal-correction-standalone`; `purchase-credit-memo.not-found` |

## 2. The November case (KMD, Localization.EE)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP1 | The November case | Read KMD November; `vat.file-return` KMD November | INF-A has exactly one row: `documentNo` SI-3, `listedNo` MA2600040, 2026-11-03, C 10000001 "Acme OÜ", net 3000.00, total 3720.00, rate 24, base 3000.00, tax 720.00, no codes (D is below the threshold). `omitted` = [{`internal-correction`, [sales-invoice SI-2, sales-credit-memo SC-1], rows SI-2 +3000.00 / +720.00 and SC-1 −3000.00 / −720.00}]. Box 1 3900.00 with sources SC-1 −3000.00, SI-1 900.00, SI-2 3000.00, SI-3 3000.00; box 4 936.00. No warnings; filing commits without confirmations. Without the mark INF-A lists SI-2, MA2600040 and SC-1 and `omitted` is null (nothing is inferred) |
| AP2 | AP1 | The file | One `saleLine`, `invoiceNumber` MA2600040 |
| AP3 | The pack; the core | `KmdReturn.Definition`, `VdReturn.Definition`, TEST | INF-A and INF-B `omit`; VD-BUYERS and TEST's annexes `list` |
| AP4 | November test data (SC-1 credits SI-1 on 26 Nov, not marked); then SC-1 marked | File KMD November | Unmarked: K47's golden file byte for byte (with SC-1's negative row). Marked: `salesAnnex` is exactly the two `saleLine`s of SI-2 (24 % 1500.00 and 9 % 100.00, `invoiceSum` 1600.00, `comments` 03); `omitted` [SI-1, SC-1] with rows ±350.00; INF-B unchanged; boxes 1 3700.00, 2 100.00, 4 897.00, 5 609.60 as K46 |
| AP5 | AP1 | Simulate `vat.file-return`, then execute; replay | The same `vat.return-filed` (return with `omitted`, file, hash); the replayed period state is identical |
| AP6 | The November case, TEST | File TEST November | TEST-A lists SI-2, SI-3, SC-1, `omitted` null |

## 3. What is left out (core: PAIRS against TEST)

Unless a scenario says otherwise: C's SI-1 dated 3 Nov (1 × 3000.00 STANDARD), SI-2 dated 5 Nov (1 × 1500.00, so C
stays listed), SC-1 crediting SI-1 on 30 Nov, marked. "Omitted" means: every box and source equal; PAIRS' rows are
TEST's without SI-1's and SC-1's; `omitted` = [{`internal-correction`, [SI-1, SC-1], TEST's rows of SI-1 then SC-1}].
"Listed" means: PAIRS' rows equal TEST's and `omitted` is null.

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP28 | The givens | Read November | Omitted |
| AP21 | SI-1 dated 30 Nov, its credit memo dated 1 Dec, marked | Read November, December | Listed in both |
| AP23 | SI-1 with 1 × 3000.00 STANDARD and 1 × 400.00 REDUCED-9 (two rates, code M) | Read | Omitted: all four rows (24 % and 9 % of both documents, code M) |
| AP24 | USD 0.92 from 1 Nov, 0.95 from 20 Nov; SI-1 in USD (1 × 3000.00 USD, 3 Nov), SC-1 on 30 Nov | Read | Omitted; the omitted rows net to 0.00 in base, tax, net and total (±2760.00 EUR at the invoice's rate) |
| AP25 | SI-2 is 1 × 2500.00 (so C stays above the threshold with or without the pair); a standalone credit memo SC-1 to C naming SI-1 (1 × 1000.00, 20 Nov), then SC-2 credits SI-1 in full (30 Nov), SC-2 marked | Read | SI-1 and SC-2 omitted; SC-1 (standalone) listed |
| AP26 | P (natural person): SI-3 to P 1 × 3000.00 (3 Nov), SC-2 credits it (30 Nov), marked | Read | `omitted` adds [SI-3, SC-2] with `rows` null (P is not listed; no name or number kept); C's rows unchanged |
| AP27 | KMD October filed with C's SI-1 (1 × 3000.00, 15 Oct) and SI-2 (1 × 1500.00, 16 Oct); SC-1 credits SI-1 dated 28 Oct, posted 10 Nov; marked | `vat.amend-return` KMD October | The mark emits `vat.amendment-due` (KMD, October, SC-1); the amendment: box 1 −3000.00, INF-A row SI-1 removed, none added; `omitted` [SI-1, SC-1]. Without the mark the amendment adds SC-1's row −3000.00 instead |

## 4. Across periods and late postings (KMD)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP20 | SI-1 to C dated 28 Oct (3000.00); October filed; SC-1 credits it dated 3 Nov, marked; SI-2 to C dated 3 Nov `issuedNo` MA2600040 (3000.00); SI-3 to C dated 5 Nov (1500.00) | Read October and November | October lists SI-1; November lists SC-1, MA2600040, SI-3; `omitted` null in both; the mark raised no `vat.amendment-due` |
| AP22 | October filed with C's SI-1 (1000.00); SI-2 to C dated 27 Oct (400.00) and its credit memo dated 28 Oct, both posted 10 Nov; the credit memo marked | `vat.amend-return` October (simulated and executed) | `vat.amendment-not-needed` (SI-2, SC-1); no filing 2; the period stays filed |

## 5. Purchases: INF B (KMD)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP30 | E's E-501 dated 3 Nov, 1 × 1500.00 to 4000 (PI-1); PC-1 credits it dated 20 Nov without a vendor number, marked; E-501 entered again, to 4100 (PI-2) | Read; file | INF-B has one row: PI-2, E-501, 2026-11-03, E, total 1860.00, tax 360.00; `omitted` [PI-1, PC-1] with rows ±1860.00 / ±360.00; box 5 360.00; the file's `purchasesAnnex` lists E-501 once. Unmarked, INF-B lists PI-1, PC-1 and PI-2 |
| AP33 | E's PI-1 dated 28 Oct; PC-1 credits it dated 3 Nov, marked; E's PI-2 dated 5 Nov 1 × 3000.00 | Read November | INF-B lists PC-1 and PI-2; `omitted` null |
| AP34 | October filed (nil); E-495 dated 25 Oct posts on 10 Nov (reported 10 Nov, K27); PC-1 credits it 12 Nov, marked; E's PI-2 dated 15 Nov 1 × 1500.00 | Read November | The pair is omitted; INF-B lists PI-2 only |
| AP35 | November test data | File | INF-B rows A-1001, A-1002, `omitted` null |

## 6. A party is judged after the omission (#410)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP40 | November test data, F and F's November (SI-7 4774.00, SI-8 2604.00); F registered 10000005; SC-2 and SC-3 credit SI-7 and SI-8 (30 Nov), both marked; F's invoices posted again as MA2600046 and MA2600047 | Read; file without confirmation | No warning; INF-A lists F under 10000005 with MA2600046 and MA2600047 only; `omitted` [SI-7, SC-2] and [SI-8, SC-3] with `rows` null (their partner, F without a number, is not listed); filing commits with `confirmedWarnings` null. **Note:** the "no warning" part already holds on main for these givens (as IN42), while a real company's data warned; that data is being checked separately, and AP40 stays as the specification of the rule |
| AP41 | F without numbers: SI-9 (3 Nov, 1500.00) and F's November credited by SC-2 and SC-3, both marked | Read | One `vat.annex-identifier-missing` for F: `amount` 1500.00, `documents` "SI-9" |

## 7. Marking after filing (KMD)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP50 | The November case without the mark; KMD November filed (SI-2 and SC-1 listed) | Mark SC-1; read; `vat.amend-return`; unmark SC-1; `vat.amend-return` | The mark emits `vat.amendment-due` (KMD, November, sales-credit-memo SC-1) and SC-1 is a late document; the preview's difference has no box change and INF-A rows SI-2 and SC-1 removed, none added; the amendment files that (the file lists MA2600040 only). The unmark emits `vat.amendment-due` again; the second amendment adds both rows back |
| AP51 | KMD November filed with C's SI-1 (1 × 2000.00 EXEMPT, 3 Nov) credited by SC-1 (30 Nov), and P's SI-2 (1 × 3000.00, 3 Nov) credited by SC-2 (30 Nov); nothing marked | Mark SC-1; mark SC-2; unmark both | No `vat.amendment-due` (no line of either pair is covered by INF-A's rules); no late documents; the period stays filed and its preview has no difference |

## Invariants touched (property-tested)

- **Only marked internal pairs are left out, and they change nothing but the annex rows** (AP1–AP51): for random sales
  (C, D, F, P; one or two rates; EUR or USD; some with an issued number), credit memos of them (some with an issued
  number), standalone credit memos, purchases and their credit memos (some with the vendor's number), marks and
  unmarks, `autoSend` switched on and off (postings marked for automatic sending), and e-invoice sends with and
  without a recorded failure, over October–December, November's PAIRS return against TEST on the same books:
  - every box (amount and sources) is equal;
  - PAIRS' rows are TEST's rows minus exactly the rows of the marked, same-period pairs an oracle finds in the log;
  - `omitted` names exactly those pairs, with TEST's rows where TEST lists the partner and null where it does not;
  - the omitted rows sum to zero per party (base, tax, document net and total);
  - no omitted document has an issued number, an e-invoice sent or in progress, or a vendor credit memo number, and no
    standalone credit memo is ever marked;
  - replay gives the same returns, and simulate equals execute for every command;
  - omissions happen: a run that does not reach a marked same-period pair does not count, and at least a third of the
    runs do.

## Not in this change

- Option (b), a correction command that changes a posted document's issued number or party.
- The web (decision 11).
- Pairs on the per-party annex VD (they net to zero there).
- A PostgreSQL race of a mark against a filing: the mark writes the credit memo's stream, which the filing reads, as
  K30 does for postings.

## Open questions

1. **Email and hand delivery** (decided with Villem's approval): not checked; the person asserts it by marking, and
   the reason recorded with the mark is the evidence.
2. **A marked document is not sent** (decided by the test author, decision 5): otherwise a later send would make an
   omitted row wrong without any amendment. Alternative: unmark automatically on send.
3. **Approved tests:** no scenario changes. Three pinned command lists gain the four new commands (amended
   with this spec): `SalesLabelTests.Contracts` (`sales.mark-internal-correction`, `sales.unmark-internal-correction`),
   `PurchaseRegistrationTests` P51 (`purchase.mark-internal-correction`, `purchase.unmark-internal-correction`) and
   `ProvenanceContractTests.Marked` (PV40, PV41: all four, `[RequiresReason]`). The optional member `omitted` and the four
   commands change the generated contracts (`contracts/ui-metadata.json`), which the implementer regenerates.
