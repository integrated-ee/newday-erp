# Slice 4 — month-end: general, reversing and recurring journals; exchange-rate revaluation

**Goal.** An accountant closes a month in New Day: posts manual general journals (accruals, corrections,
reclassifications) with simulate, lets accruals reverse themselves on the next day, keeps recurring entries
(rent, depreciation) as templates that a schedule posts, and revalues open foreign-currency receivables and
payables at the period-end rate, with the unrealised result reversed on the first day of the next period.
Every posting has a compensating command.

**Status.** Draft by the month-end test author, 1 Dec 2026 (night-3 brief, decisions logged on #194 item 84).
Agents build from it; Villem reviews afterwards.

**Issues:** #63 (general journals, recurring entries with schedules, reversing entries), #69 (exchange-rate
revaluation; open receivables and payables only, see "Not in this stream"). #70 (period close workbench) is not
in this stream beyond scenario G42, which shows that the kernel's soft close already lets a listed close step
post while journals are held back.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events,
journal lines or a typed error (`code`, field). Amounts in EUR unless stated; journal amounts are debit
positive. Every scenario is also simulated: the simulation returns exactly what execute writes and writes
nothing (K3). Rates are base currency per one unit (0.92 EUR per USD), as in Slice 1. 30 Nov 2026 is a Monday.

## Model

- **Module.** `NewDay.Modules.Ledger` (module `ledger`, core, country-neutral). It owns general journals,
  recurring journal templates and revaluation. It reads finance (accounts, posting groups, tax categories,
  currencies, periods) and payments (open items) through their public types; neither knows it.
