# Modules.Ledger (`src/NewDay.Modules.Ledger`)

> The ledger module (`LedgerModule`, name `ledger`): manual general journals, reversing journals, recurring journal
> templates, and period-end exchange-rate revaluation of open foreign-currency invoices and credit memos. It also tells
> the period close what is missing (close blockers). It does **not** own the ledger tables, journal entry posting,
> periods, number series or account balances: those are the kernel's (the balance projection is kernel code, see
> [ADR 0029](../../adr/0029-balance-projection.md)). It does not own accounts, dimensions, currencies or rates (that is
> `Modules.Finance`), nor open items (that is `Modules.Payments`, whose events it reads for revaluation). People use it
> through the general journal and recurring journal screens; agents through MCP: an agent may
> revalue, its general journals and their reversals wait for a person's approval, and recurring journals are person-only
> (#1105). The scheduler posts recurring journals as the schedule's owner. Country-neutral:
> the Estonian localization fills its one provider slot. Since #71 (increment B) it also closes, reopens and hard-closes
> fiscal years: the closing entry moves the year's profit and loss to the company's year-end result account.

**Specs:** [month-end (G1–G66)](../../specs/slice-4/month-end.md),
[period close (PC20–PC63)](../../specs/slice-4/period-close.md),
[general journal UI (GJU)](../../specs/general-journal-ui.md),
[recurring journal UI (RJ)](../../specs/recurring-journal-ui.md),
[paged read models](../../specs/paged-read-models.md), [list usability](../../specs/slice-4/list-usability.md),
[year-end close (YE1–YE105, errata YEE1–YEE26)](../../specs/year-end-close.md),
[an agent's general journals (AJ1–AJ31)](../../specs/agent-journals.md).
**ADRs:** [0013 chart of accounts and account names](../../adr/0013-chart-of-accounts-and-account-names.md),
[0015 list indexes](../../adr/0015-list-indexes.md),
[0017 multi-event projections](../../adr/0017-multi-event-projections-and-follow-up-retries.md),
[0018 multi-key sync projections](../../adr/0018-multi-key-sync-projections.md),
[0025 general journal UI](../../adr/0025-general-journal-ui.md),
[0029 balance projection](../../adr/0029-balance-projection.md),
[0040 closing entries in the ledger](../../adr/0040-closing-entries-in-the-ledger.md).
**Reference:** [commands and events](../reference/ledger.md) (generated).

## Concepts

- **General journal** — a manual, balanced entry in the base currency, numbered `GJ-n` from series `GJ`
  (`LedgerNumberSeries.Journal`). Its number is also the document number of its ledger entries.
- **Reversing journal** — a general journal with `reverseOn`: the same command also posts the negated entry on that
  later date, under the same number (an accrual).
- **Reversal** — `journal.reverse`, the compensating command of a journal. Marks the journal `reversed`.
- **Recurring journal (template)** — a versioned record with a code (`^[A-Z0-9-]{1,20}$`), description, fixed lines and
  a "reverse next day" flag. Posting it produces an ordinary general journal that remembers the template code.
- **Control account** — any receivables, payables or VAT account that a customer posting group, vendor posting group or
  tax category has ever named. Only documents post there; journals and the ledger setup refuse them. The list is
  append-only (month-end decision 17): an account stays a control account after the setup moves on.
- **Revaluation** — `RV-n` from series `RV`: on the last day of a period, each open foreign-currency invoice and credit
  memo is restated at that day's rate; differences go to unrealised gains/losses, and the whole entry reverses itself
  on the next day.
- **Ledger setup** — per company: the unrealised exchange gains and losses accounts, and the year-end result account
  (an equity account that is no control account, e.g. EE 2990).
- **Year-end close** — `year-end.close` of a fiscal year (finance's `FiscalYearState`): one closing entry
  (`closing: true`, ADR 0040) on the year's last day that brings every income and expense account to zero per account
  and global dimension slot values, with the opposite total on the result account; then the year's last period is
  closed. A closed year can be reopened (its closing entry is reversed on the same date) or hard-closed (final).

## Streams and state

All keys start with the company id (`D` format); numbers and codes are URI-escaped.

| Stream / record | Key | Kind | State | Fed by |
|---|---|---|---|---|
| `ledger.journal` | `{company}:{no}` | event stream | `JournalState(JournalPosted Journal, DateOnly? ReversedOn)` | `JournalPosted`, `JournalReversed` |
| `ledger.revaluation` | `{company}:{no}` | event stream | `RevaluationState(RevaluationPosted, bool Reversed)` | `RevaluationPosted`, `RevaluationReversed` |
| `ledger.recurring-journal` | `{company}:{code}` | versioned record | `RecurringJournalState(Code, Description, Lines, ReverseNextDay)` | `journal.create-recurring`, `journal.update-recurring` |
| `ledger.setup` | `{company}` | versioned record | `LedgerSetupState(UnrealizedGainsAccount?, UnrealizedLossesAccount?, YearEndResultAccount?)` | `ledger-setup.set` |
| `ledger.journal-dimensions` | `{company}:{no}` | record | `JournalDimensions` — resolved dimensions per line, global slots included | saved by journal posting when any line has dimensions (spec G18) |
| `ledger.revaluation-accounts` | `{company}:{no}` | record | `RevaluationAccounts(Gains?, Losses?)` — accounts the revaluation used | saved by `revaluation.post`, read by `revaluation.reverse` |
| `ledger.year-end` | `{company}:{yyyy-MM-dd}` (year start) | event stream | `YearEndState(Status Open/Closed/HardClosed, Closes, DocumentNo?, PendingReversal)` | `YearClosed`, `YearReopened`, `YearClosingReversed`, `YearHardClosed` |
| `ledger.year-end-closing` | `{company}:{yyyy-MM-dd}` | internal record | `YearEndClosing(DocumentNo?, Currency, Decimals, Lines, Result, ClosedBy)` — the holding closing entry's lines, the result and the actor who closed | saved by `year-end.close`, read by `year-end.reverse-closing` and the fiscal year list |

Synchronous projections (`LedgerIndexes`), which exist because a handler reads by key and cannot list a category:

| Category | Key | Row | Source event | Used by |
|---|---|---|---|---|
| `ledger.recurring-posted` | `{company}:{code}:{yyyy-MM-dd}` | `LedgerNumbers` | `JournalPosted` with a recurring code | once-per-template-and-date rule |
| `ledger.recurring-month` | `{company}:{yyyy-MM}` | `LedgerNumbers` | `JournalPosted` with a recurring code | recurring close warning |
| `ledger.revaluation-date` | `{company}:{yyyy-MM-dd}` | `LedgerNumbers` | `RevaluationPosted` | once-per-date rule, close blocker |
| `ledger.open-items` | `{company}:{bucket}` (`00`–`15`) | `LedgerOpenItems(Entries, Months)`: the bucket's invoices and credit memos open now (not reversed, remaining in their own currency not 0) as `LedgerItemEntry(DocumentNo, Currency, PostingDate)` by document number; and `LedgerItemMonth(Currency, Month, EarliestPosting)` per currency and month with an item event, the earliest posting date among those items | `payments.item-opened`, `-settled`, `-unsettled`, `-reversed` (multi-event, sees the item before and after) | revaluation, close blocker |
| `ledger.item-activity` | `{company}:{bucket}:{yyyy-MM}` | `LedgerItemActivity(Entries)`: the bucket's invoices and credit memos with an event dated in that month, each once | the same four events | revaluation, close blocker |
| `ledger.account-uses.{customer,vendor}-group-{created,updated}`, `ledger.account-uses.tax-category-{created,updated}` | `{company}` | `AccountUses` (code → accounts, append-only) | finance's posting group and tax category events | control-account rule |

The two item rows (`LedgerItemRows`, spec month-end §6, #301) list every currency, the base currency too (a fold cannot
tell the base currency), and never a payment. An open row's entries are bounded by what is open now, not by history;
its months grow by one per currency and month with an item event and are never pruned.
The bucket of a document number is FNV-1a 32 bit over its raw UTF-8 bytes,
then `(h XOR (h >> 16)) AND 15` (`LedgerItemRows.Bucket`): every event of an item is on its stream
`payments.open-item/{company}:{no}`, so the number routes all of them to one bucket, and writers of different items
rarely share a row. The key sees only the stream and the event, so a payment item's event also raises the version of
its bucket's existing rows with the state unchanged. They replace `ledger.currency-items` and `ledger.currencies`,
retired in #301: the kernel folds the new categories from the event log on first use and drops the rows of the retired
ones (raising the bucket count would rename the categories the same way).

Because the ledger projects finance and payments events, a company that posted before the ledger module was installed
gets these rows on upgrade (spec G48, `LedgerPostgresTests.G48_…`).

## Commands

All handlers are pure (`LedgerHandlers`, `Revaluations`); simulate and commit run the same code. Every command first
needs the company (`company.not-found` from finance otherwise). Scopes per spec G51: `journal.*` and `revaluation.*`
need `ledger.post`; `ledger-setup.set` needs `setup.admin`, as do `year-end.close`, `year-end.reopen` and
`year-end.hard-close` (by exact name; the internal `year-end.reverse-closing` has no scope).

### General journals

**An agent's journal waits (#1105,** [agent-journals](../../specs/agent-journals.md)**).** `journal.post` and
`journal.reverse` carry the consequence class `manual-journal`, and the handlers have no check of the actor. The kernel
stores an agent's command as a request for approval, whatever its sources and rules, after it was decided in full, so a
journal that breaks a rule below is refused and never waits. The number is drawn when a person approves. When only the class
holds the request, the person the agent acts for may be that person ([Kernel](Kernel.md#an-agents-general-journals-1105)). A
person, a plugin and the system post at once, as does a follow-up in their plans.

**`journal.post`** (requires a reason; an agent's waits). Checks (`LedgerRules.CheckLines`, spec G5–G8):

| Rule | Code |
|---|---|
| Description present | `journal.description-required` |
| At least one line | `journal.no-lines` |
| Amount not zero, below 10^12, at base-currency precision | `journal.amount-invalid` |
| Account is not a control account | `journal.control-account` |
| Account exists and allows direct posting (finance's `PostingSetup.DirectPostingAccount`) | finance's account codes |
| Dimension values known (finance's `DimensionSets.Resolve`) | finance's dimension codes |
| Lines sum to zero (checked only when every amount is valid) | `journal.unbalanced` (arg `difference`) |
| `reverseOn` after the posting date, and in an open period | `journal.reverse-date-invalid`, kernel period codes |

Writes: `JournalPosted` on `ledger.journal` with the number from series `GJ`; the `DimensionSetRegistered` events of
dimension sets used for the first time; the `ledger.journal-dimensions` record when any line has dimensions. Posts: one
entry on the posting date, a line per input line (debit positive, credit negative, base currency, the line's text or
else the journal's description). With `reverseOn`: a second entry on that date with every line negated. The posting
date's period is checked by the kernel when it posts the entry.

**`journal.reverse`** (requires a reason; an agent's waits) — the compensating command. Refused when the journal does not
exist (`journal.not-found`), was already reversed (`journal.already-reversed`), the date is before the journal
(`journal.reverse-before-posting`), or the journal reversed itself on or before the date
(`journal.reverse-after-automatic-reversal`). Writes `JournalReversed`. Posts the negated original on the given date
(with the dimensions kept in `ledger.journal-dimensions`) and, for a reversing journal, also undoes its automatic
reversal on that reversal's own date, so the journal nets to zero on every account (month-end decision 5).

### Recurring journals

All three commands refuse an agent, also one acting for a person, with `journal.person-only` (`LedgerRules.PersonOnly`,
rule `journal-by-a-person`): a template is posted later by a person's schedule, with nobody looking.

**`journal.create-recurring`** (person-only): code format (`journal.code-invalid`), unique code
(`journal.recurring-exists`), and the same line checks as `journal.post`. Saves the template record. No events.

**`journal.update-recurring`** (person-only): null members keep their value. With `expectedVersion` the command is
refused when the record moved on (`journal.recurring-version-conflict`, args `code`, `version`; spec RJ52); the current
version is found with a doubling and halving search over `GetVersion`. Line checks again. An unchanged template is a
no-op (`Decision.None`).

**`journal.post-recurring`** (person-only; also the scheduled step). Refused when the template is missing
(`journal.recurring-not-found`, suggests `journal.create-recurring`) or a journal from it for that date still holds
(`journal.recurring-already-posted`, suggests `journal.reverse`; reading the `ledger.recurring-posted` row makes two
racers conflict, spec G24). The template's lines are checked again (an account may have been blocked since, G26). With
"reverse next day", the next day must be in an open period; the error is reworded to name the automatic reversal (G29).
Posts exactly as `journal.post` with `recurringCode` set.

### Revaluation

**`revaluation.post`** (agents allowed: computed from stored rates, decision 16, G55). Rules:

| Rule | Code |
|---|---|
| The date is the last day of an accounting period | `revaluation.not-period-end` |
| No holding (unreversed) revaluation on that date | `revaluation.already-posted` (suggests `revaluation.reverse`) |
| Every foreign currency with open items has a usable rate | finance's rate codes, e.g. `currency.rate-outdated` |
| At least one item has a difference | `revaluation.nothing-to-revalue` |
| The gains / losses account needed is set and allows direct posting | `setup.missing-account` (suggests `ledger-setup.set`), finance's account codes |

What is revalued (`Revaluations.Compute`, spec month-end §4 and §6): every invoice or credit memo (not a payment) in a
currency other than the base, posted on or before the date and not reversed on or before it, whatever its date, so
items posted before the first accounting period too (decision 27). Its open amount on the date is the item amount minus
the settlements dated on or before the date and not unapplied on or before it (in both currencies).

How it finds them (decisions 24–25): an item open on the date but not open now has an event dated after it, so the
candidates are the entries of the 16 `ledger.open-items` rows in another currency posted on or before the date, plus,
for each (currency, month) of a row's months in another currency from the date's month on with an earliest posting on or
before the date, the entries of that month's `ledger.item-activity` row of the bucket in that currency posted on or
before the date. Each row and each candidate item is read with `IReadContext.Use`, keeping only what the run uses: a
row as a canonical string (entries `Currency|yyyy-MM-dd|DocumentNo` joined by `;` by document number, then for an open
row `#` and its months `Currency|yyyy-MM`; `%`, `|`, `;` and `#` inside a code or number are percent-escaped), an
item as `ItemOnDate` (role, party, account, currency, posting date, reversed by the date, amounts open on the date). So
what the run does not use (base-currency items, payments, items posted after the date, a later settlement of an item
that stays open and already had an event in that month) never reruns it, and the read set is bounded by the open
items, not by history. Rates are looked up only for a currency with an item open on the date; currencies without a
usable rate are refused in ordinal order. For a
non-zero open amount: `revalued = round(open × rate, base precision, half away from zero)`,
`difference = revalued − open base amount`. Items with a zero difference are left out; items are ordered by currency,
then document number.

Writes `RevaluationPosted` (number from series `RV`, items, totals) and the `ledger.revaluation-accounts` record.
Posts two entries:

| Line | Account | Amount |
|---|---|---|
| per item | the item's control account, with its party; source amount 0 in the item's currency | `difference` (positive = debit) |
| gains | ledger setup unrealised gains account | credit, sum of positive differences |
| losses | ledger setup unrealised losses account | debit, sum of negative differences |

…on the revaluation date, and the same entry negated on the next day (`ReversalDate`).

**`revaluation.reverse`** (requires a reason) — the compensating command. Refused when not found
(`revaluation.not-found`) or already reversed (`revaluation.already-reversed`). Writes `RevaluationReversed`; posts the
original negated on the revaluation date and the automatic reversal undone on its date, with the accounts the
revaluation used (not today's setup).

### Setup

**`ledger-setup.set`** (requires a reason): null keeps a value, empty text clears it. A control account is refused
(`ledger-setup.control-account`, G47); otherwise the account must allow direct posting. The year-end result account
(`yearEndResultAccount`) must also be an equity account (`ledger-setup.result-account-not-equity`, args `account`,
`category`); the first failing rule wins, so 1200 gives only the control-account error (YEE25). Saves a new record
version, or nothing when unchanged. Also issued internally by the pack reactor (below).

### Year-end close

Handlers in `YearEndHandlers` (pure), commands and errors in `YearEnd.cs` (codes `year-end.*`, each with en and et
text and next step). Every error has field `start` and args `from` / `to` of the year (the new year for
`later-year-closed`, YEE25).

**`year-end.close`** (agents allowed). Stops at once on: the company missing, `year-end.year-not-found` (no fiscal year
starts on `start`), `year-end.already-closed` (suggests `year-end.reopen`), `year-end.year-hard-closed`. Otherwise it
collects, in this order, and refuses with `year-end.close-blocked` (the first failure's rule and suggestion, args
`count` and `blockers`) followed by every failure: the previous fiscal year still open
(`year-end.previous-year-open`); earlier periods of the year not closed (`year-end.periods-not-closed`, one failure
naming the count and the first); no period ending on the year's last day (`period.not-open`); the last period closed (`year-end.last-period-closed`) or soft-closed without
`year-end.close` in its allowed commands (`year-end.last-period-soft-closed`); the result account missing, unknown,
blocked or not equity; and the hard close blockers of the last period (`PeriodSlots.CloseBlockers`, sorted by code
then subject). Then it reads `LedgerBalances(start, end, ClosingEntries.Include)` and posts, on the last day, one
closing entry: per income and expense account and slot values the negated net, and the opposite total on the result
account; document number `YE{yyyy-MM}` (`/n` from the second close on), no entry when everything is zero. Emits
`YearClosed` (result, accounts, number, close number), saves `ledger.year-end-closing`, and a sync reactor adds
`period.close` of the last period to the plan. The close reads the balances when it runs, never a simulation's.

**`year-end.reopen`** (requires a reason, its own `reason` member; only a person signed in now: declared
`[RequiresSignedInPerson(YearEndErrors.PersonOnly, "person-only", Field = "start")]`, so since #813 the kernel refuses
anyone else, a schedule's run, a follow-up and an approval not asked for and approved by persons signed in, with
`year-end.person-only`, field `start`, no args, before the handler; ADR 0063).
Refused for a year not closed (`year-end.not-closed`), hard-closed, or when the next year is closed
(`year-end.later-year-closed`). Emits `YearReopened`; a sync reactor adds `period.reopen` of the last period (audited
with the reopen's reason, see Kernel) and, when the close posted an entry, the internal `year-end.reverse-closing`, which
posts the closing entry negated on the same date (`YearClosingReversed`). After the plan nothing is pending.

**`year-end.hard-close`** (requires a reason; the kernel's recent sign-in, 15 minutes, checked first; only a person
signed in now, declared as `year-end.reopen` is). Refused for a year
not closed, already hard-closed, or whose previous year is not hard-closed (`year-end.previous-year-not-hard-closed`).
Emits `YearHardClosed`. Nothing reopens the year or its periods afterwards.

**Validators.** `period.reopen` of a period inside a closed or hard-closed year is refused (`year-end.year-closed`,
suggests `year-end.reopen`; `year-end.year-hard-closed`), in any plan, unless the year's `YearReopened` came first in
the same plan. `company.open-fiscal-year` is refused when the year after the new one is closed
(`year-end.later-year-closed`), so no open year sits before a closed one.

## Events

The eight events (four journal and revaluation events, four year-end events: `year-end.closed`, `year-end.reopened`,
`year-end.closing-reversed`, `year-end.hard-closed`) are in the [reference](../reference/ledger.md). Consumers outside the module: none in `src/` read the
ledger events directly; the ledger's own projections and list indexes consume them. The module consumes
`CountryPackApplied`, `CurrencyCreated`, the posting group and tax category events (finance) and `OpenItemOpened`
(payments).

## Read side

Read names in `LedgerReadNames`; implementation in `LedgerReads`, view definitions in `LedgerViews`.

| Read | What it shows | Source |
|---|---|---|
| `journal.list` (query) | Posted journals, newest first: number, date, description, total (sum of debits), status `posted`/`reversed`, reverse-on, reversed-on, recurring code. Filters `status`, `recurringCode`; range `postingDate`; search number and description | list index `ledger.journal-list` v2 (`ListKeys.DocumentEntries`), partitions per company, per status, per template, by number |
| `general-journal` (record) | The journal with its lines as debit/credit, account names as they stood at posting (via explain, ADR 0013), history, journal entries, attachments; action *Reverse* while `posted` | `ledger.journal` state |
| `journal.recurring-list` (query) | Templates in code order: code, description, total, reverse-next-day; search code and description words | list index `ledger.recurring-journal-list` |
| `fiscal-year.list` (query, grid in the Finance section, navOrder 60, scope `setup.admin`) | One row per opened fiscal year, oldest first: start, end, status `open`/`closed`/`hard-closed`, closing entry number (links to explain), result, closed at (commit time of the holding `year-end.closed`), closed by (the actor kept with the closing entry). Filter `status` | finance's `finance.fiscal-year` states, `ledger.year-end`, `ledger.year-end-closing`, the year-end stream's envelopes |
| `fiscal-year` (record, id = start `yyyy-MM-dd`) | The list's fields and the year's periods with their status; history; actions *Close year* (open), *Reopen year* and *Hard close* (closed) | as the list, and the period calendar |
| `recurring-journal` (record + lookup) | The template with lines (account names as of today), history, related list *Posted journals* (`journal.list` by `recurringCode`); actions *Post now* and *Edit* (passes `expectedVersion = $version`) | `ledger.recurring-journal` record |

Views: `journal.general` (entry form with a `journal-lines` preview), `journal.list`, `journal.recurring`,
`journal.update-recurring`, `journal.post-recurring`, `journal.recurring-list`. Revaluations have no record or list
(spec general-journal-ui "Not in this change"). Account balances and the G/L detail are kernel reads, not this module's.

**Record existence probe (#745).** `fiscal-year` declares `RecordReadDefinition.Locate`: the fiscal year's finance row
(`FiscalYearAsync`, shared with the read) decides, and the stream is the year's year-end stream whether or not it was
closed, as the read names it. Journals and recurring journals use the kernel's key-form probe.

## Extension points

- **Declares** `ledger.pack-setup` (`LedgerSlots.PackSetup`, chained, starts at null): the ledger setup a country pack
  gives. `LedgerPackSetup` (a sync reactor on `CountryPackApplied`) issues `ledger-setup.set` with a deterministic
  command id (`SetupPacks.StepCommandId`, step `ledger-setup`) only when the company has no ledger setup yet: a pack
  never overrules a chosen setup. It reacts to `CountryPackAdditionsApplied` too (the automatic pack update, #505), then
  with `SetupPacks.AutoStepCommandId`; creating a setup only when there is none is additive, so it is one of
  `SetupPacks.AdditiveFollowUps`. Filled by `Localization.EE` (`LedgerSetupProvider`: accounts 3520 / 4520, G43).
- **Declares** `ledger.registered` (`LedgerSlots.Registered`, chained, default false; the module answers true): a
  country pack skips its steps on the ledger setup when the system has no ledger module (EE pack version 19's
  year-end result account step).
- `LedgerSetupRules.CanBeYearEndResultAccount` tells a country pack whether `ledger-setup.set` would accept an account
  as the year-end result account (EE pack version 19 skips its step otherwise).
- `LedgerSetupDefaults` carries `YearEndResultAccount` too (YE3: a new EE company gets 2990).
- **Fills** `PeriodSlots.CloseBlockers` with `LedgerCloseBlockers` (see Invariants and the period-close spec):
  - hard `revaluation.rate-missing` per currency with items open at the period end but no usable rate (subject the
    currency; suggests `currency.set-exchange-rate`);
  - hard `revaluation.not-posted` (subject the end date) when what `revaluation.post` on the end would revalue now
    differs from the holding revaluation's items, or there is none and there is something to revalue (suggests
    `revaluation.post`, or `revaluation.reverse` then post again); it calls `Revaluations.Compute`, so it reads the same
    open-item rows as the revaluation (month-end decision 28);
  - warning `journal.recurring-not-posted` per template posted (and holding) in the previous calendar period but not in
    this one (subject the code, arg `date`; PC50–PC56).
- The number series `GJ` and `RV` are defined by the country pack, not by this module.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `journal.post` and `journal.post-recurring` (kind `journal`, GJ, through `LedgerHandlers.Post`, which now gets the command name and the reads) and `revaluation.post` (`revaluation`, RV). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

- **Scheduled recurring journals.** The module registers `journal.post-recurring` as a scheduled input on
  `postingDate`; `RecurringJournalInput` (an `IScheduledInput`, registered in `NewDay.Server/ServerApp.cs`) fills the
  posting date with the occurrence's date in the schedule's time zone. A schedule is created with `schedule.create` and
  the step `journal.post-recurring {"code": …}`; it runs as its owner, so a person's schedule posts and an agent's is
  refused `journal.person-only` (G53, G54). An agent's schedule with a step `journal.post` or `journal.reverse` waits when it
  runs and, while the company requires a second person (#1107), needs another person than the one the agent acts for, since the
  run's own record is part of the request (AJ26). The module has no worker of its own and no external integration.

## Invariants

| Invariant | Proved by |
|---|---|
| Every entry balances; simulate equals execute; a refused plan changes nothing; replay rebuilds state; `GJ` numbers gapless; a reversed journal nets to zero; a template posts at most once per holding date | `LedgerPropertyTests.Random_journals_reversals_and_recurring_postings_keep_numbers_gapless_and_reversals_net_to_zero` |
| Retrying a committed command with its id changes nothing | `LedgerPropertyTests.Retrying_every_committed_journal_command_with_its_id_changes_nothing` |
| Each revalued line = `round(open × rate) − open base amount`; after the automatic reversal every account is back | `LedgerPropertyTests.Revaluation_lines_are_round_of_open_times_rate_minus_booked_and_reverse_to_the_original_balances` |
| A close commits exactly when revaluing again would give the same items | `PeriodClosePropertyTests.A_close_commits_exactly_when_posting_the_revaluation_again_would_give_the_same_items` |
| The revaluation over the open-item rows equals the release-before algorithm over every invoice and credit memo, to the cent, for `revaluation.post`, its simulation and the close blocker; the item rows are the open items and each month's activity after every command, and replay rebuilds them; what month-end decision 25 calls unused never reruns the revaluation | `RevaluationOpenItemsPropertyTests` |
| On PostgreSQL the same histories give the same rows and revaluations; a rebuild and the first-use fold of a database without the rows give the live rows | `RevaluationOpenItemsPostgresTests` |
| PostgreSQL equals in-memory; 20 concurrent journals get GJ-1..GJ-20; two racers per template-date or revaluation-date commit once | `LedgerPostgresTests` |
| Year-end: the closing entry sums to zero and brings every P&L account to zero over the year; reopen restores every balance on every date; simulate equals execute; replay rebuilds `YearEndState` and the closing mark; no pending reversal survives a plan; PostgreSQL equals in-memory | `YearEndCloseTests`, `YearEndReopenTests`, `YearEndPostgresTests` and the year-end property tests in `tests/NewDay.Modules.Ledger.Tests/YearEnd/` |
| Lists return exactly the matching rows once, in order, and replay reads the same | `GeneralJournalUiPropertyTests.GJU12_…`, `RecurringJournalUiPropertyTests.RJ9_…`, `RJ51_…` |

Scenario tests: `JournalTests` (G1–G10), `ReversingJournalTests` (G11–G16), `RecurringJournalTests` (G20–G28, incl.
the scheduled input), `RevaluationTests` (G30–G42), `MonthEndReviewTests` (G17–G19, G29, G45–G47, G52, G55),
`LedgerSurfaceTests` (G43, G44, G50, G51), `FxPaymentRevaluationTests` (FX12), `PeriodCloseTests` (PC20–PC29,
PC50–PC56, PC60–PC63), `RevaluationOpenItemsTests` (G56–G62, decisions 22–25), `RevaluationOpenItemsPostgresTests`
(G63, G64, G66), `RevaluationLockTableTests` (G65: 20,000 items on a default lock table), `GeneralJournalUi*Tests`,
`RecurringJournalUi*Tests`.

## Known limits and follow-ups

- Journals post in the base currency only; no balancing account per line, batches, drafts or "post again"
  (month-end "Not in this stream", general-journal-ui "Not in this change").
- Templates are fixed amounts (no variable/balance methods); no delete/block command, no schedule action on the record
  (recurring-journal-ui "Not in this change").
- Revaluation covers open receivables and payables only; foreign-currency bank accounts are not revalued (#69 stays
  open).
- A revaluation dated long ago (after reopening old periods) reads the activity rows of every month since its date and
  every item with an event since: bounded by what happened since then. A settlement after the date that closes an item
  the run uses reruns it once (month-end §6, open question 2). Activity rows are never pruned.
- Every item event rewrites its bucket's open row whole (about a sixteenth of the company's open items, plus its months);
  at a scale where that is too much, raise the bucket count or split the months out (to look at with #318).
- A revaluation always reads the activity rows of its date's own month (whenever a bucket had an item event that month),
  although only events after the date can make an item open on it that is not open now: the selection works by month,
  not by day, so it also reads items that had all their events on or before the date (decision 24).
- A holding revaluation posted before #301 on the end of a period still open left out items posted before the first
  period; closing that period is blocked `revaluation.not-posted` until it is reversed and posted again (decision 27,
  G58).
- Reversing a revaluation posts on the revaluation date; once that period is closed the kernel refuses the reversal.
- No record or list for revaluations.
- Year-end: one closing entry per close, to one result account; no automatic carry-forward of retained earnings
  between equity accounts and no undo of a hard close (year-end-close "Known limits").

## Accent-insensitive lookups (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md): lookup word keys are folded (`ListKeys.SearchFold`, marks off), so the recurring journal list (`ledger.recurring-journal-list`, a lookup index) raised its definition version to 2
and is rebuilt on the next start; a search without accents (`pohja`) finds accented options. Their sort keys are
unchanged (names in this module's lists keep the invariant order; a collated order can follow with the same overload).
