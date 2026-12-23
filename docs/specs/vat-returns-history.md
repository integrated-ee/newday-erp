# VAT returns before July 2025: KMD4, KMD5 and VD from January 2024 (issue #495)

**Goal.** A company with history before 1 July 2025 can file its Estonian VAT returns for those months. Today the EE
pack offers KMD and VD only from July 2025 (`KmdReturn.ValidFrom`, `VdReturn.ValidFrom`). An earlier period is refused
with `vat.period-before-definition`. The demo data generator's standard run starts on 1 Dec 2024
(`demo-data.md` §2.4) and files `KMD` and `VD` every month (§3.3, check V4). A company migrating 2024–2025 history
needs the same. Villem decided #495 comes before the demo generator's standard run (4 Dec 2026, issue comment).

**What changes.** The KMD form and its XML changed twice between January 2024 and July 2025. The core learns that one
return code can have several **definition versions**, each from its own first period. The EE pack adds the versions
**KMD4** (periods 01.2024–12.2024) and **KMD5** (01.2025–06.2025) next to today's KMD6, and moves VD's first period to
January 2024. The core stays country-neutral: it knows versions of a return, never which country has them.

**No existing company changes without opting in** (decisions 13–17). Villem tests on Windows with a migrated real
company. A company created before this change keeps July 2025 as the first period New Day files: it gets no new due
periods, close warnings or home VAT figure until a person sets an earlier first period with `vat.set-first-period`. A
company created after it, such as the demo's, starts at the earliest period offered.

**Status.** Draft by the spec author, 4 Dec 2026. Extends `slice-3/tax-returns.md` (definitions, K45–K56),
`vat-returns-web.md` (the period list, VD, VR15, VR20, VR26), `slice-4/period-close.md` (PC40–PC42) and
`slice-4/vat-settlement.md` (unchanged rules, new periods). The approved scenarios that change are listed in
section 8. This PR also amends the earlier prose that said otherwise: `vat-returns-web.md` *Model* (the listed periods,
VD's first period) and `slice-3/tax-returns.md` K50.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
values or a typed error (`code`, field, rule). Amounts in EUR. Every command scenario is also simulated: the simulation
returns the same events and errors and writes nothing (design rule 3). For `vat.file-return` the simulation is the
preview of the return and of the exact file.

## Sources

All read on 4 Dec 2026. The XSDs and PDFs are EMTA's own files, linked from EMTA's technical information page.

| # | Source | What it says here |
| --- | --- | --- |
| S1 | EMTA, *Technical information for e-services*: https://www.emta.ee/en/business-client/e-services-training-courses/how-use-e-services/technical-information-services | KMD XML schema, composition of data, classifiers and rules, each "from 1 January 2025" and "from 1 July 2025"; CSV examples `vatdeclaration_example5.csv` (from 1 Jan 2025) and `…example6.csv` (from 1 Jul 2025) |
| S2 | `vatdeclaration.xsd` from 1 Jul 2025: https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd | Element `version`: "from 01.2024 until 12.2024 KMD4, from 01.2025 until 06.2025 KMD5 and started from 07.2025 KMD6". `transactions24` is "line 1 … valid from 07.2025". `transactions22` is "line 1 of VAT return from 01.2024 until 06.2025, line 1² started from 07.2025". `transactions20` is "line 1¹ … from 01.2024". `transactions13` is "line 2² … from 01.2025". `transactions5` is line 2¹ from 08.2022 |
| S3 | `vatdeclaration.xsd` from 1 Jan 2025: https://ncfailid.emta.ee/s/5SGqmZJD3TbLgYB/download/vatdeclaration.xsd | The same schema without `transactions24`. Version KMD4 for 2024 and KMD5 from 2025. Otherwise identical to S2 apart from documentation: same element names, same order, same annexes |
| S4 | *Rules of the system for VAT returns (KMD)*, from 07.2025: https://ncfailid.emta.ee/s/aRrabiQRBASmB9d (and from 01.2025: https://ncfailid.emta.ee/s/9fx8WzLmifDHQnX) | XML_VERSION_24/25/26: the version must be KMD4 for 2024, KMD5 for 01–06.2025 and KMD6 from 07.2025. XML_TRANSACTIONS_24: no `transactions24` for 06.2025 or earlier. XML_TRANSACTIONS_13: no `transactions13` for 12.2024 or earlier. XML_TRANSACTIONS_22: no `transactions22` for 12.2023 or earlier. XML_VERSION_23: no `version` tag for 2023 or earlier. INFA5: a column-7 rate must be on the classifier, so no 13 % before 01.2025 and no 24 % before 07.2025. KMD2: a return of the previous calendar year can be corrected electronically until 20 July of the current year. KMD3: no electronic submission for a period more than three years back |
| S5 | *Classifiers*, from 07.2025: https://ncfailid.emta.ee/s/eF3t9a5bn8QD9Hz (from 01.2025: https://ncfailid.emta.ee/s/jpGpzjM5onNWijt) | TAX_RATE_SALES: `24` from 07.2025; `22` from 01.2024; `20`; `13` from 01.2025; `9`; `5` from 08.2022; `…erikord` variants. COMMENT_SALES `03` is the same code throughout; only its wording lists the rates of the time (2024: 22, 20, 9, 5; 01–06.2025: adds 13; from 07.2025: adds 24) |
| S6 | *Composition of data*, from 07.2025: https://ncfailid.emta.ee/s/5CEp7H97HYBQiKT (from 01.2025: https://ncfailid.emta.ee/s/oKisCTFZoNxm4kk) | The same field list as S2/S3. INF A column 9 "sum declared on lines 1, 1¹, 2, 2¹ or 2²" (2025-01), "1, 1¹, 1², 2, 2¹ or 2²" (2025-07) |
| S7 | KMD forms (English, information only) on *VAT return, forms VD and VDP*: https://emta.ee/en/business-client/taxes-and-payment/tax-returns-exchange-information/vat-return-forms-vd-and-vdp, namely `vorm_kmd_2024_eng.pdf` (01.01.2024–31.12.2024): https://emta.ee/sites/default/files/documents/2023-12/vorm_kmd_2024_eng.pdf, `vorm_kmd_2025_eng.pdf` (01.01.2025–30.06.2025): https://emta.ee/sites/default/files/documents/2025-02/vorm_kmd_2025_eng.pdf, `vorm_kmd_2025_07_eng.pdf` (from 01.07.2025): https://emta.ee/sites/default/files/documents/2025-07/vorm_kmd_2025_07_eng.pdf | 2024: rows 1 (22 %), 1¹ (20 %), 2 (9 %), 2¹ (5 %), 3 … 13; line 4 = 22 % × 1 + 20 % × 1¹ + 9 % × 2 + 5 % × 2¹. 2025-01: adds row 2² (13 %) and 13 % × 2² in line 4. 2025-07: row 1 becomes 24 %, new row 1² (22 %), line 4 = 24 % × 1 + 20 % × 1¹ + 22 % × 1² + 9 % × 2 + 5 % × 2¹ + 13 % × 2². Line 1² "indicates changes to the taxable value due to credit invoices … which concern transactions with the 22 % rate". Every other row is the same in all three |
| S8 | Same page, form VD "valid from 01.02.2021 onwards"; guide `vorm_vd_juhend_eng_2020.pdf`: https://emta.ee/sites/default/files/documents/2021-08/vorm_vd_juhend_eng_2020.pdf | VD did not change in 2024 or 2025: the same form and columns (goods, triangular, services per buyer VAT number), monthly, by the 20th, credit memos in their own period |
| S9 | EMTA, standard rate: https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibemaksumaarad-ja-maksuvaba-kaive/uldine-kaibemaksumaar | "Alates 01.07.2025 on Eestis käibemaksu standardmäär 24%" (22 % until then) |
| S10 | EMTA, 13 % rate: https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibemaksumaarad-ja-maksuvaba-kaive/kaibemaksumaaraga-13-maksustatav-kaive | Accommodation 13 % from 1 Jan 2025 instead of 9 % (cash-accounting transition to 31 Dec 2026) |
| S11 | EMTA, 9 % rate: https://www.emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibemaksumaarad-ja-maksuvaba-kaive/kaibemaksumaaraga-9-maksustatav-kaive | Press publications 5 % from 1 Aug 2022 to 31 Dec 2024, 9 % again from 1 Jan 2025 |
| S12 | Riigi Teataja, the Minister of Finance's regulation establishing forms KMD (annex 1) and KMD INF (annex 2) under KMS §27(1): https://www.riigiteataja.ee/akt/112112024005 | Its redaction in force from 1 Jan 2025 applies to taxation periods from 1 Jan 2025. The page needs JavaScript and could not be read in full here, so S7 (EMTA's published forms per period) is the source for the rows |

**What changed at 1 Jul 2025.** The KMD XML structure stays the same (S2 vs S3): the element names are per rate, so
`transactions22` is the 22 % amount in every version. Three things change:

1. **The version tag:** KMD5 becomes KMD6.
2. **The rows:** row 1 moves from 22 % to 24 %, and 22 % moves to the new row 1².
3. **The INF A rate classifier** gains `24`.

INF A and INF B keep their columns, threshold and codes. Only the wording of code 03 lists the new rate (S5).

**Reduced rates.** Accommodation went from 9 % to 13 % on 1 Jan 2025 (S10). That is why KMD5 has row 2². Press
publications went from 5 % back to 9 % on the same day (S11). Row 2¹ (5 %) stays on the form for transitional supplies
and credit notes. The 9 % rate itself did not change.

**VD** did not change (S8).

## Test data

- **Demo OÜ** (reg. no 12345678, EUR, country EE) with the Estonian pack as shipped (version 16) and the modules of
  `slice-3/tax-returns.md`, **created after this change**: its `company.create` recorded KMD and VD from 2024-01-01
  (decision 14). Fiscal years 2023 (VH50 only), 2024, 2025 and 2026 exist, and every accounting period is open unless
  a scenario closes it.
- **Old OÜ** (reg. no 12345679, EUR, country EE, same pack and modules), **created before this change**: its event log
  has no `vat.first-period-set` (the test builds it by appending the events a pre-change `company.create` committed). The pack's categories carry their dated rates (`EstonianSetup`, already shipped):
  - STANDARD: 22 % from 1 Jan 2024, 24 % from 1 Jul 2025.
  - ACCOMMODATION: 9 %, then 13 % from 1 Jan 2025.
  - PRESS: 5 %, then 9 % from 1 Jan 2025.
  - REDUCED-9: 9 %.
  - EU-SERVICES, RC-PURCHASE: as in slice-3.
- **Customers:** C "Acme OÜ" (10000001, domestic), D "Beta OÜ" (10000003, domestic), N "Nordic Design AB"
  (SE556677889901, eu).
- **Vendors:** V "Kontoritarbed OÜ" (10000002, domestic), W "Cloudware Ltd" (IE6388047V, eu).
- **December 2024** (KMD4):

| Doc | Given | Tax lines (tax date) |
| --- | --- | --- |
| SI-121 | C, dated and posted 10 Dec 2024: 1 × 1200.00 SERVICES (STANDARD) | 22 % 1200.00 / 264.00 |
| SI-122 | C, dated and posted 11 Dec 2024: 1 × 100.00 naming ACCOMMODATION | 9 % 100.00 / 9.00 |
| SI-123 | C, dated and posted 12 Dec 2024: 1 × 100.00 naming PRESS | 5 % 100.00 / 5.00 |

- **June 2025** (KMD5):

| Doc | Given | Tax lines (tax date) |
| --- | --- | --- |
| SI-61 | C, dated and posted 10 Jun 2025: 2 × 1000.00 SERVICES | 22 % 2000.00 / 440.00 |
| SI-62 | C, dated and posted 12 Jun 2025: 1 × 300.00 naming ACCOMMODATION; 1 × 200.00 SERVICES | 13 % 300.00 / 39.00; 22 % 200.00 / 44.00 |
| SI-63 | D, dated and posted 20 Jun 2025: 1 × 500.00 naming PRESS | 9 % 500.00 / 45.00 |
| SI-64 | N, dated and posted 18 Jun 2025: 1 × 800.00 SERVICES naming EU-SERVICES | EU-SERVICES 800.00 |
| PI-61 | V A-2001 dated 5 Jun 2025, posted 6 Jun: 1 × 1500.00 to 4000 STANDARD | 22 % 1500.00 / 330.00; total 1830.00 |
| PI-62 | W IE-90 dated 9 Jun 2025, posted 10 Jun: 1 × 400.00 to 4100 naming RC-PURCHASE | RC 22 % 400.00 / self-assessed 88.00 |