- **General journal.** `journal.post` posts one balanced entry in the base currency, numbered from the series
  `GJ` (GJ-1, GJ-2, ...; the number is the entry's document number). The journal is stream
  `ledger.journal/{company}:{no}` (`JournalPosted`, then possibly `JournalReversed`). A line without its own text
  takes the journal's description. Lines carry dimensions as on document lines.
- **Control and VAT accounts are refused** (decision of the night-3 brief): a journal line may not name an
  account that a customer posting group uses as its receivables account, a vendor posting group as its payables
  account, or a tax category as one of its VAT accounts (payable, deductible, reverse-charge payable)
  (`journal.control-account`), because party balances and the VAT return read only the documents' own lines. The
  check uses the setup as it is when the journal posts, so an account that becomes a control account later is
  refused from then on. Accounts with direct posting off are refused too (`account.no-direct-posting`).
- **Reversing.** `reverseOn` on `journal.post` posts, in the same command, a second entry on that date with
  every line negated (same number GJ-n). `journal.reverse` is the compensating command: it negates the journal's
  entry on the given date and, when the journal reversed itself automatically, also negates that automatic
  reversal (on the later of its own date and the given date), so the journal's net effect on every account is
  zero. A journal is reversed once.
- **Recurring journal.** A template is a versioned record `ledger.recurring-journal/{company}:{code}` (code,
  description, lines, `reverseNextDay`), saved by `journal.create-recurring` and `journal.update-recurring`
  (no events; the record's version history is the kernel's). `journal.post-recurring` (code, posting date)
  posts the template's current lines as a general journal (`JournalPosted` with `recurringCode`). A template is
  posted at most once per posting date: a second posting for the same date is refused
  (`journal.recurring-already-posted`) unless the first was reversed, also under concurrency. A schedule runs it:
  the step `journal.post-recurring` with arguments `{"code":"RENT"}`; the scheduler's input
  `RecurringJournalInput` fills `postingDate` with the occurrence's date in the schedule's time zone.
- **Revaluation.** `revaluation.post` (posting date = the last day of an accounting period) revalues every
  item that is open on that date, is an invoice or a credit memo (role `Invoice` or `CreditMemo`, sales or
  purchases), and is in a currency other than the base currency, at the rate valid on the date
  (`ExchangeRates.Lookup`, the stored ECB or manual rates). "Open on the date" means: posted on or before it,
  not reversed on or before it, and its amount minus the settlements dated on or before it that were not
  unapplied on or before it. Payment items are not revalued: an unapplied payment is a prepayment, a
  non-monetary item kept at its transaction rate (IAS 21, RTJ 1 p.97; design doc tab 2).
  - Per item: `revalued = round(open amount × rate, base decimals, half away from zero)`,
    `difference = revalued − open base amount`. Items with a zero difference get no line.
  - One entry on the date, numbered from series `RV` (RV-1, ...): one line per item on its control account
    naming its party, text = the item's document number, source amount 0 in the item's currency (the item's
    foreign-currency balance does not change); then one credit line to the unrealised gains account for the
    total of positive differences and one debit line to the unrealised losses account for the total of negative
    ones (each only when not zero). Items are ordered by currency code, then document number (ordinal).
  - The same command posts the reversal of that entry on the next day, the first day of the next period, with
    the same number. So the open items stay as booked (`remainingAccounting` unchanged), and a later settlement
    realises the full difference against the original rate, as today.
  - The accounts come from the ledger setup, a record `ledger.setup/{company}` set by `ledger-setup.set`
    (`unrealizedGainsAccount`, `unrealizedLossesAccount`; null keeps, empty clears). A country pack gives a
    company without a ledger setup its accounts (slot `LedgerSlots.PackSetup`).
  - One revaluation per date: another for the same date is refused unless the earlier one was reversed.
    `revaluation.reverse` (the compensating command) negates both entries on their own dates.
- **Estonian pack version 8** adds accounts 3520 "Realiseerimata kasum valuutakursi muutustest" (income) and
  4520 "Realiseerimata kahjum valuutakursi muutustest" (expense), the number series GJ (`GJ-`) and RV (`RV-`), and
  gives the ledger setup 3520 and 4520.
- **Scopes.** A new scope `ledger.post` covers `journal.*` and `revaluation.*`; `ledger-setup.*` is
  `setup.admin`. The seeded Bookkeeping permission set gains `journal.*` and `revaluation.*`.

Givens used below: company "Demo OÜ", base EUR, fiscal year 2026 with monthly periods open, the Estonian pack
version 8 applied; customer C (receivables 1200), vendor V (payables 2100); USD created with rate 0.92 from
1 Nov. Accounts: 1020 bank, 2000 short-term loans, 4100 operating expenses, 1300 other receivables,
2410/1310/2411 VAT, 3520/4520 unrealised gains/losses.

## 1. General journal (#63)

| # | Given | When | Then |
| --- | --- | --- | --- |
| G1 | Company with the pack | `journal.post` 30 Nov, "November rent accrual", lines 4100 +500.00 "Office rent", 2000 −500.00 | `JournalPosted` GJ-1 with the lines as given; one entry dated 30 Nov, document GJ-1, text "November rent accrual": 4100 debit 500.00 "Office rent", 2000 credit 500.00 "November rent accrual"; number GJ-1 drawn |
| G2 | — | Simulate G1, then execute it, then post another | Simulate shows the same entry and the number preview GJ-1 and writes nothing; the real journals get GJ-1 and GJ-2 |
| G3 | G1 committed with id X | `journal.post` with id X again; with id X and another amount | The original result, nothing new written (duplicate); `kernel.command-id-reused` |
| G4 | Dimension DEPT (global 1) with value SALES | G1 with DEPT=SALES on the 4100 line; with DEPT=NOPE | The 4100 line has global 1 = SALES and the set id of {DEPT=SALES}; the 2000 line none. NOPE: `dimension.value-not-found` (`lines[0].dimensions[0]`) |
| G5 | — | Blank description; no lines; amount 0 or 10.001; lines 100.00 and −99.99 | `journal.description-required` (`description`); `journal.no-lines` (`lines`); `journal.amount-invalid` (`lines[i].amount`); `journal.unbalanced` (`lines`, args `difference` 0.01). Field errors are reported together; the balance is checked only when every amount is valid |
| G6 | — | A line on account 9999; on a blocked account; on an account with direct posting off | `account.not-found`, `account.blocked`, `account.no-direct-posting` (`lines[i].account`) |
| G7 | — | A line on 1200, 2100, 2410, 1310 or 2411 | `journal.control-account` (`lines[0].account`, args `account`); nothing posted, no number drawn |
| G8 | Customer posting group EXPORT2 created with receivables account 1300 | A line on 1300 | `journal.control-account`: the setup decides, not the account's direct-posting flag |
| G19 | Every tax category on 2410 (STANDARD, ACCOMMODATION, REDUCED-9, PRESS) moved to a new 2412; EXPORT2 (G8) moved from 1300 to a new 1301 | A line on 2410; on 1300; on 2412; on 1301 | `journal.control-account` for all four: an account a posting group or tax category ever named stays refused (append-only), so balances already on it cannot be moved by hand |
| G9 | October closed; November soft-closed allowing only `revaluation.post` | `journal.post` 15 Oct; 30 Nov | `period.closed` (`postingDate`, suggestion `period.reopen`); `period.soft-closed` |
| G10 | A company without series GJ (accounts made by hand) | `journal.post` | `kernel.unknown-number-series` |

## 2. Reversing (#63)

| # | Given | When | Then |
| --- | --- | --- | --- |
| G11 | — | G1 with `reverseOn` 1 Dec | Two entries, both document GJ-1: 30 Nov as in G1, and 1 Dec with 4100 −500.00, 2000 +500.00; one number drawn; `JournalPosted` has `reverseOn` 1 Dec |
| G12 | — | `reverseOn` 30 Nov or 29 Nov (not after the posting date) | `journal.reverse-date-invalid` (`reverseOn`) |
| G13 | December closed | G1 with `reverseOn` 1 Dec | `period.closed` (`reverseOn`); nothing posted, no number drawn |
| G14 | G1 posted (GJ-1) | `journal.reverse` GJ-1 on 30 Nov | `JournalReversed` (GJ-1, 30 Nov); one entry 30 Nov, document GJ-1: 4100 −500.00, 2000 +500.00; 4100 and 2000 back to 0 |
| G15 | GJ-1 reversed | `journal.reverse` GJ-1 again; GJ-9; GJ-1 dated 29 Nov (before it); dated in closed October | `journal.already-reversed` (`journalNo`); `journal.not-found` (`journalNo`); `journal.reverse-before-posting` (`postingDate`); `period.closed` (`postingDate`) |
| G16 | G11 posted (GJ-1 reversing on 1 Dec) | `journal.reverse` GJ-1 on 30 Nov (before the automatic reversal) | Two entries: 30 Nov 4100 −500.00, 2000 +500.00; 1 Dec 4100 +500.00, 2000 −500.00. Over all four GJ-1 entries every account nets to 0 |
| G17 | G11 posted | `journal.reverse` GJ-1 on 1 Dec or 5 Dec (on or after the automatic reversal) | `journal.reverse-after-automatic-reversal` (`postingDate`, args `no` GJ-1, `reverseOn` 2026-12-01): the journal already took itself back; a reversal then would only post and take back the same amounts |
| G18 | DEPT is global dimension 1; GJ-1 posted with DEPT=SALES on 4100; then the global dimensions change (PROJECT is global 1) | `journal.reverse` GJ-1 | The reversal lines carry the original lines' dimensions (global 1 = SALES, the same set id), so 4100 nets to 0 per dimension value |

## 3. Recurring journals (#63)

| # | Given | When | Then |
| --- | --- | --- | --- |
| G20 | — | `journal.create-recurring` RENT "Office rent", 4100 +500.00 / 1020 −500.00 | Record version 1 (code, description, lines, `reverseNextDay` false); no events, no entry |
| G21 | — | Code blank, lower case or with spaces; RENT again; unbalanced lines; a line on 1200 | `journal.code-invalid` (`code`); `journal.recurring-exists` (`code`); `journal.unbalanced` (`lines`); `journal.control-account` (`lines[0].account`) |
| G22 | RENT version 1 | `journal.update-recurring` RENT lines 4100 +550.00 / 1020 −550.00; unknown code | Version 2 with the new lines, description kept, version 1 in the history; `journal.recurring-not-found` (`code`) |
| G23 | RENT version 2 | `journal.post-recurring` RENT 30 Nov | GJ-1 on 30 Nov, text "Office rent", 4100 +550.00, 1020 −550.00; `JournalPosted` with `recurringCode` RENT |
| G24 | G23 committed | `journal.post-recurring` RENT 30 Nov with another command id; after `journal.reverse` GJ-1, again | `journal.recurring-already-posted` (`postingDate`, args `no` GJ-1), nothing posted; after the reversal it posts GJ-2 |
| G25 | RENT with `reverseNextDay` | `journal.post-recurring` RENT 30 Nov | GJ-1 on 30 Nov and its reversal on 1 Dec |
| G26 | RENT; account 4100 blocked afterwards | `journal.post-recurring` RENT 30 Nov | `account.blocked` (`lines[0].account`): the accounts are checked again when posting |
| G27 | RENT | `schedule.create` with step `journal.post-recurring` `{"code":"RENT"}`, monthly; with `{}` | Saved (the input fills `postingDate`); `{}`: `schedule.step-invalid` (`steps[0].arguments`) |
| G28 | The schedule "0 6 1 * *" Europe/Tallinn | It runs on 1 Dec 2026 06:00 local time | `RecurringJournalInput` fills `postingDate` 1 Dec (the occurrence's local date, keeping the step's command id and code); GJ-1 is posted on 1 Dec |
| G29 | RENT with `reverseNextDay`; December closed | `journal.post-recurring` RENT 30 Nov | `period.closed` (`postingDate`, the command's only date; args `date` 2026-12-01); the message says it is the automatic reversal on 2026-12-01, the day after the posting date, that cannot post |

## 4. Exchange-rate revaluation (#69)

Givens: SI-1 to C, 124.00 USD posted 5 Nov at 0.92 (114.08 EUR); PI-1 from V, 1000.00 USD posted 5 Nov at 0.92
(−920.00 EUR on 2100); USD 0.95 from 30 Nov.

| # | Given | When | Then |
| --- | --- | --- | --- |
| G30 | SI-1, PI-1 | `revaluation.post` 30 Nov | RV-1. Entry 30 Nov: 2100 (V) −30.00 "PI-1", 1200 (C) +3.72 "SI-1", 3520 −3.72, 4520 +30.00; item lines have source amount 0.00 USD. Entry 1 Dec: the same negated, document RV-1. `RevaluationPosted` (RV-1, 30 Nov, reversal 1 Dec, items PI-1 (−1000.00, −920.00, 0.95, −950.00, −30.00) and SI-1 (124.00, 114.08, 0.95, 117.80, 3.72), gains 3.72, losses 30.00) |
| G31 | G30 | Payment 124.00 USD from C on 10 Dec at 0.96 applied to SI-1 | SI-1 and its booked 114.08 unchanged by the revaluation; the settlement realises the full 4.96 gain on 3510 against the original rate; 3520 nets to 0 after 1 Dec |
| G32 | SI-1 half paid (62.00 USD on 20 Nov at 0.95) | `revaluation.post` 30 Nov | SI-1 revalued on what is open: 62.00 USD booked 57.04, revalued 58.90, difference 1.86 |
| G33 | SI-1 paid in full on 3 Dec; PI-2 (10.00 USD) posted 2 Dec | `revaluation.post` 30 Nov, run after both | SI-1 still revalued in full (open on 30 Nov); PI-2 not (posted after) |
| G34 | SI-1 paid on 20 Nov, that settlement unapplied on 2 Dec | `revaluation.post` 30 Nov | SI-1 not revalued (settled on 30 Nov) |
| G35 | SI-2 in EUR; PR-1, 50.00 USD received from C and not applied | `revaluation.post` 30 Nov | Neither is revalued (base currency; payment) |
| G36 | Only items at an unchanged rate (USD 0.92 on 30 Nov) | `revaluation.post` 30 Nov | `revaluation.nothing-to-revalue` (`postingDate`); no number drawn |
| G37 | PI-1 and PI-2 of 1.00 USD each at 0.92; USD 0.925 on 30 Nov | `revaluation.post` 30 Nov | Each item: 0.925 rounds half away from zero to 0.93, difference −0.01 per item; losses 0.02 (per item, not 1.85 − 1.84 on the total) |
| G38 | The ledger setup without an unrealised losses account | G30 | `setup.missing-account` with suggestion `ledger-setup.set`; nothing posted |
| G39 | — | `revaluation.post` 27 Nov; 31 Dec 2026 (no 2027 periods) | `revaluation.not-period-end` (`postingDate`); `period.not-open` (the reversal day 1 Jan 2027 has no period) |
| G40 | G30 (RV-1) | `revaluation.post` 30 Nov again; after `revaluation.reverse` RV-1, again | `revaluation.already-posted` (`postingDate`, args `no` RV-1, suggestion `revaluation.reverse`); after the reversal: RV-2 |
| G41 | G30 | `revaluation.reverse` RV-1; again; RV-9 | Entries 30 Nov and 1 Dec negating RV-1's; `RevaluationReversed` RV-1; 1200, 2100, 3520 and 4520 net 0 over RV-1. Again: `revaluation.already-reversed` (`revaluationNo`); `revaluation.not-found` (`revaluationNo`) |
| G42 | November soft-closed allowing only `revaluation.post` | `revaluation.post` 30 Nov; `journal.post` 30 Nov | The revaluation posts; the journal is refused `period.soft-closed` |
| G43 | Company EE | `countrypack.apply` EE (version 8) | Accounts 3520 and 4520, series GJ and RV, ledger setup 3520 / 4520 |
| G44 | G43 | `ledger-setup.set` unrealised losses 4510; gains 9999 | Record version 2 with 3520 / 4510, no events; 9999: `account.not-found` (`unrealizedGainsAccount`) |
| G45 | SI-1 124.00 USD (0.92, 0.95 on 30 Nov); SI-2 124.00 GBP at 1.15 (142.60), GBP 1.12 from 30 Nov | `revaluation.post` 30 Nov | Each currency at its own rate; GBP items first: SI-2 (124.00, 142.60, 1.12, 138.88, −3.72), then SI-1 (+3.72); gains 3.72, losses 3.72 |
| G46 | As G45, but the GBP rate imported from ECB for 5 Nov only (a publication of 6 Nov on is missing) | `revaluation.post` 30 Nov | `currency.rate-outdated`: one currency without a usable rate refuses the whole run; nothing posted, no number |
| G47 | — | `ledger-setup.set` with gains 2410 or 1200, losses 2100 | `ledger-setup.control-account` (`unrealizedGainsAccount` / `unrealizedLossesAccount`, args `account`) |
| G48 | A database where the company applied Estonian pack 7 and posted SI-1 (124.00 USD) and EXPORT2 on 1300 before the ledger module was installed | The ledger module is added; `countrypack.apply` EE (upgrade to 8); then `journal.post`, a line on 1300, `revaluation.post` 30 Nov | The upgrade gives 3520, 4520, GJ, RV and the ledger setup; GJ-1 posts; 1300 is refused `journal.control-account`; RV-1 revalues SI-1 (+3.72): the module's rows are built from the existing event log (decision 14) |

## 5. Contracts and access

| # | Given | When | Then |
| --- | --- | --- | --- |
| G50 | The shipped distribution | Contracts | The ledger module handles exactly `journal.post`, `journal.reverse`, `journal.create-recurring`, `journal.update-recurring`, `journal.post-recurring`, `revaluation.post`, `revaluation.reverse`, `ledger-setup.set`; every command and field has one en and one et label; every error code has en and et texts |
| G51 | — | Scope of each command | `journal.*` and `revaluation.*`: `ledger.post`; `ledger-setup.set`: `setup.admin` |
| G52 | GJ-1 and template RENT exist | As an agent (also acting for a person): `journal.post`, `journal.reverse` GJ-1, `journal.post-recurring` RENT, `journal.create-recurring` PARKING, `journal.update-recurring` RENT; simulated too | `journal.person-only`; nothing posted or saved, no number drawn. Manual journals and the templates a person's schedule posts are a person's decision |
| G53 | The monthly RENT schedule saved by a person (G28) | It runs | It runs as that person (schedule owner, #194 item 35), so GJ-1 posts; the audit names the person |
| G54 | The same schedule saved by an agent | It runs | The run is refused `journal.person-only` and recorded as refused |
| G55 | §4 givens | `revaluation.post` 30 Nov as an agent | Posts RV-1: revaluation is computed from the stored rates, not chosen by the agent |

## Invariants (property-tested)

- Random sequences of journals (some reversing), reversals and recurring postings: every entry balances,
  simulate equals execute, a refused plan changes nothing, replay rebuilds identical state, every entry is
  audited; GJ numbers are GJ-1..GJ-n with no gap or duplicate; a reversed journal nets to zero on every
  account; a journal not reversed adds exactly its lines on its posting date and nets to zero once it reversed
  itself; a template is
  posted at most once per date among the journals that hold.
- Retrying any committed journal command with its id changes nothing.
- Random USD items (sales and purchase invoices, open credit memos, part payments of both, settlements dated before
  and after the revaluation date) and a random closing rate: each revalued
  item's line equals `round(open × rate) − open base amount`; item lines plus the gains and losses lines
  balance; after the automatic reversal every account is back to its balance without the revaluation; the
  receivables or payables balance of every party on the revaluation date equals the sum of its items' amounts open on
  that date, revalued.
- On PostgreSQL: the same script gives the same results as in memory; 20 concurrent journals get GJ-1..GJ-20;
  two concurrent postings of one template for one date, and two concurrent revaluations of one date, commit
  exactly once.

## Known limits (follow-up issue)

- **Items posted before the first accounting period** (opening balances migrated with an earlier date) are not
  revalued: the revaluation reads the per-month item rows from the company's first period on.
- **Revaluation reads grow with history**: each run reads one row per currency and month since the first period, and
  every item ever opened in those months. Fine for years of a small company; a later index of open items only is the
  follow-up.

## Not in this stream

- **Revaluing foreign-currency bank accounts.** Bank accounts with a currency come with #68 (bank stream, not on
  this branch's base). The rest of #69 stays open; the same `revaluation.post` will add bank-account lines.
- **Foreign-currency general journals.** Journals post in the base currency only.
- **The designed general journal screen** (one of the eight core layouts). The generated command forms work;
  the designed layout is a follow-up.
- **#70** (close workbench, blockers, accruals checklist, close command). Only G42 shows the kernel's soft close.
- **Variable or balance-type recurring methods** (BC's Variable/Balance). Templates are fixed amounts.

## Open questions (decided)

1. **One new module `ledger`** for journals and revaluation, rather than finance (which cannot read payments'
   open items) and payments (journals are not payments). #70 lands here too. The architecture test's
   `CoreAssemblies` list gains it (a change to a test file on `main`, as with purchases).
2. **Signed amounts** on journal lines (debit positive), as everywhere in the kernel, rather than debit and
   credit columns; a UI may still show two columns.
3. **Journal descriptions are required**: every manual entry says why (audit, explain).
4. **Control accounts by setup**: the refusal follows what posting groups and tax categories name now, so a new
   posting group's account is protected at once; a direct-posting flag alone would miss VAT accounts, which have
   it on. VAT settlement transfers need their own command later (tax-returns stream), because the VAT return
   reads only document tax lines. **Confirmed by the orchestrator (1 Dec, night 3):** journals refuse receivables,
   payables and VAT accounts; the VAT settlement gets its own command later (#299).
5. **Reversal of a self-reversing journal** undoes both entries, so `journal.reverse` always leaves the journal's
   net effect at zero.
6. **Recurring templates are records** (versioned, no events), like the payment setup; a posting is a journal.
   "At most once per date" protects a manual run and a scheduled run of the same day; command ids alone would
   not.
7. **Revaluation reverses itself** on the next day (the brief's decision), so settlement keeps computing the
   realised difference against the original rate, and no open item changes. A settlement dated on or before a
   revaluation date but entered after the revaluation leaves that period's unrealised amount overstated until
   the reversal next day; revaluing again needs `revaluation.reverse` first.
8. **Only invoices and credit memos are revalued**; payment items (prepayments) are not (IAS 21, RTJ 1 p.97).
9. **Rounding per item**, half away from zero, at base currency decimals, as the realised differences.
10. **The revaluation date must be a period end** and the next day must be in an open period, so the reversal
    can post; otherwise refused.
11. **Nothing to revalue is refused** (`revaluation.nothing-to-revalue`) rather than recording an empty run.
12. **Separate unrealised accounts** (3520, 4520) in the Estonian pack, so reports can tell realised from
    unrealised; both sit in financial income and expense like 3510/4510. They live in a new ledger setup record,
    not in the payment setup, so the payment setup's shape is unchanged.
13. **Number series** GJ and RV come with Estonian pack version 8, like PR and PM came with version 6; a company
    without them is refused `kernel.unknown-number-series`.
14. **What the handlers decide on** (implementation, night 3). A handler reads streams by key and cannot list a
    category, so the ledger keeps synchronous projection rows: the receivables, payables and VAT accounts per company
    (one row per finance event type, as the latest creation or change of each group and category names them); the
    journals of one template and date and the revaluations of one date (reading them makes two racers conflict); the
    invoices and credit memos per company, currency and posting month (a revaluation reads the months from the first
    accounting period on for each currency the company created, never the base currency's rows); and the currencies a
    company created. Rows are folded from the event log when the module is added to an existing database.
15. **A revaluation keeps the accounts it posted to** in a record (`ledger.revaluation-accounts`), so
    `revaluation.reverse` negates exactly what was posted even after the ledger setup changed; `RevaluationPosted`
    carries only the amounts.
16. **Journals are person-only** (orchestrator, after review, #194): `journal.post`, `journal.reverse` and
    `journal.post-recurring` refuse an agent actor (`journal.person-only`), also one acting for a person. A
    schedule runs as its owner, a person, so recurring journals still post on schedule. Revaluation is allowed for
    agents: it is computed from the stored rates. Template commands (`journal.create-recurring`, `journal.update-recurring`) are person-only too
    (re-review): otherwise an agent could edit what a person's schedule then posts as that person.
17. **Control accounts are remembered** (append-only): an account a posting group or tax category ever named stays
    refused after the setup moves on, so balances already posted there by documents cannot be moved by hand.
18. **A reversal keeps the original dimensions**, not the current global-dimension slots, so every dimension value nets
    to zero.
19. **No reversal on or after the automatic reversal date** (`journal.reverse-after-automatic-reversal`): it would only
    post and take back the same amounts; before that date `journal.reverse` undoes both entries (decision 5).
20. **The ledger setup refuses control accounts** (`ledger-setup.control-account`) as unrealised accounts, for the
    same reason journals do.
