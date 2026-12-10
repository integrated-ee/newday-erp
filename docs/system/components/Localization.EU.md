# Localization EU (`src/NewDay.Localization.EU`)

> The EU pack: rules shared by the member states, used by every EU country pack (Localization.EE declares it as its
> dependency). It supplies the ECB euro reference rates and their TARGET publishing calendar, a party's VAT treatment
> from its VAT number's prefix, the ISO 20022 bank files camt.053 (statements in) and pain.001 (payments out), and the
> Peppol BIS Billing 3.0 e-invoice format. Like every localization it registers through `IModuleBuilder` and the core
> never references it. It has no commands, events or streams of its own. Depends on Finance (exchange rates, setup
> packs, tax slots), the kernel's schedules, Banking (file format interfaces) and E-invoicing (format interface).

**Specs:** [slice-2/currencies.md](../../specs/slice-2/currencies.md) §4–5 (X45, X50–X59, X66),
[slice-3/tax-returns.md](../../specs/slice-3/tax-returns.md) (K57),
[slice-3/bank.md](../../specs/slice-3/bank.md) (B52, B100–B103),
[slice-3/e-invoicing.md](../../specs/slice-3/e-invoicing.md) §8 (N59–N64),
[system-modules.md](../../specs/system-modules.md) §4.
**ADRs:** [0005 finance setup, tax and setup packs](../../adr/0005-finance-setup-tax-and-setup-packs.md).
**Reference:** none (no commands or events of its own).

## Concepts

- **Pack code** `EU`; module version `1.0.0`; setup pack version `1` (`EuLocalizationModule.PackVersion`). The
  country pack `EU` ("European Union") has no dependencies.
- **ECB reference rates** — the ECB's daily euro rates, quoted as units of a currency per one euro; source code `ECB`.
- **TARGET calendar** — the days the ECB publishes rates: Monday–Friday except the TARGET closing days.
- **Party VAT treatment** — `domestic`, `eu`, `non-eu` or none, from the VAT number's first two letters.

## Streams and state

None of its own. Its setup pack creates a kernel schedule record; imported rates are stored by Finance.

## Commands

None of its own. What it adds to core commands:

| Core command | What EU adds |
|---|---|
| `countrypack.apply` `EU` | one step `schedule:ecb-rates`: `schedule.create` of schedule `ecb-rates` ("ECB exchange rates") running `currency.import-rates` with `source = ECB`, recurrence `0 17-22 * * 1-5` in `Europe/Berlin` (hourly 17:00–22:00 on weekdays; later runs retry a late publication). Skipped when the company's base currency is not EUR or it already has a schedule with that code. The step is `Delegating` (#505): a schedule runs commands later, so the automatic pack update never adds it; a person applies the pack. |
| `currency.import-rates` with source `ECB` | the server's `EcbExchangeRateSource` (below) and the TARGET calendar |

## ECB rates

- `EcbReferenceRates.Parse` reads `eurofxref-daily.xml` and `eurofxref-hist-90d.xml` into `RatePublication`s
  (date, base EUR, currency codes, decimal rates, origin). Untrusted input: DTDs prohibited; a malformed date,
  currency code (not three upper-case letters) or rate (not a positive invariant decimal) refuses the whole document
  with `EcbFeedException`.
- `EcbExchangeRateSource` (`IExchangeRateSource`, code `ECB`): `FetchAsync(onOrBefore)` reads the daily feed, and the
  90-day feed when the daily one has nothing on or before the date. `FetchSinceAsync(after, onOrBefore)` reads the
  daily feed, and the 90-day feed too when a TARGET publishing day between the last stored date and the newest daily
  publication is missing (or nothing is stored yet), oldest first. Documents over 4 MiB are refused.
- Where it is used is decided by the server (`Distribution.ExchangeRateSources`): with `ExchangeRates:Ecb:Url` set,
  the real feed at that URL (the 90-day feed next to it); otherwise in Development, or with
  `ExchangeRates:UseFixed=true`, a fixed local source recorded with the origin `fixed`, never `ECB`; otherwise the
  server refuses to start.

## TARGET calendar

`TargetCalendar` answers `finance.exchange-rate-calendar` for source `ECB` with publishing days Monday–Friday and
the closing days in the requested range. Closing rules as data (`TargetCalendar.Rules`): 1 January, Good Friday
(Easter − 2), Easter Monday (Easter + 1), 1 May, 25 and 26 December. Easter by the anonymous Gregorian algorithm.
`TargetCalendar.Publishes(date)` is used by the ECB source to find gaps.

