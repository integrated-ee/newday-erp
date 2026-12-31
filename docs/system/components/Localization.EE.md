# Localization EE (`src/NewDay.Localization.EE`)

> The Estonian pack: everything the system knows about Estonia. It fills the core's extension points with Estonian
> rules — chart of accounts, VAT categories and number series (setup pack), public holidays, the 7-3-1 reference
> number, party number checks, the VAT returns KMD (with INF A/B) and VD, their XML formats and the `emta` filing
> channel, the annual report `EE-ANNUAL` with its XBRL format, e-arve 1.2 and the e-invoice operator, document
> templates, record retention, and the demo company. It
> registers through the same `IModuleBuilder` as every core module, and the core never references it. It has no
> commands, events or streams of its own: its rules run inside core commands as providers and validators. It depends
> on Localization.EU (declared as the country pack's dependency) and on the Finance, Payments, Ledger, Documents,
> E-invoicing, Tax returns and Reporting modules whose slots it fills.

**Specs:** [slice-3/tax-returns.md](../../specs/slice-3/tax-returns.md) §5 (K27–K29, K47–K57),
[vat-returns-web.md](../../specs/vat-returns-web.md) §3–4 (VD, reconciliation),
[vat-returns-history.md](../../specs/vat-returns-history.md) (KMD4, KMD5, VD from 2024, the legacy first period),
[slice-4/vat-settlement.md](../../specs/slice-4/vat-settlement.md) (V9),
[durable-filing-answer.md](../../specs/durable-filing-answer.md) (DF26, DF27),
[annex-internal-pairs.md](../../specs/annex-internal-pairs.md),
[issued-numbers-and-annex-warnings.md](../../specs/issued-numbers-and-annex-warnings.md) (decision 8, IN43),
[registration-normalisation.md](../../specs/registration-normalisation.md),
[annual-report.md](../../specs/annual-report.md) §6 and its et-gaap errata (EE1–EE29, E1–E12; #89),
[slice-4/parties.md](../../specs/slice-4/parties.md) (decision 3),
[vat-from-item.md](../../specs/vat-from-item.md) (decision 15, T37, T43),
[vat-treatment-person-only.md](../../specs/vat-treatment-person-only.md),
[slice-3/e-invoicing.md](../../specs/slice-3/e-invoicing.md) §9 (N65–N76),
[e-invoice-channel-seams.md](../../specs/e-invoice-channel-seams.md) (decisions 25 and 30; ES72, ES74, ES80; #339),
[slice-2/documents.md](../../specs/slice-2/documents.md) (D34–D39),
[slice-3/services.md](../../specs/slice-3/services.md) (J3, J68),
[slice-4/company-time-zone.md](../../specs/slice-4/company-time-zone.md) (Z2),
[slice-4/personal-data.md](../../specs/slice-4/personal-data.md) (decision 9),
[system-modules.md](../../specs/system-modules.md) §4,
[kernel-ids-audit.md](../../specs/kernel-ids-audit.md) (K7, K8, K11).
**ADRs:** [0005 finance setup, tax and setup packs](../../adr/0005-finance-setup-tax-and-setup-packs.md),
[0009 slice 1 polish](../../adr/0009-slice1-polish.md) (item 5: new pack content is a new pack version).
**Reference:** none (no commands or events of its own).

## Concepts

- **Pack code** `EE` (ISO 3166-1 alpha-2). A company whose country is `EE` is offered the Estonian rules; most
  party rules run only once the `EE` setup pack has been applied to the company (`AppliedSetupPackState`).
- **Module version** `1.0.0` (`EstonianLocalizationModule.ModuleVersion`, shown on the System and modules page) and
  **pack version** `14` (`EstonianSetup.Version`, the version of the setup pack content) are separate.
- **Registry code** (registrikood) — 8 digits. **VAT number** (KMKR) — `EE` and 9 digits.
- **KMD** — the monthly VAT return; **KMD INF** — its annex, part A (sales invoices) and part B (purchase
  invoices); **VD** — the EU sales list. **EMTA** — the tax authority, channel code `emta`.
- **e-arve** — the Estonian e-invoice standard 1.2; **RIK operator** — the e-invoice service, channel `ee-operator`.

## Streams and state

None of its own. It reads Finance state (company, tax categories, fiscal years, applied setup packs) and the tax
period status through `tax-returns.period-status`, for the period `TaxReturnVersions.PeriodOf` gives.

## Commands

None of its own. What it adds to core commands:

| Core command | What EE adds |
|---|---|
| `countrypack.apply` `EE` | the setup pack steps (below) |
| `customer.create/update/restore-version/propose-vat-treatment/accept-vat-treatment` and the vendor twins | validator: `localization.ee.eu-party-estonian-vat-number` (rule `eu-needs-foreign-vat-number`) when the party's resulting treatment is `eu` and its VAT number starts with `EE`; only when the pack is applied |
| party create/update (via `finance.party-numbers`) | `localization.ee.invalid-registration-number` (rule `ee-registry-code`): a party in `EE` with a registration number that is not 8 digits; `localization.ee.invalid-vat-number` (rule `ee-vat-number`): a number starting with `EE` that is not `EE` + 9 digits (`.`, `-`, `/` and spaces ignored). No check digits. A party in `EE` without a registration number (a person) passes. |
| `vat.file-return` / `vat.amend-return` (via the formats) | `localization.ee.kmd-registration-code-required` (the company has no registration number); `localization.ee.kmd-rate-not-in-version` (field `annexes`, rule `inf-tax-rate`, args `rate`, `documentNo`, `version`: an INF A row at a rate the period's KMD version does not know, no file written); for VD `localization.ee.vd-buyer-vat-number-required` and `localization.ee.vd-buyer-vat-number-invalid` (a buyer number without a two-letter prefix of another member state) |

## Setup pack and chart of accounts

`EstonianSetup.Pack` (pack `EE`, version 22), answered on `finance.setup-pack` and applied with `countrypack.apply`:

- **Accounts** — a short Estonian chart (Estonian names). Roles the code refers to (`EstonianAccounts`): cash 1000,
  bank 1020, receivables 1200 (no direct posting), input VAT 1310, inventory 1500 *Varud* (no direct posting from
  version 12), tax authority prepayment account 1350, payables
  2100 (no direct posting), output VAT 2410, self-assessed reverse-charge VAT 2411, revenue 3000, purchases 4000,
  rounding 4900, realised exchange gains/losses 3510/4510, unrealised 3520/4520; from version 13 shipped not invoiced
  1510 and goods received not invoiced (GRNI) 2110, both without direct posting.
- **VAT categories** (`EstonianTaxCategories`), with dated rates and tax point rules:
  `STANDARD` (20% from 2009-07-01, 22% from 2024-01-01, 24% from 2025-07-01), `ACCOMMODATION` (9%, 13% from
  2025-01-01), `REDUCED-9`, `PRESS` (9%, 5% from 2022-08-01, 9% from 2025; before version 20 the 5% row was from 2022-01-01), `ZERO`, `EXPORT`, `EU-GOODS` (tax point the
  15th of the following month or the document date), `EU-SERVICES` (reverse charge, invoice note
  "pöördmaksustamine"), `EXEMPT`, `OUTSIDE-SCOPE`, `RC-PURCHASE` and `RC-EU-GOODS` (self-assessed on 2411, deducted on
  1310). Normal categories book on 2410/1310.
- **Posting groups** — customer and vendor groups `DOMESTIC`, `EU`, `FOREIGN` (receivables 1200, payables 2100);
  product groups `SERVICES` and `GOODS`, both defaulting to `STANDARD`; general posting setup to revenue 3000 and
  purchases 4000.
- **Treatment mappings** — `eu`: sales `STANDARD`/`REDUCED-9`/`PRESS` → `EU-SERVICES` (services) or `EU-GOODS`
  (goods); purchases `STANDARD` → `RC-PURCHASE` or `RC-EU-GOODS`. `non-eu`: sales → `OUTSIDE-SCOPE` or `EXPORT`;
  purchased services → `RC-PURCHASE`. `ACCOMMODATION` is never mapped. One definition of these version-7 rows
  (`Version7MappingRows`) feeds both the base mapping steps and version 22's PRODUCTS steps. With inventory, version 22
  adds the PRODUCTS rows (the GOODS rows with the group changed): see below.
- **Number series** — `SI-`, `SC-`, `PI-`, `PC-`, `SQ-`, `PR-`, `PM-`, `GJ-`, `RV-`, `BP-`, `ST-` (stock documents,
  version 12), `PO-` (purchase orders, version 13), `GR-` (purchase receipts, version 13), `SO-` (sales orders, version 14), `SH-` (shipments, version
  14), `CA-` (cost adjustments, version 15), `PRT-` and `SRT-` (returns, version 16), and `C-`/`V-` with four digits.
- **Inventory (version 12, spec inventory, #140)** — the guarded step `account-update:1500:no-direct-posting`
  (`SetupPackBuilder.AccountUpdate`) turns an existing 1500 off direct posting only while it is still *Varud*, an
  asset, not blocked and named by no setup, and only while 4000 is usable (absent, or not blocked with direct posting);
  then `inventory-setup:GOODS` runs `inventory.set-posting-setup` GOODS → 1500 / 4000. That step runs only when 1500
  is pack-shaped (created by the pack now, unchanged and being updated, or already *Varud*, asset, not blocked, direct
  posting off and without uses) and 4000 is usable; it is skipped when the GOODS setup exists or the system has no
  inventory module (`InventorySlots.Registered`). So the upgrade always commits: it never sends a setup command that
  validation would refuse (review of PR #457, logged on #194). From version 12 the
  module answers `inventory.pack-setups` with GOODS → 1500 / 4000, so the inventory setup page warns
  `inventory.setup-not-applied` when the pack skipped it.
- **Orders (version 13, spec orders, #139)** — the step `order-setup:GOODS` runs `order.set-posting-setup` GOODS →
  GRNI 2110, shipped not invoiced 1510, cost of goods 4000, price difference 4000. It is skipped when the system has
  no orders module (`OrderSlots.Registered`), when the GOODS order setup exists, or unless 2110 and 1510 are held as
  the pack makes them (created now, or existing unblocked with the pack's name and category, without direct posting
  and named by no other module) and
  4000 is usable, so the upgrade always commits. Purchase receipts take the series `GR-` (the orders module's
  series `GR`), not `PR-`, which received payments use.
- **Sales orders (version 14, spec orders O2, #139)** — the series `SO-` (sales orders) and `SH-` (shipments), after
  `GR-`. Nothing else changes; the GOODS order setup of version 13 already names shipped not invoiced 1510 and cost of
  goods 4000.
- **Costing (version 15, spec costing, #141)** — the series `CA-` (`EstonianNumberSeries.CostAdjustment`, the inventory
  module's series `CA`) for the cost adjustment entries, after `SH-`. Nothing else changes.
- **Returns (version 16, spec orders O3, #139)** — the series `PRT-` (`EstonianNumberSeries.PurchaseReturn`, return
  shipments to vendors) and `SRT-` (`EstonianNumberSeries.SalesReturn`, return receipts from customers), after `CA-`.

- **Manufacturing and standard cost (version 17, spec manufacturing, #150)** — gated on inventory
  (`InventorySlots.Registered`): accounts finished goods 1530 (no direct posting), cost of products sold 4030,
  purchase price variances 4040 and standard revaluation 4060; the product group `PRODUCTS` (*Valmistooted*, tax
  default `STANDARD`) with general posting setup DOMESTIC × PRODUCTS → 3000 / 4030. Gated on manufacturing
  (`ManufacturingSlots.Registered`): WIP 1520 (no direct posting), production variances 4050, abnormal loss 4070 and
  capitalisation 4400. A new company gets the GOODS inventory setup complete with 4040 / 4060; on an upgrade the
  guarded step `inventory-setup-standard:GOODS` adds them only while GOODS is still 1500 / 4000 without them and both
  accounts are usable. Then `inventory-setup:PRODUCTS` (1530 / 4000 / 4040 / 4060), the series `SV-` (standard
  revaluation), `order-setup:PRODUCTS` (2110 / 1510 / 4030 / 4000), `manufacturing-setup:GOODS` and `:PRODUCTS` (WIP
  1520, the nine variances 4050, abnormal loss 4070), `manufacturing-settings` (applied labour and machine 4400), and
  the series `MO-` and `MP-` (production orders and postings, gated on manufacturing). Every step is skipped when its
  module is missing or its setup exists, so the upgrade always commits. `inventory.pack-setups` adds PRODUCTS from
  version 17.

- **Step kinds (#505, spec auto-pack-updates).** Every step is `Additive` except `account-update:1500:no-direct-posting`,
  `inventory-setup-standard:GOODS`, the rate rows of tax categories a company already has, and the later Modifying
  steps listed per version below, versions 18–20 and 22 (`Modifying`): the
  pack update worker adds the additive steps of a newer version by itself and leaves those for a person.
  `inventory-setup:GOODS` is additive but `Requires` the 1500 update, so it waits with it; the PRODUCTS tax default
  `Completes` the PRODUCTS group. The gated steps keep their kind, `Requires` and `Completes`. A company on version
  11 gets everything versions 12–17 add except those two steps, and the System modules page shows *Needs
  confirmation*. `inventory.pack-setups` now reads `SetupPacks.EffectiveVersion` (an automatic update that left nothing
  waiting counts) rather than the version applied in full.

The version history is in the `EstonianSetup.Version` comment (2 … 17). Other providers that give a company its
defaults: payment setup (`payments.pack-setup`: scheme `EE-731`, gains 3510, losses 4510), ledger setup
(`ledger.pack-setup`: 3520/4520 and, from version 19, the year-end result account 2990), default time zone `Europe/Tallinn` (`company.default-time-zone`, country `EE` only).

### Version 18 (manufacturing M2, #151)

- With inventory: account **4080 Valmistoodangu varude korrigeerimine** (expense, direct posting) and a guarded update
  of the PRODUCTS inventory setup to adjustment 4080 and revaluation 4080, only when PRODUCTS is exactly as version 17
  made it (1530 / 4000 / 4040 / 4060) or is made in the same apply.
- With manufacturing: the settings' capitalisation account 4400 (guarded: settings as version 17 made them, or none)
  and the GOODS consumption pair, `productionConsumptionAccount` 4000 (guarded: GOODS as version 17 made it, or none).
- The pack has 137 steps; a new company runs 106 of them in the inventory-only test kernel.

### Version 19 (year-end close, #71)

Spec [year-end close](../../specs/year-end-close.md) YE3, YE4, errata YEE20, YEE25 and YEE26. Villem approved releasing it on
5 Dec 2026 (#194).

- `EstonianAccounts.YearEndResult` = **2990 Aruandeaasta kasum** (equity, already in the chart since version 1).
- The ledger slot answers 3520 / 4520 / 2990, so a new company gets 2990 as its year-end result account with the
  ledger setup the pack makes (YE3).
- The step `ledger-setup:year-end-result-account` (kind `Modifying`, no `Requires`) runs `ledger-setup.set` with only
  `yearEndResultAccount` 2990, so the unrealised accounts stay. It is skipped when the system has no ledger module
  (`ledger.registered`), the company has no ledger setup yet (the slot gives it 2990), the setup already names a
  result account (a pack never overwrites one the company chose), or `ledger-setup.set` would refuse 2990 (not
  equity, blocked, not directly postable or a control account). As a
  modifying step the automatic pack update holds it until an admin applies the pack (YE4).
- The pack has 138 steps; a new company still runs 106 in the inventory-only test kernel (the new step is skipped).

### Version 20 (press rate date, #499)

Spec [vat-returns-history](../../specs/vat-returns-history.md) "EE pack v20", decisions E5–E8, scenarios PP1–PP11.
Villem approved releasing it on 5 Dec 2026 (#194).

- `PRESS` is 9% from 2009-01-01, **5% from 2022-08-01**, 9% from 2025-01-01 (KMS: press publications 5% from 1 Aug
  2022 to 31 Dec 2024). A new company gets this table with the category.
- The builder's rate-row step `tax-rate:PRESS:2022-08-01` takes the place of versions 1–19's
  `tax-rate:PRESS:2022-01-01` (after the 2009 row, before the 2025 row).
- The last step of the pack, `tax-rate-correction:PRESS:2022-01-01` (kind `Modifying`, `Requires`
  `tax-rate:PRESS:2022-08-01`, no `Completes`), runs `tax.set-rate` PRESS 2022-01-01 9. It runs only while PRESS has a
  row from 2022-01-01 at exactly 5% (as versions 1–19 made it); it is skipped when PRESS does not exist, has no such
  row (every company created on version 20), or the tenant changed that row's rate (the pack never overwrites it).
- Both steps change the PRESS category the company already has, so both are `Modifying`: the automatic pack update
  holds them (`countrypack.additions-applied` 20 from 19, `Added` empty, `Held` both) until an admin applies the pack.
  After the apply the company's rows are 9% 2009-01-01, 9% 2022-01-01, 5% 2022-08-01, 9% 2025-01-01: the same rate on
  every date as a company created on version 20.
- Posted documents keep the rate they were posted with; nothing is reposted, and no notice is raised for a posted
  2022 PRESS document at 5% (E7; ruling on open question E-Q5).
- The pack has 139 steps; a new company still runs 106 in the inventory-only test kernel (both new steps are skipped).

### Version 21 (planning proposal sets, #492)

Spec [planning](../../specs/planning.md) P3: a proposal set draws its number from series `PLN`.

- After version 20's last step, the number series `PLN` (prefix `PLN-`, not gapless), gated on the planning module:
  the pack names the slot `planning.registered` by name only (Planning provides it), so the localization takes no
  reference to Planning, and without the module the step counts as done.
- It adds a record the company does not have, so the automatic pack update adds it (`Added`), as the other gated
  module series. The pack has 140 steps.

### Version 22 (EU and non-EU VAT for products, #599)

Spec [ee-products-vat-mapping](../../specs/ee-products-vat-mapping.md), Option A (Villem, 9 Dec 2026: Option A,
modifying, RC-EU-GOODS for EU purchases, guarded update). PRODUCTS behaves exactly like GOODS for VAT (KMS §2(1)).

- In the inventory-gated step, after DOMESTIC × PRODUCTS: the general posting setups
  `general-posting-setup:EU:PRODUCTS` and `general-posting-setup:FOREIGN:PRODUCTS` → revenue 3000 / purchases 4030,
  kind `Additive` (skipped when the company has one; it keeps its own). The automatic update adds them at once.
- Then `tax-treatment-mapping-products:eu` and `tax-treatment-mapping-products:non-eu`, kind `Modifying`, no `Requires`
  or `Completes`, each sending `tax.set-treatment-mapping` with the **whole version-22 table**: version 7's rows in
  their order, then the PRODUCTS rows (`eu`: sales `STANDARD`/`REDUCED-9`/`PRESS` → `EU-GOODS`, purchase `STANDARD` →
  `RC-EU-GOODS`, 8 → 12 rows; `non-eu`: sales `STANDARD`/`REDUCED-9`/`PRESS` → `EXPORT`, 7 → 10 rows). Purchases of
  PRODUCTS from outside the EU stay unmapped (import VAT is on the customs declaration).
- Guard (`ProductsMappingSkipped`, inside the inventory gate): the step runs only when the mapping is exactly version
  7's rows in their order (compared as the ordered row sequence), or there is none yet (a new company: the base step
  makes version 7's table in the same apply, so the mapping gets version 1 then version 2). It is skipped (complete)
  when the mapping already is the version-22 table, and skipped when the company changed its mapping in any other way:
  the pack never overwrites a company's own mapping; that company maps PRODUCTS itself. Without the inventory module
  (no PRODUCTS group) both steps and both setups are skipped, and the update completes.
- The automatic pack update holds the mapping steps until a person applies the pack (`Held`); until then a PRODUCTS
  line to an `eu` or `non-eu` party without a category is still refused `tax.no-treatment-mapping`. Posted documents
  keep their categories.
- The pack has 144 steps; a new company in the inventory-only test kernel runs 110 (all four new steps run).

## Holidays and reference numbers

- `EstonianHolidays` on `finance.public-holidays` for holiday set `EE`: 1 Jan, 24 Feb, Good Friday, Easter Sunday,
  1 May, Pentecost (Easter + 49), 23 and 24 Jun, 20 Aug, 24–26 Dec, with Estonian names; years 1583–9999.
- `EstonianReferenceNumber` on `payments.reference-schemes`, code `EE-731`: base = the document number's digits
  without leading zeros (1–19 digits), plus a 7-3-1 check digit (`SI-1` → `13`). Validation refuses non-digits and
  more than 20 digits.

## Party numbers and VAT numbers

- `EstonianPartyNumbers.Provider` on `finance.party-numbers` (format checks above).
- `EstonianPartyNumbers.FormProvider` on `finance.party-registration-number`: a party in `EE` or without a country is
  stored in compact form (`RegistrationNumbers.Compact`); foreign parties pass through.
- `EstonianPartyVatNumbers` validators (above): an `EE` VAT number makes a party domestic, so it cannot be `eu`. An
  acceptance re-checks the pending treatment against the party as it is now.
- A party's treatment from its VAT prefix comes from Localization.EU (`EuVatNumbers`), not from here.

## VAT returns: KMD with INF A/B, and VD

Offered on `tax-returns.definitions` to a company whose country is `EE` (`EstonianVatReturnProviders`):

**KMD** (`KmdReturn`, code `KMD`, monthly from 2024-01-01, due the 20th of the next month, nil returns required) in
three versions of one return, each following its period's official form (`KmdReturn.Definitions`, oldest first):

| Version | Periods | Format | Rows |
|---|---|---|---|
| KMD4 (`Kmd4Definition`) | 01.2024–12.2024 | `kmd4` | 26: row 1 at 22 %, 1¹ 20 %, 2 9 %, 2¹ 5 %; box 4 = 1×0.22 + 1¹×0.20 + 2×0.09 + 2¹×0.05 |
| KMD5 (`Kmd5Definition`) | 01.2025–06.2025 (`Kmd5From`) | `kmd5` | 27: KMD4 plus 2² at 13 % after 2¹; box 4 adds 2²×0.13 |
| KMD6 (`Definition`) | from 07.2025 (`Kmd6From`) | `kmd6` | 28, below |

KMD4 and KMD5 take every other row, rule and label, the annexes, the due rule and the settlement from KMD6. A
reverse-charged purchase is self-assessed on the 22 % row (row 1 in KMD4 and KMD5, 1² in KMD6). KMD6's 28 boxes with
English and Estonian labels:

| Boxes | Rule |
|---|---|
| 1, 1¹, 1², 2, 2¹, 2² | base of normal sales and of reverse-charged purchases at 24, 20, 22, 9, 5, 13 % |
| 3 | base of zero-rated, reverse-charge and outside-scope sales |
| 3.1 / 3.1.1 | `EU-GOODS` + `EU-SERVICES` sales / `EU-GOODS` sales |
| 3.2 | `EXPORT` sales |
| 4 | formula: Σ box × rate |
| 5 | tax of normal and reverse-charge purchases |
| 6 / 6.1 | base of `RC-EU-GOODS` purchases and of `RC-PURCHASE` from `eu` parties / `RC-EU-GOODS` |
| 7 | base of `RC-PURCHASE` from parties that are not `eu` |
| 8 | exempt sales |
| 12 / 13 | formula 4 + 10 − 5 − 11, positive part / negative part |
| 3.2.1, 4¹, 5.1–5.4, 7.1, 9, 10, 11 | no rule (always 0) |

Annexes: `INF-A` (sales, normal treatment, base, one row per document and rate, mixed-document code `03`) and `INF-B`
(purchases, normal treatment, tax, one row per document). Both: threshold 1000, registration pattern `^[0-9]{8}$`,
`RegistrationForm.Compact`, `MissingIdentifier.Confirm`, `InternalPairs.Omit`.

**VD** (`VdReturn`, code `VD`, one definition, monthly from 2024-01-01, format `vd-xml`, due the 20th, `NilReturnRequired: false`).
Boxes `GOODS` (`EU-GOODS` base), `TRIANGULAR` (no rule), `SERVICES` (`EU-SERVICES` base); one per-party annex
`VD-BUYERS` with the same three columns. VD has no settlement.

**Formats** (`tax-returns.format`):

- `Kmd4Format` (`kmd4`), `Kmd5Format` (`kmd5`), `Kmd6Format` (`kmd6`), all written by the one writer `KmdXml`:
  root `vatDeclaration` without namespace; `taxPayerRegCode`, `year`, `month`, `declarationType` 1, `version`
  `KMD4`/`KMD5`/`KMD6`; `declarationBody` with `noSales`/`noPurchases` flags and one element per non-zero box in XSD
  order (`BodyElements` per version: KMD4 maps 1 → `transactions22`, 1¹ → `transactions20`, 2 → `transactions9`,
  2¹ → `transactions5`; KMD5 adds 2² → `transactions13`; from box 3 on all share KMD6's map; boxes 4, 4¹, 12, 13 are
  not written); `salesAnnex/saleLine` and `purchasesAnnex/purchaseLine`. Two decimals, UTF-8 without BOM, LF,
  two-space indentation. File `KMD-{regcode}-{yyyy-MM}.xml`. An INF A row at a rate the version does not know (KMD4:
  22, 20, 9, 5; KMD5: adds 13; KMD6: 24, 22, 20, 13, 9, 5) writes no file: `localization.ee.kmd-rate-not-in-version`.
- `VdXmlFormat` (`vd-xml`, provisional: the authority's VD format is not checked yet): root `vdDeclaration`, one
  `salesLine` per buyer with `buyerVatNumber` and non-zero `goodsSum`/`triangularSum`/`servicesSum`. File
  `VD-{regcode}-{yyyy-MM}.xml`.

**Settlement** (`tax-returns.settlement`, KMD only): authority 1350, rounding 4900, payable = box 12 − box 13.
Reconciliation rules: `output-vat` (box 4 against 2410 and 2411, sign −1) and `input-vat` (box 5 against 1310,
sign +1).

**Late purchase invoices** (`finance.tax-reporting-date`, `LatePurchaseInvoices`): a purchase invoice line (not a
credit memo) whose tax point is in a filed KMD month and whose posting date is in a later month that is not filed is
reported in the posting month. Reverse-charge lines never move (they raise an amendment of their filed month); a line
whose category is not found keeps its tax point; when both months are filed the line keeps its tax point. A KMD month
before the company's effective first period (`TaxReturnStarts.Effective`) counts as filed: a line dated there moves to
an open posting month, and otherwise keeps its tax point (spec vat-returns-history decision 16).

**KMD correction deadline** (`tax-returns.period-warnings`, `KmdCorrectionDeadlineWarnings`; EMTA rule KMD2, spec
[vat-returns-history](../../specs/vat-returns-history.md) "EE pack v20", decisions E1, E3, E4, scenarios KD1–KD9; #498):
a KMD return can be corrected electronically until 20 July of the year after the period's year
(`KmdReturn.CorrectionDeadline(periodStart)`; `CorrectionDeadlinePassed(periodStart, today)` is `today` after it; both
pure). For an `EE` company the period's preview read adds one warning `localization.ee.kmd-correction-deadline-passed`
(field `channel`, rule `kmd-correction-deadline`, args `returnCode`, `periodStart`, `year`, `deadline`, suggestion
`vat.amend-return`, its reason says to file by hand with channel `manual`; no `confirmKey`) when the definition is `KMD` (any version), the next step is
`Amend` and today is after the deadline. 20 July itself is still in time. Never on `File` or `None`, never on VD. The
commands have no clock, so `vat.amend-return`, its simulation and `period.close` neither refuse nor warn; the `emta`
channel is still offered (EMTA itself refuses the late electronic correction; the local fake has no clock and accepts).

**Legacy first period** (`tax-returns.legacy-first-period`, `LegacyFirstPeriods`): for an `EE` company that recorded no
first period (created before #495), KMD and VD answer 2025-07-01 (`KmdReturn.Kmd6From`), so existing companies get no
new due periods; a person moves it with `vat.set-first-period`.

The VAT returns view gets the keywords `kmd`, `vd`, `eu sales list` / `ühendusesisene käive`.

## Annual report: `EE-ANNUAL` and the `ee-xbrl` file

The reporting module computes the report, its checks and the reads ([Modules.Reporting](Modules.Reporting.md)); the
localization supplies data and the file format (`EstonianAnnualReport.cs`, spec
[annual-report](../../specs/annual-report.md) §6). Nothing here is a setup pack step, so the pack version does not change.

**Definition** (`EstonianAnnualReport.Version2026` on `reporting.annual-report-definitions`): code `EE-ANNUAL`
(*Majandusaasta aruanne (osaühing)*), one version from 2026-01-01, taxonomy `et-gaap 2026-01-01`, for a private limited
company only.

- It is offered to a company whose country is `EE`, as KMD, whether or not the pack is applied.
- Statements `BS` (Balance sheet / Bilanss, 38 lines) and `IS` (Income statement / Kasumiaruanne, scheme 1, 22 lines),
  60 lines in all, each with an `et-gaap:` element and no dimension members. Assets have the debit sign, every other
  line the credit sign, so costs, unpaid capital and own shares are negative and every total is a plain sum.
- `ASSETS`, `LIAB_EQUITY` and `PROFIT` are required: written even when zero.
- Checks `balance-sheet-balances` (`ASSETS` = `LIAB_EQUITY`) and `result-matches` (`YEAR_RESULT` = `PROFIT`). The
  taxonomy has no relation for either, so only these checks find such an error.
- The default mapping covers every account of the chart by number ranges. The first match wins, so the exchange
  difference accounts 3510, 3520 (`OTHER_INCOME`) and 4510, 4520 (`OTHER_EXPENSES`) come before the ranges of
  `OTHER_FINANCE`. 2990 feeds `RETAINED`. 1350 feeds `ST_RECEIVABLES`; a company that owes tax there remaps it to
  `ST_PAYABLES` with `annual-report.set-mapping`.

**Format** (`EstonianAnnualReportFormat`, `ee-xbrl` on `reporting.annual-report-format`): an XBRL instance written with
the core's `XbrlInstanceWriter`: the schema reference and namespace of et-gaap 2026, the company's registry code
(trimmed) as entity identifier, and the facts of `AnnualReportXbrl.Facts`. File name
`aastaaruanne-{registrikood}-{yyyy}.{extension}`, where `{yyyy}` is the calendar year in which the fiscal year ends.

**As shipped it writes no file.** The entity identifier scheme, the media type and the extension the register's portal
expects are not known (E6). They are the format's constructor argument (`EstonianAnnualReportPortalValues`), null in the
module; no setting or command supplies them. The statements are shown all the same. The format reports every error that
applies:

| Error | Field, rule | When |
|---|---|---|
| `localization.ee.annual-report-registry-code-required` | `registrationNumber`, `registry-code-required` | the company has no registration number, or an empty or blank one; suggests `company.set-details` |
| `localization.ee.annual-report-registry-code-invalid` | `registrationNumber`, `registry-code-valid` | any other number that is not 8 digits (spaces around it are ignored); suggests `company.set-details` |
| `localization.ee.annual-report-format-unconfirmed` | `definition`, `format-confirmed` | a portal value is not confirmed: none are given, or one is empty or blank; arg `missing` names each missing one of `entity-scheme`, `media-type`, `extension`, in that order, separated by a comma and a space (as shipped, all three) |
| `localization.ee.annual-report-year-before-taxonomy` | `fiscalYearStart`, `taxonomy-period` | the fiscal year starts before 2025-01-01; args `start`, `first`. The prior column's year does not count |

**Conformance.** `tests/NewDay.Conformance.EE.Tests` validates the files with Arelle 2.49.0, in a container without a
network, against the official et-gaap 2026 package. The package (EUPL 1.1) is committed there unmodified, is in no
product project or image, and is listed in the test data section of `THIRD-PARTY-NOTICES.md`. Full CI runs these tests;
fast CI does not for a change here, so run `tools/annual-report-conformance.sh` after changing the definition or the
format. They use test values for the portal and say nothing about what it accepts.

## EMTA filing and its local fake

The `tax-returns.channels` provider adds `emta` (electronic, formats `kmd4`, `kmd5`, `kmd6` and `vd-xml`) for an `EE` company. There
is no real EMTA client. `LocalEmtaFilingChannel` (`ITaxFilingChannel`, code `emta`) is the only implementation; the
server registers it in Development and Testing, or with `TaxFiling:UseLocalAuthority=true`
(`Distribution.TaxFilingChannels`). Elsewhere no implementation is registered, so a filing through `emta` is recorded
as failed with `channel-unavailable`.

The fake, without network:

- parses the file with DTDs prohibited; not XML or a wrong root → rejected `not-a-declaration`;
- KMD: `version` must be the period's (`KMD4` in 2024, `KMD5` in 01–06.2025, `KMD6` from 07.2025) and the period from
  2024-01 on, else problem `version`; a `transactions24` element before 07.2025 or `transactions13` before 01.2025 is
  problem `element`; a `saleLine/taxRate` not on the period's list is problem `tax-rate`;
- `taxPayerRegCode` must equal the filer's registration number (`tax-payer-code`); `year`/`month` the period
  (`period`);
- accepted → reference `LOCAL-` + the first 12 hex digits of the file hash;
- remembers each answer by submission id and file hash for the life of the instance and answers `FindAsync` from
  that memory only (a restarted server's fake knows nothing).

## E-invoicing

Registered as an `IEInvoiceProviderSource` (`e-invoicing.providers`):

- `EArveFormat` (`e-arve-1.2`): `E_Invoice` with one `Invoice`, header and footer; PDF not embedded. Credit notes are
  type `CRE` with negative amounts and quantities, TotalToPay 0.00 and `Payable` NO. VAT blocks: `TAX` (taxable, any
  rate), `TAXEX` (exempt); outside-scope is written as `TAX` 0% with reference `KMS15-4-1`; `NOTTAX` is read, never
  written. Validation: `E-ARVE-01` (seller registry code), `E-ARVE-02` (no payment account, field
  `invoice.paymentAccounts`, suggestion `company.set-details`), `E-ARVE-03` (the buyer has no registry code, or one of
  spaces only; suggestion `customer.update`), `E-ARVE-04` (a registry or VAT number of either party is over 15
  characters without spaces; suggestion `company.set-details` for the seller's, `customer.update` for the buyer's),
  `E-ARVE-06` (the currency is not three capital letters A–Z), `E-ARVE-07` (the invoice number is over 100 characters,
  or has a character that `PaymentDescription` does not take, outside U+0020 to U+00FF and Š š Ž ž; or a credit note's
  credited invoice number is over 20), `E-ARVE-XML-TEXT`; all are `e-invoice.business-rule` on their
  field, every broken rule is reported, and `Serialize` still writes a model that breaks one (`@regNumber` is then the
  buyer's VAT number, or empty). Parsing refuses DTDs and files with more than one invoice, and reads a credit note's
  quantity with the sign of its line's amount, whatever the sender wrote (positive when the amount is 0).
- **The fields, cuts and roundings of decisions 31 to 33** (spec e-invoice-channel-seams, ES72 to ES76c, #963). Only the
  file changes: the model in `e-invoice.send-requested` and the printed invoice keep what they have.
  - Written in addition: `Header/AppId` `NewDay` between `FileId` and `Version`; `RowNo`, the line's place from 1, first
    in each `ItemEntry`; the invoice's `Currency` after `VATSum` in each block of `InvoiceSumGroup` (a line's `VAT` has
    none); `PaymentDescription` "Arve {number}" or "Kreeditarve {number}", never cut; `PayToBIC` after `PayToName` when
    the first account has a BIC; and on a credit note `PaymentTotalSum` is its total, negative.
  - `Invoice/@invoiceId` is the id the channel gave the document, else the invoice number. `InvoiceNumber`, `PaymentId` and
    `PaymentDescription` always have the number, and that is what is read back (decision 27, ES61). `Header/Test`, the first
    element of the header, is `YES` for a channel in `test` and `NO` in `live`, and is left out for `local` (decision 28, ES63).
    [Modules.EInvoicing](Modules.EInvoicing.md) says where both come from (#84).
  - The payment reference is written as `PaymentRefId` and as `InvoiceInformation/PaymentReferenceNumber` (between
    `InvoiceNumber` and `InvoiceDate`) only when it is 1 to 20 digits, spaces at the ends not counted or written;
    otherwise in neither place (the PDF still shows it).
  - Party names and `PayerName` are cut to 100 characters, `PayToName` to 70, item descriptions and notes to 500, with
    `EInvoiceText.Cut`, never leaving half a character. Registry and VAT numbers are written without spaces, also in
    `@regNumber` and `@sellerRegnumber`.
  - `ItemAmount` and `ItemPrice` are rounded to 4 decimals, half away from zero; a credit note's `ItemAmount` has the
    sign of its amounts, so quantity × price is the line's sum. `ItemSum`, the VAT and every total are the invoice's
    own and are not recomputed (ES76c).
- The address and the account as the official e-arve 1.2 schema requires them (spec e-invoice-channel-seams, #339);
  what can still break the schema is under [Known limits](#known-limits-and-follow-ups):
  - **Address (decision 25).** A party's `ContactData/LegalAddress` (`PostalAddress1`, `City`, `PostalCode` when
    known, `Country`, in the schema's order) is written only when both its street and its city are known; a blank one
    is not known. Otherwise the party has no `ContactData` at all: no city is invented and nothing is refused (the PDF
    still shows the address). Each party is judged alone. The buyer has one when its customer has a street and a city in
    their own fields (#503); a customer with one address text, or without a street, has none. The seller has none yet: the
    issue snapshot keeps its address as one line. A file read back has the addresses that were written, so a received one
    still breaks BR-08 (the seller), and BR-10 when the buyer has none, and needs attention.
  - **Address lengths (decision 32, ES76b, #900).** In the file, `PostalAddress1` and `City` are cut to 100 characters
    and `PostalCode` to 10, for either party, with `EInvoiceText.Cut`
    ([Modules.EInvoicing](Modules.EInvoicing.md)). A character of two halves at the limit is left out whole. Only the
    file is cut: the model in `e-invoice.send-requested` and the printed invoice keep the full address
    (`EArveAddressLengthTests`).
  - **Account (decision 30).** `PayToAccount`, which the schema requires, is the first payment account and comes right
    before `PayToName`, on credit notes too: the core gives a credit note the seller's accounts like an invoice
    ([Modules.EInvoicing](Modules.EInvoicing.md)). A model without any account is refused with `E-ARVE-02`, so
    `e-invoice.send` is refused and an automatic send records the refusal.
- `EstonianOperator.Info`: channel `ee-operator`, carries `e-arve-1.2`, sends and receives, 10 MB message limit, environment
  `local` (the stand-in operator; `EInvoiceChannelInfo.Environment` has no default since #971, so the module says it).
  A later module that connects this channel to an operator describes it again with its own environment, and that description
  counts ([ADR 0066](../../adr/0066-connected-channel-names-its-environment.md)).
  `LocalOperatorChannel` is its in-memory stand-in (receiver register, a mailbox per tenant and registry code,
  "already sent" for a repeated message key); the server uses it in Development or with
  `EInvoicing:UseLocalOperator=true`. The channel `Onboards`: the stand-in agrees to every connect and disconnect
  (`IEInvoiceOnboarding`), keeps nothing of it, and sends and receives without. It starts with the demo company and its customers registered as receivers.
- Slot answers: `e-invoicing.vat-code` (`EU-GOODS` → K / VATEX-EU-IC, `EXPORT` → G / VATEX-EU-G, `EU-SERVICES` → AE /
  VATEX-EU-AE), `e-invoicing.electronic-address` (an `EE` party with a registration number → scheme `0191` and the
  number), `e-invoicing.purchase-tax-category` (received S 24/22 → `STANDARD`, S 13 → `ACCOMMODATION`, S 9 →
  `REDUCED-9`, Z → `ZERO`, E → `EXEMPT`, AE → `RC-PURCHASE`, K → `RC-EU-GOODS`).

## Document templates

`EstonianDocumentTemplates` (an `ISystemTemplateSource`, country `EE`, the version of the core layout,
`SalesDocumentLayout.Version`, 2 since #503): `ee.sales-invoice.et`,
`ee.sales-invoice.en`, `ee.sales-credit-memo.et`, `ee.sales-credit-memo.en`. They use the core
`SalesDocumentLayout` with Estonian or English labels (registrikood, KMKR, viitenumber, kreeditarve); drafts print
"MUSTAND / DRAFT". Golden files: `tests/NewDay.Localization.EE.Tests/Golden/`.

## Retention

`EstonianRetention` answers the exclusive slot `person-data.retention`: a record is kept seven years after the end of
the financial year that holds it (the company's opened fiscal year containing the date, else the year its fiscal-year
start gives). It answers only for a company whose country is `EE` (the company's country decides, not whether the
Estonian pack was applied); for any other company it throws `MissingProviderException`, so the caller gets
`kernel.no-provider` as when no provider is installed ([personal data PD83–PD84](../../specs/slice-4/personal-data.md), #451).
The slot stays exclusive: a second country's retention needs a per-country or chained slot.

## Demo company

`EstonianDemoCompany` builds the plans the server's `DemoCompanySeed` runs for the dev tenant (Development and
Testing; Staging only with `Seed:DemoData=true`): company "Demo OÜ" (registration 12345678, EUR, country `EE`) with
its fiscal year and the `EE` pack; three Estonian customers and a USD rate; two vendors (domestic, and an EU software
vendor); their VAT treatments; the `EU` pack; the current-pack upgrade (`countrypack.apply` with an id derived from the
pack version, so each new version applies once); e-invoicing through `ee-operator` and `e-arve-1.2`; a projects demo
(calendar STANDARD with Estonian holidays, two resources, WIP accounts 1250 and 3050, one project). Plan and command
ids are `DerivedIds.For(tenant, …)`; each plan's `LegacyId` is the older tenant-less id, so a database seeded before
#254 sees a duplicate. A later run is a duplicate; `SeededByAnEarlierVersion` recognises a plan whose ids an earlier
version already used.

## Extension points

Filled (as declared on the System and modules page): `finance.setup-pack`, `finance.public-holidays`,
`payments.reference`, `tax-returns.vat-return`, `tax-returns.filing-channel`, `e-invoicing.format`. Slots answered,
in addition to those above: `payments.pack-setup`, `ledger.pack-setup`, `company.default-time-zone`,
`finance.party-numbers`, `finance.party-registration-number`, `finance.tax-reporting-date`, `tax-returns.definitions`,
`tax-returns.format`, `tax-returns.channels`, `tax-returns.settlement`, `tax-returns.legacy-first-period`,
`tax-returns.period-warnings`, `e-invoicing.vat-code`,
`e-invoicing.electronic-address`, `e-invoicing.purchase-tax-category`, `reporting.annual-report-definitions`,
`reporting.annual-report-format`, `person-data.retention`,
`inventory.pack-setups`. Declares none.

## Workers and integrations

None of its own. Its channels run in the core workers: `LocalEmtaFilingChannel` in the tax filing worker
([Modules.TaxReturns](Modules.TaxReturns.md)), `LocalOperatorChannel` in the e-invoice workers. Both are local fakes;
there is no real EMTA, RIK operator, business register or X-tee client.

## Pack fingerprint and versioning

`EstonianPackFingerprintTests` pins a SHA-256 fingerprint of the pack's steps (key, contract name, command with a
fixed id, as canonical JSON) for every version up to the current one (22). `EstonianPackHistory.At(21)` is the current pack without
version 22's four keys and hashes to the released `[21]` pin. `EstonianPackHistory.At(19)` rebuilds version 19 from the current
pack (v20's two keys removed, PRESS's table back to 5% from 2022-01-01) and hashes to the released `[19]` pin. Changing pack content without raising
`EstonianSetup.Version` fails CI. Command members left at their declared default are left out of the fingerprint, so
a new optional member does not force a new version; every such member and its default is pinned in
`LeftOutAtDefault`, so a changed default also fails. A company already on the current version refuses a second apply
with `countrypack.already-applied`.

## Invariants

| Invariant | Proved by |
|---|---|
| Pack content changes only with a new pack version | `EstonianPackFingerprintTests`, `EstonianPackTests`, `EstonianPackHeadroomTests` |
| KMD4, KMD5 and KMD6 rows, files, rate checks and the fake's version checks | `TaxReturns.Tests/Estonia/History/KmdVersionTests`, `KmdHistoryTests`, `KmdHistoryPropertyTests`, `EstonianFirstPeriodTests`, `Golden/kmd` |
| KMD boxes, INF rows and the KMD6 file match the golden files | `TaxReturns.Tests/Estonia/KmdReturnTests`, `Golden/kmd`, `Golden/vd`, `VatReturnsWeb/VdReturnTests` |
| Only reverse-charge late purchase lines stay at their tax point and raise the amendment | `Estonia/LatePurchasePropertyTests` |
| The fake accepts only the company's declaration of the period; a restart records its remembered answer | `Estonia/LocalEmtaChannelTests` (K54, K55), `FilingRestartTests` (DF26, DF27) |
| The KMD correction deadline is 20 July of the next year; only a KMD amendment past it warns, and only on the read | `TaxReturns.Tests/Estonia/History/KmdCorrectionDeadlineTests` (KD1–KD9) |
| PRESS after the v20 apply has the rate of a new v20 company on every day; the tenant's own rows are never overwritten | `PackHistory/EstonianPressRateTests` (PP1–PP8), `EstonianAutoUpdatePropertyTests` (PP10), `TaxReturns.Tests/Estonia/History/PressRatePostingTests` (PP3, PP9) |
| `EE-ANNUAL` is the spec's 60 lines with their elements, signs, labels, formulas and default mapping | `AnnualReports/EeAnnualReportDefinitionTests` (EE14), `EeAnnualReportFileTests` (EE15), `EeAnnualReportTests` (EE16) |
| Random balanced books on the chart reach their default lines, both checks hold, and closing the year does not change the file | `AnnualReports/EeAnnualReportPropertyTests` (AR100–AR102) |
| As shipped the annual report has no file; the format reports every error that applies | `AnnualReports/EeAnnualReportTests` (EE4, EE12, EE13), `EeAnnualReportFileTests`, `EeAnnualReportRouteTests` |
| The file is valid against et-gaap 2026 with its calculation relations | `Conformance.EE.Tests` (EE20–EE22) |
| KMD settles to 1350 within rounding | `Settlement/KmdSettlementTests` |
| INF leaves out internal correction pairs | `AnnexInternalPairs/KmdInternalPairsTests` |
| e-arve round-trips and refuses hostile input | `EArveTests`, `EstonianEInvoicingTests`, `EstonianOperatorTests`, `EstonianPoisonTests` |
| An address without a street or a city is never written; every other field round-trips (decision 25); credit notes carry `PayToAccount`, no account is E-ARVE-02, which suggests `company.set-details` (decision 30) | `EArveAddressTests`, `EArveBuyerAddressTests` (from the customer's record to the received invoice), `EArveAccountTests`, Modules.EInvoicing `EArveAccountSendTests` |
| In the file a party's street and city are cut to 100 characters and its post code to 10, never leaving half a character; the model and the printed invoice keep the full address (ES76b, #900) | `EArveAddressLengthTests` |
| Names, descriptions, notes and `PayToName` are cut; quantities and prices have 4 decimals and never move a total by a cent; a payment reference that is not 1 to 20 digits is left out; the fields of decision 33; E-ARVE-03, 04, 06 and 07 on their fields; a credit note's quantities are negative in the file and read with the sign of their amounts (decisions 31 to 33, ES72 to ES76c, #963) | `EArveFieldTests`, `EArveTests` (N66, N67, N68a) |
| The channel's id and the test mark change nothing else in the file, which reads back the same (decisions 27 and 28) | `EArveDocumentIdTests` |
| The whole e-arve file of the ES80 models (among them an invoice and a credit note at ES76's limits), and of a posted invoice and its credit memo as sent, is valid against the official e-arve 1.2 XSD (only when `NEWDAY_EARVE_XSD` names a copy; the cases under Known limits are not) | `EArveSchemaTests`, `EArveTests.Optional_outside_scope_and_mixed_invoices_validate_against_the_official_XSD`, `EstonianEInvoicingTests.ES80_the_e_arve_files_sent_for_a_posted_invoice_and_its_credit_memo_are_valid_against_the_official_schema` |
| Templates print what the law requires | `EstonianDocumentTemplateTests`, `EstonianPdfATests` |
| Party number and VAT-number rules | `EstonianPartyNumberTests`, Sales/Purchasing `VatTreatmentPersonOnlyTests` |
| Demo seed is idempotent per tenant | `EstonianDemoCompanyTests`, `EstonianDemoCompanyTenantIdTests`, `EstonianDemoDataTests`, `EstonianDemoTreatmentsTests` |

## Known limits and follow-ups

- No real EMTA, RIK e-invoice operator, business register or X-tee integration; local fakes only.
- The VD file format is provisional (spec vat-returns-web open question 1); the triangular box has no rule (open
  question 4).
- KMD boxes 3.2.1, 4¹, 5.1–5.4, 7.1, 9, 10 and 11 have no rule; the KMD6 elements `selfSupply20`, `selfSupply9`,
  `numberOfCars`, `numberOfCarsPartial` are not written.
- The annual report file waits for the portal's values (E6); until then a person enters the figures in the portal's
  forms. Only a private limited company's primary statements are covered: no other legal form (E10), no notes, cash flow
  or statement of changes in equity.
- Registry codes and VAT numbers are checked for format only, not check digits (parties open question 2).
- The official e-arve 1.2 XSD is not committed (its header says "License rules: no"). `EArveSchema` (tests) pins its
  address and SHA-256 and reads it with DTDs prohibited and no resolver. The schema tests are skipped unless
  `NEWDAY_EARVE_XSD` names a local copy, and fail instead of skipping when `NEWDAY_REQUIRE_SCHEMAS=1`. CI's
  `NewDay.Localization.EE.Tests` job (`.github/workflows/ci.yml`) downloads that file, checks its SHA-256 and sets both;
  a local run without a copy skips them.
- A document posted to a customer without a registry code, for example a person, cannot be sent in e-arve (`E-ARVE-03`):
  the file's `regNumber` must be one. Like the seller's account, the buyer's code comes from the snapshot frozen at
  posting, so only documents posted after `customer.update` gives the code carry it.
- A document posted while the company details named no bank account cannot be sent in e-arve, not even after the
  account is added: the e-invoice is built from the seller snapshot frozen at posting (spec documents-as-posted), so
  `E-ARVE-02` stays. Only documents posted after `company.set-details` names the account carry it.
- e-arve files carry no `LegalAddress` for the seller, whose address the issue snapshot keeps as one line, nor for a buyer
  without a street and a city of its own (decision 25). The seller's is the next step of that decision.
- Accounts and BICs are written as the model has them; the schema wants an account in capitals and digits without
  spaces. Bank accounts are stored that way, but nothing normalises or refuses others yet (E-ARVE-05, #841).

## Estonian list order (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md) (LV90–LV101). `EstonianCollation` (name `et`) orders by the Estonian alphabet, CLDR `et` at primary
strength: A … S Š Z Ž T U V W Õ Ä Ö Ü X Y, case ignored; a marked letter outside the alphabet (é, ç, å) as its base
letter; space, digits and ASCII below `A` before the letters, any other character after them, both by code point. The
key is built from the alphabet (NFC, upper-cased invariant, cut at `ListKeys.MaxText`; each letter becomes `'A' + place`,
characters below `A` stay, any other character becomes `~` plus itself), never from ICU collation, so it is the same on
every OS and ICU version and replay gives the same keys. The pack answers the slot `company.collation` with it for a
company whose `CompanyState.Country` is `EE` (no stored setting); a company of another country keeps what the chain had.

`EstonianCollation.KeyVersion` (1) is the collation's `Version`; raise it with any change of `SortKey`, so the indexes
keyed by it are rebuilt on the next start. Its provider implements `ITextCollationSource` (it may answer `et`).
