# Parties: customer and vendor numbers, contact details, structured address, blocked, duplicate warnings, number formats (issue #248)

**Goal.** A customer or vendor has a short number of its own (`C-0001`, `V-0001`) to search by and quote, the
contact details a BC user expects on the card (e-mail, phone, contact person, postal code, city, country, language),
and a blocked flag that stops new invoices. A registration or VAT number another party already has is saved with a
warning naming that party; a registration or VAT number that cannot be one is refused, by a country-neutral shape
rule in the core and by the country's format rule in its localization (Estonia: an 8-digit registry code, `EE` and 9
digits).

**Status.** Draft by the test author for the orchestrator, 1 Dec 2026 (night-3 brief, parties stream). Decisions
below are the orchestrator's or made here (open questions); Villem reviews afterwards.

**Issues.** #248 (QA: no customer number, e-mail or structured address; duplicates accepted silently; any text taken
as a VAT number). Builds on `party-snapshot.md` (#247/#253), `vat-from-item.md` (#268), `vat-treatment-person-only.md`
(#273/#296) and the vendor bank account rules of `slice-3/bank.md` (#215/#293), which are unchanged.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** records, events or a
typed error (`code`, field). Every command scenario is also simulated: the simulation returns the same records,
numbers, warnings and errors and writes nothing (design rule 3). Test data as in `slice-1.md` and
`slice-2/purchases.md`: company EE with the Estonian pack (version 10), customer **C** "Acme OÜ" (DOMESTIC, `10000001`,
`EE100000001`, "Tartu mnt 1, Tallinn"), customer **D** "Beta AS", vendor **V** "Kontoritarbed OÜ" (`10000002`,
`EE100000002`), vendor **W** "Cloudware Ltd" (EU, no registration number, `IE6388047V`). Every create states a VAT
treatment and runs as a person unless a scenario says otherwise (`vat-treatment-person-only.md`).

## Decisions

1. **Party numbers come from a number series, drawn by the kernel.** `customer.create` draws the next number of
   series `C` (`SalesNumberSeries.Customer`), `vendor.create` of series `V` (`PurchaseNumberSeries.Vendor`), through
   the kernel's numbering (`Decision.WithNumber`): gapless and unique per company under concurrency and retries, a
   simulation previews the number without using it, a refused command uses none. The number is in no command: a
   person or an agent never types it, and it never changes (update and restore keep it). The Estonian pack version 10
   defines `C` with prefix `C-` and width 4 and `V` with `V-` and width 4 (`C-0001`, …, `C-9999`, `C-10000`). A company
   without the series cannot create parties: refused `kernel.unknown-number-series` (the kernel's refusal). The
   number is the new state member `Number`; a party stored before this change reads with `Number` null (shown "—") and
   keeps it null (see open question 1).
2. **New party fields** (customer and vendor alike; trailing optional members of the create command, `Optional<>`
   members of the update command, trailing members with defaults of the state, so a stored state without them reads
   with null / false and nothing is migrated):
   - `email`: one address. Trimmed; blank is none (null). Valid when it has no white space, exactly one `@`, a
     non-empty part before it, and after it a domain of at least two non-empty labels separated by dots (no leading,
     trailing or double dot), at most 254 characters. Otherwise `customer.invalid-email` / `vendor.invalid-email`
     (`email`, rule `email-format`). Stored as typed (trimmed). Used later by e-mail sending (#93); nothing reads it yet.
   - `phone`: trimmed; blank is none. Valid when it has only digits, spaces and `+ ( ) - . /`, a `+` only as the first
     character, at least 5 digits and at most 30 characters. Otherwise `customer.invalid-phone` (`phone`, rule
     `phone-format`). **Vendors keep their one existing phone rule** (review of #248): an optional `+` and 7 to 15
     digits once spaces, dashes and brackets are removed, else `vendor.phone-invalid` (`phone`, rule `phone-valid`), the
     rule of the callback phone; `vendor.invalid-phone` is not raised.
   - `contactName`: the contact person, free text, trimmed; blank is none. Not checked.
   - `address` keeps its meaning and name: the street address line (an old one-line address stays as it was).
     `postalCode` and `city`: free text, trimmed; blank is none. Not checked (a postal code format is a later
     localization slot).
   - `countryCode`: a two-letter code of ISO 3166-1 (alpha-2) in any case, stored upper case (`ee` → `EE`); blank is none.
     Otherwise `*.invalid-country-code` (`countryCode`, rule `iso-3166-alpha-2`), which names the right code when one is
     known: arg `instead` is `GB` for `UK` and `XI`, and `GR` for `EL` (amended by #903, section 8; first only the shape was
     checked). Left out, the party has no country: it is never defaulted from the company's.
   - `languageCode`: ISO 639-1, two letters a–z in any case, stored lower case; blank is none. Otherwise
     `*.invalid-language-code` (`languageCode`, rule `iso-639-1`). Documents do not use it yet (open question 6).
   - `blocked`: `customer.update` / `vendor.update` member `blocked` (`true` blocks, `false` unblocks, null or left out
     keeps), as for G/L and bank accounts. A new party is not blocked. A restore keeps the blocked flag as it is: an
     old version never unblocks or blocks a party (decision 7). **Only a person unblocks** (review of #248): an
     update that sets `blocked` from true to false run by an agent (also on a person's behalf), a plugin or the system
     is refused `customer.unblock-needs-person` / `vendor.unblock-needs-person` (`blocked`, rule `person-required`, no
     suggestion), the whole command with it; anyone may block, and `false` on a party that is not blocked is no change.
   All field errors of one command are reported together, as for the existing fields.
3. **Registration and VAT number checks.** First a length cap, then two layers, all on the values the command gives:
   - *Length* (review of #248): at most 50 characters after trimming, else `*.registration-number-too-long`
     (`registrationNumber`) / `*.vat-number-too-long` (`vatNumber`), rule `max-length`, arg `max` `50`. No register
     issues longer numbers, and a longer one must never reach the duplicate index (a 400-letter number was a 500 on
     PostgreSQL); both kernels give the same typed error.
   - *Core shape rule* (country-neutral: every tax or register number has a digit): a registration number or VAT
     number is refused unless it has at least one digit and only letters, digits, spaces and `. - /`:
     `*.invalid-registration-number` (`registrationNumber`) / `*.invalid-vat-number` (`vatNumber`), rule
     `number-shape`. "not a vat" is refused here.
   - *Localization slot* `finance.party-numbers` (`PartySlots.Numbers`, chained, starting from no problems): asked by
     `customer.create` / `vendor.create` always and by `*.update` when it gives a registration number, a VAT number
     or a country, with the party's country, registration number and VAT number after the command and the party kind.
     Each provider adds problems (`PartyNumberProblem`: which number, code, message, rule). A problem is refused on
     the number's field when the command gave that number, else on `countryCode` (the command changed the country);
     a problem about a number the command did not touch, on an update that did not change the country, is not
     raised (the party already had it). Restores are not checked (decision 7).
   - *Estonian pack* (only for a company the Estonian pack was applied to): a party whose country is `EE` needs a
     registration number of exactly 8 digits: `localization.ee.invalid-registration-number` (rule `ee-registry-code`);
     any VAT number that starts with `EE` (case and spaces ignored) must be `EE` and exactly 9 digits (spaces ignored):
     `localization.ee.invalid-vat-number` (rule `ee-vat-number`). A party without a country is not checked against
     the registry code rule; foreign VAT numbers are left to their own localizations (open question 3). No check
     digits (open question 2).
4. **Duplicate registration and VAT numbers are warnings, and the command still saves.** The kernel had no warning
   mechanism, so this change adds one (open question 7): a decision may carry warnings (`Decision.AndWarn`, typed
   like errors: code, message, field, rule, args, no suggestion), returned per step as `StepResult.Warnings`, on the
   wire as `warnings` of each step and of the result, in simulate exactly as in execute. A warning never changes what
   is saved, never refuses, and a refused step carries none. Warnings are advice at decision time; since
   `command-warnings.md` (#324) they are stored on the step's audit record and a retry returns them as decided then
   (amended; originally they were not stored).
   - `customer.create`, and `customer.update` that changes a registration or VAT number (another comparison key than
     the current one), warn once per **other** customer that has the same number: `customer.duplicate-registration-number`
     (`registrationNumber`, rule `unique-registration-number`) / `customer.duplicate-vat-number` (`vatNumber`, rule
     `unique-vat-number`), with args `number` (the other customer's number; left out when it has none) and
     `customerId` (so the UI links to it), in the order of the other customers' numbers. **No name** (review of #248):
     the caller may not have read access to the other party, so the warning names it by number only and the UI shows
     the name only to those who may read it. At most **ten** other parties are named per number, those with the lowest
     numbers (open question 13). The same for vendors (`vendor.duplicate-*`, args `number`, `vendorId`).
   - The rows the check reads are keyed by the **SHA-256 (lowercase hex) of the comparison key** (UTF-8), never by the
     number: no registration or VAT number appears in a stream key, a lock or an audit read (review of #248).
   - Numbers are compared ignoring case, spaces and `. - /`: `ee 100-000-001` is `EE100000001`.
   - Customers and vendors are separate: a vendor with a customer's VAT number is no duplicate (one business is often
     both).
   - **Natural persons are not indexed** (Villem, 2 Dec; spec personal-data decision 12 (w), PD76, PD77): while a
     customer's or vendor's `naturalPerson` is true, its registration and VAT numbers are not in the index, so it gets
     no duplicate warning and is never named in one. Everything above holds for legal persons (`naturalPerson` false
     or null) unchanged.
   - A party whose number was changed or cleared (by an update or a restore) no longer counts for it, and a restore that
     brings a number back makes it count again (a restore itself gives no warning, decision 7). Of two parties saved at the same time with
     the same number, the one that commits second warns about the first (the check reads what it compares, so a
     concurrent save reruns it). A party stored before this change counts from its next saved change (open question 1).
5. **Blocked refuses what creates a new receivable or payable, and nothing else** (orchestrator decision).
   `sales.post-invoice` for a blocked customer is refused `customer.blocked` (`customerId`, rule
   `customer-not-blocked`, suggesting `customer.update` to a person and nothing to an agent, a plugin or the system,
   who cannot unblock); `purchase.post-invoice` for a blocked vendor `vendor.blocked` (`vendorId`, rule
   `vendor-not-blocked`, suggesting `vendor.update` to a person only). Everything that posts
   invoices through those commands (project billing, contract billing, e-invoice intake) is refused with them. Not
   refused: credit memos of the party's invoices, payments received or made and their settlements, sales quotes
   (an offer creates nothing to collect; the invoice that would follow is refused), every `customer.*` / `vendor.*`
   command (unblocking only by a person, decision 2), reads, explain.
6. **The party snapshot gains the structured address.** `PartySnapshot` gains `PostalCode`, `City` and `CountryCode`
   (trailing, optional, null when the party has none), filled by the posting handler from the same recorded read as
   the other fields (`party-snapshot.md` decision 3). Documents posted before keep their snapshot: an event or state
   stored without the new members reads with them null, and a credit memo still copies its invoice's snapshot, so the
   credit memo of an old invoice has no city even when the customer has one now. The four posted-document record
   views show `{party}PostalCode`, `{party}City`, `{party}CountryCode`, optional, labelled en/et. Explain facts and
   PDF/e-invoice templates are not changed here (open question 5). The number is not part of the snapshot.
7. **Restore** (`customer.restore-version` / `vendor.restore-version`) sets back every field of decision 2 except
   the number (never changes) and `blocked` (kept as it is), runs no format check and gives no duplicate warning
   (the version's values were accepted once, or predate the checks). The existing rules (VAT treatment by a person,
   bank accounts kept) are unchanged.
8. **Read side.** The customer and vendor records show `number`, `email`, `phone`, `contactName`, `postalCode`,
   `city`, `countryCode`, `languageCode` and `blocked`, labelled en/et. The list rows have `number` and `blocked`;
   the `customer.list` and `vendor.list` views show `number` as their first column. The customer and vendor pickers
   (lookups) show the number in the option's second line — `C-0001 · 10000001`, `C-0001` without a registration
   number, the registration number alone for a party without a number — and find a party by its number. The forms
   are generated from the commands (views as data), so the new members appear on the card without web code.

## 1. Numbers

| # | Given | When | Then |
| --- | --- | --- | --- |
| P1 | Pack applied, no customers | `customer.create` C; then D | C saved with `number` `C-0001`, D with `C-0002`; each step's numbers are exactly that draw of series `C` |
| P2 | Pack applied | Simulate `customer.create` C; then execute it | The simulation previews `C-0001` and writes nothing; the execution gets `C-0001` |
| P3 | Pack applied | `customer.create` without a name (refused); then C | Nothing saved, no number used; C gets `C-0001` |
| P4 | Pack applied | One plan: create C, create D | `C-0001`, `C-0002`, in plan order |
| P5 | C created (`C-0001`) | `customer.update` C (rename, every new field); `customer.restore-version` 1 | Both keep `number` `C-0001`; no command has a `number` member (contract) |
| P6 | C created | The same `customer.create` command id again | Duplicate: the stored result, no new number; the next customer gets `C-0002` |
| P7 | A company without series `C` (no pack) | `customer.create` | `kernel.unknown-number-series`; nothing saved |
| P8 | C stored before this change (no `number`) | Read it; `customer.update` it | Reads with `number` null and every other field unchanged; the update keeps `number` null (no backfill) |
| P9 | — | P1–P8 for vendors: `vendor.create`, series `V` | `V-0001`, `V-0002`, …; customers and vendors count separately (C-0001 and V-0001 in the same company) |
| P10 | PostgreSQL, pack applied | 12 `customer.create` commands at the same time (and 6 `vendor.create`) | Every one commits; the numbers are exactly `C-0001`–`C-0012` (`V-0001`–`V-0006`), each once |

## 2. Contact details and address

| # | Given | When | Then |
| --- | --- | --- | --- |
| P11 | Pack applied | `customer.create` C with e-mail `arved@acme.ee`, phone `+372 5123 4567`, contact `Mari Maasikas`, postal code `10115`, city `Tallinn`, country `ee`, language `ET` | Saved trimmed, country `EE`, language `et` |
| P12 | Pack applied | Create with blank (`""`, `"  "`) values for each new field | Each stored as null |
| P13 | Pack applied | Create with e-mail `arved` / `arved@acme` / `a b@acme.ee` / `a@b@acme.ee` / `@acme.ee` / `arved@.ee` / `arved@acme..ee` / `a@acme.ee, b@acme.ee` | `customer.invalid-email` (`email`, rule `email-format`); nothing saved, no number used |
| P14 | Pack applied | Phone `call me` / `12` / `372+5123` / 31 characters | `customer.invalid-phone` (`phone`) |
| P15 | Pack applied | Country `EST` / `E1` / `Estonia`; language `est` / `e` / `e1` | `customer.invalid-country-code` (`countryCode`); `customer.invalid-language-code` (`languageCode`) |
| P16 | Pack applied | One create with a bad e-mail, phone, country and language | All four errors together |
| P17 | C with every field | `customer.update` C giving only `city`; then each new field as null; then left out | Only the city changes (version 2); each null clears its field (version 3); left out keeps everything (no new version) |
| P18 | — | P11–P17 for vendors | The same with `vendor.*` codes; bank accounts and their pending change untouched |

## 3. Registration and VAT numbers

| # | Given | When | Then |
| --- | --- | --- | --- |
| P19 | Pack applied | Create with VAT number `not a vat` / `EE` / `---`; registration number `abc` | `customer.invalid-vat-number` (`vatNumber`, rule `number-shape`) / the same / the same; `customer.invalid-registration-number` (`registrationNumber`) |
| P20 | Pack applied | Create with VAT number `EE12345678` (8 digits) / `EE1000000010` (10) / `EE10000000A`; `ee 100 000 001` | `localization.ee.invalid-vat-number` (`vatNumber`, rule `ee-vat-number`) for the first three; the last is accepted and stored as typed |
| P21 | Pack applied | Create with country `EE` and registration number `1234567` / `123456789` / `1000000A`; with country `EE` and `10000001`; with country `FI` and `1234567-8`; without a country and `Q-1001` | `localization.ee.invalid-registration-number` (`registrationNumber`, rule `ee-registry-code`) for the first three; the rest accepted |
| P22 | C created without a country, registration number `Q-1001` | `customer.update` C setting country `EE`; renaming C | Refused `localization.ee.invalid-registration-number` on `countryCode`; the rename is accepted (the party already had the number) |
| P23 | A company without the Estonian pack (the series defined by hand) | Create with VAT number `EE123` and country `EE`, registration number `123` | Accepted: the Estonian rules run only where the pack is applied; the core shape rule still runs |
| P24 | A test localization fills `finance.party-numbers` | Create with a registration number it refuses | Refused with the provider's code and rule on `registrationNumber`: the core asks the slot and knows no country (design rule 8) |
| P25 | Pack applied | `vendor.create` / `vendor.update` with the inputs of P19–P22 | The same with `vendor.*` codes and the same `localization.ee.*` codes |

## 4. Duplicates

| # | Given | When | Then |
| --- | --- | --- | --- |
| P26 | C (`C-0001`, `10000001`, `EE100000001`) | `customer.create` D "Saare Kala OÜ" with `10000001` and `EE100000001` | D saved (`C-0002`) exactly as without the duplicate; warnings `customer.duplicate-registration-number` (`registrationNumber`) and `customer.duplicate-vat-number` (`vatNumber`), each with args `number` `C-0001` and `customerId` C and no name; the simulation has the same warnings |
| P27 | C | Create D with VAT number `ee 100-000-001` | One warning `customer.duplicate-vat-number` naming C |
| P28 | C, D both with `EE100000001` | Create E with `EE100000001` | Two warnings, naming `C-0001` then `C-0002` |
| P29 | C | `customer.update` C renaming it; `customer.update` D giving D's own current VAT number again | No warnings (C is not its own duplicate; an unchanged number is not re-checked) |
| P30 | C; D without numbers | `customer.update` D setting VAT number `EE100000001` | Saved; warning naming C |
| P31 | C, D with `EE100000001`; D changes its VAT number to `EE100000009` | Create E with `EE100000001` | One warning, naming C only (D no longer has it) |
| P32 | Vendor V with `EE100000001`, no customers | `customer.create` C with `EE100000001` | No warning: customers and vendors are compared separately |
| P33 | C | Create D with `EE100000001` and a bad e-mail | Refused `customer.invalid-email`; no warnings on the refused step |
| P34 | — | P26–P33 for vendors | The same with `vendor.duplicate-*` and arg `vendorId` |
| P35 | PostgreSQL, pack applied | Two `customer.create` with the same VAT number at the same time, 5 times | Both commit each time; the one that committed second (higher number) warns naming the first; the first carries no warning |

## 5. Blocked

| # | Given | When | Then |
| --- | --- | --- | --- |
| P36 | C | `customer.update` C `blocked: true` | Version 2, `blocked` true |
| P37 | C blocked | `sales.post-invoice` V1 for C | `customer.blocked` (`customerId`, rule `customer-not-blocked`, suggestion `customer.update`); nothing posted, no number drawn; the simulation gives the same |
| P38 | SI-1 posted, then C blocked | `sales.post-credit-memo` SI-1; `payment.record-received` from C applied to SI-1 | Both post |
| P39 | C blocked | `customer.update` C renaming it (blocked left out); then `blocked: false`; then post V1 | The rename keeps it blocked; unblocked; SI-1 posts |
| P40 | C blocked (v2), renamed (v3) | `customer.restore-version` 1 | Version 4 with version 1's name, still blocked; and an unblocked customer restoring a blocked version stays unblocked |
| P41 | Vendor V blocked | `purchase.post-invoice` P21 | `vendor.blocked` (`vendorId`, rule `vendor-not-blocked`, suggestion `vendor.update`); nothing posted |
| P42 | PI-1 posted, then V blocked | `purchase.post-credit-memo` PI-1; `payment.record-made` to V | Both post |

## 6. Snapshot, read side, contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| P43 | C with postal code `10115`, city `Tallinn`, country `EE` (version 1) | Post V1 | `customer` snapshot = (Acme OÜ, 10000001, EE100000001, Tartu mnt 1, Tallinn, 1, postal code 10115, city Tallinn, country EE); the record shows them |
| P44 | SI-1 posted on C without city (v1); C gets a city (v2) | Credit SI-1; post another invoice | SC-1 copies SI-1's snapshot (city null); the new invoice has the city, version 2 |
| P45 | `sales.invoice-posted` stored with a snapshot of the five old members only | Read it; credit it | Reads with postal code, city and country null; the credit memo copies that |
| P46 | Vendor V with a city | Post P21 | `vendor` snapshot has the city; purchase record shows it |
| P47 | C, D created; D blocked | Read `customer/C`, `customer.list`, the customer lookup with `C-0001`, `c-0002`, `0001` and with no text | The record has every field of decision 8; list rows carry `number` and `blocked`; the lookup finds C and D by number, option detail `C-0001 · 10000001` |
| P48 | The modules | Generate contracts and UI metadata | `customer.create/update` and `vendor.create/update` have the new members with en/et labels; `blocked` is boolean or null on update and absent on create; no party command has `number`; the records list the new fields labelled en/et; the posted-document events' snapshot has `postalCode`, `city`, `countryCode` optional; every new error and warning code has en/et texts and the result schema has `warnings` |

## 7. Review of #248

| # | Given | When | Then |
| --- | --- | --- | --- |
| P49 | Pack applied | `customer.create` with a registration number / VAT number of 50 characters; of 51 | Accepted; `customer.registration-number-too-long` (`registrationNumber`) / `customer.vat-number-too-long` (`vatNumber`), rule `max-length`, arg `max` `50`; nothing saved, no number used |
| P50 | PostgreSQL and in-memory | Create with a VAT number of 399 Cyrillic letters and a digit; the same as registration number | The same typed error on both kernels (`*-too-long`), no exception; nothing saved |
| P51 | C with `EE100000001`, `10000001` | Read the index rows and the audit of the create | Each row key holds the SHA-256 hex of its comparison key and no part of the number; no audit read names a stream with the number |
| P52 | C blocked by a person | An agent (also on a person's behalf), a plugin or the system runs `customer.update` C `blocked: false` (also with a rename); an agent blocks D; an agent sends `blocked: false` for unblocked E; a person unblocks C | `customer.unblock-needs-person` (`blocked`, rule `person-required`, no suggestion), nothing saved; D blocked; nothing saved for E; C unblocked |
| P53 | C blocked | An agent posts V1 for C; a person posts V1 | `customer.blocked` without a suggestion; `customer.blocked` suggesting `customer.update` |
| P54 | — | P49, P52, P53, P55 for vendors | The same with `vendor.*`; a vendor phone is checked by `vendor.phone-invalid` (`phone-valid`) only |
| P55 | 11 customers with `EE100000001` (C-0001…C-0011) | Create a 12th with `EE100000001` | Ten warnings, naming C-0001…C-0010 in that order |
| P56 | PostgreSQL; customers A and B without VAT numbers | Two `customer.update`s setting `EE100000001` on A and B, both decided before either commits (`BetweenPhases`), 5 times | Both commit; exactly one warns, naming the other (the second reran on the index row, as no number draw orders them) |
| P57 | PostgreSQL; customers created, changed, restored | `RebuildProjectionsAsync` | The index rows are identical to the live ones and to the in-memory kernel's (state and version); a record projection is folded in commit order |
| P58 | PostgreSQL; a database with records saved before a record projection was registered | First start with the projection | Its rows equal those of a kernel that had it from the start (commit order) |

## Invariants (property-tested)

- **Party numbers are gapless and unique per series.** For random sequences of customer and vendor creates (valid
  and refused, alone and in plans of up to three, simulated and executed, retried with the same id), the committed
  customers' numbers are exactly `C-0001`…`C-000n` in commit order and the vendors' `V-0001`…`V-000m`; a party's
  number never changes through updates, restores and blocks.
- **A warning never changes what is saved.** Creating a party with numbers another party has saves exactly the record
  that creating it without that other party would save (apart from the number drawn), and simulate equals commit,
  warnings included.
- **The duplicate warning is exact.** After random creates, updates (numbers given, changed, cleared) and restores,
  a create warns for exactly the other parties of the same kind whose current number has the same comparison key.
- **Blocked stops only new invoices.** For random sequences of block/unblock/rename/restore and postings, an invoice
  posts if and only if its party is not blocked at that moment; credit memos and payments are never refused for it.
- **Replay** of the change log rebuilds identical party states and identical duplicate-index rows; PostgreSQL and
  in-memory give the same states, numbers and warnings. The duplicate-warning property includes restores, number
  changes and clears.

## Notes from the review of #248

- **Record projections stay the kernel mechanism.** Unifying `RecordProjection` (ADR 0023) with #320's
  `RecordDirectory` is follow-up #318.
- **Rolling deploys.** A record projection is folded by the kernel version that saves the record: while an old and a new
  server run side by side, saves through the old one do not fold into the index; run `RebuildProjectionsAsync` after
  the last old server stops (or deploy without overlap).
- **Existing companies on pack 7** get series C and V only when the pack is re-applied (pack version 10); until then
  `customer.create` / `vendor.create` are refused `kernel.unknown-number-series` (P7).

## 8. Country codes (#903)

The list is data in the core (`country-codes.txt`: the 249 codes of ISO 3166-1, from the public-domain time zone database,
with the release and date in the file) and `XK`, which is not in ISO 3166-1 but in common use. A list of codes is no country
rule (design rule 8): no code is treated differently from another. Through the slot `finance.country-codes`
(`CountryCodes.AddCountryCodes`) a module returns codes of its own and the core unites them with the list, so a module cannot
take one away; null counts as none ([ADR 0065](../../adr/0065-country-codes-are-data.md)). Codes that tax data uses beside ISO (`EL`, `XI`)
belong to the VAT number and stay with the localization; `XI` is not valid as a country, and the refusal names `GB`.

An import is a set of the same commands, so it is checked too. The source's own codes (`UK`, `EL` and the like) are mapped to
the codes of the list before the import; the simulation shows each row that is refused, with the code to use when it is known.

The check runs where a country is entered or changed: `customer.create`, `customer.update`, `vendor.create`,
`vendor.update` and `company.create`. A stored country is never refused: it is read, printed and kept, and an update that
gives it again is accepted. A restore runs no check (decision 7). The rows of `customer.list` and `vendor.list` carry
`countryCode` and `unknownCountry`, and the lists filter by `unknownCountry`, so old values are found.

| # | Given | When | Then |
| --- | --- | --- | --- |
| P59 | Pack applied | `customer.create` with country `UK` / `el` / `XI` / `XX`; `gb`; `XK` | `customer.invalid-country-code` (`countryCode`, rule `iso-3166-alpha-2`) with arg `instead` `GB` / `GR` / `GB` / without it, nothing saved, no number used; `GB` and `XK` are saved |
| P60 | C stored with country `UK` before the check | `customer.update` C renaming it; giving country `uk` again with a new city; giving `EL`; giving `GB`; then `UK` | The rename and the new city are saved and keep `UK`; `EL` is refused; `GB` is saved; `UK` is now refused. While it is stored, an invoice, its credit memo and their e-invoices post with `UK` |
| P61 | C with `UK` (version 1) changed to `GB` | `customer.restore-version` 1 | Saved with `UK` |
| P62 | C with `UK`, D with `GB`, E without a country | `customer.list`; filtered by `unknownCountry` `true`; `false` | C's row alone says unknown; C; D and E |
| P63 | A module that adds `XX` | `customer.create` with country `xx`; `customer.list` | Saved with `XX`; its row is not unknown |
| P64 | — | P59–P63 for vendors | The same with `vendor.*` |
| P65 | — | `company.create` with country `UK` / `ee` / `XX`; `XX` with a module that adds it | `company.country-invalid` (`country`) with `instead` `GB` / `EE` / without it; created |

**The country field (#1014).** The forms offer the countries by name. The codes come from the lookup `country`: the same
list the check uses, with what modules add. The lookup has codes only and says so in the metadata (`codesOf: "region"`); the
web app names them with the browser's `Intl.DisplayNames` in the UI language. Without a limit it is answered
whole. Its definition says that it holds no company's data (`HoldsNoCompanyData`, no by default), so a member who names no
company reads it too (the form for the first company).

| # | Given | When | Then |
| --- | --- | --- | --- |
| P66 | A module that adds `XX` | `GET /lookup/country` and the MCP tool `lookup`; with `q=x`; by a member without a company | Every code once with `XX`, in order; `XK`, `XX`; the same list, while every other lookup is refused without a company, and so is a caller who is not signed in |
| P67 | — | The UI metadata | The country of `company.create`, `company.set-country`, `customer.*` and `vendor.*` (create, update) is a reference to `country`; only that lookup has `codesOf` |
| P68 | The app in English / Estonian | The country field: opened; `king`; `Niger`; `ee`; `saks` in Estonian | The names in order with the code beside; United Kingdom; Niger, not Nigeria; Estonia (EE); Saksamaa (DE). The code is stored. Accents and the kind of apostrophe do not matter, the field takes its own text `name (code)`, and the option the arrow keys are on stays in view |
| P69 | A party with `UK`; one with `GB`; the list cannot be read | The form opens | `UK` with a note that it is not on the list, kept until another is picked; United Kingdom (GB); the code alone without a note |

## 9. Correcting a company's country (#1017)

`company.set-country` (`country`, `expectedVersion`) corrects the country of the context's company. It needs a reason, checks
the code as section 8 does and saves `company.country-changed` with the country before: a new version of the company, shown in
its history. The country the company has already saves nothing, also when it is stored but unknown. It is part of the seller's
address on e-invoices, so, as with `company.set-details`, only a person corrects it (`company.country-needs-person`, rule
`person-required`, for an agent, also on a person's behalf, and a plugin; an extension cannot send it or fill in its fields at all, wasm-plugin-host WPH39) and it has the consequence class `address`.

The country decides which country pack may be applied, which tax returns and annual reports are offered and which rules the
localization answers with. So it is free only until something has been made for it, and the refusal names what stands in the
way (field `country`):

| Stands in the way | Error | Args |
| --- | --- | --- |
| A country pack was applied, a regional one too: its accounts, tax categories and series are the company's setup, and no command takes a pack back | `company.country-pack-applied` (rule `no-country-pack`) | `packs` |
| A tax return is filed: a filing that counts. One the authority refused does not | `vat.country-return-filed` (rule `no-return-filed`) | `returnCode`, `periodStart` of the last period filed |
| An annual report is filed | `annual-report.country-report-filed` (rule `no-annual-report-filed`) | `definition`, `fiscalYearStart` of the last year filed |

Postings alone do not stand in the way: tax categories carry no country. The ones of a country come with its pack, which
already stands there; the ones a company made by hand say nothing about a country. A module whose own records depend on the
country validates the command in the same way. With a pack applied to the wrong country, a new company is created and this one
archived.

What follows from a correction:

- The returns of the new country get their first period as at `company.create` (`vat.first-period-set`, source
  `company-country-changed`), counted from the company's first fiscal year start. A first period recorded before stays.
- The time zone, the base currency and the fiscal year stay as they are; `company.set-time-zone` changes the first.
- Posted documents stay as they are, but an e-invoice takes the seller's country when it is built, also for an invoice posted
  before the correction. E-invoices already sent stay. Every correction answers with the warning
  `company.sent-e-invoices-keep-country` (`country`, arg `previousCountry`), whether any were sent or not: finding out would
  cost every posting a row. It also says to check the company's address in the e-invoice channel, if one is used.

| # | Given | When | Then |
| --- | --- | --- | --- |
| P70 | Company in `XX`, a reason | `company.set-country` `YY` | `company.country-changed` (`YY`, previous `XX`); version 2; nothing else of the company changed |
| P71 | Company in `XX`; a company stored with `UK` before the check | Giving `XX`; giving `UK` | Nothing saved, version 1 |
| P72 | Company in `XX`; one stored with `UK` | `UK` / `nz` / `QQ` / blank; `GB` for the stored one | `company.country-invalid` (`country`) with `instead` `GB` / `NZ` / without it / without it; `GB` is saved |
| P73 | Version 2 | A change made against version 1; against 2 | `company.version-conflict` (`expectedVersion`); saved |
| P74 | — | Tenant-wide; in a company never created; an agent, an agent for a person, a plugin | `company.context-required`; `company.not-found`; `company.country-needs-person`, nothing saved |
| P75 | Pack `XX` applied; a pack without a country applied; both; none, and a plan with a correction and a pack | `company.set-country` `YY`; `XX`; the plan with `YY` then pack `XX`, with pack `XX` then `YY`, with `YY` then pack `YY` | `company.country-pack-applied` with `packs`; nothing saved, no error; both refused whole; saved with both |
| P76 | Own accounts and tax categories, an invoice posted, no pack | `company.set-country` `YY`; then `YY` again | Saved with the warning `company.sent-e-invoices-keep-country` (`previousCountry` `XX`), the invoice as it was; nothing saved, no warning |
| P77 | A tax return filed; the same pending; refused by the authority; refused and filed again | `company.set-country` `YY` | `vat.country-return-filed` naming return and period; the same; saved; `vat.country-return-filed` |
| P78 | A return offered in `YY` only, company in `XX` | `company.set-country` `YY`, then `XX`, then `YY` | One `vat.first-period-set` (`company-country-changed`) with the value a company created in `YY` gets; none for the later two |
| P79 | An annual report filed | `company.set-country` `YY` | `annual-report.country-report-filed` naming report and year |
| P80 | PostgreSQL; version 1 | Four corrections at once against version 1; a correction and `countrypack.apply` at once; a correction and the filing of a return offered in `XX` only at once; books from before this change with a pack applied, a return filed or a report filed | One commits; one of the two commits, the other is refused with the error the winner causes and the country is the winner's; the same; the first start builds the rows and the correction is refused as in P75, P77 and P79 |

**Invariant (property-tested).** For any order of corrections and packs applied, the country of a company with an applied pack is
the one it had when the first pack was applied.

## Not in this change

- Giving parties stored before this change a number (open question 1).
- Explain facts and PDF / e-invoice templates for the new snapshot fields; the document language from the party; the
  e-mail recipient from the party (#93 follow-up).
- Several e-mail addresses or contact persons per party (CRM contacts already link to parties, `contact.link-party`).
- Check digits of registration and VAT numbers, VIES lookups, other countries' formats.
- A list of valid language codes.
- Hiding blocked parties from the pickers; blocking only payments (BC's "Payment" block) or only shipments.
- Demo data with the new fields (the demo parties get their numbers from the series).

## Open questions (decided here for building; Villem may change them)

1. **Parties without a number.** (a) **They keep none** (chosen): there is no production data, the dev database is
   seeded after the pack applies so every demo party has a number, and drawing a number inside an unrelated update
   would make the series order depend on edit order. (b) A `customer.assign-number` command, or the next update draws
   one: later, if old data appears. The same for duplicate checks: a party stored before counts from its next save.
2. **Check digits.** The orchestrator asked for the format (8 digits; `EE` and 9 digits). Estonian registry codes and
   VAT numbers have check digits; checking them would refuse test numbers like `10000001`. Left for a follow-up with
   real sample data.
3. **Which VAT numbers the Estonian pack checks.** Only those starting with `EE`, for any party: a Finnish company
   registered for Estonian VAT has an `EE` number. Foreign numbers belong to their localizations (the EU module could
   check member state formats; not here). A party in Estonia with a foreign VAT number is not refused.
4. **Country and language codes** were checked for shape only (two letters); `XX` passed. Since #903 the country is
   checked against a list (section 8). The language is still checked for shape only.
5. **Snapshot scope.** The orchestrator asked for the address fields. The party number, e-mail and language are not
   in the snapshot: a document's party is identified by its id; the e-mail is where to send it, not what it says.
6. **Language** is stored only: documents keep the company's default language until the document profile reads it.
7. **The warning mechanism.** The kernel had none. (a) **Warnings on the decision and the step result** (chosen):
   generic, typed like errors so the catalogue gives them texts in both languages, shown by simulate before a person
   saves and returned to agents in the same result, never stored. (b) A module-only read ("parties with this
   number") that the UI asks separately: agents would not see it in the result. (c) Refuse duplicates: the issue and
   the orchestrator say warn, because the same registration number is legitimate (a branch, a re-created customer).
8. **Blocked on create.** Not a member of `*.create`: a party is created to be used; blocking is a later decision
   (BC creates unblocked too).
9. **Blocked and restore.** Kept as it is (decision 7): restoring last year's address must not silently unblock a
   customer someone blocked today.
10. **A party in EE without a registration number** (decided by the implementer). The Estonian rule checks the
    registration number a party in `EE` has; a party in `EE` without one (a private person) is not refused. Refusing it
    would make every private customer in Estonia need a fake registry code.
11. **Separators in an Estonian VAT number** (decided by the implementer). The Estonian rule reads a VAT number as the
    duplicate comparison does, ignoring `. - /` as well as spaces, so `ee 100-000-001` (P27) is accepted like
    `EE100000001`; `EstonianPartyNumbers.IsVatNumber` itself ignores spaces only, as its tests state.
12. **How duplicates are found** (decided by the implementer, ADR 0023 item 6). Records publish no events (C1 and
    C4 assert it) and handlers cannot read list indexes, so the kernel folds a record projection of the party records
    into rows per comparison key, in the plan and the commit; the duplicate check reads those rows in its read set (P35)
    and confirms each listed party's current number. On an existing database the first start folds it from the change
    log, so parties stored before count at once.
13. **At most ten named per number** (decided by the implementer). A warning names at most the ten other parties with
    the lowest numbers per number; a number thousands of parties share would otherwise make every save read and name
    all of them (the 6000-customer list test took hours).
14. **Unblocking by a person only** (orchestrator, review of #248, logged on #194). Blocking is safe for anyone;
    unblocking lets invoices flow again, so it is a person's decision, as treatments and bank accounts are.
15. **Warnings without names** (orchestrator, review of #248). The result goes to the caller of the command, who may
    lack read access to the other party; the number and id are enough to link to it.
16. **Index keys are hashes** (orchestrator, review of #248). Stream keys, locks and audit reads are logged and shown in
    explain; a hash keeps registration and VAT numbers out of them and bounds the key length.