- **July 2025** (KMD6), after KMD June is filed on 15 Jul 2025:

| Doc | Given | Tax lines (tax date) |
| --- | --- | --- |
| SI-71 | C, dated and posted 3 Jul 2025: 1 × 2000.00 SERVICES | 24 % 2000.00 / 480.00 |
| SC-71 | Credit memo of SI-62 in full, dated and posted 8 Jul 2025 (reverses SI-62's lines) | 13 % −300.00 / −39.00; 22 % −200.00 / −44.00 |
| PI-71 | V A-2101 dated and posted 4 Jul 2025: 1 × 500.00 to 4000 STANDARD | 24 % 500.00 / 120.00; total 620.00 |
| PI-63 | V A-2002 dated 27 Jun 2025, posted 16 Jul 2025: 1 × 1000.00 to 4000 STANDARD | 22 % 1000.00 / 220.00: rate 22 of the tax point 27 Jun, **tax date 16 Jul 2025** (June filed, July open: the late rule reports it on its posting date, K27); total 1220.00 |

- **Core test definition `TESTV`** (core tests only, in the test module next to `TEST`). It is monthly and has two
  versions:
  - **v1** from 2026-01-01, format `testv-1`: box `S` (sales base, normal, rate 24) and box `X` (formula S × 0.24).
  - **v2** from 2026-07-01, format `testv-2`: box `S` (rate 25), box `S0` (rate 24) and box `X` (S × 0.25 + S0 × 0.24).
  - Both are due 1 month after the period, on day 20; nil returns are required.
  - The test channel `fake` also carries `testv-1` and `testv-2` (besides the formats it carries today). The test
    channel `fake2` carries only `testv-2`.
  - The test module answers `TaxReturnSlots.LegacyFirstPeriod` for TESTV with 2026-07-01 (decision 14), and a test
    company created after this change has TESTV recorded from 2026-01-01.

## Decisions

1. **One return code, several definition versions (core).** The definitions slot (`tax-returns.definitions`) may
   offer more than one `TaxReturnDefinition` with the same `Code`. These are the **versions** of that return.
   - A version applies from its `ValidFrom` up to the day before the next version's `ValidFrom`.
   - The return's **first period** is the earliest `ValidFrom`.
   - For a period, the core uses the version with the greatest `ValidFrom` on or before the period's start. If two
     versions have the same `ValidFrom`, the one later in the slot's order wins.
   - A walk over periods (the list, the close warnings, the home figure) starts at the return's first period and steps
     by the `PeriodMonths` of the version of the period it is on. *(Changed by errata #908 and #991 below: one function
     gives the periods, and an old length goes on until a period of the new one can start.)*
   - These two rules are the run-time answer even for a set that fails the conformance check (decision 3), for example
     a partner plugin's: the core never throws on a malformed set, it resolves it deterministically.
   - The `TaxReturnDefinition` record gains no field. The first-period setting (decision 13) is the only new contract.

   *Reason:* the tax authority changes forms over time, in every country. A definition is data valid from a date,
   like the master data and settings that keep a version history (design rule 4). Today the core takes the first
   definition with the code (`TaxReturnHandlers.ResolveDefinition`). That cannot express "KMD5 until June, KMD6 from
   July" without a second code, and a second code would split one return's periods, filings, settlement and due list.

   *Alternative rejected:* a single KMD definition from 2024 with all rate boxes, and a format that switches the
   version tag by period. It would file the right XML, because the elements are per rate. But it would show the 22 %
   amount of June 2025 as row 1², a row the June form does not have, and rows 1 (24 %) and 2² (13 %) on a 2024 return.
   A person filing by hand copies rows into e-MTA (the demo files `manual`, `demo-data.md` decision 6), so the rows on
   screen must be the form's rows.
2. **Everything that walks the definitions walks returns, then periods, and takes each period's version.** This covers:
   - filing and amending (the resolution);
   - the preview read (`PeriodAsync`: layout, labels, format, channels);
   - the period list (`PeriodsAsync`, one row per return and period, labelled by that period's version);
   - the home figure (`PeriodToFileAsync`);
   - the close warnings (PC40–PC42, once per return and period);
   - the amendment-due contributors (posting, internal-correction marks: whether a line is selected is asked of the
     version of the line's period);
   - `Declares` for returns without nil filings.

   `vat.return-unknown` lists each code once. `vat.period-before-definition` names the first period ("The KMD return
   applies to periods from 2024-01-01."), with field `periodStart` and rule `period-in-definition` as today. A
   period's filings, settlement and late documents are keyed by code and period start (`TaxReturnStreams.Period`), so
   none of them changes.

   *Reason:* a version is a property of a period, not a second return. Counting it twice would list duplicates and
   warn twice on close.
3. **The versions of one code must agree, checked by a conformance test, not at run time.** The versions of a code
   must have:
   - the same `PeriodMonths`;
   - distinct `ValidFrom`, each the first day of a period of that length.

   A public, pure helper, `TaxReturnVersions.Problems(definitions)`, returns the problems found (code and text). A
   core test runs it over every shipped country's slot answer, and each localization's tests run it too. Labels,
   boxes, annexes, format, `Due` and `NilReturnRequired` may differ by version. Each period uses its own version's.

   *Reason:* a malformed pack is a programming error, found in CI. A handler that threw on it would break every
   command of the company. Decision 1 says how the core resolves such a set anyway.

   A pack may add a version only where it changes no period a company could already file: **a new version may only
   start at or after the first period that could not be filed before.** Adding history before the return's first
   period (this change) or a version from a period that has not begun when the pack ships is allowed. A version that
   would re-define an already fileable period is not. Review checks this; it cannot be tested mechanically.
4. **The channel must carry the format of the period's version.** `emta` carries `kmd4`, `kmd5`, `kmd6` and `vd-xml`.
   `manual` carries anything, as today.
5. **KMD versions in the EE pack.** Each follows its period's official form (S7):

   | Version | `ValidFrom` | Format | Rows (box codes) | Box 4 |
   | --- | --- | --- | --- | --- |
   | KMD4 | 2024-01-01 | `kmd4` | 26: 1 (22 %), 1¹ (20 %), 2 (9 %), 2¹ (5 %), 3, 3.1, 3.1.1, 3.2, 3.2.1, 4, 4¹, 5, 5.1–5.4, 6, 6.1, 7, 7.1, 8, 9, 10, 11, 12, 13 | 1 × 0.22 + 1¹ × 0.20 + 2 × 0.09 + 2¹ × 0.05 |
   | KMD5 | 2025-01-01 | `kmd5` | 27: as KMD4 plus 2² (13 %) after 2¹ | KMD4's + 2² × 0.13 |
   | KMD6 | 2025-07-01 | `kmd6` | 28, unchanged (1 is 24 %, 1² is 22 %) | unchanged |

   - The rate rows have KMD6's rules (`AtRate`: normal sales and reverse-charged purchases at that rate) with the
     version's rate.
   - Every other box has KMD6's rule and labels.
   - The annexes INF-A and INF-B are KMD6's: threshold 1000.00, pattern, code 03, identifier confirmation, internal
     pairs.
   - Labels follow the form, for example box 1 of KMD4/KMD5 is "Supplies and transactions taxable at 22%" / "22%
     määraga maksustatavad toimingud ja tehingud".
   - All three share KMD6's settlement setup and reconciliation (boxes 4, 5, 12, 13 mean the same in all three).

   *Reason:* a box code is the form's row number, so the person types box 1 into row 1 of the form they see in e-MTA.
6. **One writer, three versions.** The XML writer is the same for KMD4, KMD5 and KMD6. Only these differ:
   - the `version` text (`KMD4`, `KMD5`, `KMD6`);
   - the box → element map. For KMD4/KMD5: 1 → `transactions22`, 1¹ → `transactions20`, 2 → `transactions9`,
     2¹ → `transactions5`, 2² → `transactions13` (KMD5 only). Every other box maps as in KMD6.

   Element order is the XSD's (S2), so `transactions22` comes before `transactions20`. Everything else is shared with
   KMD6: root, header, flags, annexes, number format, encoding, line ends and file name. Public types are
   `Kmd4Format` (`kmd4`) and `Kmd5Format` (`kmd5`) next to `Kmd6Format` (`kmd6`, unchanged), each with `Version` and
   `BodyElements`. `KmdReturn.Definition` stays KMD6. New: `KmdReturn.Kmd4Definition`, `KmdReturn.Kmd5Definition`,
   `KmdReturn.Definitions` (the three, oldest first), `KmdReturn.Kmd5From` (2025-01-01) and `KmdReturn.Kmd6From`
   (2025-07-01). `KmdReturn.ValidFrom` becomes **2024-01-01**, the first KMD period. The late
   purchase invoice rule no longer uses this constant: a period before the company's effective first period of KMD
   counts as filed (decision 16).

   *Reason:* S2 and S3 are one schema. Only the tag and the row numbering differ.
7. **The writer refuses an INF A rate its version does not know.** The rates are:
   - KMD4: 22, 20, 9, 5;
   - KMD5: 22, 20, 13, 9, 5;
   - KMD6: 24, 22, 20, 13, 9, 5.

   These are the TAX_RATE_SALES codes valid in the version's periods (S5), without the `erikord` codes, which New Day
   does not write. A row with another rate refuses the file with `localization.ee.kmd-rate-not-in-version` (field
   `annexes`, rule `inf-tax-rate`, args `rate`, `documentNo`, `version`). No file is written, as with
   `kmd-registration-code-required`.

   *Reason:* EMTA refuses such a file (INFA5). The rate comes from the category's dated rows, so only a wrongly dated
   rate row can cause it, and the person should fix the row rather than file. Such a line is in no rate box either, so
   the preview also shows `vat.reconciliation-box-differs` on output VAT (VR35); nothing new is needed for the boxes.
8. **The local fake checks what EMTA checks for the version.** As today, it rejects:
   - `version`: the tag does not match the period (KMD4 for 2024, KMD5 for 01–06.2025, KMD6 from 07.2025;
     XML_VERSION_24/25/26), or the period is before 2024, where EMTA wants no version tag at all (XML_VERSION_23) and
     New Day writes none;
   - `tax-payer-code`, `period`, `not-a-declaration`.

   New:
   - `element`: the body has an element that is not valid for the period, namely `transactions24` before 07.2025 or
     `transactions13` before 01.2025 (XML_TRANSACTIONS_24, XML_TRANSACTIONS_13);
   - `tax-rate`: a `saleLine/taxRate` that is not on the period's classifier (INFA5, decision 7's lists).

   The fake still never uses the network or a clock. It does not apply KMD2/KMD3 (correction and submission deadlines,
   open question 2).
9. **VD has one definition, from 2024-01-01.** The form has not changed since 01.02.2021 (S8), so `VdReturn.ValidFrom`
   moves to 2024-01-01 with no second version. Its format `vd-xml` stays provisional (vat-returns-web open question 1).

   *Reason:* VD's first period follows KMD's (vat-returns-web *Model*: "the first period New Day files KMD for").
10. **The earliest period is January 2024.**
    - KMD4 is the first version of the schema in force. For 2023 and earlier the file must have **no** `version` tag
      (XML_VERSION_23) and no `transactions22`, and row 1 is 20 % (S2 `transactions20`). That would be a fourth layout
      for periods hardly anyone files now.
    - It is the start of the 22 % rate, the rate the issue asks for.
    - The demo standard run starts on 1 Dec 2024 (a KMD4 month), so KMD4 is needed anyway. One version covers all of
      2024 at no extra cost.
    - EMTA takes no electronic submission for a period more than three years back (KMD3). On 4 Dec 2026 only
      December 2023 would still be in reach.
    - 24 months back from any day from 1 Jan 2026 on starts in 2024 or later.
11. **No EE pack version bump.** Return definitions are offered per country through the slot, not written into a
    company by the pack. The categories already carry the dated rates. So pack version 16 stays as shipped and the
    manufacturing spec's v17 (M1) and v18 (M2) plan is untouched (`manufacturing.md` decisions 32, 81).
12. **Rates follow the tax point (a credit memo's, its invoice's); rows follow the period.** A line keeps the rate of
    its tax point and is reported in the version of the period of its tax date. This is existing behaviour
    (`TaxEngine`: "the rate stays the tax point's", K32), made visible by the rate change:
    - a credit memo dated in July 2025 of a June 22 % invoice reverses the invoice's 22 % lines and is in KMD6 row 1²
      (negative), as S7 says for row 1²;
    - a June 22 % purchase invoice posted in July after June was filed keeps rate 22, gets the posting date as its tax
      date (KMS §31(9), K27, `EstonianVatReturn.LatePurchaseInvoices`) and adds to July's box 5 and INF B, which have
      no rate.
13. **A per-company first period for each return (core).** New stream `tax-return-start/{company}:{returnCode}`,
    command `vat.set-first-period` (`returnCode`, `firstPeriod`), event `vat.first-period-set` (`returnCode`,
    `firstPeriod`, `previous`: the effective first period before, `source`: `person` or `company-created`).
    - **Effective first period** of a return for a company: the last `vat.first-period-set`; with none, the
      `TaxReturnSlots.LegacyFirstPeriod` answer (decision 14); with none, the return's first period. Never earlier than
      the return's first period. One public, pure core helper computes it:
      `TaxReturnStarts.Effective(IReadContext reads, CompanyId company, string returnCode)` → `DateOnly`. Every core
      place of decision 2 and the EE late purchase rule (decision 16) call it; nothing else recomputes it.
    - **A period before it without a counting filing of its own is treated as filed elsewhere:** not listed, never
      overdue, no `vat.period-not-filed` or `vat.amendment-pending` on close, not in the home figure, and **filed** for
      the late purchase rule (decision 16). A person can still file and amend it through `vat.file-return` and
      `vat.amend-return`. **A period with its own counting filing in New Day behaves as normal:** listed, its late
      documents raise `vat.amendment-due`, and it gets close warnings like any period.
    - **Guards:** `vat.return-unknown` (`returnCode`), `vat.period-start-invalid` (`firstPeriod`),
      `vat.period-before-definition` (`firstPeriod`), and person-only (decision 17). Setting the effective value again
      emits nothing (idempotent). Scope `vat.file`, the scope that files the returns the setting makes due.
    - **Moving it later hides periods; the decision says which.** When the new first period is later than the effective
      one, the command still commits, with the warning `vat.first-period-hides-periods` (field `firstPeriod`, args
      `returnCode`, `periods`, oldest first). **Hidden periods** are the periods from the old first period up to the new
      one, without a counting filing of their own, that would **stop being due or stop being warned on close**. A nil
      period with no tax lines counts for a return with nil returns: it is warned on close today even though the list
      does not show it (so VH76's setup lists 2024-01 … 2024-11 for KMD). For a return without nil returns (VD) a month
      with nothing to report was never due nor warned, so it is not hidden (review ruling): VH76's VD setting hides
      nothing and has no warning. The simulation (the preview) shows the same warning.
    - **History and compensation.** The stream's events are the version history. The record read `tax-return-start`
      (id the return code) shows the effective value, where it comes from (`recorded`, `legacy`, `definition`) and
      every change with its previous value. A change is undone by setting the previous value again; nothing is ever
      deleted.
    - Simulate works like every command: the simulation of `vat.set-first-period` returns the event and writes
      nothing, and the period list read after a simulated set is not available (reads see committed state only).

    *Reason:* the core had no migration cutoff (no "first period filed in New Day" in tax-returns, finance or the
    ledger; the opening balances are journals with no tax lines). Without one, decision 1 would give Old OÜ 18 new
    overdue KMD periods (Jan 2024 – Jun 2025) and close warnings the day this ships. A setting that a person changes by
    command keeps "no rows outside commands" and has a history like other settings (design rule 4).
14. **How the default is recorded.** Two parts, neither writes outside a command:
    - **New companies record it in their own creation.** A tax-returns contributor on `company.create` adds one
      `vat.first-period-set` (`source` `company-created`, `previous` null) per return offered to the command's
      `Country`. It writes to `tax-return-start/{CreateCompany.CompanyId}:{code}`, keyed on **the command's
      `CompanyId`, never `reads.Context.Company`**: `company.create` is tenant-wide, and its context may name another
      company or none. The value is the later of the return's first period and the start of the company's first fiscal
      year (`CreateCompany.FiscalYearStart`). For an EE company with fiscal year from 1 Jan 2024 or earlier that is
      2024-01-01, for KMD and VD. A migration that imports documents dated before that start runs
      `vat.set-first-period` first (a person, decision 17), so the imported months are not due by accident.
    - **Older companies have no record, and the localization states its own history.** New slot
      `TaxReturnSlots.LegacyFirstPeriod` (request: company, country, return code; answer: a date or null). The EE pack
      answers 2025-07-01 (`KmdReturn.Kmd6From`) for KMD and VD: the first period it offered before #495. The core
      names no date.

    *Alternatives rejected:*
    - "absence means the earliest counting filing, else the first offered period": a migrated company that has not
      filed in New Day yet would get 18 overdue months;
    - "absence means the first period of the latest version": a future KMD7 would hide the periods of a company that
      never recorded anything;
    - a start-up job that writes the setting for every existing company: it would be a system command nobody asked for,
      on every tenant, and the legacy answer already gives the same result without writing anything;
    - an EE pack version bump that gates the periods: it collides with the manufacturing spec's v17/v18 plan and ties a
      core behaviour to one pack's numbering.
15. **The demo generator.** Checked against `demo-data.md` §2.4: setup creates the company with the fiscal year that
    *contains* Start, starting 1 January, so the fiscal year starts 1 Jan 2024, not on Start. Decision 14 therefore
    gives 2024-01-01. The list and the home figure start at the first month with a tax line (December 2024), so they
    are right. But setup closes January–November 2024 (`period.close`), and each close would warn
    `vat.period-not-filed` for a nil KMD. So the demo's setup runs, as the Owner (a person), `vat.set-first-period` KMD
    and VD at Start's month (2024-12-01) right after `company.create`. That is a change to `demo-data.md` §3.1 for #406
    (open question 3). A run with `--months` reaching before January 2024 sets the first period to 2024-01-01 at the
    earliest and files nothing for earlier months.
16. **Late documents dated before the first period (orchestrator, re-review MA).**
    - **Purchases.** For the late purchase rule (KMS §31(9), K27), a period before the company's effective first
      period counts as **filed**. The rule itself does this, by calling `TaxReturnStarts.Effective`: it is the only
      consumer, and changing the `PeriodStatus` answer would also change what the period page shows. A line dated in
      such a period:
      - moves to the posting month when the posting month is open;
      - keeps its tax point, and raises nothing, when the posting month is also filed or also before the first
        period. There is no New Day filing to amend.

      A reverse-charge line never moves (K27a); it falls under the sales rule below.
    - **Sales, and lines that keep a tax point before the first period.** These are reported in no New Day return. The
      return of the posting month (the period that contains the document's posting date) shows the preview warning
      `vat.before-first-period` (field `lines`, args `returnCode`, `documentNo`, `taxDate`, `firstPeriod`, and `reverses` for a reversal, decision 19), once per
      document. `period.close` of the accounting period that contains the posting date has the same code as a close
      warning (never a blocker), so the person can file the correction elsewhere or move the first period.
      **No warning for a migrated history (review ruling):** when the posting month's period is itself before the
      effective first period and has no counting filing of its own, neither the preview nor the close warns (e.g. Old
      OÜ, first period 2025-07: a purchase dated 2024-03-28 and posted 2024-04-03 gives no warning in KMD 2024-04 or on
      closing April 2024). Nothing is filed for that month in New Day, so there is nothing for the warning to protect.
      **The simulation is the preview (review ruling):** simulating `vat.file-return` or `vat.amend-return` for month
      M carries the same `vat.before-first-period` warnings as M's preview.
    - **Where the warning's data comes from: an index by posting month (orchestrator, final check).** The tax-line rows
      are keyed by tax-date month (`TaxReturnStreams.MonthKey`) and a line has no posting date, so neither can answer
      "which documents posted in month M are dated earlier". So:
      - `TaxReturnLine` gains `PostingDate` (the document's posting date; for a credit memo or a reversal, its own).
        It is **nullable**: a line row folded before this change has none, and a row without it is treated as not late.
      - A new stream category `tax-returns.late-lines`, one stream per company and **posting month**
        (`{company}:{yyyy-MM}`), holds every tax line whose tax-date month is earlier than its posting month: document
        kind and number, party, tax date, category, treatment, base, VAT and the kind (`sale`, `reverse-charge`,
        `purchase`). It is built by the same synchronous projection as the line rows, from the posted events (and
        their reversals), so it is replayable and nothing writes to tables. A purchase line the late rule moved has
        its posting date as tax date, so it is not in the index.
      - The index holds facts only. Whether a row is before the first period is decided **at read time** with
        `TaxReturnStarts.Effective`, so a later `vat.set-first-period` changes the warning without rewriting anything.
      - The month-M return's preview and the close of the accounting period that contains M read **only** month M's
        index stream; that one stream joins their read set, never the other months'. The preview's hash is the file's
        content, which the index does not change: the warning is advisory, so the index's version is not a hash
        input (review ruling).
    - This changes one behaviour for existing companies, by decision: a forgotten purchase invoice dated before
      July 2025 and posted now is deducted in the posting month, as the law says. Today it is lost from every return.
      It creates no new due period.
17. **`vat.set-first-period` is person-only (orchestrator, re-review MB).** An actor that is not a person (an agent, a
    plugin, the system) is refused with `vat.person-required` (rule `file-by-person`), the same guard as
    `vat.file-return`. The one exception is the `company.create` contributor, which emits the event itself and never
    runs the command. **An agent's simulation is refused the same way**, as for `vat.file-return` (VR57): the guard
    runs in simulate and execute alike (design rule 3), so nothing differs between them. Agents (and people) see what
    a change would do through the read `TaxReturnReader.FirstPeriodChangeAsync(returnCode, firstPeriod)` (route
    `GET /tax-returns/{returnCode}/first-period-change?firstPeriod=yyyy-MM-dd`, the tax-returns read scope). It returns
    `TaxFirstPeriodChange`: the effective first period and its source, the proposed one, `hidden` (the hidden periods of
    decision 13: without a counting filing, would stop being due or warned on close; oldest first; for a return without
    nil returns, such as VD, a month with nothing to report was never due nor warned, so it is not listed (review
    ruling)) and `due` (the
    periods that would become due, by the period list's rules). It writes nothing, and its errors are the command's
    guards except the person check.

    *Reason:* the setting decides which periods are due, a compliance decision like filing.
18. **Existing data: the index is built automatically; the line rows are not rebuilt (orchestrator, final check).**
    Villem tests from main on real data, so no manual deployment step may be needed.
    - **What the kernel has.** I checked the Kernel and Host. There is no version for a synchronous projection's fold.
      A changed fold is rebuilt only by `PostgresKernel.RebuildProjectionsAsync`, a manual step. List indexes have a
      definition version (ADR 0015). But **a new synchronous projection category is folded automatically**: on first
      use after start, `BuildOnFirstUseAsync` (ADR 0015 item 4) folds, from the event log, every category the database
      has not recorded in `sync_projection`, and only those. Then the commits keep it current.
    - **So:**
      - `tax-returns.late-lines` is a **new category** and is built by that existing mechanism, from the whole event
        log, the first time the host uses the kernel after deployment. No manual step, nothing country-specific, and
        only that category is folded. The fold takes the lock the mechanism already takes while it folds (exclusive on
        the projection table, at first use before requests are served). H1 adds no new mechanism and no new lock.
      - The existing line categories are **not** rebuilt, so their fold version does not change. The index reads the
        posted events, not the line rows. `TaxReturnLine.PostingDate` is nullable and null means not late, so old rows
        stay valid. A later full `RebuildProjectionsAsync` fills it in.
    - **Test (H1, the K10 pattern, PostgreSQL):** write a history with the catalog without `late-lines`. It has sales
      and purchases posted late, standalone credit memos and their reversals in the same and in later months, over
      2025–2026. Start a kernel with the new catalog and use it once. The `late-lines` rows equal those of a fresh
      kernel that committed the same events with the new catalog. The line rows are untouched (byte-equal), and
      `sync_projection` records `tax-returns.late-lines`.
19. **Reversals in the index (orchestrator, final check).** A reversal (`sales.credit-memo-reversed`,
    `purchase.credit-memo-reversed`) has its own posting date as tax date, so the general rule (tax-date month earlier
    than posting month) never puts it in the index.
    - **The rule.** A reversal of a document whose tax date is earlier than the reversal's posting month adds an
      opposite-sign row to the index. The row names the reversal and the original document, carries the original's
      tax date and kind, and is keyed by **the reversal's own posting month**.
    - **Why not the original's posting month.** That would be the orchestrator's first wording. A projection's key
      function sees only the event, and the reversal event does not carry the original's posting date. Adding it
      would change three event contracts, and old reversal events would still lack it. The observable behaviour the
      scenarios ask for is the same either way:
      - **Same month:** the original's row and the reversal's row are in one stream, and they net to zero.
      - **Later month:** the original's month keeps its row, so its warning stays. That return was filed without the
        original, which is still true. The reversal's month has the reversal's row, so it warns, naming the reversal.
      The original's tax date comes from the stream state before the event (`SyncFoldInput.Before`, the posted credit
      memo).
    - **Reading.** At read time the rows of month M's stream are **netted per original document**. A document whose
      rows net to zero gives no `vat.before-first-period`. A reversal row that nets against nothing in M warns with
      args naming the reversal (`documentNo` the reversal's number, plus `reverses` the original's number and `taxDate`
      the original's tax date).
    - **How the reversal counts.** It counts in its own period's boxes, as reversals do today: rate of the original,
      tax date = its posting date. The original, dated before the first period, is in no New Day return. So the person
      corrects the earlier period elsewhere, and the warning's next step says so.

## 1. Definition versions (core, `TESTV`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH1 | `TESTV` v1 and v2 offered (v2 first in the slot's order, v1 second) | Resolve via `PeriodAsync("TESTV", …)` for 2025-12-01, 2026-01-01, 2026-06-01, 2026-07-01, 2026-11-01 | 2025-12-01: `vat.period-before-definition` (`periodStart`), message "The TESTV return applies to periods from 2026-01-01."; 2026-01 and 2026-06: layout of v1 (boxes `S`, `X`; X's formula S × 0.24), format `testv-1`; 2026-07 and 2026-11: v2 (boxes `S`, `S0`, `X`), format `testv-2`. The slot's order does not matter |
| VH2 | A sale of 100.00 at 24 % dated 10 Jun 2026; one of 100.00 at 25 % and one of 50.00 at 24 % dated 10 Jul 2026 | `vat.file-return` TESTV June, then July, channel `manual` | June (v1): S 100.00, X 24.00. July (v2): S 100.00, S0 50.00, X 37.00. Each `vat.return-filed` in its own period stream; the filed file is written by the version's format |
| VH3 | VH2 before filing; a 25 % line dated in June (a wrongly dated rate) | Read TESTV June | No v1 box selects it: S 100.00, X 24.00 (the line is in no box); filing June is not refused by the core |
| VH4 | VH2 with June and July filed | A sale at 24 % of 200.00 dated 28 Jun 2026, posted 3 Aug 2026 | One `vat.amendment-due` (TESTV, 2026-06-01, the invoice), none for July. `vat.amend-return` TESTV June: difference S 100.00 → 300.00, X 24.00 → 72.00 (v1's formula), nothing else |
| VH5 | TESTV offered; tax lines in May, June and July 2026 and in December 2025; today 4 Aug 2026 | `PeriodsAsync` | One row per period: TESTV 2026-08 (current), 07, 06, 05, 04, 03, 02, 01. Never 2025-12, never two rows for one period. Each row has its version's labels. With `TEST` (single version) also offered, both returns are listed per period, ordered by code |
| VH6 | TESTV offered; nothing filed; lines in June and July 2026 | `period.close` July 2026; then June | One `vat.period-not-filed` TESTV:2026-07-01 (with `TEST`'s warning as in PC40), never two for TESTV; June likewise |
| VH7 | TESTV June | `vat.file-return` TESTV June, channel `fake2`; July with `fake2`; read June | June: `vat.channel-unknown` (`channel`): `fake2` does not carry `testv-1`. July files. June's preview lists channels `manual`, `fake`; July's lists `manual`, `fake`, `fake2` |
| VH8 | — | `TaxReturnVersions.Problems` over: TESTV as given; TESTV with v2 quarterly; TESTV with v2 from 2026-07-15; TESTV with two versions from 2026-01-01; the definitions every shipped country offers (EE, LV, …) | None; one problem (TESTV, period length); one (TESTV, not a period start); one (TESTV, same first period); none |
| VH9 | Any sequence of postings, filings and amendments of TESTV across January–December 2026 | Replay; simulate each filing | Identical state of every stream; every simulation returns the same events as its commit and writes nothing (K60) |

## 2. The Estonian definitions (Localization.EE)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH10 | The pack | Definitions slot for a company in EE; in LV | EE: `KMD` 2024-01-01 `kmd4`, `KMD` 2025-01-01 `kmd5`, `KMD` 2025-07-01 `kmd6`, `VD` 2024-01-01 `vd-xml` (in that order); LV: none. `TaxReturnVersions.Problems` over EE's answer: none |
| VH11 | `KmdReturn.Kmd4Definition` | Its boxes | The 26 codes of decision 5 in form order with en/et labels. Box 1 selects normal sales and reverse-charged purchases at 22, 1¹ at 20, 2 at 9, 2¹ at 5. Box 4's formula 1 × 0.22, 1¹ × 0.20, 2 × 0.09, 2¹ × 0.05. 12 and 13 as KMD6. Monthly, due 1 month / day 20, nil returns required. Annexes INF-A, INF-B equal to KMD6's |
| VH12 | `KmdReturn.Kmd5Definition` | Its boxes | KMD4's plus 2² (13 %) after 2¹, 27 codes; box 4 adds 2² × 0.13 |
| VH13 | `KmdReturn.Definition` | — | KMD6 exactly as today (K45, VR10's layout): 28 boxes, `kmd6`, from 2025-07-01 |
| VH14 | `Kmd4Format.BodyElements`, `Kmd5Format.BodyElements` | — | KMD4: (1 `transactions22`), (1^1 `transactions20`), (2 `transactions9`), (2^1 `transactions5`), then KMD6's from (3 `transactionsZeroVat`) to (11 `adjustmentsMinus`). KMD5: the same with (2^2 `transactions13`) after (2^1 `transactions5`). `Version` `KMD4` / `KMD5` |

## 3. Filing across the rate change (June 2025 at 22 %, July 2025 at 24 %)

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH20 | June 2025 test data | Read KMD 2025-06-01 | Layout KMD5 (27 boxes, no 1²). Boxes 1 2600.00 (SI-61 2000.00, SI-62 200.00, PI-62 400.00), 2 500.00 (SI-63), 2² 300.00 (SI-62), 3 800.00, 3.1 800.00, 3.1.1 0.00, 4 656.00 (572.00 + 45.00 + 39.00), 5 418.00 (PI-61 330.00, PI-62 88.00), 6 400.00 (PI-62, eu party), 6.1 0.00, 7 0.00, 12 238.00, 13 0.00, every other 0.00. Reconciliation: output VAT box 4 656.00 = booked 2410 568.00 + 2411 88.00; input VAT box 5 418.00 = 1310 418.00; no warnings. Channels `manual`, `emta` |
| VH21 | VH20 | `vat.file-return` KMD June 2025 `manual` on 15 Jul 2025 | `vat.return-filed` filing 1 with the file `KMD-12345678-2025-06.xml` equal byte for byte to the golden file `Golden/kmd/kmd-2025-06.xml`. Annex rows are in the writer's order (party registration number, document date, document number, rate descending; `TaxReturnModel`): header `taxPayerRegCode` 12345678, `year` 2025, `month` 6, `declarationType` 1, **`version` KMD5**; flags `noSales` false, `noPurchases` false, `sumPerPartnerSales` false, `sumPerPartnerPurchases` false; body in this order `transactions22` 2600.00, `transactions9` 500.00, `transactions13` 300.00, `transactionsZeroVat` 800.00, `euSupplyInclGoodsAndServicesZeroVat` 800.00, `inputVatTotal` 418.00, `euAcquisitionsGoodsAndServicesTotal` 400.00 and no other box element (no `transactions24`); `salesAnnex` with C's rows SI-61 (`invoiceSum` 2000.00, `taxRate` 22, `sumForRateInPeriod` 2000.00), SI-62 at 22 (`invoiceSum` 500.00, 200.00, `comments` 03), then SI-62 at 13 (`invoiceSum` 500.00, 300.00, `comments` 03), no row of D (500.00 < 1000.00) or N (not normal treatment); `purchasesAnnex` with V's row A-2001, `invoiceDate` 2025-06-05, `invoiceSumVat` 1830.00, `vatInPeriod` 330.00. Then `vat.return-settled` `KMD-2025-06-1`, posting date 30 Jun 2025, payable 238.00: 2410 568.00, 2411 88.00, 1310 −418.00, 1350 −238.00 |
| VH22 | VH21; June's VD | Read and file VD 2025-06-01 `manual` | Boxes GOODS 0.00, TRIANGULAR 0.00, SERVICES 800.00; one buyer row SE556677889901 SERVICES 800.00 (SI-64). File `VD-12345678-2025-06.xml` equal to golden `Golden/vd/vd-2025-06.xml` (`year` 2025, `month` 6, one `salesLine` with `servicesSum` 800.00). No settlement |
| VH23 | VH21; July 2025 test data posted (PI-63 on 16 Jul, after June was filed) | Posting PI-63 | No `vat.amendment-due` for KMD June: PI-63's lines are reported in July (June filed, July open; K27). PI-63's tax line: rate 22 (tax point 27 Jun 2025), tax date 16 Jul 2025 |
| VH24 | VH23 | Read KMD 2025-07-01 | Layout KMD6 (28 boxes). Boxes 1 2000.00 (SI-71), 1² −200.00 (SC-71), 2² −300.00 (SC-71), 4 397.00 (480.00 − 44.00 − 39.00), 5 340.00 (PI-71 120.00, PI-63 220.00), 12 57.00, 13 0.00, every other 0.00. Reconciliation: box 4 397.00 = 2410 397.00 for July |
| VH25 | VH24 | `vat.file-return` KMD July 2025 `manual` | File `KMD-12345678-2025-07.xml` equal to golden `Golden/kmd/kmd-2025-07.xml`: **`version` KMD6**, `month` 7; body `transactions24` 2000.00, `transactions22` −200.00, `transactions13` −300.00, `inputVatTotal` 340.00 and nothing else; `salesAnnex` with C's rows, in the writer's order: SI-71 (24, `invoiceSum` 2000.00, 2000.00), SC-71 at 22 (`invoiceSum` −500.00, −200.00, `comments` 03), then SC-71 at 13 (`invoiceSum` −500.00, −300.00, `comments` 03) (C's net 1500.00 ≥ 1000.00); `purchasesAnnex` with V's rows A-2002 (`invoiceDate` 2025-06-27, 1220.00, 220.00), then A-2101 (2025-07-04, 620.00, 120.00). Settled `KMD-2025-07-1`, posting date 31 Jul 2025, payable 57.00: 2410 397.00, 1310 −340.00, 1350 −57.00 |
| VH26 | VH21 and VH25 via channel `emta` instead of `manual` | The filing worker with the local fake | Both accepted with `LOCAL-` + 12 hex digits of each file's hash |
| VH27 | Random documents dated across 1 May – 31 Aug 2025 (STANDARD, ACCOMMODATION, PRESS, REDUCED-9, credit memos of earlier months, late purchase invoices) | Read KMD May–August | Property, for each month: box 4 equals the output VAT booked for the month on 2410 + 2411 within the reconciliation allowance, and the preview has no `vat.reconciliation-box-differs`; no 24 % amount in May or June; a 22 % amount in July or August comes only from credit memos of invoices whose tax point is before 1 Jul 2025 |

## 4. KMD4: December 2024, and the reduced rates of 2024

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH30 | December 2024 test data | Read KMD 2024-12-01 | Layout KMD4 (26 boxes, no 1², no 2²). Boxes 1 1200.00, 2 100.00 (SI-122, accommodation at 9 % in 2024), 2¹ 100.00 (SI-123), 4 278.00 (264.00 + 9.00 + 5.00), 12 278.00, every other 0.00 |
| VH31 | VH30 | `vat.file-return` KMD December 2024 `manual` | File `KMD-12345678-2024-12.xml` equal to golden `Golden/kmd/kmd-2024-12.xml`: `version` **KMD4**, `year` 2024, `month` 12; `noPurchases` true; body `transactions22` 1200.00, `transactions9` 100.00, `transactions5` 100.00 and nothing else; `salesAnnex` with C's rows SI-121 (22, 1200.00), SI-122 (9, 100.00), SI-123 (5, 100.00) (by document date), none with `comments` (one rate each). Settled `KMD-2024-12-1`, 31 Dec 2024, payable 278.00 |
| VH32 | January 2025: SI to C dated 15 Jan 2025, 1 × 100.00 naming ACCOMMODATION and 1 × 100.00 naming PRESS, plus 1 × 1000.00 SERVICES | File KMD January 2025 | KMD5: boxes 1 1000.00, 2 100.00 (press at 9 %), 2² 100.00 (accommodation at 13 %), 4 242.00 (220.00 + 9.00 + 13.00); file `version` KMD5 with `transactions22`, `transactions9`, `transactions13`; INF A rows of the one document in the writer's order 22, 13, 9, each with `comments` 03 (three rates) |

## 5. Amending a period before July 2025

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH40 | VH21 (KMD June 2025 filed and settled) | SI-65 to C dated 30 Jun 2025, posted 16 Jul 2025, 1 × 500.00 SERVICES | SI-65's tax line: rate 22 (STANDARD on 30 Jun 2025), 500.00 / 110.00, tax date 30 Jun 2025; `vat.amendment-due` (KMD, 2025-06-01, SI-65); June lists late documents [SI-65], `next` `amend` |
| VH41 | VH40 | Read KMD June; then `vat.amend-return` KMD June 2025 with the preview's hash | Layout still KMD5. Difference: box 1 2600.00 → 3100.00 (+500.00), 4 656.00 → 766.00 (+110.00), 12 238.00 → 348.00 (+110.00), nothing else; INF A row SI-65 22 % 500.00 added. `vat.return-amended` filing 2 with the whole June declaration equal to golden `Golden/kmd/kmd-2025-06-amended.xml` (`version` **KMD5**, `month` 6, `transactions22` 3100.00, the other elements as VH21, SI-65's `saleLine` added). Settled `KMD-2025-06-2`, posting date 30 Jun 2025, payable 110.00: 2410 110.00, 1350 −110.00 |
| VH42 | VH41 via `emta` | Worker with the local fake | Accepted (KMD5 for a June 2025 period) |
| VH43 | VH21 and VH25 (June and July filed) | W IE-95 dated 25 Jun 2025, posted 20 Jul 2025, 1 × 100.00 to 4100 naming RC-PURCHASE | Reverse charge keeps its tax point (K27a): rate 22, tax date 25 Jun; `vat.amendment-due` for KMD June, none for July. Amending June: box 1 2600.00 → 2700.00, 4 656.00 → 678.00, 5 418.00 → 440.00, 6 400.00 → 500.00, 12 unchanged (238.00); the amendment's settlement posts the difference per account (vat-settlement): 2411 22.00, 1310 −22.00, payable 0.00, nothing on 1350 |
| VH44 | KMD June 2025 filed; accounting period June 2025 closed | Amend June after a late SI as VH40 | Posting date of the settlement: the first open date (V13) |

## 6. The first period, the refusals and the lists

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH50 | Fiscal year 2023 open; a sale dated 15 Dec 2023 posted then (STANDARD 20 %) | `vat.file-return` KMD 2023-12-01; VD 2023-12-01; `PeriodAsync("KMD", 2023-12-01)` | `vat.period-before-definition` (`periodStart`, rule `period-in-definition`), message "The KMD return applies to periods from 2024-01-01."; for VD the same with "VD … 2024-01-01"; the read throws `TaxReturnReadException` with that code |
| VH51 | VH50, plus tax lines in every month from January 2024 to November 2026; today 4 Dec 2026 | `PeriodsAsync` | KMD rows from 2026-12 back to 2024-01, one per month, none for 2023-12; each row labelled by its version (all three KMD labels are "VAT return (KMD) with annex INF"); VD rows only for months with EU sales |
| VH52 | Lines from 1 Dec 2024 (the demo's Start month), nothing filed, today 4 Dec 2026 | `PeriodToFileAsync(today)` | KMD 2024-12-01, overdue (due 2025-01-20) |
| VH53 | December 2024 with lines, KMD December not filed | `period.close` December 2024 | `vat.period-not-filed` KMD:2024-12-01 once (and VD only if December has EU sales, VR29a) |
| VH54 | A June 2025 purchase invoice dated 15 Jun posted 3 Jul 2025, KMD June **not** filed; and an invoice dated 20 Dec 2023 posted 10 Jan 2024 (STANDARD, KMD January 2024 open) | Posting | The first stays in June (the late rule moves a line only when its tax point's period counts as filed). The second: December 2023 is before Demo OÜ's effective first period (2024-01-01), so it counts as filed and the line moves to January 2024 (rate 20 of its tax point, tax date 10 Jan 2024), in January's box 5 and INF B (decision 16) |

## 7. The rate check and the local fake

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH60 | STANDARD given a wrongly dated rate row 24 % from 1 Jun 2025; SI to C dated 10 Jun 2025, 1 × 1000.00 SERVICES | Read KMD June 2025; file it | Box 1 0.00 (no KMD5 box takes 24 %); preview warning `vat.reconciliation-box-differs` (output VAT, declared 0.00, booked 240.00); no file and error `localization.ee.kmd-rate-not-in-version` (field `annexes`, rule `inf-tax-rate`, args `rate` 24, `documentNo` the invoice, `version` KMD5); `vat.file-return` refused with it, nothing written |
| VH61 | ACCOMMODATION given a wrong 13 % row from 1 Dec 2024; SI to C dated 10 Dec 2024, 1 × 1000.00 | File KMD December 2024 | `localization.ee.kmd-rate-not-in-version` (`rate` 13, `version` KMD4) |
| VH62 | The local fake | Submissions (period: file): (a) 2024-12: VH31's file; (b) 2025-06: VH21's; (c) 2025-07: VH25's; (d) 2025-06: VH21's with `version` KMD6; (e) 2024-12: VH31's with KMD5; (f) 2025-07: VH25's with KMD5; (g) 2025-06: VH21's with a `transactions24` element added; (h) 2024-12: VH31's with `transactions13` added; (i) 2025-06: VH21's with one `saleLine` `taxRate` 24; (j) 2023-11: VH31's file with `year` 2023 and `month` 11 | (a)–(c) accepted; the problems of (d), (e), (f) and (j) contain `version`; of (g) and (h) contain `element`; of (i) contain `tax-rate`. Never any network |
| VH63 | The pack | `emta` channel info for EE | Electronic, formats `kmd4`, `kmd5`, `kmd6`, `vd-xml` |

## 8. Approved scenarios that change

These tests are updated by the test author, never by the implementer:

| Scenario | Today | After |
| --- | --- | --- |
| K45 (`slice-3/tax-returns.md`) | The slot offers `KMD` with 28 boxes | Offers the three KMD versions and VD (VH10); `KmdReturn.Definition` is still KMD6 (VH13) |
| K49 (1), K50 | 2025-06-01 refused: only KMD6 periods | 2025-06-01 files KMD5 (VH21); the refusal moves to 2023-12-01 (VH50); "version KMD6 for every period from 07.2025" stays |
| K54, VR26 | `emta` carries `kmd6`, `vd-xml` | Carries `kmd4`, `kmd5`, `kmd6`, `vd-xml` (VH63); K54's "KMD5 for November" stays rejected `version` (November 2026 needs KMD6), as DF27's |
| VR15 (`vat-returns-web.md`) | `PeriodAsync` KMD 2025-06-01 → `vat.period-before-definition` | KMD 2023-12-01 → the same error (VH50) |
| VR20 | VD from 2025-07-01; EE slot `[KMD, VD]` | VD from 2024-01-01; EE slot as VH10 |

Pinned today (in `tests/NewDay.Modules.TaxReturns.Tests/`):

- `Estonia/KmdReturnTests.cs:76` (`KmdReturn.Definition`'s fields stay as they are: KMD6 from 2025-07-01);
- `Estonia/KmdReturnTests.cs:97` (the EE slot's codes `[KMD, VD]` become `[KMD, KMD, KMD, VD]`, VH10);
- `Estonia/KmdReturnTests.cs:225-234` (K49/K50: June 2025 now files KMD5; the refusal moves to 2023-12);
- `VatReturnsWeb/TaxPeriodPreviewTests.cs:177` (`KMD`, `2025-06-01` becomes `2023-12-01`);
- `VatReturnsWeb/VdReturnTests.cs:38` (VD `ValidFrom` 2024-01-01) and `:72` (EE codes as VH10).

- `Settlement/CoreSettlementTests.cs:100-102` (the `vat.*` commands gain `vat.set-first-period`);
- `TaxReturnSurfaceTests.cs:72` (scope `vat.file` covers `vat.amend-return`, `vat.file-return`, `vat.set-first-period`);
- `src/NewDay.Host/Identity/ScopeCatalog.cs:266`: the `vat.file` scope entry gains `vat.set-first-period` (product
  code, changed in H1).

VH63 is a new assertion of the `emta` channel's formats; no test pins them today.

## 9. Existing companies and the first period (decisions 13–17)

Old OÜ has documents every month from January 2024 (migrated history) and has filed KMD and VD in New Day for
July 2025 – October 2026. Today is 4 Dec 2026. The TESTV versions of VH1–VH9 repeat VH70–VH72 in the core tests,
with the test module's legacy answer.

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH70 | Old OÜ | `PeriodsAsync`; `PeriodToFileAsync(today)`; `period.close` December 2024; read record `tax-return-start` `KMD` | The list has KMD rows from 2026-12 back to 2025-07 only, exactly as before this change; the home figure is KMD 2026-11-01 (not overdue until 20 Dec), as before; December 2024 closes with no `vat.period-not-filed`; the record: effective 2025-07-01, source `legacy`, no changes |
| VH71 | VH70 | `vat.file-return` KMD 2024-12-01 `manual` (a person chooses to) | Files KMD4 as VH31 would (version KMD4); afterwards the list also has the row 2024-12 (filed), and nothing else changes |
| VH72 | VH70 | `vat.set-first-period` KMD 2024-01-01 | `vat.first-period-set` (KMD, 2024-01-01, `previous` 2025-07-01, `source` `person`) in `tax-return-start/{Old OÜ}:KMD`. Then: the list has KMD rows from 2024-01 to 2026-12; 2024-01 … 2025-06 are open and overdue; the home figure is KMD 2024-01-01, overdue; `period.close` December 2024 warns `vat.period-not-filed` KMD:2024-12-01. The record lists the change. VD is unchanged (its own setting) |
| VH73 | VH72 | `vat.set-first-period` KMD 2025-07-01 (the compensating change); then the same again | First: `vat.first-period-set` (KMD, 2025-07-01, `previous` 2024-01-01); the list, home figure and close warnings are VH70's again; the record shows both changes. Second: nothing emitted |
| VH74 | Old OÜ | `vat.set-first-period` `NOPE` 2024-01-01; KMD 2024-01-15; KMD 2023-12-01 | `vat.return-unknown` (`returnCode`); `vat.period-start-invalid` (`firstPeriod`); `vat.period-before-definition` (`firstPeriod`). Nothing written |
| VH75 | — | `company.create` Demo OÜ (country EE, fiscal year start 2023-01-01); one with fiscal year start 2025-03-01; a company in LV | Demo OÜ's commit has `company.created` and two `vat.first-period-set` (KMD 2024-01-01 and VD 2024-01-01, `previous` null, `source` `company-created`); the second company: KMD and VD 2025-03-01 (the later of 2024-01-01 and its fiscal year start); LV: no `vat.first-period-set` (no return offered) |
| VH75a | A tenant with company A | `company.create` B (EE) run in B's own context; then C (EE) in a context with no company (the contexts Finance allows: a company created in A's context is refused with `company.context-mismatch`) | Each commit writes the new company's streams (`tax-return-start/{B}:KMD` and `…:VD`, then C's), never A's streams; A's effective first period is unchanged |
| VH76 | The demo generator's standard run (Start 1 Dec 2024) on a new company | Setup, then the run's December 2024 close step | `company.create` records 2024-01-01 (fiscal year from 1 Jan 2024); setup's `vat.set-first-period` KMD and VD 2024-12-01 by the Owner (`previous` 2024-01-01) commits; KMD's has `vat.first-period-hides-periods` listing 2024-01 … 2024-11, which is expected: nothing happened in them; VD's has no warning (no nil returns: the empty months were never due); closing January–November 2024 warns nothing about KMD or VD; KMD December 2024 is due (2025-01-20), files as KMD4, and December closes; V4 holds from December 2024 |
| VH77 | Old OÜ; V's invoice A-3001 dated 15 Jun 2025, forgotten, posted 4 Dec 2026, 1 × 1000.00 to 4000 STANDARD | Posting; read KMD December 2026 | June 2025 is before Old OÜ's effective first period, so it counts as filed (decision 16), and December 2026 is open: the line moves. Tax line rate 22 (tax point 15 Jun 2025), 1000.00 / 220.00, tax date 4 Dec 2026. No `vat.amendment-due`. KMD December 2026 (KMD6): box 5 includes 220.00 from A-3001, and INF B has V's row A-3001 (`invoiceDate` 2025-06-15, `invoiceSumVat` 1220.00, `vatInPeriod` 220.00). No new due period |
| VH77a | Old OÜ | SI to C dated 20 Jun 2025, posted 4 Dec 2026, 1 × 500.00 SERVICES (forgotten sale) | Tax line rate 22, tax date 20 Jun 2025 (sales keep their tax point); no `vat.amendment-due` (June has no New Day filing). Read KMD December 2026: warning `vat.before-first-period` (field `lines`, args `returnCode` KMD, the invoice's number, `taxDate` 2025-06-20, `firstPeriod` 2025-07-01); the boxes do not include it. `period.close` December 2026 warns the same code (and closes) |
| VH77b | Old OÜ; W's invoice dated 20 Jun 2025 posted 4 Dec 2026, 1 × 100.00 naming RC-PURCHASE | Posting; read KMD December 2026 | Reverse charge keeps its tax point (20 Jun 2025): in no return; the same `vat.before-first-period` warning as VH77a |
| VH77d | Old OÜ; standalone sales credit memo SCM-9 to C dated 20 Jun 2025, posted 4 Dec 2026, 1 × 100.00 STANDARD (22 %: −100.00 / −22.00) | (a) SCM-9 reversed on 10 Dec 2026; read KMD December 2026. (b) Instead, SCM-9 reversed on 5 Jan 2027; read KMD December 2026 and January 2027 | Before any reversal: `late-lines` 2026-12 has SCM-9's row (`sale`, 2025-06-20, −100.00 / −22.00) and December warns `vat.before-first-period` for SCM-9. (a) `late-lines` 2026-12 also has the reversal's row (+100.00 / +22.00, names the reversal and SCM-9); netted per document they are zero: no warning in December. The reversal counts in December's boxes (row 1² +100.00, box 4 +22.00), as reversals do today. (b) December still warns for SCM-9 (its stream is unchanged). `late-lines` 2027-01 has the reversal's row; January warns `vat.before-first-period` with `documentNo` the reversal's number, `reverses` SCM-9, `taxDate` 2025-06-20; the reversal counts in January's row 1² (+100.00) |
| VH77e | A PostgreSQL database with VH77a, VH77b and VH77d (b) committed by a kernel whose catalog has no `late-lines` (decision 18's test) | Start the new kernel and use it once | `late-lines` 2026-12 and 2027-01 equal those of a fresh kernel that committed the same events; the line rows are unchanged; no manual step ran |
| VH77c | VH77a and VH77b posted | Read `tax-returns.late-lines` for Old OÜ, 2026-12; then a person runs `vat.set-first-period` KMD 2025-01-01 and reads KMD December 2026 again; then `period.close` December 2026 | The index stream 2026-12 has two rows: the sale (kind `sale`, tax date 2025-06-20, 500.00 / 110.00) and W's line (`reverse-charge`, 2025-06-20, 100.00 / 22.00). A-3001 (VH77) is not in it: the late rule moved it, so its tax date is 4 Dec 2026. After the setting, June 2025 is no longer before the first period: no `vat.before-first-period` in the December preview or on close, and the index stream is unchanged (nothing rewritten). June 2025 is now due and lists the sale and W's line (no filing to amend). The December preview's read set contains `late-lines` 2026-12 and no other month's |
| VH79 | Old OÜ | An agent runs `vat.set-first-period` KMD 2024-01-01; the agent simulates it; the agent reads `FirstPeriodChangeAsync("KMD", 2024-01-01)`, then `("KMD", 2026-12-01)` | Execute and simulation: `vat.person-required` (rule `file-by-person`), nothing written (as VR57). First read: current 2025-07-01 (source `legacy`), proposed 2024-01-01, `hidden` empty, `due` 2024-01-01 … 2025-06-01. Second read: `hidden` [2026-11-01] (the only period from 2025-07 on without a counting filing), `due` empty. Nothing written by either read |
| VH80 | VH72 (KMD from 2024-01-01); KMD 2024-12 filed in New Day (VH71) | A person runs `vat.set-first-period` KMD 2025-07-01 | Commits with warning `vat.first-period-hides-periods` (`returnCode` KMD, `periods` 2024-01-01 … 2024-11-01 and 2025-01-01 … 2025-06-01: not 2024-12, which has its own filing); the simulation shows the same. Afterwards 2024-12 is still listed (filed) and gets close warnings as any filed period; the others are not listed |
| VH78 | — | A person simulates `vat.set-first-period` KMD 2024-01-01 for Old OÜ | The same event as VH72; nothing written; the list read after it is VH70's |

## Invariants touched (property-tested)

- **Exactly one version per period.** For random version sets that pass `TaxReturnVersions.Problems` and random period
  starts, resolution picks the version with the greatest `ValidFrom` on or before the start, or none before the first.
  It is the same version the period list, the close warnings and the amendment contributors use.
- **The return equals the sum of the tax lines per box** (slice-3) holds per version: VH27 across the rate change.
- **Box 4 equals the output VAT booked** on 2410 + 2411 within the reconciliation allowance, with no
  `vat.reconciliation-box-differs`, for every month from January 2024, for pack categories with their shipped rates
  (VH27, extended to 2024–2025 dates).
- **No new obligation without opting in.** For a company with no `vat.first-period-set` and random documents from
  2024 on, the period list, the home figure and the close warnings are the same with and without the KMD4/KMD5
  versions offered (VH70). The only intended difference is decision 16: purchase lines dated before the first period
  and posted in an open month are reported in that month, and lines that stay before it carry `vat.before-first-period`.
- **Replay gives the same return** (K60, VH9), and simulate equals commit for every filing and amendment of a KMD4 or
  KMD5 period.

## Increments and test notes

- **H1, core (`NewDay.Modules.TaxReturns`): definition versions.** `TaxReturnVersions` (`For(definitions, code,
  periodStart)`, `Returns(definitions)` with each code's first period and versions oldest first, `Problems(definitions)`)
  and its use in decision 2's places. The first-period setting (decisions 13–14): `vat.set-first-period`,
  `vat.first-period-set`, the `tax-return-start` stream and record read, the `company.create` contributor, the
  `TaxReturnSlots.LegacyFirstPeriod` slot and the effective first period in the list, home figure, close warnings and
  the reporting-date floor. Scenarios VH1–VH9 and the TESTV versions of VH70–VH78 in the core test module. The new
  command and event are generated contracts (English and Estonian labels, MCP tool, scope `vat.file`): run
  `tools/system-docs.py generate`. `ScopeCatalog.cs:266` adds the command to `vat.file`; `CoreSettlementTests.cs:100-102`
  and `TaxReturnSurfaceTests.cs:72` change with it (test author). `TaxReturnStarts.Effective` is public for the
  localizations. The read `FirstPeriodChangeAsync` and its route (decision 17) come with H1. The posting-month index `tax-returns.late-lines` with its reversal rows,
  `TaxReturnLine.PostingDate` and the first-use build test (decisions 16, 18 and 19, VH77c–VH77e) are in H1: the projection and the warning are core, while the EE late
  rule (H2) does not need them. Tests that pin `company.create`'s exact events for a company in a country with
  returns gain the `vat.first-period-set` events (test author). `docs/system/components/Modules.TaxReturns.md` gains
  the versions and the first period. The architecture test's country scan must still pass: no KMD, EE or EMTA
  in the core.
- **H2, `Localization.EE`: KMD4, KMD5 and VD from 2024.** Decisions 4–9, 12 and the EE legacy answer of decision 14.
  Scenarios VH10–VH63, VH70–VH78 and section 8's updates. Golden files: `kmd-2024-12.xml`, `kmd-2025-06.xml`, `kmd-2025-06-amended.xml`, `kmd-2025-07.xml`,
  `vd-2025-06.xml` in `tests/NewDay.Modules.TaxReturns.Tests/Golden/`. Write them from this spec and compare them by
  hand with S2/S3 (the XSDs are not committed, slice-3 open question 9). The new error code gets en/et texts (below).
  `docs/system/components/Localization.EE.md` updates.
- H2 depends on H1. Both fit one issue (#495) with two PRs, or one PR if the reviewer prefers. The demo generator
  (#406 D1 part 2) can start its standard run from 1 Dec 2024 once H2 is on main. Its note limiting the start to July
  2025 then goes.
- Tests run only `tests/NewDay.Modules.TaxReturns.Tests` and `tests/NewDay.Localization.EE.Tests` during development
  (one heavy run at a time). Test data needs fiscal years 2024 and 2025: create the company with its first fiscal year
  2024.

## New texts (en / et)

| Code | en | et |
| --- | --- | --- |
| `localization.ee.kmd-rate-not-in-version` | The {version} VAT return has no rate {rate}% (document {documentNo}). | {version} käibedeklaratsioonis pole määra {rate}% (dokument {documentNo}). |
| next step | Check the dated rates of the document's tax category, then correct the document. | Kontrolli dokumendi maksukategooria kehtivusajaga määrasid ja paranda dokument. |
| `vat.before-first-period` | Document {documentNo} is dated {taxDate:date}, before the first {returnCode} period filed in New Day ({firstPeriod:date}); it is in no return here. | Dokument {documentNo} on dateeritud {taxDate:date}, enne esimest New Day's esitatud {returnCode} perioodi ({firstPeriod:date}); see ei ole siin üheski deklaratsioonis. |
| next step | Correct the return of that period where it was filed, or set an earlier first period. A reversal counts in its own period here; correct the earlier period elsewhere. | Paranda selle perioodi deklaratsiooni seal, kus see esitati, või määra varasem esimene periood. Tühistamine arvestatakse siin oma perioodis; paranda varasemat perioodi mujal. |
| `vat.first-period-hides-periods` | Periods {periods} of {returnCode} have no filing and will no longer be due here. | {returnCode} perioodidel {periods} pole esitamist ja need ei ole siin enam tähtajaga. |
| next step | Make sure they were filed elsewhere. | Veendu, et need on mujal esitatud. |

## Not in this change

- Periods before January 2024 (the no-version layout with 20 % in row 1). A migration with older history files no
  return for them, and the demo generator must not start before January 2024 (open question 3).
- The KMD2 and KMD3 deadlines: no warning when amending a period of an earlier calendar year after 20 July, nor for a
  period more than three years back (open question 2).
- The `erikord` rates, cash accounting (INF columns 8, the 9 % / 5 % cash-accounting transitions of S10/S11), the 20 %
  transition for old contracts (row 1¹ has its rule; no pack category charges 20 % after 2023), VAT groups, CSV
  formats and the 2027 data-based return.
- The press category's 5 % row dated 1 Jan 2022 where EMTA says 1 Aug 2022 (S11, and S2's `transactions5` "from
  08.2022"). It only affects periods before 2024, which no definition covers. Fixing it needs a pack version (open
  question 4).
- A mechanical check of decision 3's rule that a new version starts only at or after the first period that could not
  be filed before. Review enforces it.
- VD's real EMTA format (amounts in full euros per S8): vat-returns-web open question 1.

## Open questions (with the spec author's choices)

1. **A core change in an issue scoped to `Localization.EE`.** The brief said everything goes in `Localization.EE`. The
   core cannot express two KMD layouts for one return without decision 1, nor keep existing companies unchanged
   without decision 13. Both are country-neutral (versions of any return, a first period per company and return;
   `TESTV` in tests). Choice: build them (H1) and log them on #194.
2. **EMTA's correction deadline (KMD2).** A return of the previous calendar year can be corrected electronically only
   until 20 July. On 4 Dec 2026 that rules out electronic amendments of every 2024 and 2025 period. Choice: not in this
   change. Later, the EE pack could add a preview warning (never a refusal) to an amendment past the deadline and
   suggest the manual channel. The fake channel has no clock, so it cannot apply the rule.
3. **The demo generator** (decision 15). **Decided by the orchestrator, 4 Dec 2026:** accepted. `demo-data.md` §3.1
   gains one setup step in this PR (it is built with #406 D1 part 2): the Owner runs
   `vat.set-first-period` KMD and VD at Start's month (no earlier than 2024-01). With `--months` beyond January 2024
   (§2.4 allows up to 120), months before 2024 post their documents but file no return, and V4 counts returns from
   the later of Start and 2024-01. Added to `demo-data.md` §3.1 and the Owner's command list in this PR.
4. **The PRESS 5 % row date** (1 Jan 2022 in the pack, 1 Aug 2022 at EMTA). Choice: fix it with the next EE pack
   version after v18, coordinated with the manufacturing plan. It changes nothing from 2024.
5. **The rate check also for KMD6 (decision 7).** Today a KMD6 file with an INF A rate EMTA does not know would be
   written and refused by EMTA. Choice: the check applies to all three versions. No shipped category can produce such a
   rate from July 2025, so no approved scenario changes.
6. **The first period's scope.** `vat.set-first-period` uses `vat.file`, the scope that files the returns it makes
   due. Making periods due is a compliance decision, so `setup.admin` was considered; but `setup.admin` no longer covers
   `vat.*` (K62). Choice: `vat.file`.
7. **An agent's simulation of a person-only command (decision 17).** **Decided by the orchestrator, 4 Dec 2026:** as
   VR57, the simulation is refused with `vat.person-required`; agents preview the change with
   `FirstPeriodChangeAsync`.

## Erratum #908 (22 Dec 2026): one answer to "which periods does this return have"

The period list walked the periods as decision 1 says, stepping by the length of the period it is on; the period page
asked whether a period starts on the day. When a new version has another length the two differ: monthly, and quarterly
from 1 August 2026, the list showed a period 1 August to 31 October that its page refused.

- **The rule** is SRE10 of [standard-reports](standard-reports.md): a new length applies from the next period start of
  the new version. The periods are counted from the return's first one. The next starts on the day after a period ends,
  and when the version in force on that day has no period starting then, the old length goes on (erratum #991). This replaces the walk of decision 1. A period keeps the version in force on its first day, to its end.
- **One function** gives a return's periods, and everything that needs one asks it: the period list, the period page,
  filing and amending, the reconciliation, the home figure, the close warnings, the first period and its change
  (decisions 13 and 17), and which period a tax line belongs to (late documents, corrections). A day that starts none of
  them is refused `vat.period-start-invalid`, also when a period of the version's length would start on it: with
  quarters, and months from 1 August, August is in the July quarter and is no period of its own.
- **Decision 3 stands.** `TaxReturnVersions.Problems` is a check that the tests of our packs run; loading a pack does not
  run it and refuses nothing.
- For a return whose versions have one length, the first of them valid from the first day of a period, nothing changes.
  When the first version is valid from a day inside a period, the first period is the next one that starts: a quarterly
  return valid from 1 February starts on 1 April, and `company.create` records 1 April (before: 1 February, which starts
  no period). No shipped return does either.

Returns: MQ is monthly from 1 January 2026 and quarterly from 1 August; QM is quarterly and monthly from 1 August.

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH90 | A sale in each month of 2026; today 15 Jan 2027 | The period list of MQ and of QM | MQ: January to September, October–December, January–March 2027 (#991). QM: the quarters from January, April and July; October, November, December, January. Each opens on its page with the same start and end; no other month start does (`vat.period-start-invalid`, `periodStart`) |
| VH91 | as VH90 | Each month start until November is filed, simulated | It is accepted exactly for the periods of the list; otherwise `vat.period-start-invalid`, nothing written |
| VH92 | QM, July–September filed; then a sale dated 20 August | List and page | The July quarter has 1 late document and can be amended; nothing else has one |
| VH93 | QM; the only sale is dated 5 August | The home figure on 10 October; closing August, then September | The July quarter; no warning for QM in August, `vat.period-not-filed` for the July quarter in September |
| VH94 | QM | `vat.set-first-period` 1 August / 1 July | `vat.period-start-invalid` (`firstPeriod`) / accepted |

**Invariant (property-tested).** For random versions of 1, 3, 6 and 12 months, the first from any month: every day from the first period's start on
is in exactly one period (#991); the list, the pages, filing and the reconciliation have the same periods; and each one
listed opens.

## Erratum #991 (23 Dec 2026): no days between the last old and the first new period

By SRE10 as it was, a return that is monthly, and quarterly from 1 August, had August and September in no period, so their
tax was in no return. Decided by the orchestrator, 23 Dec 2026:

- **The old length goes on until a period of the new length can start.** The day after a period ends starts the next one.
  Its length is that of the version in force on that day, when that version has a period starting then; otherwise it is
  the length of the period that just ended. A period that has begun runs to its end.
- **Only the length goes on.** Such a period has, like every other, the version in force on its first day: its boxes,
  labels, format and due rule. For MQ, August is a month on the form in force from 1 August.
- **After two changes** the length that goes on is the one of the period that just ended, not that of a version that never
  had a period: monthly, yearly from March and quarterly from August has months until September.
- **A version of 0 months ends the return**, as before this erratum: the running period ends, and none begins while that
  version is in force.
- For a return whose versions have one length, or change it on a day where the new length starts, this erratum changes
  nothing. No shipped return changes its length.

Returns as in erratum #908. In VH97 each return begins on 1 January 2026.

| # | Given | When | Then |
| --- | --- | --- | --- |
| VH95 | MQ and QM | The page of each period | Each has the labels of the version in force on its first day: for MQ, January to July the monthly version's, August, September and the quarters the quarterly one's; for QM, the July quarter the quarterly version's, October the monthly one's |
| VH96 | MQ alone; a sale of 100.00 on 5 August | The home figure on 10 October; closing August; August filed, then a sale dated 20 August; `vat.set-first-period` 1 August / 1 November | August; `vat.period-not-filed` for August; August has 1 late document and can be amended; accepted / `vat.period-start-invalid` (`firstPeriod`) |
| VH97 | Yearly, monthly from 1 May; quarterly, monthly from 1 May; monthly, quarterly from 1 February, half-yearly from 1 May; monthly, yearly from 1 March, quarterly from 1 August; monthly, quarterly from 1 July; quarterly, yearly from 1 April | The periods from January 2026 to December 2027 | The year 2026, then months; January–March and April–June, then months from July; January to March, April–June, then half-years from July; January to September, then quarters; January to June, then quarters; the quarters of 2026, then the year 2027. The list, pages, filing and reconciliation agree |
| VH98 | MQ, QM, and QF: quarterly, valid from 1 February 2026 | `company.create` with a first fiscal year from 1 January, 1 August and 1 November 2026 | The first periods recorded: MQ 1 January, 1 August, 1 October; QM 1 January, 1 July, 1 November; QF 1 April, 1 July, 1 October |
| VH99 | MQ and QM; August of MQ filed | `vat.set-first-period` 1 October 2026 for each | Accepted with `vat.first-period-hides-periods`: MQ the months January to September without August; QM the quarters from January, April and July |
| VH100 | MQ and QM with an annex that leaves marked pairs out; an invoice of 5 August, credited in full on 10 September; then July–September of QM, and August and September of MQ filed | The pair is marked an internal correction | The July quarter of QM has 1 late document, the credit memo. MQ has none: the pair spans two of its periods |
| VH101 | Quarterly, and a version of 0 months from 1 August 2026 | The periods of 2026 | The quarters from January, April and July, the last one to 30 September; then none. No month from August on opens or files (`vat.period-start-invalid`, `periodStart`) |

**Open.** There is no slot for another rule. How periods follow each other is tax law and comes with the country's package,
not a company's choice: the package chooses the versions it offers and their `ValidFrom`. If a country needs another rule,
it gets a slot then.

## EE pack v20 (#498, #499)

**Erratum, 5 Dec 2026.** Two findings of this spec's *Not in this change* (bullets 2 and 4) and open questions 2 and 4
ship together as **Estonian pack version 20**: a preview warning for a KMD amendment past EMTA's correction deadline
(rule KMD2, S4; #498), and the press 5 % rate dated 1 Aug 2022 instead of 1 Jan 2022 (S2, S5, S11; #499). Villem
approved releasing new EE pack versions on 5 Dec 2026 (#194). Everything Estonian is in `Localization.EE`; the core
gains one country-neutral slot (decision E2). Scenario ids start at **KD1** (deadline) and **PP1** (press).

### Decisions

E1. **KMD2 is a warning of the period's preview, never a refusal.** EMTA: "a return of the previous calendar year can
    be corrected electronically until 20 July of the current year" (S4). The rule needs today's date. Commands have no
    clock (design rule 2), so `vat.amend-return`, its simulation and `period.close` neither refuse nor warn for it. The
    read of the period (`TaxReturnReader.PeriodAsync`, REST and MCP) knows today (`ReadScope.Today`, the company's date,
    spec company-time-zone) and shows the warning before the person files. The amendment is still filed as today: the
    `manual` channel records that the person files by hand; the `emta` channel is still offered (EMTA itself refuses a
    late electronic correction; the local fake has no clock and still accepts, decision 8).
E2. **One country-neutral slot (core).** `TaxReturnSlots.PeriodWarnings`, contract name `tax-returns.period-warnings`,
    chained, starting empty:

    ```csharp
    /// What the period-warnings slot is asked: one period of a return as the preview reads it, on the reader's today.
    public sealed record TaxPeriodWarningRequest(
        CompanyId Company, string Country, TaxReturnDefinition Definition, DateOnly PeriodStart, TaxReturnNextStep Next,
        DateOnly Today);

    /// Warnings a localization adds to a period's preview (for example an authority's correction deadline). Read
    /// previews only: no command, simulation or close asks it, so it never refuses or changes a filing.
    public static readonly ProviderSlot<TaxPeriodWarningRequest, IReadOnlyList<TypedError>> PeriodWarnings;
    ```

    `Definition` is the version of the period (decision 1). `Next` is the preview's next step. The reader appends the
    slot's answer **after** every warning it already has (annex warnings, `vat.before-first-period`, reconciliation), in
    the slot's order. It knows no country, return code or authority; the architecture test's country scan still passes.
E3. **The EE rule.** For a company in EE, the EE provider adds one warning when all hold:
    - `Definition.Code` is `KMD` (any version: KMD4, KMD5, KMD6);
    - `Next` is `Amend` (the period has a counting filing and the preview differs from it, or late documents ask for an
      amendment; K23–K26). No warning for a period never filed (`File`; a late original is KMD3's matter, not in this
      change) or with nothing to file (`None`);
    - `Today` is after the **deadline**, 20 July of the year after the period's year:
      `KmdReturn.CorrectionDeadline(periodStart) = new DateOnly(periodStart.Year + 1, 7, 20)`. On 20 July itself the
      correction is still in time ("until 20 July"). `KmdReturn.CorrectionDeadlinePassed(periodStart, today)` is
      `today > CorrectionDeadline(periodStart)`. Both are public, pure and in `Localization.EE`.

    VD (the EU sales list) gets no such warning: KMD2 is a rule of the KMD (with its annex INF), not of VD (open
    question E-Q4).
E4. **The warning.** Code `localization.ee.kmd-correction-deadline-passed`, field `channel`, rule
    `kmd-correction-deadline`, args `returnCode` (`KMD`), `periodStart`, `year` (the period's year) and `deadline`
    (`yyyy-MM-dd`), suggestion `vat.amend-return` ("File the amendment by hand, with channel manual."). It has no
    `confirmKey`, so it never holds filing back (vat-returns-web: only a warning with a `confirmKey` does). Texts
    (intent; the legal wording waits for open question E-Q3):

    | | en | et |
    | --- | --- | --- |
    | text | KMD returns of {year} could be corrected electronically until {deadline:date}; EMTA no longer accepts this correction through e-MTA or the emta channel. | {year}. aasta käibedeklaratsioone sai elektrooniliselt parandada kuni {deadline:date}; MTA ei võta seda parandust enam e-MTA ega emta kanali kaudu vastu. |
    | next step | File the amendment by hand (channel manual) and submit the correction to the Tax and Customs Board the way it accepts corrections after the deadline. | Esita parandus käsitsi (esitamise viis manual) ja edasta see Maksu- ja Tolliametile viisil, mida amet tähtaja järel tehtud parandustele ette näeb. |

E5. **The PRESS table of v20.** `PRESS` is 9 % from 2009-01-01, **5 % from 2022-08-01**, 9 % from 2025-01-01 (S11: press
    publications 5 % from 1 Aug 2022 to 31 Dec 2024; S2 `transactions5` and S5 `5` "from 08.2022"). A company created
    on v20 gets this table with the category.
E6. **Existing companies: two Modifying steps.** A company on v19 or earlier has PRESS with 5 % from 2022-01-01.
    `tax.set-rate` adds a row or replaces the row of the same date; there is no command that removes a row. v20 brings:
    - `tax-rate:PRESS:2022-08-01`, the builder's rate-row step of the new table: `SetTaxRate(PRESS, 2022-08-01, 5)`, run
      when PRESS exists without a row on 2022-08-01. It takes the place of v19's `tax-rate:PRESS:2022-01-01` in pack
      order (after `tax-rate:PRESS:2009-01-01`, before `tax-rate:PRESS:2025-01-01`).
    - `tax-rate-correction:PRESS:2022-01-01`: `SetTaxRate(PRESS, 2022-01-01, 9)`, the **last step of the pack**,
      `Requires` `tax-rate:PRESS:2022-08-01`, no `Completes`. It runs only while PRESS has a row on 2022-01-01 at
      exactly 5 % (as v1–v19 made it). `Exists` is true when PRESS does not exist, has no row on 2022-01-01, or that
      row is not 5 % (the tenant changed it; the pack never overwrites a tenant's rate).
      The planner works from state, not from the version that brought a step: a tenant who sets the 2022-01-01 row
      back to exactly 5 % after v20 sees the correction held again at every later version, and a person's apply sets
      it to 9 % again (review of #555, minor 1; accepted as rare, and the hold shows it before anything runs).

    After both, the company's rows are 9 % 2009-01-01, 9 % 2022-01-01, 5 % 2022-08-01, 9 % 2025-01-01: on every date
    the same rate as a company created on v20.

    **Why Modifying, not Additive.** Both steps write the PRESS category stream, which existed before the run, and a
    rate row changes the VAT of later documents (auto-pack-updates §1: Additive "writes no stream that existed before
    the run"; decision 6: new tax rate rows are Modifying; AP7: every `tax.set-rate` step is Modifying). So for a
    company on v19 the worker's run adds nothing and holds both: `countrypack.additions-applied` EE 20 from 19 with
    `Added` empty and `Held` [`tax-rate:PRESS:2022-08-01`, `tax-rate-correction:PRESS:2022-01-01`]; `Version` stays 19;
    the System modules page shows *Needs confirmation* (held 2) until a person runs *Update pack*. Below 19 they wait
    with the other held steps. v20 has no Additive step and the pack has 139 steps (v19's 138 plus one).
E7. **Documents dated January–July 2022.** After the update, a PRESS line whose tax point is 1 Jan–31 Jul 2022 gets
    9 %, 1 Aug 2022–31 Dec 2024 5 %, from 1 Jan 2025 9 % (the rate of the tax point, K32). Lines already posted keep
    the rate they were posted with (`tax.set-rate`); nothing is reposted. New Day files no return for 2022 (the first
    period is 2024-01, VH50), so no return, amendment or due period changes. A posted 2022 PRESS document at 5 % is
    corrected by the person (credit memo and new invoice) like any wrong document.
E8. **The pack-history fixture (auto-pack-updates §10) at 20.** `EstonianPackHistory.Last` is 19; `At(19)` is v19
    rebuilt from the current pack: v20's two keys removed, and the PRESS category and its rate rows rebuilt with the
    public builder from the current category command and v19's table (5 % from 2022-01-01), in the same place.
    `IntroducedIn` gives 20 for both v20 keys. The fingerprint test pins `[20]` and proves that `At(19)` hashes to the
    released `[19]` pin, i.e. that the current pack is v19 plus exactly the changes above.

### Scenarios: the correction deadline (KMD2)

Demo OÜ of *Test data*. "June filed" is VH21 (KMD June 2025 filed by hand); "June late" adds VH40's SI-65 (dated 30 Jun
2025, posted 16 Jul 2025), so June's next step is `Amend`. Reads are `PeriodAsync` at the given today.

| # | Given | When | Then |
| --- | --- | --- | --- |
| KD1 | June late | Read KMD June 2025 on 2026-07-21 | The preview's last warning is `localization.ee.kmd-correction-deadline-passed`, field `channel`, rule `kmd-correction-deadline`, args `returnCode` KMD, `periodStart` 2025-06-01, `year` 2025, `deadline` 2026-07-20, suggestion `vat.amend-return`; no `confirmKey`. Exactly one such warning |
| KD2 | June late | Read on 2025-07-20, 2026-01-10 and 2026-07-20 | No such warning (same year; the previous year before the deadline; the deadline day itself) |
| KD3 | June late | Read on 2026-12-04 | The warning (KMD5 period); the preview's `Next` is still `Amend`, its difference and file are as VH41's, and the read writes nothing |
| KD4 | KD3 | `vat.amend-return` KMD June 2025 `manual` (simulated, then executed) | Commits as VH41 (filing 2, same difference, golden file); simulation equals commit; no event, warning or error of the deadline (commands have no today, E1) |
| KD5 | KD3 | `vat.amend-return` KMD June 2025 `emta`; the filing worker with the local fake | Not refused by New Day; the fake accepts (it has no clock, decision 8) |
| KD6 | June filed, nothing late (`Next` `None`); and December 2024 with lines and never filed (`Next` `File`) | Read both on 2026-12-04 | No deadline warning for either |
| KD7 | December 2024 filed (VH31), then a sale dated 15 Dec 2024 posted 10 Jan 2025 | Read KMD December 2024 on 2025-07-20 and on 2025-07-21 | `Amend` in both; no warning on 2025-07-20; on 2025-07-21 the warning with `year` 2024, `deadline` 2025-07-20 (KMD4 period) |
| KD8 | VD June 2025 filed (VH22), then an EU services sale to N dated 25 Jun 2025 posted 16 Jul 2025 | Read VD June 2025 on 2026-12-04 | `Next` `Amend`; no deadline warning (KMD2 is KMD's rule, E3) |
| KD9 | — | `KmdReturn.CorrectionDeadline` and `CorrectionDeadlinePassed` over every month from 2020-01 to 2030-12 and every day from 2020-01-01 to 2032-12-31 (property) | The deadline is 20 July of the next year; passed ⇔ the day is in a year at least two after the period's, or in the next year after 20 July; never passed in the period's own year; once passed, passed on every later day |
| KD10 | Core, `TEST` with a test provider of `tax-returns.period-warnings` that echoes its request | Read TEST November 2026 filed and late (`Amend`) on 2027-01-21; the same without the provider; `vat.amend-return` TEST November | The preview ends with the provider's warning, whose request had the company, country EE, definition `TEST`, period 2026-11-01, next `Amend`, today 2027-01-21; the warnings before it are those without the provider, in order; the command's result has no such warning and the provider is never asked by the command or its simulation |

### Scenarios: the press rate (pack v20)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PP1 | The shipped pack | Read it | Version 20, 139 steps. `tax-category:PRESS` creates rates 9 % 2009-01-01, 5 % 2022-08-01, 9 % 2025-01-01 (in that order). Rate rows `tax-rate:PRESS:2009-01-01`, `…:2022-08-01`, `…:2025-01-01` (Modifying) follow it; no `tax-rate:PRESS:2022-01-01`. The last step is `tax-rate-correction:PRESS:2022-01-01`: Modifying, `Requires` [`tax-rate:PRESS:2022-08-01`], no `Completes`, command `tax.set-rate` PRESS 2022-01-01 9 |
| PP2 | — | A company created and the pack applied (v20) | PRESS has exactly the three rows of PP1; rate 9 on 2021-12-31, 2022-01-01 and 2022-07-31; 5 on 2022-08-01 and 2024-12-31; 9 on 2025-01-01. Neither v20 step runs (the apply's steps are those of a new company, as today) |
| PP3 | Demo OÜ with fiscal years from 2022 (v20) | SI to C dated 15 Mar 2022, 1 × 100.00 naming PRESS; SI dated 1 Aug 2022, the same | Tax lines 9 %, 100.00 / 9.00 and 5 %, 100.00 / 5.00 |
| PP4 | A company that applied v19 (`EstonianPackHistory.At(19)`) | The worker's run (`countrypack.apply-additions`, add-only, system actor) | Commits `countrypack.additions-applied` EE 20 from 19, `Added` empty, `Held` [`tax-rate:PRESS:2022-08-01`, `tax-rate-correction:PRESS:2022-01-01`]; no step runs; PRESS keeps 5 % from 2022-01-01; `Version` 19, `Auto` 19 → 20 not acknowledged; `EffectiveVersion` 19; the planner holds both (none Auto) |
| PP5 | PP4 | A person simulates `countrypack.apply` EE, then executes it | The simulation: `countrypack.applied` 20, then exactly `tax.set-rate` PRESS 2022-08-01 5 and `tax.set-rate` PRESS 2022-01-01 9, in that order; execute equals it. PRESS rows 9 % 2009-01-01, 9 % 2022-01-01, 5 % 2022-08-01, 9 % 2025-01-01; `Version` 20 |
| PP6 | PP5 and a company created on v20 | `RateOn` for every day from 2009-01-01 to 2026-12-31 (property) | Equal for both companies on every day |
| PP7 | A company on v19 that set PRESS 2022-01-01 to 9 % and added 5 % from 2022-08-01 itself | The worker's run | Nothing held, nothing runs (both moot): `Held` empty, `Version` 20; the tenant's rows unchanged |
| PP8 | A company on v19 that set PRESS 2022-01-01 to 7 % | A person applies EE | Only `tax.set-rate` PRESS 2022-08-01 5 runs; the 2022-01-01 row stays 7 % (the pack never overwrites a tenant's rate) |
| PP9 | A company on v19 with fiscal years from 2022 and a PRESS SI dated 15 Mar 2022 posted at 5 % | A person applies EE; then a PRESS SI dated 16 Mar 2022 | The applied steps post nothing and write nothing to the first invoice's stream; it keeps 5 %, 100.00 / 5.00; the new invoice is 9 %, 100.00 / 9.00 |
| PP10 | Companies on every version of the history fixture (1–19), with every module combination | The worker's run, then a full apply; separately a full apply alone | AP53 / AP-P1 / AP-P3 at 20: the run commits add-only; both PRESS steps are held; both ways give the same final state; `Version` 20 |
| PP11 | The fixture | `At(19)`; fingerprints | `At(19)` hashes to the released `[19]` pin; `At(19)` has `tax-rate:PRESS:2022-01-01` (5 %) where the current pack has `tax-rate:PRESS:2022-08-01`, and PRESS's table 5 % from 2022-01-01; the current pack hashes to the pinned `[20]` |

### Approved scenarios and fixtures that change (test author)

- auto-pack-updates AP50–AP52, AP56 and the host tests (`PackUpdateHostTests`, `SystemModulesHostTests`): EE latest 20;
  a company below 20 also holds v20's two steps (AP50: held 8, the person's apply runs 8 steps; AP52: held 5; AP56: 5).
- auto-pack-updates §1's EE table gains `tax-rate:PRESS:2022-08-01` (Modifying, a rate row) and
  `tax-rate-correction:PRESS:2022-01-01` (Modifying, `Requires` the row).
- year-end-close YE4 (`EstonianYearEndStepTests`): a company on 18 whose v19 step is moot still holds v20's two
  steps, so the worker leaves it at 18; a person's apply brings it to 20.
- `EstonianPackHeadroomTests`: 139 steps; a new company still runs 106.

### Open questions (for Villem; E-Q3 is legal)

- **E-Q1.** "Until 20 July": the spec takes 20 July as the last day in time (inclusive). Confirm.
- **E-Q2.** "A return of the previous calendar year": the spec takes the **period's** year (a December 2025 return,
  due 20 Jan 2026, is a 2025 return, deadline 20 Jul 2026). Confirm.
- **E-Q3 (legal).** The route after the deadline. The texts say "submit the correction to the Tax and Customs Board the
  way it accepts corrections after the deadline" without naming the form, because S4 says only what e-MTA refuses.
  Which route does EMTA require (a written application with the corrected return, a request in e-MTA's
  correspondence, or something else), and may the text name it?
- **E-Q4.** KMD2 is applied to KMD only, not to VD. Does EMTA apply the same deadline to VD corrections?
- **E-Q5.** Posted 2022 PRESS documents at 5 % get no notice after the update (E7). Acceptable, given no 2022 return is
  filed in New Day?
