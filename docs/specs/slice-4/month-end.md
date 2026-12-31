# Slice 4 — month-end: general, reversing and recurring journals; exchange-rate revaluation

**Goal.** An accountant closes a month in New Day: posts manual general journals (accruals, corrections,
reclassifications) with simulate, lets accruals reverse themselves on the next day, keeps recurring entries
(rent, depreciation) as templates that a schedule posts, and revalues open foreign-currency receivables and
payables at the period-end rate, with the unrealised result reversed on the first day of the next period.
Every posting has a compensating command.

**Status.** Draft by the month-end test author, 1 Dec 2026 (night-3 brief, decisions logged on #194 item 84).
Agents build from it; Villem reviews afterwards. §6 (what a revaluation reads, #301) added 14 Dec 2026 by the
orchestrator; it amends decision 14 and resolves both known limits.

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
| G52 | GJ-1 and template RENT exist | As an agent (also acting for a person): `journal.post`, `journal.reverse` GJ-1, `journal.post-recurring` RENT, `journal.create-recurring` PARKING, `journal.update-recurring` RENT; simulated too | `journal.person-only`; nothing posted or saved, no number drawn. Manual journals and the templates a person's schedule posts are a person's decision. *Amended by [agent-journals](../agent-journals.md) (#1105): `journal.post` and `journal.reverse` wait for a person's approval instead* |
| G53 | The monthly RENT schedule saved by a person (G28) | It runs | It runs as that person (schedule owner, #194 item 35), so GJ-1 posts; the audit names the person |
| G54 | The same schedule saved by an agent | It runs | The run is refused `journal.person-only` and recorded as refused |
| G55 | §4 givens | `revaluation.post` 30 Nov as an agent | Posts RV-1: revaluation is computed from the stored rates, not chosen by the agent |

## 6. Reading only the items still open (#301)

**Issue:** #301 (review of #63/#69), and the foreign-currency part of #318 (period close). Amends decision 14 and
resolves both known limits. **No contract change:** no command, event, field or error code is added or changed;
G30–G48 hold as written, and so do the period-close scenarios PC20–PC29 and PC60–PC63.

Today `revaluation.post`, and the close blocker that computes the same thing (period-close decision 13), read one row
per foreign currency and month from the first accounting period on, and every invoice and credit memo listed there,
settled or not. The read set grows with history: 20,000 items are 20,000 reads, each a shared advisory lock in phase 2
on PostgreSQL, enough to exhaust the lock table (SQLSTATE 53200, a crash, not a typed refusal); a change to any of
them reruns the command; each month row is rewritten whole on every posting. Items posted before the first period
are never read.

### Decisions

21. **The open items are two synchronous projections of the ledger module**, written by the kernel in the commit of
    the command whose events change them (simulate folds them in the plan's overlay and writes nothing). Nothing else
    writes them. Shapes (all in ordinal order as stated, so equal contents serialise equally):
    - `LedgerItemEntry(DocumentNo, Currency, PostingDate)`: an invoice or credit memo (role `Invoice` or
      `CreditMemo`, sales or purchases).
    - `LedgerItemMonth(Currency, Month, EarliestPosting)`: Month is the first day of a month in which an invoice or
      credit memo of the bucket in that currency had an event (by the event's date); EarliestPosting is the earliest
      posting date among those items. It only ever goes down.
    - `ledger.open-items/{company}:{bucket}`, row `LedgerOpenItems(Entries, Months)`: `Entries` are the bucket's
      invoices and credit memos **open now** (not reversed, remaining in their own currency not 0), by document
      number; `Months` are its `LedgerItemMonth`s, by currency then month.
    - `ledger.item-activity/{company}:{bucket}:{yyyy-MM}`, row `LedgerItemActivity(Entries)`: the bucket's invoices
      and credit memos with an event dated in that month, each once, by document number.
    - Both fold `payments.item-opened`, `payments.item-settled` (a write-off is a settlement), `payments.item-unsettled`
      and `payments.item-reversed`, seeing the item's state before and after the event (ADR 0017): the open row takes
      the item out as it was before the event, puts it in as it is after, and adds the event's month to `Months`; the
      activity row of the event's month adds the item. Payment items are never listed. The rows hold no party and no
      name, so nothing personal.
    - The key sees only the stream and the event, so an event of a payment item (and of an item in any currency)
      always reaches its bucket's rows: when a row exists, its version rises with its state unchanged (only a row that
      does not exist yet and folds to null is not written, `ModuleCatalog.FoldRow`). A row's version therefore counts
      every item event of its bucket (and, for activity rows, of its month), and tests compare versions only between
      a live and a rebuilt row, never against a count of listed items.
    - **Not a record saved by commands.** Every handler that opens, settles, unapplies or reverses an item (sales,
      purchases, payments, write-offs, refunds and the modules that open items through `OpenItems.Open`) would have
      to read and save it, so two settlements of different items would conflict with each other and rerun; and
      payments would have to know a ledger concern. A synchronous row is folded under the commit's locks without being
      in the writer's read set, so writers never rerun each other, and replay rebuilds it.

22. **Split by document number into 16 buckets, not one row per currency.** The bucket of a document number is
    computed over the raw `DocumentNo` of the item's stream key (as in the event, not trimmed or case-folded) as UTF-8
    bytes: `h` = FNV-1a, 32 bit (offset basis 2166136261 = `0x811C9DC5`, prime 16777619 = `0x01000193`, for each byte
    `h = (h XOR byte) × prime mod 2^32`); bucket = `(h XOR (h >> 16)) AND 15`, written as two digits `00`–`15`. Never
    `string.GetHashCode` (randomised per process). Why fold the halves: the high bits alone put sequential numbers
    together (SI-0 to SI-9 all have the top four bits 7), the low bits alone depend weakly on the last character; the
    fold spreads them. Test vectors: SI-1 `h` = `0x760B917F`, bucket `04`; PI-1 `0x23ABDB34`, `15`; SC-1 `0xC1082BD1`,
    `09`; SI-2 `0x770B9312`, `09`.
    - Why not per currency: a synchronous projection's key sees only the stream and the event (ADR 0017 item 1), and
      `payments.item-settled`, `-unsettled` and `-reversed` do not carry the currency; but every event of an item is on
      its stream `payments.open-item/{company}:{no}`, so the number routes all of them to one bucket. Each entry
      carries its currency, and a reader selects by currency.
    - This is also the hot-spot split: an item event writes two ledger rows of its bucket, so writers of different
      items rarely share a row lock, and a row holds about a sixteenth of the company's open items. If rows still
      grow too large, the bucket count is raised by renaming the categories (`ledger.open-items.v2`,
      `ledger.item-activity.v2`): the kernel folds the new ones from the log on first use and drops the old ones
      (decision 26), so no command or result changes.
    - Rejected: a per-currency key (needs a kernel overload whose key sees the stream's state, open question 1); the
      currency added to the settlement events (events already in the log lack it); one row per company (rewritten
      whole by every item event of the company).

23. **Every currency is listed, the base currency too.** A fold cannot tell the company's base currency (no item
    event carries it, and a fold reads nothing but its row and the event), and a rate of 1 does not mean the base
    currency. The revaluation uses only entries and months in another currency (decision 25), so base-currency
    entries never rerun it; they only make the rows bigger. The entries are bounded by what is open, not by history;
    the months grow by one per currency and month with an item event (a few per month, never pruned).

24. **What a revaluation on D reads.** In each of the 16 open rows it selects the entries in a currency other than
    the base currency posted on or before D, and the `Months` in such a currency with Month from D's month on and
    EarliestPosting on or before D. For each selected (Currency, Month) it reads that month's activity row of the
    bucket and selects its entries in that currency posted on or before D. The candidates are all selected entries,
    each once. For each candidate it reads the item and computes the amount open on D by §4's rule, unchanged. Rates
    are looked up only for a currency with at least one candidate whose amount open on D is not 0 (as today);
    currencies without a usable rate are reported in ordinal order (as today). It no longer reads the first period,
    the per-month rows or the list of currencies.
    - **Why nothing is missed.** An item open on D but not open now has an event dated after D: if every event of
      the item were dated on or before D, the settlements counted on D would be exactly the ones that hold now, so
      the amount open on D would be the amount open now, 0; and a reversal dated on or before D excludes it on D
      too. That event's month M is D's month or later, so the item is in the activity row of (its bucket, M), and its
      bucket's `Months` has (its currency, M) with EarliestPosting at most its posting date, which is on or before D:
      the pair is selected (G33, G34, G57).
    - **Bounded.** An item leaves the open row in the commit that closes it (a settlement or write-off to 0, a
      reversal) and comes back with an unapplication. Activity rows are never pruned, but only months from D's on are
      read: normally D's month and the next.

25. **Value reads.** The revaluation reads every open row, activity row and item with `IReadContext.Use`, keeping only
    what it uses. `Use` accepts only values with equality and no collections (`RecordingReadContext.HasValueEquality`
    refuses any `IEnumerable` but `string`), so a row's selection is a canonical string, with no kernel change:
    - of an open row, `"{entries}#{months}"`: the selected entries as `Currency|yyyy-MM-dd|DocumentNo` joined by `;`
      in ordinal document-number order, and the selected months as `Currency|yyyy-MM` joined by `;` in currency then
      month order (only Currency and Month, not EarliestPosting); e.g. `"USD|2026-11-05|PI-1;USD|2026-11-05|SI-1#USD|2026-11;USD|2026-12"`; inside a currency code or document number the characters `%`, `|`, `;` and `#` are percent-escaped (`%25`, `%7C`, `%3B`, `%23`, `%` first), so every selection reads back exactly;
    - of an activity row, its selected entries in the same form;
    - of an item, a record without collections: role, party, account, currency, posting date, whether it was reversed
      on or before D, and the amount and base amount open on D.

    So a change the run does not use does not rerun it: anything in the base currency, payment items, items posted
    after D, and a settlement dated after D of an item that stays open and already had an event in that month (G63).
    An item posted after D never changes a selection: it is not a selected entry, and it can lower a month's
    EarliestPosting only to its own posting date, after D, so a pair selected before stays selected with the same
    (Currency, Month) and a pair not selected (EarliestPosting after D, or no pair) stays not selected. A change the
    run uses does rerun it, and the kernel decides it again on the new state, never committing a result from the
    items as they were (G64): a posting, settlement, credit memo or unapplication dated on or before D of an item it
    uses; a settlement dated after D that closes an item it uses (the item moves from the open row to an activity
    row); an unapplication that reopens an item posted on or before D; the first event, in a month from D's on, of a
    foreign-currency item posted on or before D.

26. **Existing companies: derived on first use, not rebuilt by a command.** The kernel folds a synchronous category it
    has not built yet from the whole event log on first use (#271, ADR 0018), as it did for decision 14's rows (G48),
    and drops the rows of categories no module registers any more: `ledger.currency-items` and `ledger.currencies`
    are retired in this change (the revaluation was their only reader). In memory, `Replay()` builds the new rows.
    - Why not a command: the rows are derived from events, not business data (design rule 1), so the kernel derives
      them; a rebuild command would itself read every item of a company in one command (the read this change
      removes), would have to run for every company before its next revaluation, and would race settlements.
    - Rolling deploy: as with any new synchronous projection (period-close decision 16), deploy the version that
      registers the rows, then `RebuildProjectionsAsync` if an older server committed item events meanwhile.
    - Rollback: the previous release drops the new categories' rows on its first use (and refolds its own retired
      ones). Before the next revaluation or close after returning to this release, restart it so its first use
      folds them again, or run `RebuildProjectionsAsync`; never run a revaluation or close on this release while
      item events committed by the previous release are missing from its rows, as it would see too few open items.

27. **Items posted before the first period are revalued.** "Before the first period" is a posting date earlier than
    the first day of the company's earliest accounting period: documents posted while the company had no calendar,
    such as opening balances migrated with their own dates. They are revalued like every other item: open on D by
    §4's rule, at D's rate, against their booked base amount, in the RV entry dated D (an open period) and its
    reversal on D + 1, so nothing posts before the first period.
    - **Live effect.** In a company with foreign-currency invoices or credit memos posted before its first period and
      open on a revaluation date, the next revaluation includes them. A revaluation that holds from before this
      change on the end of a period still open left them out, so closing that period is blocked
      `revaluation.not-posted` until it is reversed and posted again (G58). Closed periods keep their revaluation as
      posted; only reopening one brings the blocker back.

28. **The period close reuses it in this change.** The ledger's close blocker computes "what `revaluation.post` on
    the period end would revalue now" through the same computation, so its foreign-currency check reads the same rows
    from this change on, with no code of its own (G65). The rest of #318 (the project directory and per-project
    streams, inbound e-invoices of the period, lock batching, a 3,000-project scale test) is not in this change; #318
    stays open for it.

### Scenarios

Givens: §4's (SI-1 124.00 USD and PI-1 1000.00 USD posted 5 Nov at 0.92; USD 0.95 from 30 Nov), with USD at 0.92
from 1 Oct, unless stated. "SI-0": the company first posts without a calendar: USD 0.90 from 1 Dec 2025; SI-0 to C,
200.00 USD posted 15 Dec 2025 at 0.90 (180.00); 80.00 USD received from C on 20 Dec 2025 and applied to SI-0 (SI-0
open 120.00 USD / 108.00); then fiscal year 2026 is opened (first period January 2026). "While the revaluation waits":
the PostgreSQL kernel's test hook `BetweenPhases` (after phase 1 decided `revaluation.post` 30 Nov, attempt 0) commits
the given command from another connection before phase 2 runs.

| # | Given | When | Then |
| --- | --- | --- | --- |
| G56 | SI-0, SI-1, PI-1 | `revaluation.post` 30 Nov | RV-1. Items PI-1 (−1000.00, −920.00, 0.95, −950.00, −30.00), SI-0 (120.00, 108.00, 0.95, 114.00, 6.00), SI-1 (124.00, 114.08, 0.95, 117.80, 3.72); gains 9.72, losses 30.00. Entry 30 Nov: 2100 (V) −30.00 "PI-1", 1200 (C) +6.00 "SI-0", 1200 (C) +3.72 "SI-1", 3520 −9.72, 4520 +30.00; the same negated on 1 Dec. An item posted before the first period is revalued like any other (decision 27) |
| G57 | SI-0 paid in full on 20 Dec 2025 (200.00 USD); or SI-0 as given and its 120.00 USD received and applied on 3 Dec 2026 | `revaluation.post` 30 Nov | First: SI-0 is not revalued and its stream is not read (closed before November, no event since); RV-1 as G30. Second: SI-0 revalued on 120.00 as in G56 (open on 30 Nov, found through December's activity row, as G33) |
| G58 | SI-0, SI-1, PI-1; RV-1 on 30 Nov as the release before computed it, seeded: `RevaluationPosted` (RV-1, 30 Nov, reversal 1 Dec, items PI-1 and SI-1 as G30, gains 3.72, losses 30.00) on `ledger.revaluation/{company}:RV-1`, the record `RevaluationAccounts` (3520, 4520) and the RV series at sequence 1 (`GivenNumberSeries("RV", "RV-", lastSequence: 1)`); its journal entries are not needed. November otherwise ready to close | `period.close` November; then `revaluation.reverse` RV-1, `revaluation.post` 30 Nov, `period.close` November | Refused `period.close-blocked`, `errors[1]` `revaluation.not-posted` (args `date` 2026-11-30, `no` RV-1; suggestion `revaluation.reverse`): RV-1 left SI-0 out. Then RV-2 lists PI-1, SI-0 and SI-1 as G56, and November closes |
| G59 | §4 givens; SI-2 to C, 50.00 EUR posted 6 Nov; PR-1, 50.00 USD received from C 10 Nov, not applied; SC-1, a standalone credit memo (`sales.post-standalone-credit-memo`) to C of 10.00 USD posted 20 Nov, not applied. Buckets (decision 22): SI-1 `04`, PI-1 `15`, SC-1 and SI-2 `09` | In turn: (1) nothing; (2) 124.00 USD received from C on 3 Dec and applied to SI-1; (3) that settlement unapplied on 4 Dec; (4) `sales.reverse-credit-memo` SC-1 on 4 Dec; (5) step 2's command simulated again with a new command id | (1) Open entries: `04` SI-1 (USD, 5 Nov); `09` SC-1 (USD, 20 Nov), SI-2 (EUR, 6 Nov); `15` PI-1 (USD, 5 Nov); never PR-1 or another payment. Months: `04` (USD, Nov, 5 Nov); `09` (EUR, Nov, 6 Nov), (USD, Nov, 20 Nov); `15` (USD, Nov, 5 Nov). November activity rows: `04` SI-1; `09` SC-1, SI-2; `15` PI-1. (2) SI-1 leaves `04`'s entries; `04:2026-12` lists SI-1; `04` gains (USD, Dec, 5 Nov). (3) SI-1 is back in `04`'s entries; `04:2026-12` lists it once. (4) SC-1 leaves `09`'s entries; `09:2026-12` lists SC-1; `09` gains (USD, Dec, 20 Nov). (5) No row changes |
| G60 | §4 givens and the write-off setup (fx-payments-write-off, tolerance 1.00); 123.00 USD received from C on 20 Nov at 0.92 and applied to SI-1 (SI-1's part 113.16; SI-1 open 1.00 USD / 0.92) | `settlement.write-off` SI-1 on 21 Nov (0.92 ≤ 1.00); `revaluation.post` 30 Nov; then `revaluation.reverse` RV-1, `settlement.unapply` of the write-off on 1 Dec, `revaluation.post` 30 Nov | SI-1 leaves its open row with the write-off; RV-1 lists PI-1 only. After the unapplication SI-1 is in its open row again, but RV-2 still lists PI-1 only: the write-off holds on 30 Nov. A run that took SI-1 as open now would list SI-1 (1.00, 0.92, 0.95, 0.95, 0.03) |
| G61 | §4 givens | One plan: `sales.post-invoice` SI-9 to C, 10.00 USD in total, posted 29 Nov (at 0.92: 9.20), then `revaluation.post` 30 Nov; simulated, then executed | Both give RV-1 with PI-1, SI-1 and SI-9 (10.00, 9.20, 0.95, 9.50, 0.30), gains 4.02, losses 30.00: the revaluation sees the invoice of the plan's earlier step (the rows fold in the overlay). The simulation writes nothing |
| G62 | In memory, comparing the step's recorded read set: two companies alike but for history, calendar from January 2025, USD rates throughout; both have the same 200 USD invoices and credit memos open on 30 Nov 2026 (posted in October and November 2026) and the same November events; the small one has 1,800 more USD items posted and paid in full from January 2025 to September 2026, the large one 19,800 | `revaluation.post` 30 Nov, simulated and executed | Identical results. The large company's run reads exactly as many states as the small one's: the 16 open rows, at most 16 activity rows (November), the 200 items open on 30 Nov plus the items closed during November (the same in both), and the fixed reads (company, calendar, ledger setup, the date's revaluations, currencies, rates, number series); no item closed before November is read |
| G63 | §4 givens; 10.00 USD of SI-1 received and applied on 1 Dec; SI-3 to C, 50.00 USD posted 5 Oct at 0.92 (46.00) and paid in full on 10 Oct at 0.92; SI-5 to C, 40.00 EUR posted 6 Nov; SI-8 to C, 20.00 USD posted 2 Dec. PostgreSQL | While the revaluation waits, in one other plan: 40.00 EUR received and applied to SI-5 on 3 Dec; 20.00 USD received and applied to SI-8 on 3 Dec; 20.00 USD received and applied to SI-1 on 4 Dec | The revaluation commits on its first decision: `BetweenPhases` runs once (attempt 0) and the kernel's rerun count does not move. RV-1 as G30 (SI-1 on 124.00: its payments are dated after 30 Nov). The streams of SI-3, SI-5 and SI-8 are not among its reads. Under the reads before this change, the read of SI-1 alone reran it |
| G64 | §4 givens and G63's SI-3. PostgreSQL | While the revaluation waits, each separately (from the same givens): (a) 124.00 USD received from C on 5 Dec and applied to SI-1; (b) 62.00 USD received on 20 Nov and applied to SI-1; (c) `settlement.unapply` of SI-3's settlement on 3 Dec (SI-3 open again, 50.00 USD / 46.00, now; on 30 Nov its settlement still holds); (d) SI-2 to C, 50.00 USD in total, posted 29 Nov at 0.92 (46.00) | Each time the kernel decides the revaluation again (its rerun count rises) and commits it once: (a) RV-1 as G30 (SI-1 open in full on 30 Nov); (b) SI-1 revalued on 62.00 USD (57.04 booked, 58.90, +1.86, as G32); (c) RV-1 as G30: SI-3 is now a candidate (open, posted 5 Oct) but open 0.00 on 30 Nov, so not revalued; (d) RV-1 also lists SI-2 (50.00, 46.00, 0.95, 47.50, 1.50), gains 5.22. Never a result from the items as they were before the other commit |
| G65 | On PostgreSQL with the server's default lock settings (`max_locks_per_transaction` 64, `max_connections` 100: a lock table of 6,400): G62's large company (19,800 USD items closed before November and the same 200 open), which fails with SQLSTATE 53200 under the reads before this change (a smaller one, 7,000 items, does not exhaust the table); nothing but the revaluation blocks closing November (as PC20, PC21). Heavy (about 3 minutes), but a plain test in fast CI | `period.close` November (preview, then execute); `revaluation.post` 30 Nov (simulated, then executed); `period.close` November again | The first close is refused `period.close-blocked`, `errors[1]` `revaluation.not-posted` (args `date` 2026-11-30), not SQLSTATE 53200. RV-1 commits on its first decision and equals the in-memory result for the same company (JSON equal); its read set (what phase 2 locks) is at most 16 + 16 + 200 + 20 streams. The second close commits: the close's foreign-currency check reads the same rows (decision 28) |
| G66 | PostgreSQL. The release before is simulated by a test-only ledger module that registers `ledger.currency-items` with the old key (`{company}:{currency}:{yyyy-MM}` of the posting date, role not `Payment`) and fold (append the number), and not the new rows. Under it: SI-0 (as given); USD 0.92 from 1 Oct, 0.95 from 30 Nov; SI-1, PI-1; SI-2 (50.00 EUR, 6 Nov); PR-1 (50.00 USD, 10 Nov, not applied); SC-1 (standalone, 10.00 USD, 20 Nov); write-off setup; SI-4 to C, 30.00 USD posted 10 Nov (27.60), 29.00 USD received 12 Nov and applied (SI-4 open 1.00 USD / 0.92), SI-4 written off 13 Nov and the write-off unapplied 1 Dec; SI-1 paid in full 3 Dec; SC-1 reversed 4 Dec | Two kernels of this release start at once on that database; `revaluation.post` 30 Nov | The new rows are folded from the log once, on first use, and equal (states and versions) the rows of an in-memory kernel that always had them; no `ledger.currency-items` or `ledger.currencies` row is left. RV-1: PI-1 (−30.00), SC-1 (−10.00, −9.20, 0.95, −9.50, −0.30), SI-0 (+6.00), SI-1 (+3.72); SI-4 not revalued (its write-off holds on 30 Nov); SI-2 not (EUR); gains 9.72, losses 30.30; equal to the in-memory result |

### Invariants (property-tested)

- **The new reads give the old results, to the cent.** Random histories in memory: sales and purchase invoices and
  credit memos in USD, GBP and EUR (the base currency), some posted before the first period; payments applied in
  part and in full, credit memos applied to invoices, write-offs, unapplications, credit memo reversals; dates
  before, on and after each revaluation date, committed out of date order; random period-end rates, some currencies
  without one. For every period end D, the revaluation's computation (its items: document, party, account,
  currency, remaining, remaining in base, rate, revalued, difference, in order; and the currencies without a usable
  rate, in order) equals an oracle that is the release-before algorithm reading every invoice and credit memo from
  the month of the earliest posting on. When no item is before the first period, the oracle is exactly the
  release-before algorithm, from the first period on. `revaluation.post`, its simulation and the close blocker
  agree with the oracle.
- **The rows are the open items.** After every command of those histories, for every company: the entries of its
  open rows are exactly its invoices and credit memos (any currency) not reversed with a remaining amount in their
  own currency other than 0, each once, in the bucket of its number, with its currency and posting date; the
  activity row (bucket, month) lists exactly the bucket's invoices and credit memos with an event dated in that
  month; a bucket's `Months` are exactly the (currency, month) of those items, each with the earliest posting date
  among them. No payment is listed. Simulations and refused plans change no row; a retried command is a duplicate.
- **What decision 25 calls unused never reruns the revaluation.** In memory: decide `revaluation.post` on D (phase 1),
  then commit random commands of the unused classes (base-currency postings and settlements, payments recorded and
  applied to base-currency items or to items posted after D, foreign-currency items posted after D and their
  settlements, settlements dated after D of items that stay open and already had an event in that month);
  `ReadSet.FindChanged` over the decision's reads is empty, and the decision equals a fresh one.
- **Replay rebuilds the rows.** In memory `Replay()`, and on PostgreSQL `RebuildProjectionsAsync` and the first-use
  fold of a database without them, give the same rows (states and versions) as the live ones.
- **On PostgreSQL** the same histories give the same rows and revaluations as in memory.
- The folds and the bucket number are pure functions of the event, the item's states and the row; the handler reads
  only through its read context; simulate equals execute (design rules 2 and 3).

### Not in this change

- The rest of #318 (decision 28).
- A revaluation dated long ago (after reopening old periods) reads the activity rows of every month since D, and
  every item with an event since: bounded by what happened since D, not by history before it.
- Revaluing foreign-currency bank accounts (unchanged, "Not in this stream").

**System documentation.** The implementation PR rewrites `docs/system/components/Modules.Ledger.md`: the
`ledger.currency-items` row of its projections table (lines 72–73, with `ledger.currencies`) and the revaluation's
read path (lines 144–147).

### Open questions (with the orchestrator's choices)

1. **Per-currency rows.** One row per company and currency would need a kernel overload whose key also sees the
   stream's state (the item's currency), which ADR 0017 item 1 chose against: the plan runner's lock set and the
   rebuild filter compute keys from the stream and the event alone. *Choice: document-number buckets now (decision
   22); the overload only if another projection needs it too.*
2. **A settlement after D that closes an item reruns the revaluation once** (decision 25). Avoiding it would keep
   closed items in the open rows until some horizon, which a fold cannot know without a clock. *Choice: accept; the
   kernel bounds reruns (it decides under locks after five attempts), and the read set is small now.*
3. **16 buckets.** Fewer means bigger rows rewritten per item event; more means more rows read per revaluation (16
   open rows plus 16 per month read). *Choice: 16; raising it renames the categories, decision 22.*
4. **For Villem: migrated opening items in the live books.** If the live company's migrated open items in a foreign
   currency are dated before its first period, its next revaluation includes them, and a holding revaluation of a
   period still open blocks that period's close until it is reversed and posted again (decision 27). Recommendation:
   check the migrated items' dates against the first period before deploying, and plan the reverse-and-repost.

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
  revalued: the revaluation reads the per-month item rows from the company's first period on. *Resolved by §6
  (#301, decision 27).*
- **Revaluation reads grow with history**: each run reads one row per currency and month since the first period, and
  every item ever opened in those months. Fine for years of a small company; a later index of open items only is the
  follow-up. *Resolved by §6 (#301, decisions 21–25).*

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
    *Amended by §6 (#301):* the revaluation no longer reads the per-month invoice rows or the currency list; it reads
    the open-item and item-activity rows of decisions 21–24, and `ledger.currency-items` and `ledger.currencies` are
    retired (decision 26).
15. **A revaluation keeps the accounts it posted to** in a record (`ledger.revaluation-accounts`), so
    `revaluation.reverse` negates exactly what was posted even after the ledger setup changed; `RevaluationPosted`
    carries only the amounts.
16. **Journals are person-only** (orchestrator, after review, #194; *amended by [agent-journals](../agent-journals.md),
    #1105: an agent's `journal.post` and `journal.reverse` wait for a person's approval*): `journal.post`, `journal.reverse` and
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
