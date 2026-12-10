# Estonian compliance

*Part 2 of 5 of the [design doc](README.md).*

This spec lists the Estonian VAT, invoicing, e-invoicing, reporting and retention rules release 1 must meet, with the source of each rule and where it lands in New Day ERP. Status: draft v0.1, 5 November 2026, owned and signed off by Villem.

**Status values.** **Verified**: checked on the linked official page on 5 November 2026. **In bc4est**: encoded in Integrated's BC localization, bc4est, but not yet checked against an official text. **To check**: needs Villem's answer (see the To check list).

The VAT Act (KMS) text cited is the Riigi Teataja version in force 01.01.2026–30.09.2026, read with the Ministry of Finance annotated edition of January 2026. The Accounting Act (RPS) text cited is the official English translation.

**Fields used in "Where it lands".** Every VAT-relevant journal line carries `vat_date` (the date that decides the VAT period), `vat_category` (the VAT setup used, which decides rate, box and notes) and `vat_type` (the EMTA 2027 transaction type code, e.g. M\_101).

## Rules

**VAT rates and tax point**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| Standard rate 24% from 1 Jul 2025. Reduced rates: 13% accommodation; 9% books, listed medicines and press. 0% for exports, intra-EU supplies and other listed cases | [KMS §15](https://www.riigiteataja.ee/akt/130122025021), [EMTA VAT](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks) | Verified | Rate table dated by tax point; exclusive VAT-rate provider slot |
| Old rates (22%, 20%, 5%) stay in the table. KMD boxes 1¹, 1² and 2¹ still exist for them | [EMTA XSD](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) | Verified | Rate history, KMD projection |
| VAT uses the rate in force on the tax point date | [KMS §29(13)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Posting handler reads the rate by `vat_date` |
| Sales tax point: the earliest of delivery, service performed or payment received. A payment creates the tax point only for the amount paid | [KMS §11(1),(3)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Default `vat_date` on sales invoice and prepayment |
| Continuing services to the same buyer: tax point is the period in which the billing period ends, at most 12 months later. A service longer than one period: the period in which it ends | [KMS §11(4)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Project billing and recurring contracts set `vat_date` to the billing period end |
| Prepayment received: VAT is due in the month received. A prepayment invoice is due within 7 days | [KMS §11(1), §37(2)](https://www.riigiteataja.ee/akt/130122025021) | Verified | `sales.receive-prepayment` posts output VAT and proposes the invoice |
| Input VAT is deducted in the period of supply. If the invoice has not arrived when that period's KMD is filed, deduct it in the period it arrives | [KMS §31(8),(9)](https://www.riigiteataja.ee/akt/130122025021), [EMTA INF B](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-b-osa-ostuarved-taitmise-juhised) | Verified | `purchase.post-invoice` proposes `vat_date`; needs a "filed" state per VAT period |
| Deduction needs an invoice meeting §37. Intra-EU acquisitions and reverse-charged services from abroad need only other evidence | [KMS §31(1)–(3)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Validator on purchase invoice |
| Intra-EU supply and acquisition of goods: the 15th of the month after dispatch, or the invoice date if earlier | [KMS §11(2)](https://www.riigiteataja.ee/akt/130122025021) | Verified | `vat_date` rule per `vat_category` |
| Reverse-charged services: output and input VAT fall on the same §11 tax point | [KMS §11(1), §29(3)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Posting writes a paired output/input line |
| Import: tax point is customs release; input VAT deducted in the release period, on the customs declaration | [KMS §11(6), §31(4),(8)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Dedicated import-VAT category |
| Foreign currency: VAT uses the ECB rate on the tax point date; imports use the customs rate | [KMS §29(13)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Line stores a VAT rate when the accounting rate differs |

**KMD return**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| The tax period is a calendar month. KMD and annex are filed electronically by the 20th of the next month | [KMS §27(1),(1¹)](https://www.riigiteataja.ee/akt/130122025021) | Verified | VAT period entity, close workbench |
| Changing a filed period requires a new declaration for that period | [KMS §27(5)](https://www.riigiteataja.ee/akt/130122025021) | Verified | `vat.amend-return` |
| A credit note issued after filing goes into the credit note's period, for seller and buyer. It may cover only one specific invoice | [KMS §29(7)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Credit-memo `vat_date` is its own date |
| 28 rows, boxes 1–13; boxes 4, 12 and 13 are totals | bc4est (Vorm KMD 07.2025) | In bc4est | Box table as data |
| Box 1 is the current standard rate; 20% goes to 1¹ and 22% to 1² | [EMTA XSD](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) | Verified | `vat_category` → box |
| Reverse-charged EU acquisitions go in box 6 (goods also in 6.1); other reverse charge in 7; §41¹ purchases in 7.1 | [EMTA KMD guide](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kaibedeklaratsiooni-taitmine) | Verified | `vat_category` → box |
| Import VAT is already in box 5 through VAT entries; box 5.1 is a subset, not G/L turnover | bc4est | In bc4est | Import-VAT category |
| Cars in 5.3/5.4 require a declared number of cars | [EMTA XSD](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) | Verified | Company setting |

**KMD INF annex**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| Lists invoices with legal persons, sole traders (FIE) and state bodies with an Estonian registry code. Personal codes only for notaries and bailiffs. Rates covered: 24%, 13%, 9% | [KMS §27(1²)](https://www.riigiteataja.ee/akt/130122025021), [EMTA INF A](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-osa-muugiarved-taitmise-juhised) | Verified | INF projection |
| Threshold: €1,000 excluding VAT per partner per period, counted separately for sales and purchases. Invoices are not summed. Listing below the threshold is optional | [KMS §27(1²),(1³)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Setting, default 1000 |
| INF A: one row per invoice and rate, at most 4 rows; uses the issue date, not the posting date | [EMTA INF A](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-osa-muugiarved-taitmise-juhised) | Verified | Invoice date on the line |
| INF A special codes: 01 = §41/§42 special schemes; 02 = §41¹ (seller side); 03 = invoice also has 0%, exempt or non-supply lines, or two rates. Several codes allowed per row | [EMTA INF A](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-osa-muugiarved-taitmise-juhised) | Verified | Derived from `vat_category` |
| INF B: invoice total including VAT, and VAT deducted this period. Special codes: 11 = partial deduction; 12 = §41¹ purchase | [EMTA INF B](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-b-osa-ostuarved-taitmise-juhised) | Verified | Vendor invoice number and date on the line |
| Credit notes carry a minus sign: A columns 6, 8, 9 and B columns 6–8 | [INF A](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-osa-muugiarved-taitmise-juhised), [INF B](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-b-osa-ostuarved-taitmise-juhised) | Verified | Signed amounts |
| A non-resident without an Estonian code is not listed in A; B uses the non-resident code | [INF A](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-osa-muugiarved-taitmise-juhised), [INF B](https://emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kmd-inf-b-osa-ostuarved-taitmise-juhised) | Verified | Partner ID type |
| Transactions under professional secrecy are excluded | [KMS §27(1⁴)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Flag on `vat_category` |

**Filing format**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| XML root is `vatDeclaration`; `version` is KMD4 for 2024, KMD5 for 01–06.2025, KMD6 from 07.2025 | [EMTA XSD](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) | Verified | `vat.export-kmd-xml` |
| Element names follow the XSD: box 8 `supplyExemptFromTax`, box 9 `supplySpecialArrangements`, 3.2.1 `salePassengersWithReturnVat`, INF special code `comments` | [EMTA XSD](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) | Verified | XSD validation in CI |
| Machine-to-machine filing goes over X-tee. The company grants right XT\_MM\_KMD to our X-tee security server owner; `submitterPersonCode` is required | [EMTA X-tee](https://www.emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/x-tee-kaudu-raamatupidamistarkvarast), [EMTA XSD](https://ncfailid.emta.ee/s/W5ncAiYRyye2of3/download/vatdeclaration.xsd) | Verified | Integration service, operations |

**Invoices and credit notes**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| Issue the invoice within 7 days of supply (or of the §11(4) period end). Intra-EU goods and B2B services: by the 15th of the next month | [KMS §37(1),(2¹)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Billing deadline check |
| Mandatory fields: sequential number and date; seller name, address and VAT number; buyer name and address; buyer VAT number if the buyer is liable; description; quantity; supply or payment date if different; price excluding VAT and discount; taxable amount per rate with the rate; VAT amount in euros | [KMS §37(7)](https://www.riigiteataja.ee/akt/130122025021) | Verified | `sales.post-invoice` validator, layout |
| Required notes: legal basis for 0% or exempt (not for exports); "pöördmaksustamine" (reverse charge); "kassapõhine käibemaksuarvestus" (cash accounting) | [KMS §37(8)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Note text on `vat_category` |
| Simplified invoices only for passenger transport and machine receipts up to €160 | [KMS §37(9)](https://www.riigiteataja.ee/akt/130122025021) | Verified | Out of scope for release 1 |
| An invoice to an accounting entity carries an invoice number and party identification | [RPS §7(3)](https://www.riigiteataja.ee/en/eli/516062025001) | Verified | Invoice header |
| A credit note referring to the original invoice is itself an invoice | [KMS §37(4)](https://www.riigiteataja.ee/akt/130122025021) | Verified | `applies_to_invoice` is mandatory |

**E-invoicing**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| From 1 Jul 2025, a buyer registered as an e-invoice recipient may require e-invoices. EN 16931-1 is proper format unless the parties agree otherwise | [RPS §7¹(3),(7)](https://www.riigiteataja.ee/en/eli/516062025001), [EC country page](https://ec.europa.eu/digital-building-blocks/sites/display/DIGITAL/eInvoicing+in+Estonia) | Verified | Send whenever the buyer is in the receiver register |
| The receiver register comes from RIK's GetClientsFull, synced nightly, keyed by registry code | RIK specification V3, bc4est | In bc4est | Receiver projection |
| The company confirms RIK as its provider in the e-Business Register portal within 7 days | [RIK help](https://abiinfo.rik.ee/avalduste-esitamine/e-arve-vastuvotmise-teenusepakkuja-kinnitamine) | Verified | Onboarding step |
| Sending uses ForwardInvoiceService\_v2: e-arve 1.2 XML plus one PDF sent separately, at most 10 MB. RSA-SHA256 signature over `provider#time#xml#pdf`. `invoiceId` equals `sender_invoice_id` with the provider prefix. FileId at most 20 characters and unique | RIK specification V3, bc4est | In bc4est | E-invoice service, outside the kernel |
| Receiving: poll every 5–10 minutes, never more than once per 2 minutes, de-duplicate locally. RIK deletes XML and PDF after 6 months | RIK specification V3 | In bc4est | Originals stored as evidence |

**Reference numbers and Business Register**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| Reference number: base of 1–19 digits plus a 7-3-1 check digit from the right, 2–20 digits in total, no spaces | [Pangaliit](https://pangaliit.ee/settlements-and-standards/reference-number-of-the-invoice), bc4est | Verified | Reference-number value type, bank matching |
| The public autocomplete returns name, code and address but no VAT number. Bulk API access needs a contract | [RIK API](https://abiinfo.rik.ee/e-ariregistri-paringud/api-teenused), bc4est | Verified | Defaulter on customer and vendor |

**Annual report, retention, foreign currency**

| Rule | Source | Status | Where it lands |
| --- | --- | --- | --- |
| The annual report is the annual accounts plus a management report; micro undertakings may submit accounts only. It follows the ministry's taxonomy | [RPS §14, §14¹](https://www.riigiteataja.ee/en/eli/516062025001) | Verified | Report rows mapped to taxonomy elements |
| The XBRL file is uploaded in the e-Business Register; the upload overwrites data already entered in the forms | [RIK help](https://abiinfo.rik.ee/majandusaasta-aruannete-esitamine/5-aruande-koostamine/57-aruande-xbrl-vormingus-faili-laadimine) | Verified | `reporting.export-annual-xbrl` |
| Filing deadline: 6 months after year end | Commercial Code §179 (secondary sources only) | To check | Close calendar |
| Retention: source documents 7 years from the end of the financial year recorded; ledgers and reports 7 years; long-term contracts 7 years after expiry; accounting policies 7 years after replacement. Kept machine-processable and readable | [RPS §12](https://www.riigiteataja.ee/en/eli/516062025001) | Verified | Retention per record class; erasure blocked until it ends |
| Source documents must be machine-processable unless that is disproportionate | [RPS §7(5)](https://www.riigiteataja.ee/en/eli/516062025001) | Verified | Evidence store |
| A prepaid non-monetary item is valued at the prepayment-date rate (IFRIC 22), matching the Costing rule | [IFRIC 22](https://www.ifrs.org/issued-standards/list-of-standards/ifric-22-foreign-currency-transactions-and-advance-consideration/) (consensus text behind a paywall) | To check | Costing, revenue |

## What we reuse from bc4est

We reuse rules, algorithms, schema knowledge and test cases, not the AL code.

- **KMD:** box list and descriptions; box-to-XML mapping and standard-rate element by period; INF aggregation per partner, invoice and rate, with zero-net removal and the threshold; special codes configured per VAT setup; the import-VAT approach.
- **E-invoices:** the e-arve 1.2 export contract, including the invariant ItemSum + AddSum = SumBeforeVAT, one VAT block per (vatId, rate), and TAX/TAXEX/NOTTAX; RIK protocol details: UTC timestamps with offset, the sender ID format, "already sent" treated as success, PDF never embedded in the RIK call, a live-endpoint guard in sandboxes, a partial-sync guard, and conversion of e-arve to UBL on receipt.
- **Test cases,** ported as data-driven conformance scenarios: reference numbers; receiver register, SOAP, signer, export, import and integration; Business Register lookup.
- **Filed declarations.** The "matches to the cent" result was a one-off sandbox run against one customer's filed declarations for March and May 2026: 19 of 20 boxes. The filed files are not in the repo. Action: export filed KMD and INF XML from e-MTA for at least six periods plus the VAT entries behind them, anonymize partner codes consistently, and assert that New Day ERP output equals the filed figures, with known differences listed.

**Where bc4est differs from the XSD or the law,** New Day ERP follows the official source; those differences are not copied.

**bc4est defects found against the XSD and the law.** Do not copy these.

1. Version mapping is half a year late: bc4est files 01–06.2025 as KMD4 and 07–12.2025 as KMD5. Periods from 2026 are correct.
2. The INF special code is written as `specialCode`; the XSD element is `comments`.
3. Boxes 3.2.1, 8 and 9 use element names that are not in the XSD. Box 4¹ has no element in the XSD at all.
4. The INF B threshold is tested on totals including VAT; the law says excluding VAT.
5. INF B keeps only "Normal VAT" lines, so §41¹ purchases (code 12) never appear.
6. Code 03 is set only for 0% lines, not for invoices with two rates.
7. INF selects lines by posting date, not by VAT date.
8. The reference-number validator skips non-digits and has no 20-digit cap.
9. Coop Pank's BIC is mapped to `COOP`.
10. The VAT test codeunit is disabled.
11. Box 4¹ is written as `importVatPayable`, which is not in the XSD (see the box 4¹ answer under To check).

## Upcoming changes

| Date | Change | Source |
| --- | --- | --- |
| 1 Jan 2027 | The data-based KMD version of the VAT Act takes effect; EMTA's training environment opens to software providers | [VAT Act, version in force from 1 Jan 2027](https://www.riigiteataja.ee/akt/130122025022) (RT I, 30.12.2025, 22); [Käibedeklaratsiooni andmekoosseis](https://www.riigiteataja.ee/akt/102102026019) (Minister of Finance regulation, RT I, 02.10.2026, 19, § 2: applies to tax periods beginning on or after 1 Jan 2027), [EMTA 2027](https://www.emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kaibedeklaratsiooni-esitamine-muutub-2027-aastal-andmepohiseks) |
| Apr 2027 | Data is sent from accounting software over X-tee in XBRL GL. KMD and VD (EU sales report) merge. INF A/B are replaced by four parts: sales, reverse-charged acquisitions, accounting entries, purchases. An amendment resubmits the whole period | [EMTA 2027](https://www.emta.ee/ariklient/maksud-ja-tasumine/kaibemaks/kaibedeklaratsiooni-ja-aruannete-esitamine/kaibedeklaratsiooni-esitamine-muutub-2027-aastal-andmepohiseks), [EMTA technical files](https://ncfailid.emta.ee/s/eYF3gCr7rcYHMnz) |
| 2027 (proposed) | Mandatory B2B e-invoices and removal of the INF threshold; not in the May 2026 bill | [EMTA yearbook](https://www.emta.ee/eraklient/maksu-ja-tolliameti-aastaraamat/kmd-andmepohine-deklareerimine-kmd-inf-piirmaara-kaotamine-ja-e-arved), [ERR](https://www.err.ee/1609541110/rahandusministeerium-kais-valja-vaikeste-arvete-deklareerimise-kohustuse) |
| 1 Jul 2030 | ViDA digital reporting for cross-border B2B. Member states may mandate domestic e-invoicing since 14 Apr 2025 | [EC ViDA](https://taxation-customs.ec.europa.eu/taxation/vat/vat-digital-age-vida_en) |

**What the design must keep ready**

- **One VAT data source, two outputs.** Every VAT line carries `vat_type` (EMTA code list KMDTYYP2026ap, e.g. M\_101, S\_102, O\_101), the partner ID and ID type, invoice number and date, the prepayment invoice number, the invoice total excluding VAT, the original invoice date for credit notes, and EMTA's identifier category (100–104, 200). Today's KMD boxes are a projection of these codes.
- **VAT period states:** open, filed, amended. Each submitted file is stored with its hash.
- **One invoice model on EN 16931 business terms,** with an e-arve 1.2 serializer now and UBL/Peppol later.
- **Rate and box tables are dated data** in the localization module.

## Conflicts with the main design

- [x] **Correcting a closed period.** The design posts a reversal in the first open period. VAT requires an amended declaration for the original period (KMS §27(5)), except for credit notes (§29(7)) and late purchase invoices (§31(9)). Proposed fix: the G/L reversal still posts in the first open period, but keeps the original `vat_date`, which triggers `vat.amend-return` for that VAT period. Decided and written into the Ledger table.
- [x] **Data-based VAT return first.** The state adopts XBRL GL for VAT data from April 2027. If the pilot runs after March 2027, release 1 builds the data-based return over X-tee first, with KMD6 XML as a fallback. Decided and written into Releases.
- [ ] **VAT exchange rate.** VAT needs the ECB rate on the tax point date. This holds while ECB is our only rate source; any other source needs a second, VAT-only rate on the line.

## To check (for Villem)

- [x] Is the KMS version in force from 01.10.2026 unchanged for §11, §15, §27, §29, §31 and §37? Yes. Only §39 changed on 01.10.2026. From 01.01.2027 §27 changes (the annex and VD data merge into the KMD), and §28 and §30(6) are repealed.
- [x] Is the RPS §7¹ text in force today the same as the July 2025 translation? Yes. It is the official translation of the version in force until 31.12.2026, and the 2027 version keeps §7¹ unchanged.
- [x] Is the base of reverse-charged acquisitions also included in box 1 (or 2)? Yes, in box 1, 2 or 22. Boxes 6 and 7 are informative subsets.
- [x] Does EMTA derive box 4¹ itself, given there is no XML element for it? Yes, from customs (Impulss) data; the taxpayer cannot fill it, so the file carries no element for it. bc4est's `importVatPayable` element is therefore wrong (bc4est defect 11).
- [x] Is the `taxRate` value written as "24" in the TAX\_RATE\_SALES classifier? Yes (KMD6, required from period 07.2025).
- [x] Does RIK accept only e-arve 1.2 for sending, and not UBL? Yes. Sending is e-arve only. Receiving returns e-arve 1.2, or the original Peppol UBL on request (peppol\_xml\_file=true). Source: RIK spec V3; no newer version found.
- [ ] Does an e-arve 1.2 delivered through an operator satisfy a buyer's §7¹(7) demand? Unclear in the law. Safe route: send e-arve when the buyer agrees to it, otherwise have the operator convert to UBL. Open.
- [x] Will the B2B e-invoice mandate start on 1 Jan 2027? No. The 2027 texts have no mandate and no such bill is in the Riigikogu.
- [x] Does the €1,000 INF threshold survive in the 2027 data model? EMTA's source file still has category 103 (below €1,000). Yes. The 2027 KMS §27(1²) keeps it, and reporting below it stays optional.
- [ ] Is the first tax period filed in the data-based format March 2027? Probably. EMTA says data-based filing starts in April 2027, which implies the March period, but the KMD data regulation applies to periods from 1 January 2027. Confirm with EMTA.
- [ ] Will tax periods longer than a month end on 1 Jan 2027? Likely. Bill 992 SE repeals §27(4) from 1.1.2027; it passed its second reading on 28.10.2026 and awaits the third. Recheck after the vote.
- [x] X-tee access: decided to go through a hosted security server from an X-tee service provider, not Integrated's own membership.
- [x] Is the annual report deadline 6 months after year end under Commercial Code §179? Yes: Äriseadustik §179(4) for OÜ, §334(2) for AS.
- [x] Is the FY 2026 taxonomy available as downloadable XBRL files? Yes: et-gaap\_2026-01-01.zip on xbrl.eesti.ee.
- [x] Do the Estonian GAAP guidelines (RTJ) require the prepayment-date rate for non-monetary prepayments? Yes in effect: RTJ 1 p.97 keeps prepayments at the transaction-date rate, not revalued.
- [x] Does IFRIC 22 set a separate rate date for each advance payment? Yes (paragraph 9).
- [x] Is a fixed-price milestone's tax point the date the milestone is accepted? No. Acceptance is not a trigger in law: the tax point is when that part of the service is completed, or the payment if earlier. The design uses the milestone's completion date.
- [x] For a late purchase invoice, is "filed" judged at the actual filing time rather than on the 20th? Unclear in the law. The design takes the safe route: an invoice that arrives after the return is filed goes in through an amended return for that period, even before the 20th.
- [ ] Are e-arve credit note amounts negative, with TotalToPay 0.00? Partly. TotalToPay 0.00 is confirmed; negative amounts are practice, not in the spec. Test against RIK before release.
- [x] Does ViDA set EN 16931 as the default format and a 10-day issuing deadline? Yes, from 1 Jul 2030 for intra-EU B2B and reverse-charge supplies (Directive 2025/516).
- [ ] Will the customer whose filed declarations the one-off sandbox run used (*Filed declarations* above) consent to their use as anonymized test fixtures?

Source caveat: RIK specification V3 is a contract annex stored only in bc4est; there is no public page for it.
