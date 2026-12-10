# One party, one registration number: normalised on input and in the annexes (issue #419)

**Goal.** Found in #409 (spec `issued-numbers-and-annex-warnings.md` open question 15). Customer and vendor
registration numbers were stored as entered, and the KMD INF A/B grouping compared the raw string. `" 1234567"`,
`"1234 567"` (or with a no-break space copied from a web page) and `"1234567"` for the same party were two INF
partners with two `vat.annex-identifier-missing` warnings (sharing one confirm key, the party's `r:` key, IN47a); and
`"1000 0005"` on one invoice and `"10000005"` on the next split a partner's net in two, so neither half reached the
1 000.00 threshold and the party was left out of INF A without a warning. Now one party gives one partner, one listing
and one warning, however its number was typed.

**Status.** Draft by the test author, 3 Dec 2026; spec review by the orchestrator, 3 Dec 2026, decisions logged on #194
(Villem reviews afterwards). Extends `slice-4/parties.md` decision 3 (registration number checks) and
`issued-numbers-and-annex-warnings.md` decision 9 (the grouping and the confirm key) and answers its open question 15
(its proposed IN46b is RG20 here).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** events,
values, what the person sees, or a typed error (`code`, field, rule). Ids start at **RG1** (`RN` is taken by
`reports-and-navigation-ui.md`). `{U+XXXX}` inside a quoted value stands for that one invisible character, e.g.
`"1234{U+00A0}567"` is 1234, a no-break space, 567. Every command scenario is also simulated: the simulation returns the
same events, errors and warnings and writes nothing (design rule 3).

## Test data

- **Parties (RG1–RG13):** the givens of `slice-4/parties.md` (company with the Estonian pack applied; customer C
  `10000001`), and customer **F** "Foxtrot Net OÜ" (`…c4001`) and vendor **G** "Garage Tools OÜ" (`…f4001`) of
  `issued-numbers-and-annex-warnings.md`.
- **Annexes (RG20–RG30):** the November test data of `issued-numbers-and-annex-warnings.md` (KMD November, INF-A and
  INF-B: pattern `^[0-9]{8}$`, threshold 1000.00, `confirm`), F, F2 "Foxtrot Holding OÜ" (`…c4004`), G.
- **"Stored before this change"**: a party record whose registration number was saved as entered before this change
  (e.g. `" 1234 567"`). No command can store one any more; tests write it with a test-only module, as the parties tests
  do for a customer without a number.
- **"Filed before this change"**: a period filed while INF-A and INF-B still read numbers as posted. Tests stand it in
  with a test-only module that serves KMD with `RegistrationForm` `AsPosted` while the period is filed.
- **ZZ**: a test localization filling `finance.party-registration-number`: for a party in `ZZ` it removes every `-`
  and turns every `X` into `0`; it records each request.

## Decisions

1. **Normalised on input, by the localization's rule.** `customer.create`, `customer.update`, `vendor.create` and
   `vendor.update` handle the registration number in this order:
   - *Raw cap.* A given number longer than **200** characters (4 × `PartyDetails.MaxNumberLength`), counted after
     trimming, is refused `*.registration-number-too-long` (`registrationNumber`, rule `max-length`, arg `max`
     50, the stored cap), and nothing else is asked: the slot never sees a huge input.
   - *Trim.* Blank is none (null). **New in the core:** before, the number was checked trimmed but stored as entered,
     leading and trailing spaces included.
   - *The slot.* The new chained slot **`finance.party-registration-number`** (`PartySlots.RegistrationNumberForm`,
     request `PartyRegistrationNumberRequest`: company, party kind, the party's country after the command, the trimmed
     number) starts from the trimmed number. It is asked whenever the command gives a number that is not blank, and
     also by an update that changes the country (gives one other than the stored one) but gives no number, when the
     party has a stored number: then it is asked with the stored number (trimmed) and the new country, and its answer is checked and stored like a given number; a problem
     with it is refused on `countryCode` (as parties P22).
   - *The answer* is what every later check sees — the length cap of 50, the core shape rule, the
     `finance.party-numbers` slot (so the Estonian 8-digit rule), the duplicate index — and what is stored, so the next
     posted document's party snapshot carries it. A blank answer is none (null).

   The core fills nothing: a company without a localization that fills the slot stores the number as entered, trimmed
   (design rule 8), and its core shape rule still refuses a no-break space or a format character, as today. An update
   that gives neither the number nor the country does not rewrite the stored number; a restore brings back the version
   as it was stored, unchecked (parties decision 7).
2. **The compact form** (`RegistrationNumbers.Compact`, country-neutral, in the core for localizations to choose):
   remove every white-space character (`char.IsWhiteSpace`: space, tab, line breaks, no-break space U+00A0, figure space
   U+2007, narrow no-break space U+202F, ideographic space U+3000, …) and every format character, read by `Rune`
   (Unicode category Cf, including above the Basic Multilingual Plane: U+200B zero-width space, U+2060 word joiner,
   U+FEFF, soft hyphen U+00AD, U+E0001 language tag, U+1BCA0 shorthand format letter overlap, …; as the issued number,
   issued-numbers decision 2), then upper-case **ASCII `a`–`z` only**. Every other character stays as it is, in order
   (`ü`, `ı`, full-width digits included). Nothing left is none. So `" 1234 567 "`, `"1234{U+00A0}567"` and `"1234567"`
   are `1234567`; `"q-1001"` and `"Q-1001"` are `Q-1001`; `"aü-1"` is `Aü-1`.
3. **Hyphens, dots and slashes are kept.** The Estonian registry code has none, so removing them would be safe for an
   Estonian party, but the annex also reads parties without a country and foreign parties: the Finnish business ID
   `1234567-8` without its hyphen would be the 8-digit string `12345678`, which INF A's pattern would list as an Estonian
   registry code. A number that needs them removed to match is refused or warned about as before (RG4, RG24).
4. **The Estonian pack.** `Localization.EE` fills `finance.party-registration-number` with the compact form for every
   customer and vendor **whose country is `EE` or that has no country**, of a company the Estonian pack was applied to.
   A foreign party's number is only trimmed and keeps its spaces and case (`HRB 12345 B` stays as typed): its own
   localization owns its format. Its INF-A and INF-B declare **`RegistrationForm` `Compact`** on
   `TaxReturnAnnexDefinition` (new, default `AsPosted`): the annex reads **every** posted snapshot's registration number
   in the compact form, foreign ones included, to group partners, to match the pattern, to compute the `r:` confirm key's
   group, and to list (`TaxReturnAnnexRow.PartyRegistrationNumber`, the INF file). VD (per party, by VAT number) and the
   core test definitions TEST and CONF keep `AsPosted` (unchanged).
5. **Stored snapshots stay as posted.** Posted documents are immutable (design rule 4): a document posted before this
   change keeps `" 1234 567"` in its event. Only the annex's reading of it changes (decision 4), so the next preview
   groups old and new documents of the party together. A filed return's stored file does not change. **A period filed
   before this change may now show *Amend*** (orchestrator, review of #419): that is correct, because the INF it filed
   was incomplete; the amendment's difference lists the rows that were left out (RG22a), and it needs only the keys of
   the warnings the period now has (RG23a).
6. **The confirm key is unchanged in form** (issued-numbers decision 9): `{annex}:r:{party kind}:{lowest party id of the
   group}` for a group with a registration number, `{annex}:p:{party kind}:{party id}` without. The group is now the
   compact number, so spacing and casing variants are one group with one warning. No registration number, nor a hash
   of one, is in a key.
7. **Refused as before.** A number that still fails a rule after normalisation is refused as today, on the number's field
   (on `countryCode` for a country-only update), with nothing saved: `localization.ee.invalid-registration-number` (rule
   `ee-registry-code`) for a party in EE whose compact number is not 8 digits (`"1234 567"`, `"1000-0005"`),
   `*.invalid-registration-number` (rule `number-shape`) for one without a digit or with characters the shape rule does
   not allow, `*.registration-number-too-long` when the answer is over 50 characters or the input over 200. A number
   that does not match an annex's pattern is left out of the annex and warned about as before (IN36).

## 1. Input (customer and vendor)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RG1 | Pack applied | `customer.create` F (no country) with `" 1234 567 "`; `"1234{U+00A0}567"`; `"1234{U+0009}567"`; `"{U+200B}1234567{U+FEFF}"`; `"1 2 3 4 5 6 7"`; `"1234{U+202F}567"` | Saved; F's registration number is `1234567` in each case; an invoice then posted to F has `1234567` in its customer snapshot |
| RG2 | Pack applied | `customer.create` with country `EE` and `"1000 0005"`; `"1000{U+00A0}0005"`; `"{U+202F}10000005 "` | Accepted (before: refused `localization.ee.invalid-registration-number`); stored `10000005` |
| RG3 | Pack applied, no country | Create with `"q-1001"`; `"q - 1001"`; `"12.345.678"`; `"ab 12/3"`; `"aü-1"` | Stored `Q-1001`; `Q-1001`; `12.345.678`; `AB12/3`; `Aü-1` (hyphens, dots and slashes kept, decision 3; ASCII letters upper-cased only, decision 2) |
| RG3a | Pack applied | `customer.create` with country `FI` and `" 1234567-8 "`; with country `FI` and `"q-1001"`; `vendor.create` with country `DE` and `"HRB 12345 B"` | Stored `1234567-8`; `q-1001`; `HRB 12345 B`: a foreign party's number is only trimmed (decision 4) |
| RG4 | Pack applied | Create with country `EE` and `"1234 567"`; `"1000-0005"`; `"1000.0005"`; `"1000 000 5 1"` | Refused `localization.ee.invalid-registration-number` (`registrationNumber`, rule `ee-registry-code`); nothing saved, no number drawn |
| RG5 | Pack applied | Create with `"{U+200B}"`; `" {U+00A0} "`; F with `1234567`, then `customer.update` F giving only `"{U+200B}"` | Saved without a registration number (null): nothing is left (decision 2); the update clears F's number |
| RG6 | Pack applied | Create with 50 digits written in five groups of ten separated by spaces (54 characters); with 51 digits so written; with `"1"`, 198 spaces and `"2"` (200 characters); with `"1"`, 199 spaces and `"2"` (201 characters), in ZZ's company | Accepted, stored as the 50 digits; `customer.registration-number-too-long` (`registrationNumber`, rule `max-length`, `max` 50): the cap counts the answer; accepted, stored `12`; refused `customer.registration-number-too-long` (`max` 50) without the slot being asked (the raw cap of 200) |
| RG7 | F with `1234567` | `customer.update` F with `" 1234 567"`; with country `EE` and `"1234 567"`; with country `EE` and `"1000 0005"` | Stored `1234567`, no duplicate warning; refused `localization.ee.invalid-registration-number` (`registrationNumber`); stored `10000005`, country `EE` |
| RG7a | (a) ZZ: C with `"1-2"` and no country; (b) pack applied: F stored before this change with `"1000 0005"`, no country; (c) pack applied: C with `Q-1001`, no country | `customer.update` giving only `countryCode` `ZZ`; `EE`; `EE` (each a change of country; an update that gives the stored country again does not ask) | (a) stored `12` (the slot is asked again with the stored number and the new country); (b) accepted, stored `10000005`, country `EE`; (c) refused `localization.ee.invalid-registration-number` on `countryCode`, as P22 |
| RG8 | Pack applied, C (`10000001`) | `customer.create` D with `"1000{U+00A0}0001"`; in ZZ's company, D in `ZZ` with `"1X000001"` | D saved with `10000001` and the warning `customer.duplicate-registration-number` naming C (args `number` `C-0001`, `customerId` C), as P26; in ZZ, the same: the duplicate index compares the slot's answer, not the input |
| RG9 | Pack applied | `vendor.create` G with `" 1234{U+00A0}567"`; with country `EE` and `"1000 0005"`; with country `EE` and `"1234 567"`; `vendor.update` G with `"q-1001"`; with `"1234567-8 "` | `1234567`; `10000005`; refused `localization.ee.invalid-registration-number` (`registrationNumber`); `Q-1001`; `1234567-8` |
| RG10 | A company set up with the Estonian content under another pack code (no Estonian pack, as P23) | Create with `" 1234 567 "`, `"q-1001"`; with `"1234{U+00A0}567"`, `"{U+200B}1234567"` | Stored as entered, trimmed: `1234 567`, `q-1001` (the core has no rule but trimming, design rule 8; before, `" 1234 567 "` was stored untrimmed); refused `customer.invalid-registration-number` (`registrationNumber`, rule `number-shape`), as today |
| RG11 | ZZ | Create in `ZZ` with `"1-"` repeated 30 times (60 characters); create without a country with `"1-2"`; create in `ZZ` without a number, then `customer.update` giving `"1-2-3"`; the same for a vendor | Accepted and stored as 30 `1`s (the cap counts the slot's answer); `1-2` (not asked to change it); `123` (asked with the country after the command, `ZZ`); the vendor alike, the request naming kind `vendor` |
| RG12 | RG1–RG11, RG13 | Simulate each command | The same result, errors and warnings as the execution; nothing written |
| RG13 | Pack applied: F stored before this change with `" 1234 567"` (version 2); `customer.update` F `1234567` (version 3) | `customer.restore-version` F to version 2 | F's registration number is `" 1234 567"` again: a restore is not normalised (parties decision 7) |

## 2. The annexes (stored snapshots)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RG20 | F created with `" 1234567"` (second run `"1234 567"`, third `"1234{U+00A0}567"`); SI-7 to F (12 Nov, 1 × 4774.00); `customer.update` F `1234567`; SI-8 (19 Nov, 1 × 2604.00) | Read KMD November; file without confirmation; file confirming `INF-A:r:customer:{F}` | One warning (`party` Foxtrot Net OÜ, `amount` 7378.00, `documents` "SI-7, SI-8", `confirmKey` `INF-A:r:customer:{F}`); refused with one `vat.annex-identifier-unconfirmed` naming that key; files with `confirmedWarnings` [that key] once (open question 15's IN46b) |
| RG21 | F stored before this change with `" 1234 567"`; SI-7 (12 Nov, 4774.00); `customer.update` F `1234567`; SI-8 (19 Nov, 2604.00) | Read KMD November; file confirming the key; replay | SI-7's event keeps `" 1234 567"` in its snapshot (decision 5); one warning as RG20 with key `INF-A:r:customer:{F}`; files recording it once; the replayed kernel gives the same preview |
| RG21a | RG21's SI-7 and SI-8; then F restored to the version stored before this change (RG13); SI-9 to F (26 Nov, 1 × 100.00) | Read KMD November | SI-9's snapshot has `" 1234 567"`; one warning (7478.00, "SI-7, SI-8, SI-9", `INF-A:r:customer:{F}`) |
| RG22 | F stored before this change with `"1000 0005"`; SI-7 (12 Nov, 1 × 600.00); `customer.update` F `10000005`; SI-8 (19 Nov, 1 × 600.00) | Read KMD November | No warning; INF-A lists SI-7 and SI-8, both under `10000005` (one partner of 1200.00 reaches the threshold; before, two partners of 600.00 and the party left out silently); the file names `10000005`, never `1000 0005` |
| RG22a | RG22, KMD November filed before this change (INF-A without F's rows) | Read KMD November; `vat.amend-return` November | `next` *Amend*; the preview's difference adds SI-7 and SI-8 to INF-A under `10000005`, removes nothing of F; `vat.return-amended` with the same INF-A difference, `confirmedWarnings` null |
| RG23 | F stored before this change with `"1234 567"`, F2 with `1234567`; SI-7 to F (12 Nov), SI-8 to F2 (19 Nov), 1 × 600.00 each | Read; file confirming F's `r:` key | One warning: `party` Foxtrot Holding OÜ, `amount` 1200.00, "SI-7, SI-8", `confirmKey` `INF-A:r:customer:{F}` (F's id is the lowest, IN46); files recording it once |
| RG23a | RG23, KMD November filed before this change without any confirmation (two partners of 600.00: no warning then); then SI-11 to C dated 29 Nov, 1 × 100.00, posted 10 Dec | `vat.amend-return` November without confirmation; then confirming `INF-A:r:customer:{F}` | Refused with exactly one `vat.annex-identifier-unconfirmed` naming `INF-A:r:customer:{F}` (party Foxtrot Holding OÜ); then `vat.return-amended` with `confirmedWarnings` [`INF-A:r:customer:{F}`]: the amendment needs only that key |
| RG24 | F registered `1234567-8`: SI-7 (12 Nov, 1 × 1200.00); `customer.update` F `12345678`; SI-8 (19 Nov, 1 × 1200.00) | Read KMD November | Two partners: SI-7 warned about (`amount` 1200.00, "SI-7", key `INF-A:r:customer:{F}`), SI-8 listed under `12345678`; the hyphen is not removed (decision 3) |
| RG25 | Tax lines: one party posted as `"q-1001"` and as `"Q-1001"` (1 × 600.00 each), an annex with `RegistrationForm` `Compact` | Calculate; annex warnings | One warning, 1200.00, both documents, one `r:` key |
| RG26 | Tax lines: vendor G posted as `"1000{U+00A0}0005"` and as `"10000005"` (purchase invoices, 1 × 600.00 each), KMD INF-B | Calculate | Both rows listed under `10000005`; no warning |
| RG27 | The pack | `KmdReturn.Definition`, `VdReturn.Definition`, the core test definitions | INF-A and INF-B have `RegistrationForm` `Compact`; VD's annexes, TEST's and CONF's `AsPosted` |
| RG28 | Tax lines: one party posted as `" 1234567"` and as `"1234567"`, 1 × 4774.00 and 1 × 2604.00, an annex with `AsPosted` (default) | Annex warnings | Two warnings as before (4774.00, SI-7; 2604.00, SI-8), both with `confirmKey` `INF-A:r:customer:{F}` (IN47a): `AsPosted` reads the number as posted (the core default is unchanged) |
| RG29 | Tax lines: a party posted as `"{U+200B}"` (nothing left after compacting), 1 × 1500.00, `Compact` | Annex warnings | One warning with the party key `{annex}:p:customer:{id}`: compacted to none, it is a partner without a registration number |
| RG30 | Tax lines: a party posted as `" 1000 0005 "`, 1 × 1500.00, `Compact`; a foreign party posted as `"hrb 12345 b"` and as `"HRB 12345 B"`, 1 × 600.00 each | Calculate; annex warnings | The row lists `10000005` (the compact form); the foreign party is one partner with one warning of 1200.00 (the annex compacts every snapshot, decision 4) |

## Invariants touched (property-tested)

- **One party, one partner, one key** (RG1, RG20–RG25): for any number from a pool (matching and not matching the
  pattern, with letters and hyphens) and any variants of it (white space and format characters, also above the BMP,
  inserted anywhere, ASCII letters in any case), (a) `Compact` of every variant is the same, `Compact` is idempotent and
  leaves no white space or format character, and of any text it keeps exactly the other characters, ASCII letters
  upper-cased; (b) the annex of tax lines of one to three parties whose documents carry random variants of that number,
  in random order, has exactly one partner: when the number matches, every document is listed under the compact number
  once the net reaches the threshold, and there is no warning; when it does not, there is exactly one warning when the
  net reaches the threshold, with all the documents, the net, and the key `r:` of the lowest party id; the result does
  not depend on the order of the lines; (c) `customer.create` / `customer.update` with any variant store the compact
  number (no country), simulated and executed alike.
- **Different numbers stay apart** (RG24): for random variants of `1234567-8` and of `12345678` on one party's
  documents, there are exactly two partners: the `12345678` documents are listed (when their net reaches the threshold)
  and the `1234567-8` documents are warned about (when theirs does), never one merged partner.
- **No business party is dropped silently** (issued-numbers IN30–IN38) now also holds across spacing variants (RG22).
- **Simulate equals commit** for the changed commands (RG12) and **replay gives the same state** (RG21).

## Not in this change

- Contacts (`contact.create` / `contact.update`, CRM) and the company's own registration number: no annex groups by
  them.
- Rewriting party records stored before this change: they are normalised the next time an update gives the number or
  changes the country.
- VAT numbers: compared ignoring spaces and `. - /` already (parties decision 4); VD groups by them as posted.
- Check digits, registry lookups.

## Open questions (decided 3 Dec 2026 by the orchestrator in the spec review; logged on #194)

1. **Upper-casing**: ASCII `a`–`z` only. Registration numbers are compared case-insensitively by the duplicate check
   already; storing them upper case makes the annex and the stored value agree, and leaving other letters alone avoids
   culture rules (Turkish `i`, German `ß`).
2. **Format characters** are removed, read by `Rune`, as for the issued number, because they are invisible and come with
   copy and paste. Without the Estonian pack such a number is still refused by the core shape rule (RG10), as today.
3. **Foreign parties** are only trimmed on input (decision 4); the annex still compacts every snapshot.
4. **A country-only update** re-asks the slot with the stored number (decision 1, RG7a).
5. **Filed periods may show *Amend*** (decision 5, RG22a, RG23a).
6. **The raw cap** of 200 characters before the slot (decision 1, RG6).