## EU VAT numbers

`EuVatNumbers.Provider` answers `finance.party-vat-treatment` (Finance `TaxSlots.PartyTreatment`) only when no earlier
provider did. For a company in country *C*:

| VAT number | Treatment |
|---|---|
| none, or not starting with two letters | none |
| prefix = *C* (Greece: `EL` for `GR`) | `domestic` |
| another member state prefix (`EuVatNumbers.MemberStatePrefixes`: the 27 states, Greece as `EL`) | `eu` |
| any other two letters | `non-eu` |

Case and surrounding spaces are ignored. The tax returns module uses it for a document party whose lines recorded no
treatment (e.g. to place reverse-charged purchases in an EU or a non-EU box).

## ISO 20022 bank files

The module implements `IBankFileFormats` (Banking reads the formats of installed modules for upload, classification
of inbound files and downloads):

- `Camt053Format` (`camt.053`): reads camt.053.001.02 and .001.08 into typed statements — one per `Stmt`, booked
  entries only, signed amounts, opening balance `OPBD` (or `PRCD`), closing `CLBD`, a batch entry as one line per
  transaction. A file that is not such a statement is refused with `BankFileErrors.Unreadable`, never read in part.
  DTDs refused, nothing resolved; names and remittance text are passed on as data only.
- `Pain001Format` (`pain.001.001.09`): writes one group header, one payment information block (transfer, requested
  execution date, the company as debtor, charges `SLEV`) and one credit transfer per payment, with the payment number
  as end-to-end id and either a structured creditor reference (`SCOR`) or unstructured remittance text. The same
  document gives the same bytes.

## Peppol BIS Billing 3.0

Registered as an `IEInvoiceProviderSource` (`e-invoicing.providers`): format `PeppolBisBillingFormat`
(`peppol-bis-billing-3`), UBL 2.1 `Invoice` (type 380) and `CreditNote` (type 381), customization
`urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0`, profile
`urn:fdc:peppol.eu:2017:poacc:billing:01:1.0`.

- Validation: `PEPPOL-EN16931-R020` (seller electronic address), `PEPPOL-EN16931-R010` (buyer electronic address),
  `PEPPOL-XML-TEXT` (characters outside XML 1.0); all with code `e-invoice.business-rule` and the rule id.
- Parsing reads fields only: DTDs refused; a malformed amount or date is a typed problem naming its business term;
  notes and payment terms text are dropped.
- No channel: the EU pack ships no Peppol access point (`EInvoiceChannels()` is empty).

## Extension points

Filled (as declared on the System and modules page): `finance.setup-pack` (ECB rate schedule),
`finance.exchange-rates` (ECB reference rates), `e-invoicing.format` (Peppol BIS Billing 3.0), `bank.file-format`
(camt.053, pain.001). Slots answered: `finance.setup-pack`, `finance.exchange-rate-calendar`,
`finance.party-vat-treatment`, `e-invoicing.providers`. Declares none.

## Workers and integrations

None of its own. The ECB import runs as the scheduled command `currency.import-rates` (the kernel's schedules) through
the `ECB` exchange rate source the server registers; the real ECB feed is the only external call, and only when
`ExchangeRates:Ecb:Url` is configured.

## Invariants

| Invariant | Proved by |
|---|---|
| Feed parsing is all or nothing; hostile documents are refused | `EcbReferenceRatesTests`, `EcbFeeds` fixtures |
| Scheduled import fills gaps from the 90-day feed and imports each publication once | `ScheduledEcbImportTests`, `ScheduledEcbBackfillTests` |
| TARGET closing days are right for the years tested | `TargetCalendarTests` |
| The EU pack adds the schedule only for a EUR company, once | `EuPackTests` |
| Treatment by prefix, including `EL` and the company's own country | `EuVatNumbersTests` |
| camt.053 reads both versions or refuses the whole file; pain.001 is deterministic | `Camt053FormatTests`, `Pain001FormatTests`, `BankFileReviewTests` |
| Peppol round-trips and refuses hostile input | `PeppolBisBillingTests`, `PeppolPoisonTests` |
| The local e-invoice operator stands in only in Development or when configured | `LocalOperatorRegistrationTests` |

## Known limits and follow-ups

- No VIES check of VAT numbers; treatment comes from the prefix only.
- No Peppol access point; Peppol files can be written and read, not sent.
- Only camt.053 and pain.001.001.09; no camt.052/054 or other payment schemes.
