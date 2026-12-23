# Modules.Finance (`src/NewDay.Modules.Finance`)

> The setup every posting module reads: companies and fiscal years, the chart of accounts, dimensions and dimension
> sets, customer/vendor/product/resource posting groups and the general posting setup, tax categories with their dated rates,
> the country-neutral tax engine and tax category defaulter, currencies and exchange rates (with scheduled import),
> company calendars, the company's own seller details, country setup packs, and the shared rules for party (customer
> and vendor) numbers. It holds no ledger: journal entries, balances and periods are the kernel's and the Ledger
> module's. It knows no country: tax rates, holidays, rate sources, number formats and the chart of accounts come from
> localization modules through setup packs and provider slots. People reach it through the web (setup lists and
> records), agents through MCP, the scheduler through `currency.import-rates`; Sales, Purchasing, Payments, Banking,
> Ledger, Projects, Contracts, CRM, Documents, E-invoicing and Tax returns call its pure helpers inside their own
> handlers. Depends on `NewDay.Kernel.Abstractions`, and on `NewDay.Kernel` and `NewDay.Host` for its server edge
(the pack update worker, `FinanceServer`, #505).

**Specs:** [slice-1](../../specs/slice-1.md), [slice-1-hardening](../../specs/slice-1-hardening.md),
[chart-of-accounts](../../specs/chart-of-accounts.md), [home-key-figures](../../specs/home-key-figures.md) (cash mark),
[vat-from-item](../../specs/vat-from-item.md), [vat-treatment-person-only](../../specs/vat-treatment-person-only.md),
[currencies](../../specs/slice-2/currencies.md), [purchases](../../specs/slice-2/purchases.md) (vendor groups, P2),
[services](../../specs/slice-3/services.md) (calendars, J1–J10, J64), [tax-returns](../../specs/slice-3/tax-returns.md)
(reporting date, party treatment, K27–K57), [company-time-zone](../../specs/slice-4/company-time-zone.md),
[seller-master-data](../../specs/slice-4/seller-master-data.md), [parties](../../specs/slice-4/parties.md),
[personal-data](../../specs/slice-4/personal-data.md), [registration-normalisation](../../specs/registration-normalisation.md),
[party-snapshot](../../specs/party-snapshot.md), [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) (A3–A7),
[kernel-ids-audit](../../specs/kernel-ids-audit.md) (K3, K4),
[explain-palette-et](../../specs/explain-palette-et.md), [ui-polish](../../specs/ui-polish.md) (U40–U48),
[list-usability-2](../../specs/list-usability-2.md), [system-modules](../../specs/system-modules.md),
[auto-pack-updates](../../specs/auto-pack-updates.md) (#505),
[posting-groups-setup](../../specs/posting-groups-setup.md) (#58).
**ADRs:** [0005 finance setup, tax and setup packs](../../adr/0005-finance-setup-tax-and-setup-packs.md),
[0006 versioned master data](../../adr/0006-master-data-projections-simulate.md),
[0008 read surface](../../adr/0008-slice1-read-surface.md),
[0013 chart of accounts and account names](../../adr/0013-chart-of-accounts-and-account-names.md),
[0015 list indexes](../../adr/0015-list-indexes.md), [0023 kernel warnings](../../adr/0023-kernel-warnings.md) (party
number index).
**Reference:** [commands and events](../reference/finance.md) (generated).

## Concepts

- **Company** — a legal entity of the tenant: name, base (accounting) currency and its decimals, country, first
  fiscal year start, IANA time zone. Every finance stream key starts with the company id.
- **Fiscal year** — twelve monthly kernel periods (`period.open`) opened together; years must adjoin.
- **Company details** — the company as a seller (legal name, registration and VAT number, address, contacts, bank
  accounts); what documents, e-invoices and tax returns print. Separate from the company stream.
- **Code** — account numbers and the codes of dimensions, values, posting groups, tax categories, calendars and packs:
  `^[A-Z0-9][A-Z0-9._-]{0,19}$` (`FinanceCodes.IsValid`), checked before any stream id is built from it.
- **Account** — a G/L account: category (asset, liability, equity, income, expense), direct posting, blocked, cash
  mark (asset only; counts as money on the home page).
- **Dimension / value / global slots / dimension set** — analysis codes; four global slots; a set is the canonical
  list of (dimension, value) pairs, id = first 63 bits of SHA-256 (ADR 0005 item 6).
- **Customer / vendor posting group** — decides the receivables / payables account. The customer group code is also
  the business group of the general posting setup.
- **Product posting group** — with the business group picks the sales/purchase account; may carry a default tax
  category.
- **Resource posting group** — optional product posting group override for time billing lines and optional direct cost
  account.
- **General posting setup** — one row per business group × product group: sales account and purchase account.
- **Tax category** — treatment (normal, reverse charge, zero-rated, exempt, outside scope), dated rate table, tax point
  rule, payable/deductible/reverse-charge-payable accounts, report code, invoice note.
- **Party VAT treatment** — domestic, EU, non-EU. A treatment mapping switches a product group's default category for
  non-domestic parties.
- **Setup (country) pack** — an ordered list of ordinary commands a localization supplies; applied in one plan.
- **Currency / exchange rate** — a non-base currency and its rate table (base currency per one unit), each row with
  an optional source code.
- **Calendar** — working weekdays, hours per day, a holiday set and the company's own non-working days.

## Streams and state

All keys are `{company:D}:{part}[:{part}…]` except the two company-level streams. Every state below is a sync
projection registered in `FinanceModule` unless marked *record*.

| Stream (category / key) | State | Folded from |
|---|---|---|
| `finance.company/{company}` | `CompanyState` (version 1, +1 per zone or country change) | `company.created`, `company.time-zone-changed`, `company.country-changed` |
| `finance.fiscal-year/{company}:{yyyy}` | `FiscalYearState(Start, End)` | `company.fiscal-year-opened` |
| `finance.company-details/{company}` | `CompanyDetails` — *record* (versioned, no events) | `company.set-details`, `company.restore-details-version` |
| `finance.account/{company}:{no}` | `AccountState` | `account.created`, `account.updated` |
| `finance.dimension/{company}:{code}` | `DimensionState` | `dimension.created` |
| `finance.dimension-value/{company}:{dim}:{value}` | `DimensionValueState` | `dimension.value-created` |
| `finance.global-dimensions/{company}` | `GlobalDimensionsState` | `dimension.global-set` |
| `finance.dimension-set/{company}:{id}` | `DimensionSetState` | `dimension.set-registered` |
| `finance.customer-posting-group/{company}:{code}` | `CustomerPostingGroupState` | created / updated |
| `finance.vendor-posting-group/{company}:{code}` | `VendorPostingGroupState` | created / updated |
| `finance.product-posting-group/{company}:{code}` | `ProductPostingGroupState` | created / updated |
| `finance.resource-posting-group/{company}:{code}` | `ResourcePostingGroupState` | created / updated |
| `finance.general-posting-setup/{company}:{business}:{product}` | `GeneralPostingSetupState` | `posting.general-setup-set` |
| `finance.tax-category/{company}:{code}` | `TaxCategoryState` (rates sorted, one per date) | `tax.category-created`, `tax.category-updated`, `tax.rate-set` |
| `finance.tax-treatment-mapping/{company}:{eu\|non-eu}` | `TaxTreatmentMappingState` | `tax.treatment-mapping-set` |
| `finance.currency/{company}:{code}` | `CurrencyState` (rates sorted, one per date) | `currency.created`, `currency.exchange-rate-set` |
| `finance.applied-packs/{company}` | `AppliedSetupPacksRow(Packs)` | `countrypack.applied` |
| `finance.setup-pack/{company}:{pack}` | `AppliedSetupPackState(PackCode, Version)` | `countrypack.applied` |
| `finance.calendar/{company}:{code}` | `CalendarState` — *record* (versioned, no events) | `calendar.create`, `calendar.update` |

Versions: master data emits the whole new version with its number; an update that changes nothing emits nothing
(ADR 0005 item 5). Records (`CompanyDetails`, `CalendarState`) carry their version in the state and keep the kernel's
record history.

List indexes (ADR 0015): `finance.account-list` (version 2; partitions `{company}` by number and `{company}|sort:name`),
`finance.account-lookup`, `finance.posting-account-lookup` (unblocked, direct-posting accounts only), and the currency
lookup index. `AccountNames` registers account names for journal lines (ADR 0013). `CompanyCountryPackReader`
(`ICompanyCountryPacks`) answers the company's country and applied packs, in order of first application, for the
System and modules page; each with its automatic update (`Auto`) and `HeldNow`, the planner's count of steps that
would wait for a person now, run on committed state (null when the pack is not installed or is current; #505).
`CompanyCountryPackReader.ReadStoredAsync` gives the same packs from stored state only (no planner, `HeldNow` null), for
the home count of pack updates.

**Party number index** (`PartyNumberIndex.Register`, called by Sales and Purchasing for their own categories): a record
projection of party records; rows keyed `{company}:{registration|vat}:{sha256 of comparison key}` hold the parties
that have that number now. Natural persons' numbers are not indexed. Duplicate warnings name at most 10 holders
(`MaxHolders`).
`PartyNumberIndex.FindAsync` reads the two rows of a typed number (registration, VAT) outside a command and gives the
parties' streams: the exact match of the global search's customer and vendor sources
([global-search](../../specs/global-search.md) decision 5, #122).

## Commands

Every command except `company.create` refuses `company.not-found` when the context's company does not exist.

### Company and fiscal years

- **`company.create`** (`ICreatesCompany`, may run tenant-wide) — checks id set (`company.id-required`), context empty
  or equal (`company.context-mismatch`), unique (`company.exists`), name, ISO 4217 currency and 0–4 decimals
  (`company.currency-invalid`), a known country code (`CountryCodes`, below; `company.country-invalid`), fiscal year starts on day 1
  (`company.fiscal-year-start-invalid`), IANA zone (`company.time-zone-invalid`). Emits `company.created`; when run in
  the new company's context also `company.fiscal-year-opened`, whose sync reactor (`PeriodReactor`) adds twelve kernel
  `period.open` steps with ids `DerivedIds.For(tenant, "fiscal-year-period", company, start)`. A defaulter
  (`TimeZoneDefaulter`) fills a blank zone from slot `company.default-time-zone`.
- **`company.open-fiscal-year`** — in the company's context (`company.context-required`); start must be day 1 of the
  company's fiscal month; refused if any day is already in a period (`company.fiscal-year-overlaps`) or if it does not
  adjoin existing periods (`company.fiscal-year-gap`). Same reactor opens the months. The ledger's validator also
  refuses it when the year after the new one is closed (`year-end.later-year-closed`, year-end close YE33).
- **`FiscalYears.Containing(reads, company, date)`** — the opened fiscal year that contains a date, or null (read
  through the company's fiscal month and `finance.fiscal-year/{company}:{yyyy}`); `FiscalYears.End(start)` is the last
  day of a year starting on `start`. The ledger's year-end close finds previous and next years with it (#71).
- **`company.set-time-zone`** (reason required) — `company.time-zone-required`, `company.time-zone-invalid`,
  `company.version-conflict`; emits `company.time-zone-changed`; same zone saves nothing.
- **`company.set-country`** (reason required, consequence class `address`; people only, `company.country-needs-person` for
  agents and plugins; [parties](../../specs/slice-4/parties.md) section 9, #1017) — corrects the
  country with the check of `company.create` (`company.country-invalid`, `company.version-conflict`); emits
  `company.country-changed` with the warning `company.sent-e-invoices-keep-country`; the same country saves nothing, also an unknown stored one. Refused with
  `company.country-pack-applied` when any pack is applied (sync row `finance.applied-packs/{company}`, the codes a person
  applied). Modules whose records depend on the country validate the command themselves: Tax returns
  (`vat.country-return-filed`) and Reporting (`annual-report.country-report-filed`). Time zone, currency, fiscal year and
  posted documents stay.
- **`company.set-details`** — replaces the whole seller record. Only a person (`company.details-needs-person` for
  agents and plugins); changing the VAT number or bank accounts needs a recent sign-in (step-up refusal). Checks legal
  name, registration number shape, VAT number `^[A-Z]{2}[A-Z0-9]{2,13}$` (stored compact, upper case), street, e-mail,
  each IBAN once and an existing, unblocked company bank account through slot `finance.company-bank-account` (Banking
  fills it), `company.details-version-conflict`. Saves a new record version; same values save nothing.
- **`company.restore-details-version`** — saves an old version as a new one, re-checking bank accounts. The kernel's
  generic `record.restore-version` on this record is refused (`company.details-restore-not-supported`, validator
  `GenericRestoreGuard`).

### Chart of accounts

- **`account.create`** — code format, name, category; cash only on asset (`account.cash-not-asset`); unique
  (`account.duplicate`). Emits `account.created`.
- **`account.update`** — members left null keep; `cash` is `Optional<bool?>` (left out keeps, false/null unmarks);
  `account.version-conflict`; moving a cash account out of assets is refused on `category`. Emits `account.updated`.
  There is no delete; `blocked` stops posting.

### Dimensions

- **`dimension.create`**, **`dimension.create-value`** — code and name; unique (`dimension.duplicate`,
  `dimension.value-duplicate`); a value needs its dimension (`dimension.not-found`).
- **`dimension.set-global`** (reason required) — each slot an existing dimension, used once
  (`dimension.global-duplicate`).
- Dimension sets have no command: posting handlers call `DimensionSets.Resolve`, which checks each pair
  (`dimension.not-found`, `dimension.set-duplicate-dimension`, `dimension.value-not-found`), computes the id, fills
  the four global slots and returns a `dimension.set-registered` event to add to the posting's decision the first time
  a set is used. A hash collision is refused (`dimension.set-collision`).

### Posting groups and general posting setup

- **`posting.create-customer-group` / `posting.update-customer-group`** — receivables account optional, must exist.
- **`posting.create-vendor-group` / `posting.update-vendor-group`** — payables account optional, must exist.
- **`posting.create-product-group` / `posting.update-product-group`** — optional default tax category; it must exist
  and be normal, zero-rated or exempt (`posting.default-category-invalid`). On update, left out keeps and explicit null
  clears it.
- **`posting.create-resource-group` / `posting.update-resource-group`** — optional product posting group (must exist;
  on update left out keeps, explicit null clears) and optional direct cost account (must exist, not held by another
  module; tracked in `account.uses` under `resource-cost`).
- **`posting.set-general-setup`** (reason required) — creates or replaces the business × product row; business group
  must exist as a customer or vendor posting group, product group must exist as a product posting group
  (`posting.group-not-found`, amends ADR 0009 item 5); accounts optional, must exist.
- Shared errors: `posting.code-invalid`, `posting.description-required`, `posting.group-duplicate`,
  `posting.group-not-found`. On update, a null account keeps the old one (an account cannot be cleared).

`PostingSetup` (read helpers for posting handlers) returns the account or a typed error with the fixing command:
`ReceivablesAccount`, `PayablesAccount`, `ResourceCostAccount`, `ResourceProductGroup`, `SalesAccount`,
`PurchaseAccount` (`setup.missing-posting-group`, `setup.missing-posting-setup`, `setup.missing-account`), and
`DirectPostingAccount`; every account is checked for existence and `account.blocked`, direct postings also for
`account.no-direct-posting`.

### Tax setup

- **`tax.create-category`** — code, name, treatment; rates 0–100 with at most 4 decimals, one per date
  (`tax.rate-duplicate-date`), only 0 for zero-rated/exempt/outside scope (`tax.rate-invalid`), at least one for normal
  (`tax.rate-required`); tax point rule valid (`tax.tax-point-invalid`: day 1–28 only with the
  day-of-following-month basis); accounts must exist. Emits `tax.category-created` with rates sorted.
- **`tax.update-category`** — every member but rates and treatment; null keeps. Treatment never changes.
- **`tax.set-rate`** — adds or replaces the row for a date (`tax.rate-set`); the same row again saves nothing.
- **`tax.set-treatment-mapping`** — whole mapping for `eu` or `non-eu` (domestic refused, `tax.treatment-invalid`);
  categories and product groups must exist; rows unique by direction, category, group (`tax.mapping-duplicate`);
  `tax.mapping-category-invalid` for a sales row to a self-assessed reverse charge, a purchase row whose treatments do
  not fit (taxable → normal/reverse charge only; exempt → also exempt), or a purchase target without its deductible
  or reverse-charge payable account. Checked only when written.

### Currencies

- **`currency.create`** — three uppercase letters, not the base currency (`currency.is-base-currency`), 0–4
  decimals, unique.
- **`currency.set-exchange-rate`** — rate > 0, ≤ 10 decimals (`currency.rate-invalid`); adds or replaces the row for
  the date with no source. The same manual row again saves nothing; a manual rate equal to an imported one still saves
  (the source changes).
- **`currency.import-rates`** — one publication: source code `^[A-Za-z0-9-]{1,20}$`, base currency must equal the
  company's (`currency.import-base-mismatch`), at least one rate, each currency once. Units-per-base rates become
  `1/rate` rounded half away from zero to 10 decimals. Only currencies the company created get a row; a row equal in
  date, rate and source emits nothing; `fillMissingOnly` skips currencies that already have a row that day. One
  `currency.exchange-rate-set` per changed currency, with `source`. Registered as a scheduled input
  (`ScheduledInput<ImportExchangeRates>`).

### Calendars

- **`calendar.create`** / **`calendar.update`** — records, not events. Code, name, at least one working weekday each
  once, hours > 0 ≤ 24 with 2 decimals, holiday set known to slot `finance.public-holidays` (probed for year 2000;
  `calendar.holiday-set-unknown`); `calendar.version-conflict`. On update an explicit null `holidaySet` clears it, an
  empty `nonWorkingDays` clears them. Weekdays are stored Monday first, days sorted and distinct.
- **Holidays of a calendar.** A provider of `finance.public-holidays` may answer null for a year it has no data for,
  not only for a set it does not know (spec services open question 24). `WorkingCalendars.Holidays` (handlers) reads
  an unanswered year as no holidays. `WorkingCalendars.TryHolidays` (#297, spec services §12) answers the set's
  holiday dates from `from` to `to` only, empty for a calendar without a set, and **null when any year the range
  touches is unanswered**, so a figure that needs the holidays (the resource record's capacity, Projects) is not shown
  without them. Years before 1583 are not asked and contribute none, in both.

### Setup packs

- **`countrypack.apply`** — asks slot `finance.setup-pack` for the pack (`countrypack.not-installed`); the pack's
  country must be the company's (`countrypack.country-mismatch`); the steps for missing records must fit one plan
  (≤ `CommandPlan.DefaultMaxSteps` − 1 = 249 since ADR 0032, `countrypack.too-large`); the applied version must be newer (`countrypack.already-applied`). Emits
  `countrypack.applied`. The sync reactor `StepReactor` then adds one command per step whose record does not exist,
  ids `DerivedIds.For(tenant, "setup-pack-step", company, pack, version, stepKey)`. Existing records are skipped,
  never overwritten. `SetupPackBuilder` offers steps for accounts, dimensions and values, posting groups, product
  group tax defaults, treatment mappings, general posting setup, tax categories (plus one `tax.set-rate` step per row
  for companies that already have the category), kernel number series, and any other module's command (`Step`).
  **`AccountUpdate(no, name, category, directPosting: false)`** (key `account-update:{no}:no-direct-posting`, #140)
  sends `account.update` turning direct posting off only while the account is still the pack's own: it exists,
  allows direct posting, has the pack's name and category, and `account.uses` lists no use of it
  (`SetupPackBuilder.IsUnchangedPackAccount`). A tenant's changed account is left alone.
- **Step kinds (#505).** Every `SetupStep` declares a `PackStepKind`: `Additive` (creates a record the company does
  not have), `Modifying` (changes an existing record: `AccountUpdate`, the rate rows of a tax category the company
  has, `TaxRate`) or `Delegating` (a schedule, which runs commands later). `Requires` names steps of the same pack it
  relies on; `Completes` names the step whose record it finishes (`ProductGroupTaxDefault` completes
  `product-posting-group:{code}`). The `SetupPack` constructor refuses an undefined kind, a missing or self reference,
  `Completes` on a non-additive step and a `Requires` cycle (`ArgumentException` naming pack and key).
- **`SetupPackPlanner.Plan(pack, company, reads)`** — the one planner of both paths: the missing steps in pack order,
  each Auto or Held. Modifying and Delegating steps are Held; a step that completes another is Held unless that step
  is missing and Auto; a step is Held while a step it requires (transitively) is missing and Held. Pure; a fixpoint.
- **`countrypack.apply-additions`** (`ApplyCountryPackAdditions`, internal, `[AddOnlyPlan]`, system actor only) —
  refusals in order: `countrypack.system-only`, not installed / country mismatch, `countrypack.not-applied`,
  `countrypack.already-applied`, `countrypack.additions-already-applied` (rule `additions-version-newer`),
  `countrypack.too-large` over the Auto steps. Emits `countrypack.additions-applied` (pack, installed version,
  country, the version applied before, the Auto steps counted per command in first-seen order, the Held keys). The
  `StepReactor` re-plans and adds the Auto steps with `SetupPacks.AutoStepCommandId` (kind `setup-pack-step-auto`,
  so a step a tenant later undoes can run again by hand under `StepCommandId`); the ledger and payment setups follow
  (`SetupPacks.AdditiveFollowUps`). The kernel runs it only as the first step of an add-only plan.
- **`countrypack.record-additions-refusal`** (internal, system only) — emits `countrypack.additions-refused` with the
  reasons (code, field, rule, step key; `countrypack.additions-failed` for an exception, never its text). An empty
  list is refused `countrypack.refusal-reasons-required` (field `reasons`). The
  worker does not try that version again.
- **`countrypack.acknowledge-update`** (person only, `countrypack.person-only`; scope `setup.admin`) — marks the
  notice of the unread automatic update of that version read (`countrypack.no-update-to-acknowledge` otherwise);
  emits `countrypack.update-acknowledged`.
- **`AppliedSetupPackState.Auto`** (`PackAutoUpdate`) — the automatic runs since an admin last read the notice,
  merged: earliest from-version, summed additions, the last run's held keys or refusal, acknowledged. A full
  `countrypack.apply` keeps the notice (empties Held). `SetupPacks.EffectiveVersion` is the version readers treat the
  pack as being at: the automatic update's when it was not refused and the planner holds nothing now, else `Version`.

### Protected accounts (`account.uses`, #140)

`FinanceSlots.AccountUses` (chained, default none) lists `AccountUse(account, use, owner, NoDirectPosting)`. Finance
lists the accounts of its posting groups, general posting setup and tax categories from one synchronous row per
company (`finance.account-uses/{company}`); Payments its write-off and realised exchange accounts; Inventory its
inventory accounts (`NoDirectPosting`); Orders the accounts of its order posting setups (GRNI and shipped not
invoiced with `NoDirectPosting`, #139). `account.update` refuses turning direct posting back on for a
`NoDirectPosting` use, and Finance's setups refuse an account another module lists, both `account.in-use` (args
`account`, `use`, `owner`). `NoDirectPosting` defaults to false; the owning module sets it (Inventory: true), so
Finance knows no use names. A later provider keeps every use and its `NoDirectPosting` (#909,
[Kernel](Kernel.md#extension-points)).

No finance command posts to the ledger. Corrections are new versions (master data) or a later dated row (rates);
there is nothing to reverse.

## Events

Consumers outside the module:

| Event | Consumer |
|---|---|
| `company.created` | Documents (`SellerDetailsUpgrade` reads the stream to seed seller details) |
| `company.fiscal-year-opened` | finance `PeriodReactor` → kernel `period.open` |
| `countrypack.applied` | finance `StepReactor`; Ledger `LedgerPackSetup` and Payments `PaymentPackSetup` add their pack setup in the same plan |
| `account.created`, `account.updated` | Reporting (chart projection by category) |
| `tax.category-created` | Ledger and Banking sync projections (setup code lists) |
| `currency.exchange-rate-set` | none outside; read through `ExchangeRates.Lookup` |

## Read side

Registered in `FinanceReads`, `AccountReads`, `CurrencyReads`, `CalendarReads` and `SetupReads` (lists read at most
5 000 rows per company where not index-backed).

| Read | Kind | Shows / source |
|---|---|---|
| `company.list` | tenant query (`GET /companies`) | `CompanyRow` from `finance.company` |
| `account.list` | query + grid (Finance section) | chart by number or name, with ledger balance as of company today (`AccountBalancesAsync`) |
| `account` | record + lookup | `AccountView` with history, related journal lines, Edit action (`account.update`) |
| `account.journal-line-list` | query | journal lines of one account, newest first |
| `posting-account` | lookup | unblocked direct-posting accounts |
| `currency.list`, `currency` | query + grid, record, lookup | currencies with latest rate; lookup lists the base currency first |
| `calendar.list`, `calendar` | query + grid (Setup), record, lookup | `CalendarListRow`, `CalendarView` |
| `customer-posting-group(.list)`, `vendor-posting-group(.list)`, `product-posting-group(.list)`, `resource-posting-group(.list)` | record + query + grid (+ lookup) | groups with account names |
| `general-posting-setup(.list)` | record + query + grid | rows with account names |
| `tax-category(.list)` | record + query + grid + lookup | `TaxCategoryView` with rate table; list shows the rate valid today |
| `tax-treatment-mapping(.list)` | record + query + grid | `TaxTreatmentMappingView` (`eu` / `non-eu`) with rows and Edit prefill |
| `accounting-period(.list)` | record + query + grid | the kernel's periods, with allowed commands |
| `number-series(.list)` | record + query + grid | kernel series with last committed and next number, and `family` (#626): the base (code before the first ".") of a series `number-series.prefixes/{company}` lists as `Member`, null for a base, a `Legacy` code and while the record is absent or not indexed (never fails). Default order by code (ordinal), so members follow their base. Grid columns code, family, prefix, width, lastNumber, nextNumber. The list pages on the rows without their numbers and reads the last number only for the page's rows (O(page)). The grid's `create` names the form `number-series.define` |
| `number-series.define` | form view | *Define number series* / *Määra numbriseeria*: the generated form of `number-series.define` (no sections), offered by the list when permitted (RDN105) |
| `business-posting-group` | lookup | customer and vendor group codes, each once |

Setup grids sit in the Setup section with scope `setup.admin` (U48). There is no list or record view of applied packs
in this module.

Shared explain fact codes: `TaxFacts` (`tax.*`), `PostingLineFacts` (`posting.*`, `document.*` including
`document.due-date-rule` (#549), `reversal.of`),
`PartySnapshotFacts` (`party.*`). `PartySnapshot` is the record a posted document stores of its party.
The `party.*` fact labels have one text, the `[Text]` on each `PartySnapshotFacts` constant (*Party name*, *Party
registration number*, *Party VAT number*, *Party address*, *Party record version*, with Estonian texts):
`PartySnapshotFacts.Of` reads it with `CodeTexts.Of`, so the explain fact over the kernel, REST and MCP and the UI's
`messages.facts` catalogue name a fact the same (`docs/specs/party-snapshot.md` S22–S23, #636).

**The buyer's printed address (#503).** Spec [invoice-logo-and-address](../../specs/invoice-logo-and-address.md),
decisions A3–A7. `PartySnapshot` also holds a buyer's `Street2`, `Region` and `PrintedAddress`, the address line its
document prints.
`BuyerAddresses.Printed` composes the line once, at posting, so a later change of the customer or of the order never
changes an issued document. The order is the seller's (`CompanySellers.AddressLine`: street, second line, postal code and
city, region; blank parts left out), then the customer's country code when it differs from the company's country.
`PrintedAddress` is null, and the document prints `Address` as entered, when there is no other part or when every other
part already stands in `Address` as whole pieces between commas (a comparison that ignores case; nothing is parsed out of
the text). It is null for a vendor and for a document posted before #503. `party.address` cites the line the document
prints: `PrintedAddress`, else `Address`.

**Record existence probe (#745).** Two records declare `RecordReadDefinition.Locate`: `accounting-period` (a row of the
company's period calendar, a stream outside the record's category: `PeriodAsync`, shared with the read) and
`tax-treatment-mapping` (only `eu` and `non-eu` are records; a domestic mapping row is not). The other finance records
use the kernel's key-form probe.

## Extension points

Declared extension points: `finance.setup-pack`, `finance.public-holidays`, `finance.exchange-rates`.

Provider slots (all chained; the core default is shown):

| Slot | Default | Filled by |
|---|---|---|
| `finance.setup-pack` (`SetupPacks.Content`) | null | Localization.EE, Localization.EU |
| `account.uses` (`FinanceSlots.AccountUses`) | none | Finance (its setups), Payments, Inventory |
| `finance.public-holidays` (`WorkingCalendars.PublicHolidays`) | null | Localization.EE |
| `finance.exchange-rate-calendar` (`ExchangeRateCalendars.Slot`) | null (every rate taken as given) | Localization.EU |
| `finance.tax-point` (`TaxSlots.TaxPoint`) | `TaxDates.Determine(rule, facts)` | none today |
| `finance.tax-rate` (`TaxSlots.Rate`) | the category's rate row and report code | none today |
| `finance.tax-reporting-date` (`TaxSlots.ReportingDate`) | the tax point | Localization.EE (VAT return) |
| `finance.party-vat-treatment` (`TaxSlots.PartyTreatment`) | null | Localization.EU; asked by Tax returns |
| `finance.party-numbers` (`PartySlots.Numbers`) | no problems; a later provider keeps every problem (#909) | Localization.EE |
| `finance.party-registration-number` (`PartySlots.RegistrationNumberForm`) | the trimmed number | Localization.EE |
| `finance.company-bank-account` (`CompanyBankAccounts.Slot`) | null | Banking |
| `finance.country-codes` (`CountryCodes.AddCountryCodes`): a module's own country codes; the core unites them with the list, so none is taken away | none | none today |
| `company.default-time-zone` (`CompanyTimeZones.CountryDefault`) | null | Localization.EE |
| `finance.due-date` (`FinanceSlots.DueDate`, a decision rule) | the document date + the party's payment terms (`DueDates.BuiltIn`) | none shipped; a company binds a provider, a localization may add a statutory refinement |

**Due-date rule (#549).** Spec [reservation-due-date-numbering-rules](../../specs/reservation-due-date-numbering-rules.md) §2 (RDN40–RDN67, RDN203–RDN204), [ADR 0041](../../adr/0041-replaceable-decision-rules.md)
item 6. `DueDates.cs`. Finance declares the decision rule `finance.due-date` (request `finance.due-date-request`:
company, side `receivable`/`payable`, party, document and posting dates, currency, the party's payment terms days and
the command's name; no party name, no amount; result `finance.due-date-result`, one date). `sales.post-invoice` and
`purchase.post-invoice` ask it through `DueDates.Decide` only when the command has no `dueDate`, after their
validations and before the number is drawn; an explicit due date asks nothing and reads no binding. The check refuses
an answer before the document date or more than 999 days after it (`kernel.rule-result-invalid`). `DueDates.Bound`
gives the marker the invoice events carry (`dueDateRule`: the bound provider, null for `built-in`). The explain fact
`document.due-date-rule` (`PostingLineFacts.DueDateRule`, "Due date rule" / "Maksetähtaja reegel") names that provider
by its title on the receivables or payables line. A statutory cap on payment terms is a localization's
`Refinement.Statutory` provider on the slot (none is shipped; the core names no limit).

Finance fills the kernel's `CompanyTime.Zone` slot (`ZoneProvider`) and `ICompanyCountryPacks`, and registers a
defaulter (`TimeZoneDefaulter`) and a validator (`GenericRestoreGuard`).

Pure helpers other modules call inside their handlers:

- `TaxEngine.Calculate(TaxLineRequest)` — category → tax point (slot) → rate on `RateDate ?? taxPoint` (slot) →
  reporting date (slot). Treatments that charge: normal (both directions), reverse charge (purchase only). Tax =
  base × rate / 100 rounded half away from zero to currency decimals. Postings (debit positive): sales normal credits
  the payable account; purchase normal debits the deductible account; purchase reverse charge debits deductible and
  credits reverse-charge payable (sums to zero). `ChargedAmount` = tax only for normal. Errors `tax.category-not-found`,
  `tax.no-rate`, `setup.missing-account`. `TaxReporting.CreditMemoDates` gives a credit memo's dates.
- `TaxCategoryDefaults.Resolve(…, TaxParty, …)` — a category on the line wins; else the product group's default,
  as-is for domestic and through the mapping (group row beats any-group row) otherwise. Refusals:
  `tax.category-required`, `posting.group-not-found`, `tax.no-default-category`, the party's own
  `*.vat-treatment-required` (suggesting the accept command when a proposal waits), `tax.no-treatment-mapping` (no
  "keep the category" fallback), `tax.business-party-required` (outside-scope default for a non-business).
- `ExchangeRates.Lookup` — base currency gives rate 1; else the row valid on the date (`currency.not-found`,
  `currency.no-rate`), refused `currency.rate-outdated` when the row's source has a publishing day between the row and
  the date (calendar slot).
- `PostingSetup.*`, `DimensionSets.Resolve`, `CompanySellers.Read` (seller as documents print it, only unblocked
  bank accounts), `PartyDetails` (trim, e-mail/phone/language shape, the country, number shape and length ≤ 50, format
  slot, duplicate warnings), `CountryCodes` (below), `RegistrationNumbers.Compact`, `BankIdentifiers.IsIban` / `IsBic`, `WorkingCalendars`
  (working days and hours; `Holidays` and `TryHolidays`, above).

**Country codes (#903).** Spec [parties](../../specs/slice-4/parties.md) section 8 (P59–P65), [ADR 0065](../../adr/0065-country-codes-are-data.md). `CountryCodes` holds the ISO
3166-1 alpha-2 codes and `XK` (in common use, not in ISO) from the embedded `country-codes.txt`, which names its source and
release; the list is data, the same on every machine, and no code is treated specially. `IsKnown` is asked where a country
is entered or changed: `company.create`, and customers and vendors through `PartyDetails.CheckContact`. A party's stored
country given again is not checked, and a restore checks nothing. A refusal carries arg `instead` when another code is
meant (`UK` and `XI` → `GB`, `EL` → `GR`). The customer and vendor lists read through `ReadAsync`, which asks the modules
only when a row's code is not on the list. The lookup `country` gives the codes, with those modules add and
without names, to the forms and over MCP (#1014, P66–P69). Tests:
`CountryCodesTests`, `CustomerCountryCodeTests`, `VendorCountryCodeTests`.

## Workers and integrations

- **Scheduled rate import.** `ExchangeRateImportInput` (an `IScheduledInput` registered by `NewDay.Server`) fills
  `currency.import-rates` when the kernel scheduler runs a schedule step naming a source code: it reads the latest
  stored date from that source, fetches every newer publication (`FetchSinceAsync`), and returns one command per
  publication (older ones with `fillMissingOnly`), each with a provenance reference `exchange-rates`
  `{source}:{date}` and the content hash. Refusals: `currency.source-unknown`, `currency.source-unavailable` (fixed
  text, never the exception). The schedule itself is the tenant's; finance ships none.
- **Sources** (`IExchangeRateSource`, chosen by `NewDay.Server/Distribution.cs`): the ECB feed from
  Localization.EU when `ExchangeRates:Ecb:Url` is set; otherwise, in Development or with `ExchangeRates:UseFixed`,
  `FixedExchangeRateSource` (local fake: USD, GBP, SEK, NOK, CHF, JPY per EUR on weekdays, recorded as `fixed`).
  Startup fails without either.
- **The pack update worker (#505).** `FinanceServer` (the module is an `IHostedModule`) registers `PackUpdateService`
  when the host has a database. It runs `PackUpdateRunner.RunAsync(tenant)` for every tenant
  `TenancyGuard.TenantsToServeAsync` returns, once shortly after startup (retrying while the database starts) and
  then every `CountryPacks:CheckInterval` (default one hour; `00:00:00` turns it off, startup run included; a value
  that is not a non-negative time span is logged as a warning and the default is used; with more than a day or less than
  100 ms the server does not start, #951). The
  runner lists the `finance.setup-pack` states, in catalog dependency order, and for each pack whose installed version
  is newer than the applied one and the last automatic run executes an add-only plan as `SetupPacks.UpdateActor`
  (`country-packs`, System) with the reason `Country pack {code} {from} → {version}: automatic additions.` and a
  vouched source `country-pack:{code}@{version}`; plan and command ids derive from tenant, company, pack and version,
  so several servers commit one run. A refusal is recorded once (`countrypack.record-additions-refusal`); an exception
  is counted in memory per (tenant, company, pack, version) and recorded at the third; a failure of the moment is not counted
  (`SubscriberFailures.Passes`, [Host](Host.md), #1061). Never inside a person's command.
- **The number series index (#549).** `FinanceServer` also registers `NumberSeriesIndexService` when the host has a
  database ([reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3,
  "Building it once"). One server at a time does the work, under the lease `number-series.index`. When it gets the lease, at
  start-up or later (retrying while the database starts), it runs the kernel's internal
  `number-series.index-prefixes` for every company (`finance.company` states) of every tenant served whose
  `number-series.prefixes/{company}` record is absent or not indexed, passing the codes of the company's
  `number-series.definition` streams; then, through the event subscriber of the same name
  (poll `NumberSeries:IndexPollInterval`, default 500 ms; built by `PostgresKernel.Subscriber`, so
  with `Database:MigrateOnStartup` off it never creates the kernel's tables and polls again until the migration job has
  run, [migration off](../../specs/migration-off.md), #643), it does the same after each
  `company.created` and each `number-series.defined` of a company not indexed yet. It runs as the system actor
  `number-series.index`; the command id derives from tenant, company and the record's version, so a repeat is a
  duplicate. An event whose work fails because the database is away or too busy, or a time limit ran out (not that of a text pattern; `SubscriberFailures.Passes`,
  [Host](Host.md)) is delivered again until it succeeds. After any other failure, also an error that the database would give
  each time, it is left after three attempts (error 2624), so that one company never holds up those of all tenants (#964).
  The pass does the same: it goes on with the next company and comes back to those that failed, with three attempts for
  each, then error 2627. After a failure that passes the round ends and starts again, five times in all; that is no attempt
  of a company. The pass at the next start, or under the next lease, finds a company that was left. The worker asks before
  each command whether the lease is still held and stops when it is not (#906). It finds the tenant of an event with
  `PostgresKernel.FindTenantAsync`, so a stored command that this version cannot restore does not hold it up (#998).
  The module surfaces the kernel's internal `number-series.index-prefixes` (`builder.Surface`), so it is in the
  contracts but never offered by the gateway. Since decision 26 (Villem, 9 Dec 2026) it also surfaces
  `number-series.define` under `setup.admin` on REST, MCP and the UI; the kernel refuses an agent's or plugin's define of
  a family member or of a last sequence above 0 (`number-series.needs-person`, `IPersonCommitRule`, see Kernel.md).
- The dev demo company is seeded by the host (ADR 0005 item 13).

## Invariants

| Invariant | Proved by |
|---|---|
| Any sequence of setup commands: simulate = execute, refusals change nothing, replay rebuilds state; versions count accepted changes; posting groups name existing accounts; rate tables ordered, one row per date, untaxed treatments only 0 % | `FinancePropertyTests` |
| Rates enter only through `currency.import-rates` / `currency.set-exchange-rate`; rate table = last rate per date; replay equals state; simulate equals commit; re-import emits nothing; retried command id is a duplicate (X71–X74) | `ExchangeRatePropertyTests` |
| An account's balance is the same in the list, record, journal lines, explain and the posted sum (A20) | `ChartOfAccountsPropertyTests` |
| Zone changes are simulatable, atomic, replayable and versioned | `CompanyTimeZoneTests.Any_sequence_of_zone_changes_…` |
| Each details change adds exactly one version holding its values | `CompanyDetailsTests.Property_simulate_equals_commit_…` |
| Fiscal-year period ids are injective over tenant, company and start (K4) | `FiscalYearPeriodIdTests` |
| The most specific mapping row of the line's direction wins | `TaxCategoryDefaultTests.Invariant_the_most_specific_row_…` |
| `RegistrationNumbers.Compact`: spacing and casing variants give one form, compacting twice changes nothing, other characters keep their order | `RegistrationNumberCompactTests` |
| A buyer's printed line is the parts in one order, or the address as entered, and every part can be found in what prints; the seller's line has the same order and no country (#503) | `BuyerAddressTests` |
| The core names no country | `NewDay.Architecture.Tests/CountryNeutralityTests` |

Scenario tests by area: `CompanyTests`, `CompanyTimeZoneTests` (Z-series), `CompanyDetailsTests` and
`CompanyDetailsSecurityTests` (SM1–SM8), `AccountTests`, `CashAccountTests` (HK1–HK4), `ChartOfAccountsTests`,
`DimensionTests`, `PostingSetupTests`, `VendorPostingGroupTests`, `ProductPostingGroupTests`,
`ResourcePostingGroupTests` (PG1–PG9), `GeneralPostingSetupValidationTests` (PG15–PG19), `TaxSetupTests`,
`TaxEngineTests`, `TaxDatesTests`, `TaxReportingDateTests`, `TaxCategoryDefaultTests` (T-series),
`TaxTreatmentMappingReadsTests` (PG20–PG22), `CurrencyTests`,
`RateLookupTests`, `ExchangeRateImportTests`, `ScheduledRateImportTests`, `RateImportReviewTests`, `SetupPackTests`,
`CountryPackApplyTests`, `SetupReadSurfaceTests`, `CurrencyReadsTests`, `PagedFinanceListTests`.

## Archived companies (#699)

[company-archive](../../specs/company-archive.md): finance validates the kernel's `company.archive` and `company.unarchive` like `record.restore-version`
(`CompanyHandlers.ArchiveCompanyGuard`): a company `company.create` never created in this tenant is refused
`company.not-found`; the empty company is left to the kernel. `PackUpdateRunner.RunAsync` leaves archived companies out
(`CompanyArchive.LeaveArchivedOutAsync`): no additions, no refusal record; the next run after the unarchive brings the
company up to date (CA41).

## Transient kernel answers (#318)

A `kernel.locks-exhausted` answer ([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict") is not a refusal of the command:
`PackUpdateRunner` tries the version again at the next tick, without counting a try (#1061), instead of recording it as the version's
refusal (`countrypack.record-additions-refusal`), and `NumberSeriesIndexService` throws `TransientResultException` for
`number-series.index-prefixes`, which its subscriber counts as transient and delivers again.

## Known limits and follow-ups

- No delete or block of dimensions, dimension values, posting groups, tax categories or currencies; dimensions and
  values cannot be renamed.
- A posting group's or tax category's account can be changed but not cleared (null keeps).
- Treatment mappings are validated only when written; changing a category's accounts later does not recheck them.
  No read view of applied packs in this module.
- The `finance.tax-point` and `finance.tax-rate` slots have no provider; rates and tax points are pack data.
- Exchange rate sources are wired by the server (`Distribution`), not through a module slot, although the module
  declares the `finance.exchange-rates` extension point. Cross rates for a base other than the source's are not
  supported (currencies spec, "Not in this slice").
- A pack larger than 99 missing steps must be split; a pack applied in the same plan as an in-company
  `company.create` has 86 steps left and fails with the kernel's plan-length error (ADR 0005 item 9).

## Language-aware account names (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md) (LV96). `finance.account-list` (v3) keys its `{company}|sort:name` partition by the name in the company's
collation (an Estonian company: Arveldusarve, Šokolaadimüük, Žiroarved, Tulud, Õigusabi, Ärikulud, …; another country
keeps the invariant order). `finance.account-lookup`, `finance.posting-account-lookup` and `finance.currency-lookup`
(v2) fold their word keys, so a search without accents finds accented names.
