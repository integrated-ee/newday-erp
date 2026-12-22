# Year-end close: the income statement to retained earnings (#71)

**Goal.** At the end of a fiscal year the income statement is closed: one closing entry moves the balance of every
income and expense account into one equity account (retained earnings, or the year's result account where a country
keeps one). The close is simulated first, so the person sees the entry before it commits. It can be undone while the
year is closed but not hard-closed, and closing, reopening and closing again gives the same balances. The income
statement of a closed year still shows the year's result. The balance sheet never counts the result twice.

**Status.** Draft by the spec author, 5 Dec 2026, for #71. Revised the same day after the spec review of PR #540
(majors M1–M6 with the orchestrator's rulings, and the minors). Agents build from it; Villem reviews afterwards.

**Issues.** #71. Depends on #70 (period close, `docs/specs/slice-4/period-close.md`). Touches the reporting spec
(`docs/specs/slice-4/reporting.md`, #88/#95) and the home key figures spec (`docs/specs/home-key-figures.md`,
ADR 0030); both are amended in *Errata to other specs*. The annual report (#89) reads what this spec produces.
Fiscal years shorter or longer than 12 months are #541 (decision 21).

**Design doc.** *Tab 1*, release 1: "Year-end close: close the income statement to retained earnings, simulated
first, reversible while the year is soft-closed". *Periods*: "Three states: open; soft-closed (only listed commands,
run by listed roles); closed". *Correcting a closed period*: "The G/L reversal posts in the first open period". The
design doc has no other year-end passage. *Documents, reporting, migration* says the balance projection's grain is
company × ledger × account × fiscal month and that the annual report comes from report definitions.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events,
rows or a typed error (`code`, field). Amounts in EUR, journal amounts debit positive. Every command scenario is also
simulated: the simulation returns exactly what execute writes and writes nothing (K3).

## Increments

There are two increments, built in this order:

| Increment | Projects | Scenarios | What it delivers |
| --- | --- | --- | --- |
| **A. Closing entries in the kernel and the reports** | Kernel, Kernel.Abstractions, Reporting, Home key figures | YE70–YE81 (with a test closing command), YE84–YE96, invariants YE101, YE106, YE107 | The closing mark on journal entries and its storage, the `closing` key of the balance projection, the `LedgerBalances` read for handlers with its own recorded-read kind, the `closingEntries` filter of `JournalLineQuery`, and how the standard reports and the home key figures treat closing entries |
| **B. The year-end close** | Ledger, Finance (the fiscal year lookup), Localization.EE, web | YE1–YE62, YE70–YE81 end to end, invariants YE100–YE107 | The setup account, `year-end.close`, `year-end.reopen`, `year-end.reverse-closing`, `year-end.hard-close`, the Ledger validators on `period.reopen` and `company.open-fiscal-year`, the fiscal year list and record, labels |

A is a kernel change: a new journal entry column, a new key column in the balance projection, a new read-context read
with its own recorded-read kind, and a new query filter. The kernel and the reports must agree on it before any module
posts a closing entry. In A, a test module's registered closing command posts the entry of YE10.

## Decisions

The author made these decisions under Villem's delegation (5 Nov), and the orchestrator revised them after the spec
review (marked **[review]**). Each is logged on #194 with this spec's PR. Nothing here needs Villem's escalation: no
money, production or legal commitment.

1. **One-step close into one equity account, chosen by a company setting.** The closing entry credits (profit) or
   debits (loss) a single account: the ledger setup's new `yearEndResultAccount`. The core does not know whether it
   is "retained earnings" or "result for the year". The localization picks it through the existing ledger pack setup
   slot (`ledger.pack-setup`, `LedgerSlots.PackSetup`). A two-step close (into a current-year result account, then on
   to retained earnings) is not core: the second step is profit appropriation, which follows a decision by the owners
   (out of scope). Why: IFRS and most GAAPs need only the closed result in equity. A country that keeps a separate
   result account (Estonia: 2990 *Aruandeaasta kasum*) gets one by pointing the setting at it. One account takes both
   profit and loss; see the localization note for countries that split them.
2. **Which accounts are closed: category, not a list.** The close covers every account whose category is `income` or
   `expense` when the close decides, with a non-zero net over the year per global slots. The category comes from
   finance's `AccountState`, read with `Use` as a value read, so a rename does not rerun the close. Blocked accounts
   and accounts without direct posting are closed too, because their balance must reach zero all the same. The result
   account must be of category `equity` (`ledger-setup.result-account-not-equity`). Income and expense lines dated
   before the company's first fiscal year (a company posts freely before it has periods) are in no year, so no close
   ever reaches them. They stay in the balance sheet's `RESULT` row (known limits).
3. **[review M4] Keep the global slot values verbatim; drop everything else.** The entry has one closing line per
   (account, global slots 1–4) with a non-zero net. The line copies the four slot values exactly as the balance
   projection holds them, and its `DimensionSetId` is 0. The kernel accepts that: `JournalEntry.Check` checks
   accounts, non-null dimensions, one currency and the balance per ledger, never that slots match a set. Copying the
   slots, rather than rebuilding a set from today's global dimension setup, matters after a mid-year remap of the
   global slots (`dimension.set-global`). Lines posted before the remap hold the old dimension's value in slot 1 and
   lines after it hold the new one. Closing per stored slot value brings every projection key to zero, while a set
   built from today's mapping would put the old values in the wrong slot (YE15a). Non-global dimensions, the party,
   the stock reference, the cost object, the tax date and the source amount are not carried. Why: reports filter only
   by global dimensions (reporting decision 9), and the balance projection's grain is account × month × global slots
   (ADR 0029). The result line has no dimensions.
4. **Base currency only, primary ledger only.** P&L balances are in the base currency. Lines have no source amount.
   The kernel refuses a closing entry with any line on a parallel ledger (`kernel.closing-entry-not-allowed`, rule
   `closing-primary-ledger`). When parallel ledgers come (`JournalLine.Ledger` is reserved), each ledger gets its own
   closing entry. That is a follow-up.
5. **Dated on the year's last day and marked as a closing entry.** The entry posts on the fiscal year's last day (31
   Dec 2026 for a calendar year), in the year's last period, so every balance dated after the year includes it. It
   carries a kernel mark, `JournalEntry.Closing = true`, so reports can leave it out (decision 7). There is no 13th
   "closing period": kernel periods are non-overlapping date ranges, and a closing period would need a date that is
   not a date.
6. **Only registered commands may post closing entries.** A module registers its closing commands with the kernel
   (`IModuleBuilder.ClosingEntries<TCommand>()`). Any other command whose entry carries the mark is refused
   `kernel.closing-entry-not-allowed` (rule `closing-command`). `JournalEntry.Reverse` keeps the mark, so the reversal
   of a closing entry is a closing entry too. The ledger registers `year-end.close` and `year-end.reverse-closing`.
7. **Reports: the income statement excludes closing entries; the balance sheet and the trial balance include them.**
   A report column gains `closingEntries` (`Include`, the default, or `Exclude`). The standard `IS` sets `Exclude` on
   both its columns, so a closed year's income statement still shows its result. `BS` and `TB` include them. The
   balance sheet's `RESULT` row is then the result of the years not yet closed up to the date, and the closed results
   sit in equity, so nothing is counted twice. At the end date of a closed year `RESULT` is 0 for that year and the
   result is in the result account. In the middle of a closed year `RESULT` is still that year's result to date,
   because the closing entry is dated later. The trial balance is the "after closing" view; a definition with
   `Exclude` gives the "before closing" one. The home key figures follow the same rule (decision 19).
8. **No opening entry.** Balance sheet accounts carry into the next year as running balances: the opening balance of 1
   Jan 2027 is every line before it, closing entry included. After the close, income and expense accounts open the new
   year at zero. There is no opening-balance entry, so there is nothing to keep in step and nothing for explain to
   follow. Explain of an opening balance lists the lines behind it, and the closing entry is one of them, labelled as a
   closing entry. Migrated opening balances are migration's entries and are unchanged.
9. **The year's state lives in the ledger.** Fiscal years themselves stay finance's (`finance.fiscal-year`). The ledger
   keeps `ledger.year-end/{company}:{start yyyy-MM-dd}` with status `open` → `closed` → `hard-closed`, the number of
   closes, the holding closing entry's document number and lines, and `pendingReversal` (decision 13). In this spec
   **closed** is the design doc's "soft-closed year": reversible. A **hard-closed** year cannot be reopened. The word
   "soft-closed" stays reserved for periods, whose meaning is different (listed commands may post).
10. **Preconditions: every period but the last is closed; the close then closes the last one.** `year-end.close`
    refuses while any earlier period of the year is not closed. The year's last period must accept the command: open,
    or soft-closed listing `year-end.close`. The handler checks this itself, so a year with nothing to close is
    refused the same way as one with an entry (YE13, YE22). In the same plan a ledger sync reactor adds `period.close`
    of the last period. Why not "the command closes them all": each period close has its own blockers and its own
    decision, and closing twelve months in one plan would hide which one failed. Why not "all twelve closed": then
    nothing could post the closing entry without a kernel exemption from the period check, which would weaken the
    "no posting into a closed period" invariant.
11. **Every precondition is collected, for the workbench.** Two checks stop at once because nothing else means
    anything without them: the year must exist, and it must be open. Every other precondition is checked and every
    failure collected, in a fixed order:
    1. the previous year;
    2. the earlier periods;
    3. the last period;
    4. the result account;
    5. then the last period's **hard** close blockers. The handler asks `PeriodSlots.CloseBlockers` for the last
       period as `period.close` does, sorted the same way.

    Any failure refuses with `year-end.close-blocked` first. Its field is `start`. It takes the rule and suggestion of
    the first failure, and its args are `from`, `to`, `count` and `blockers` (the codes in order, comma-separated).
    Every failure's own error follows it. So one simulation lists everything that is left. The `period.close` that the
    reactor adds afterwards asks the slot again and agrees, because nothing has changed within the plan. Warnings are
    not refusals; they appear on that `period.closed`.
12. **Years close in order, and neighbours are found by date.** A year closes only when the previous year (if any) is
    closed or hard-closed. A year reopens only while the next year (if any) is open. A year hard-closes only when the
    previous year is hard-closed. **[review M6]** The previous and next year are found through a finance lookup,
    `FiscalYears.Containing(reads, company, date)`, with `start − 1` and `end + 1`. That lookup is a pure helper that
    reads through the read context. The same lookup checks that `start` is the first day of a fiscal year. The ledger
    never computes `start.Year ± 1`, so years of other lengths (decision 21) need only finance's lookup to change. A
    Ledger validator on `company.open-fiscal-year` refuses opening a year when the year after it (the one containing
    the new year's end + 1) is closed or hard-closed. The code is `year-end.later-year-closed`. Without it, a year
    opened before a closed one would break the order.
13. **[review M3] Reopen is the compensating command: it reverses, never deletes, and the reversal is guarded by
    state.**
    - `year-end.reopen` emits `year-end.reopened`, which sets `pendingReversal` on the year state when a closing entry
      holds.
    - A ledger sync reactor then adds, in the same plan, `period.reopen` of the year's last period, and then
      `year-end.reverse-closing` when `pendingReversal` is set.
    - `year-end.reverse-closing` refuses `year-end.nothing-to-reverse` unless `pendingReversal` is set. This is the
      same pattern as tax returns' `vat.post-settlement-reversal` and `vat.reversal-not-pending`.
    - Otherwise it posts the exact reversal of the holding closing entry: `JournalEntry.Reverse`, the same date and
      document number, marked closing. It emits `year-end.closing-reversed`, which clears `pendingReversal`.
    - The whole reopen is one atomic plan, so `pendingReversal` is never true after a commit, and a direct call
      always finds nothing to reverse.
    - The command carries the existing `[InternalCommand]`. It is left out of the UI metadata, the MCP tools and the
      OpenAPI document, and REST and MCP refuse it with `auth.internal-command` (internal-commands spec, #280).
    - It has no actor rule: the state guard alone decides, so it holds whatever actor the reactor's step carries.

    After the reopen, every balance on every date is what it was before the close. Closing again posts a new entry
    with the next document number.
14. **Hard close is a lock, not a posting.** `year-end.hard-close` (person only, reason, recent sign-in) makes the year
    final: no reopen of the year or of its periods. It has no undo command, because its purpose is that the filed
    annual report's books never change. A correction found later posts in the current year (for example a
    prior-period adjustment to the result account, IAS 8 style), not in the hard-closed year. See open question 1.
15. **Who may run them.** `year-end.close` may be run by agents, like `revaluation.post`: it is deterministic,
    simulated and reversible, and the policy engine can still ask for approval. `year-end.reopen` and
    `year-end.hard-close` are person only (`year-end.person-only`) and need a reason. All three are in the
    `setup.admin` scope with `period.*` (pattern `year-end.*`). **[review]** No owner-level scope exists above
    `setup.admin` (`ScopeCatalog` has `setup.admin`, `identity.admin` and module scopes, none of them a superset).
    Hard close therefore stays on `setup.admin`, guarded by person-only, a reason and step-up sign-in. A future
    owner scope would be the place for it (open question 5).
16. **Document numbers without a series.** The closing entry's document number is `YE{end yyyy-MM}`, e.g.
    `YE2026-12`. A second close of the same year is `YE2026-12/2`, a third `/3`. The reversal keeps the number of the
    entry it reverses (the `journal.reverse` convention). The number comes from the year state, so no number series
    has to exist. It is unique per company because two fiscal years never end in the same month.
17. **A year with nothing to close still closes.** When every income and expense net (per global slots) is zero,
    `year-end.closed` has `documentNo` null and no entry. The last period is closed as usual. Reopening it posts
    nothing.
18. **[review M1, M2] Closing entries in storage, and the handler's balance read (increment A).**
    - *Storage.* The PostgreSQL migration adds `journal_entry.closing boolean NOT NULL DEFAULT false`. That is a
      constant default, so no existing row is updated or rewritten. It also adds the key column
      `account_period_balance.closing boolean NOT NULL DEFAULT false`. The unique key becomes (company, account,
      period, global_dim_1 … 4, closing), still `NULLS NOT DISTINCT`. The commit batch's upsert aggregates per that key
      and sorts it with `closing` last (false before true) in ADR 0029's total order. The in-memory projection keys its
      rows the same way. `RebuildAccountBalancesAsync` and the in-memory `Replay()` take the flag from the entry. A
      `Include` read sums both rows of a key, `Exclude` only `closing = false`, and `Only` only `closing = true`.
      Partial months filter lines by their entry's flag. Each read touches at most one more row per key and month
      than today (one closing row a year), so reads stay flat in the history's size (YE96).
    - *The read.* Today a handler cannot read ledger balances. The kernel adds
      `IReadContext.LedgerBalances(from, to, closingEntries)`, which returns the net per (account, global slots 1–4)
      of the primary ledger over [from, to] (from ≤ to). It returns non-zero keys only, sorted by account and then by
      slots (null first, then ordinal). It includes the entries of earlier steps of the same plan (the plan's
      overlay), like every other read.
    - *The recorded read.* It is a new `RecordedRead` kind, `LedgerBalanceRead`. The audit record stores `from`,
      `to`, the mode, the row count and the SHA-256 of the canonical rows (account, slots and net as invariant text,
      one row per line).
    - *Phase 2.* The read is queried again in the commit transaction while the company's period calendar stream is
      held **exclusively**. Every posting takes that lock shared (the period rule), so no posting of the company can
      commit between the re-query and the commit. If the rows differ, the plan is decided again. So YE89 holds for
      any handler, not just year-end. The cost is accepted: a company-wide stall of postings for the length of the
      phase-2 transaction, once per close.
    - The in-memory kernel commits plans one at a time and recomputes the read at commit.
19. **Year-end close and other modules.**
    - *Inventory and manufacturing*: cost adjustment must have run. That is the existing hard blockers `cost.pending`
      and `cost.cycle-unsettled` of the last period, plus the closed earlier periods. A cost adjustment that arrives
      after the close posts on the first open day of the next year (`PeriodCalendar.EntryDate`).
    - *VAT*: the closing lines carry no tax facts, so no return changes. `TaxReturnReader`'s ledger side reads the
      accounts of the localization's reconciliation rules, which in EE are balance sheet accounts (VAT payable and
      deductible). Closing entries never post to them, so the reader's reconciliation is unchanged and needs no filter.
      A localization whose rules named an income or expense account would need `closingEntries: Exclude` there. Unfiled VAT periods ending in the last month stay
      a warning on its `period.closed`.
    - *Project WIP and revaluation*: hard blockers of the last period, as #70.
    - *[review M5] Home key figures* (ADR 0030): `ProfitAndLoss` (all four periods) excludes closing entries, as the
      standard `IS`. `BalanceSheet` includes them, as the standard `BS`, so its `Result` is the result not yet closed
      and `Equity` holds the closed ones (YE81).
    - Write-downs (#445) and depreciation (no fixed assets yet) will add their own blockers through the same slot.
    - *[erratum YEE8] Manufacturing*: `production.fixed-overhead-actual` (a month's movement on the fixed overhead
      rules' expense accounts) is a profit-and-loss read and reads with `Exclude`, so a closing entry never changes a
      month's actual fixed overhead or its settlement.
20. **The close workbench's year-end items are the simulation.** #117's workbench screen does not exist yet. Its
    year-end section is the fiscal year list (§9) plus a simulation of `year-end.close`. That simulation either
    returns every open item at once (decision 11) or, when it would commit, the closing entry and the last period's
    warnings. No new checklist record or slot is added.
21. **[review M6] Fiscal years of other lengths are a separate issue.** Calendar and offset fiscal years exist today:
    the company's first fiscal year start sets the month, and every year has twelve monthly periods. A first year or a
    changeover year shorter or longer than 12 months is a finance change. It needs a change of the fiscal year
    stream's key, which today is the start's `yyyy`. It is issue #541. This spec depends
    only on `FiscalYears.Containing` and on `FiscalYearState(Start, End)`, so year-end close works for any length
    without change.
22. **Descriptions and audit fields.** The closing entry's stored description is English, the base language:
    `Year-end close 2026-01-01–2026-12-31`. Screens show *Closing entry* / *Sulgemiskanne* from the closing mark, so
    the stored text is never translated. The fiscal year list's `closedAt` and `closedBy` come from the envelope of
    the holding `year-end.closed` event (its commit time and actor), not from event fields.

## Model

### Setup

- **`ledger-setup.set`** gains `yearEndResultAccount` (*Year-end result account* / *Aruandeaasta tulemuse konto*).
  Its rules are those of the other setup accounts (exists, not a control account, direct posting) plus category
  `equity`. Null keeps the value and empty text clears it, as for the others. `ledger.pack-setup` returns it, and
  Localization.EE returns 2990 for new companies. An existing company gets it from the next EE pack version as a
  *Modifying* step: held, so an admin applies it (#505).

### Kernel (increment A)

- `JournalEntry` gains `Closing` (`bool`, default false; constructor parameter last, optional). `Reverse` keeps it.
  `PostedEntry`, the explain line (`ExplainedLine`, `Explain.cs`) and the G/L detail line gain `closing`.
- `IModuleBuilder.ClosingEntries<TCommand>()` registers a closing command. The plan runner refuses a closing entry from
  any other command, or with a line on a parallel ledger, with `kernel.closing-entry-not-allowed`. Its rule is
  `closing-command` or `closing-primary-ledger`, and its args are `command`.
- `ClosingEntries` enum: `Include` (every line), `Exclude` (no line of a closing entry), `Only` (only lines of
  closing entries).
- `JournalLineQuery` (the public query of explain and reports; `EntryQuery` is the kernel's internal form) gains
  `ClosingEntries` (default `Include`). Every balance, total, explain and G/L detail read honours it.
- `IReadContext.LedgerBalances(DateOnly from, DateOnly to, ClosingEntries closingEntries)` returns
  `LedgerBalanceRows`: a list of (account, global1–4, net), compared by value. It is recorded as `LedgerBalanceRead`
  (decision 18). `from > to` throws `ArgumentException`: it is a bug in the handler.

### Reporting (increment A)

- A column gains `closingEntries` (`Include` default | `Exclude`). A definition saved before has none and reads as
  `Include`. The cell's query carries it, and explain of the cell uses it.
- The standard `IS` sets `Exclude` on `PERIOD` and `YTD`. `TB` and `BS` are unchanged (include).

### Commands (increment B)

| Command | Fields | Actor | Emits |
| --- | --- | --- | --- |
| `year-end.close` | `start` (first day of the fiscal year) | person or agent | `year-end.closed` + the closing entry; reactor: `period.close` of the last period |
| `year-end.reopen` | `start`, reason | person | `year-end.reopened`; reactor: `period.reopen` of the last period (same reason), then `year-end.reverse-closing` when `pendingReversal` |
| `year-end.reverse-closing` | `start` | `[InternalCommand]`; only acts when `pendingReversal` | `year-end.closing-reversed` + the reversal entry |
| `year-end.hard-close` | `start`, reason | person, recent sign-in | `year-end.hard-closed` |

**`year-end.close`**:

1. `FiscalYears.Containing(start)` is a year starting on `start`; else refused `year-end.year-not-found` (alone).
2. Status is `open`; else refused `year-end.already-closed` or `year-end.year-hard-closed` (alone).
3. Collected (decision 11), in this order:
   1. the previous year, if any, is closed or hard-closed; else `year-end.previous-year-open`;
   2. every period of the year except the last is closed; else `year-end.periods-not-closed`;
   3. the last period is open, or soft-closed listing `year-end.close`; else `year-end.last-period-closed` or
      `year-end.last-period-soft-closed`;
   4. `yearEndResultAccount` is set; else `year-end.no-result-account`. When set, it exists, is not blocked and is of
      category equity; else finance's `account.not-found` or `account.blocked`, or
      `ledger-setup.result-account-not-equity`;
   5. the hard close blockers of the last period, sorted as `period.close` sorts them.

   Any failure refuses with `year-end.close-blocked` and then each failure's error. Nothing is written.

It then reads `LedgerBalances(start, end, Include)` and keeps the keys whose account (`Use` of `AccountState`'s
category) is income or expense. For each key it adds a line with the negated net, the account, and the key's slot values
verbatim with `DimensionSetId` 0. The lines are ordered by account (ordinal), then slots 1–4 (null first, then ordinal).
A last line on the result account carries the negated sum of those lines (left out when it is 0). The entry posts on
`end`, document `YE{end yyyy-MM}[/n]`, description `Year-end close {start}–{end}` (decision 22), `Closing = true`.

`year-end.closed` (`YearClosed`): `start`, `end`, `documentNo` (null when there are no lines), `resultAccount`,
`result` (income − expenses over the year = minus the sum of the closed nets; a profit is positive), `accounts`
(number of distinct accounts closed), `close` (1, 2, … per year).

**`year-end.reopen`**:
- the year exists; else `year-end.year-not-found`;
- its status is `closed`; else `year-end.not-closed` (open) or `year-end.year-hard-closed`;
- the next year (`Containing(end + 1)`), if any, is open; else `year-end.later-year-closed`;
- the actor is a person; else `year-end.person-only`;
- there is a reason; else `kernel.reason-required`.

*[erratum #813]* The person rule is the kernel's now ([ADR 0063](../adr/0063-person-only-commands.md)), checked before
the year guards above: anyone but a person signed in (a known sign-in time) is refused `year-end.person-only` first,
even for a year that does not exist or is not closed; a sync reactor's follow-up is refused
`kernel.person-only-in-follow-up`, and a schedule cannot hold the command.

`year-end.reopened`: `start`, `end`, `documentNo` (of the entry to be reversed, or null), `reason`. It sets
`pendingReversal` when `documentNo` is not null.

**`year-end.reverse-closing`**: `pendingReversal` is set; else `year-end.nothing-to-reverse`. It posts the reversal and
emits `year-end.closing-reversed` (`start`, `documentNo`), which clears `pendingReversal` and the holding entry.

**`year-end.hard-close`**:
- the year exists; else `year-end.year-not-found`;
- its status is `closed`; else `year-end.not-closed` or `year-end.year-hard-closed`;
- the previous year, if any, is hard-closed; else `year-end.previous-year-not-hard-closed`;
- the actor is a person, there is a reason, and the person signed in recently; else `year-end.person-only`,
  `kernel.reason-required` or `kernel.recent-sign-in-required`.

*[erratum #813]* The kernel checks the sign-in rules before the year guards above
([ADR 0063](../adr/0063-person-only-commands.md)): step-up first (`kernel.recent-sign-in-required`, also for a person
with no known sign-in time), then the person rule (`year-end.person-only`, e.g. for an agent), then the reason; a sync
reactor's follow-up is refused `kernel.step-up-in-follow-up`, and a schedule cannot hold the command.

`year-end.hard-closed`: `start`, `end`, `reason`.

**Ledger validators.** Both read the year state as of the plan's earlier steps:
- On `period.reopen`: a period inside a fiscal year whose status is `closed` is refused `year-end.year-closed`, and
  one in a `hard-closed` year is refused `year-end.year-hard-closed`. The reopen plan's own `period.reopen` passes,
  because `year-end.reopened` came first.
- On `company.open-fiscal-year`: the year after the new one is `closed` or `hard-closed` → `year-end.later-year-closed`
  (field `start`).

### Errors

Every error has English and Estonian texts and a next step (`[Text]`, `[NextStep]`, #272). The field is `start`
unless stated, and the args are `from` and `to` (the fiscal year) unless stated.

| Code | Rule | Extra args | Suggestion |
| --- | --- | --- | --- |
| `year-end.close-blocked` | the first failure's | `count`, `blockers` | the first failure's |
| `year-end.year-not-found` | `fiscal-year-exists` | `start` (no `from`, `to`) | `company.open-fiscal-year` |
| `year-end.already-closed` | `year-open` | — | `year-end.reopen` (`start`) |
| `year-end.year-hard-closed` | `year-not-hard-closed` | — | none |
| `year-end.not-closed` | `year-closed` | — | `year-end.close` (`start`) |
| `year-end.previous-year-open` | `previous-year-closed` | `previous` (its start) | `year-end.close` (`start` = previous) |
| `year-end.previous-year-not-hard-closed` | `previous-year-hard-closed` | `previous` | `year-end.hard-close` (`start` = previous) |
| `year-end.later-year-closed` | `later-year-open` | `next` (its start) | `year-end.reopen` (`start` = next) |
| `year-end.periods-not-closed` | `earlier-periods-closed` | `count`, `first` (start of the first period not closed) | `period.close` (`start` = first) |
| `year-end.last-period-closed` | `last-period-postable` | `period` (its start) | `period.reopen` (`start` = period) |
| `year-end.last-period-soft-closed` | `last-period-postable` | `period` | `period.reopen` (`start` = period) |
| `year-end.no-result-account` | `result-account-set` | — | `ledger-setup.set` |
| `ledger-setup.result-account-not-equity` | `result-account-equity` (field `yearEndResultAccount`) | `account`, `category` | `ledger-setup.set` |
| `year-end.year-closed` (validator, field `start` of `period.reopen`) | `year-open` | `year` (the year's start) | `year-end.reopen` (`start` = year) |
| `year-end.person-only` | `person-only` | — | none |
| `year-end.nothing-to-reverse` | `reversal-pending` | — | none |
| `kernel.closing-entry-not-allowed` (increment A, no field) | `closing-command` / `closing-primary-ledger` | `command` | none |

## Givens

The reporting framework chart (`docs/specs/slice-4/reporting.md`) plus one account: company Demo, EUR, accounts 1000
Bank, 1200 Receivables (Asset); 2100 Payables, 2410 VAT payable (Liability); 2900 Share capital, **2950 Retained
earnings** (Equity); 3000 Revenue, 3100 Other income (Income); 4000 Purchases, 4100 Salaries (Expense). Dimension
`DEPT` (values `SALES`, `ADMIN`) is global dimension 1; `PROJ` (value `P1`) is not global. Fiscal years 2026 and 2027
(calendar), no 2025 unless stated. Ledger setup `yearEndResultAccount` 2950. The actor is a person with `setup.admin`
and `ledger.post`.

Entries of 2026: reporting's E1–E5, plus **E7**, 10 Dec, `INV-3`: 1200 +620.00 (party C), 3000 −500.00 (DEPT SALES),
2410 −120.00.

| Account | 2026 net | By slot 1 |
| --- | --- | --- |
| 3000 | −1500.00 | SALES −1500.00 (E2 −1000.00, E7 −500.00) |
| 4000 | +300.00 | ADMIN +300.00 |
| 4100 | +800.00 | ADMIN +800.00 |
| Result | **400.00 profit** | |

Periods January–November 2026 closed, December 2026 open, 2027 open, unless stated. Before any close, the balance
sheet at 31 Dec 2026: assets 1000 2940.00 + 1200 620.00 = 3560.00; liabilities 2100 300.00 + 2410 360.00 = 660.00;
equity 2900 2500.00; result 400.00.

**The closing entry of 2026 (YE2026-12)**, 31 Dec 2026, closing, set id 0 on every line:

| Line | Account | Amount | Slots |
| --- | --- | --- | --- |
| 0 | 3000 | +1500.00 | slot 1 SALES |
| 1 | 4000 | −300.00 | slot 1 ADMIN |
| 2 | 4100 | −800.00 | slot 1 ADMIN |
| 3 | 2950 | −400.00 | none |

## 1. Setup (increment B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE1 | No ledger setup | `ledger-setup.set` `yearEndResultAccount` 2950 | A new setup version with 2950; the record shows it as *Aruandeaasta tulemuse konto* `2950 Retained earnings` |
| YE2 | — | `yearEndResultAccount` 3000; 1200 (a control account through a customer posting group); 9999 | `ledger-setup.result-account-not-equity` (`yearEndResultAccount`, args `account` 3000, `category` income); `ledger-setup.control-account`; `account.not-found`. Empty text clears it |
| YE3 | A new company with the EE pack (the version that carries it) | `countrypack.apply` | The ledger setup has `yearEndResultAccount` 2990 (*Aruandeaasta kasum*) next to 3520 / 4520 |
| YE4 | An EE company with a ledger setup from an older pack version | The automatic pack update (#505) | The step that sets 2990 is held (Modifying): the setup is unchanged until an admin applies the pack |

## 2. Closing the year (increment B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE10 | Givens | `year-end.close` `start` 2026-01-01 | `year-end.closed` {start 2026-01-01, end 2026-12-31, documentNo `YE2026-12`, resultAccount 2950, result 400.00, accounts 3, close 1}; the closing entry above (closing, description `Year-end close 2026-01-01–2026-12-31`); then `period.closed` {start 1 Dec 2026, warnings null}. The fiscal year's status is `closed` and every 2026 period is closed |
| YE11 | Givens | Simulate `year-end.close` 2026 | Exactly YE10's events and entry, with account names (A12); nothing written. Executing right after commits exactly that |
| YE12 | Only E1 and E5 in 2026 (salary 800.00, no income) | `year-end.close` 2026 | Result −800.00; lines 4100 −800.00 (slot 1 ADMIN), 2950 +800.00 |
| YE13 | Only E1 (no income or expense) | `year-end.close` 2026 | `year-end.closed` with documentNo null, accounts 0, result 0.00; no journal entry; December closed. With December soft-closed without `year-end.close`: refused as YE22 although there is no entry |
| YE14 | Only E1 and two journals: 1000 +100.00 / 3100 −100.00 (DEPT SALES) and 3100 +100.00 (DEPT ADMIN) / 1000 −100.00 | `year-end.close` 2026 | Lines 3100 −100.00 (slot 1 ADMIN), 3100 +100.00 (slot 1 SALES), in that order; no 2950 line (it would be 0); result 0.00, accounts 1 |
| YE15 | E7's revenue line also carries PROJ P1 and party C; a 4000 line carries the cost object `production-order:PO-1` | `year-end.close` 2026 | The closing lines are YE10's exactly: slot values only, set id 0; no PROJ, party, cost object, stock, tax date or source amount |
| YE15a | Givens, but `REGION` (values `NORTH`, `SOUTH`) exists and on 1 Jul 2026 `dimension.set-global` makes REGION slot 1 and DEPT slot 2; E7 carries REGION NORTH and DEPT SALES (slot 1 NORTH, slot 2 SALES) | `year-end.close` 2026 | Lines, in the rule's order (slot 1 ordinal, so NORTH before SALES): 3000 +500.00 (slot 1 NORTH, slot 2 SALES), 3000 +1000.00 (slot 1 SALES, slot 2 null: E2 as posted before the remap), 4000 −300.00 (slot 1 ADMIN), 4100 −800.00 (slot 1 ADMIN), 2950 −400.00; set id 0 everywhere. After the close every (3000, slots) key of 2026 nets to 0 in `LedgerBalances`, and a `JournalLineQuery` over 2026 for 3000 with `GlobalDimensionValue(1, "SALES")`, with `(1, "NORTH")` and with `(2, "SALES")` each nets to 0. (A report filter `REGION=SALES` is refused `report.dimension-value-not-found`, so the slot-1 check is made on the query, not a report.) `TB` December filtered by `DEPT=SALES` (now slot 2) shows 3000 closing 0 |
| YE16 | Givens, plus a journal on 5 May 2026 (while allowed): 1000 +50.00 / 3100 −50.00, no dimensions; then 4100 blocked and 3100 set to no direct posting | `year-end.close` 2026 | Lines 3000 +1500.00 (slot 1 SALES), 3100 +50.00 (no slots), 4000 −300.00 (slot 1 ADMIN), 4100 −800.00 (slot 1 ADMIN), 2950 −450.00; result 450.00, accounts 4 |
| YE17 | Fiscal year 2025 exists with E0 (30 Jun 2025: 1000 +100.00 / 3100 −100.00) and is closed (`YE2025-12`: 3100 +100.00 / 2950 −100.00); 2027: 5 Jan 3000 −50.00 / 1000 +50.00 | `year-end.close` 2026 | YE10's entry exactly: lines of 2025 and 2027 are outside [1 Jan, 31 Dec 2026] |
| YE18 | December soft-closed allowing `revaluation.post` and `year-end.close` | `year-end.close` 2026 | As YE10: the entry posts into the soft-closed month, then `period.close` closes it |
| YE19 | Givens; a person adds an income account 3200 and posts 3200 −10.00 / 1000 +10.00 on 15 Dec, after simulating | Execute `year-end.close` 2026 | The close reads the new balance (the simulation is not a promise): 3000, 3200, 4000, 4100 closed, result 410.00 |

## 3. Refusals (increment B)

Each refusal writes nothing, simulate included.

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE20 | November 2026 open and October soft-closed | `year-end.close` 2026 | `errors[0]` `year-end.close-blocked`: field `start`, rule `earlier-periods-closed`, suggestion `period.close` `start` 2026-10-01, args `from` 2026-01-01, `to` 2026-12-31, `count` 1, `blockers` `year-end.periods-not-closed`. `errors[1]` `year-end.periods-not-closed` (args `count` 2, `first` 2026-10-01) |
| YE21 | All twelve 2026 periods closed | `year-end.close` 2026 | `year-end.close-blocked` then `year-end.last-period-closed` (args `period` 2026-12-01; suggestion `period.reopen` 2026-12-01) |
| YE22 | December soft-closed allowing only `revaluation.post` | `year-end.close` 2026 | `year-end.close-blocked` then `year-end.last-period-soft-closed` (args `period` 2026-12-01; suggestion `period.reopen` 2026-12-01); the same with or without anything to close (YE13) |
| YE23 | Givens; W at SHOP with an uncosted issue dated 28 Dec (`cost.pending`, costing COST50) | `year-end.close` 2026 | `year-end.close-blocked` (rule `cost-adjusted`, suggestion `cost.adjust`, `count` 1, `blockers` `cost.pending`) then `cost.pending`'s error. No closing entry; the year stays open |
| YE24 | Givens; the company files TEST monthly and December is not filed | `year-end.close` 2026 | Commits as YE10, and December's `period.closed` has the warning `vat.period-not-filed` TEST:2026-12-01. Warnings never refuse |
| YE25 | No `yearEndResultAccount`; or 2950 blocked | `year-end.close` 2026 | `year-end.close-blocked` then `year-end.no-result-account` (suggestion `ledger-setup.set`); `account.blocked` (args `account` 2950) |
| YE26 | — | `year-end.close` `start` 2026-02-01; 2030-01-01 | `year-end.year-not-found` alone (args `start`; suggestion `company.open-fiscal-year`) |
| YE27 | YE10 | `year-end.close` 2026 | `year-end.already-closed` alone (suggestion `year-end.reopen` 2026-01-01). After YE60: `year-end.year-hard-closed` |
| YE28 | Fiscal year 2025 open (its periods closed) | `year-end.close` 2026 | `year-end.close-blocked` then `year-end.previous-year-open` (args `previous` 2025-01-01; suggestion `year-end.close` 2025-01-01) |
| YE29 | Givens | `year-end.close` 2026 by an accountant without `setup.admin`; `year-end.reopen` by an agent | 403 `auth.missing-scope` (rule `setup.admin`); `year-end.person-only` |
| YE30 | Givens; YE10 | `year-end.reverse-closing` 2026 over REST or MCP; the same command sent in-process by a test as a person | 403 `auth.internal-command` (rule `internal-command`); `year-end.nothing-to-reverse` (`pendingReversal` is false after every commit). It is in neither the UI metadata, the MCP tool list nor the OpenAPI document |
| YE31 | PostgreSQL, many rounds: `year-end.close` 2026 and a `journal.post` dated 15 Dec (4000 +10.00 / 1000 −10.00), concurrently | Both run | Never a committed close whose entry misses a committed December posting: either the journal commits first and the close is decided again (4000 closed at −310.00), or the close commits first and the journal is refused `period.closed`. After every round the 2026 income and expense nets (closing entries included) are all zero |
| YE32 | PostgreSQL, many rounds: 2026 closed, 2027's periods but December closed; `year-end.close` 2027 and `year-end.reopen` 2026, concurrently | Both run | Never both: either 2027 closes and the reopen is refused `year-end.later-year-closed`, or 2026 reopens and the close is refused `year-end.close-blocked` carrying `year-end.previous-year-open`. The two plans lock both year-end streams in key order, so they never deadlock |
| YE33 | 2026 closed; no 2025 | `company.open-fiscal-year` 2025-01-01 | `year-end.later-year-closed` (field `start`, args `next` 2026-01-01; suggestion `year-end.reopen` 2026-01-01). With 2026 open it opens as today |
| YE34 | Fiscal year 2025 open; November 2026 open; no `yearEndResultAccount`; W's issue dated 28 Dec uncosted | `year-end.close` 2026 | One refusal listing everything: `year-end.close-blocked` (rule `previous-year-closed`, suggestion `year-end.close` 2025-01-01, `count` 4, `blockers` `year-end.previous-year-open,year-end.periods-not-closed,year-end.no-result-account,cost.pending`), then those four errors in that order |

## 4. A closed year (increment B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE40 | YE10 | `journal.post` dated 20 Dec 2026; `sales.post-invoice` dated 2 Mar 2026 | `period.closed` (args `date`, `firstOpen` 2027-01-01) |
| YE41 | YE10 | `period.reopen` 2026-12-01; `period.reopen` 2026-03-01 | `year-end.year-closed` (field `start`, args `year` 2026-01-01, `from` 2026-01-01, `to` 2026-12-31; suggestion `year-end.reopen` 2026-01-01) |
| YE42 | GJ-5 posted 15 Nov 2026; YE10 | `journal.reverse` GJ-5 | The reversal posts on 1 Jan 2027, the first open date (design doc *Correcting a closed period*); 2026 is unchanged |
| YE43 | YE10; a stock movement dated 20 Dec 2026 gets a cost correction afterwards (an earlier receipt revalued) | The cost worker runs | `CA-n` dated 1 Jan 2027 (`PeriodCalendar.EntryDate`): late cost goes into 2027's result |
| YE44 | YE10 | Close and then reopen 2027's January | Allowed: the validator refuses only periods of closed years |

## 5. Reopening and closing again (increment B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE50 | YE10 | `year-end.reopen` 2026, reason *Late supplier invoice* | `year-end.reopened` {start, end, documentNo `YE2026-12`, reason}; `period.reopened` December 2026 (same reason); `year-end.closing-reversed` {start, documentNo `YE2026-12`} with the reversal of YE2026-12: 31 Dec 2026, document `YE2026-12`, closing, lines 3000 −1500.00 (slot 1 SALES), 4000 +300.00 (slot 1 ADMIN), 4100 +800.00 (slot 1 ADMIN), 2950 +400.00. Status `open`, `pendingReversal` false; December open, January–November still closed. Every account's balance on every date equals its balance before YE10 |
| YE51 | YE10 | Simulate `year-end.reopen` 2026 | YE50's events and the reversal; nothing written |
| YE52 | YE10, then YE50; `period.reopen` November; `journal.post` 20 Nov 4000 +100.00 / 1000 −100.00; `period.close` November | `year-end.close` 2026 | `year-end.closed` {documentNo `YE2026-12/2`, result 300.00, close 2}; lines 3000 +1500.00, 4000 −400.00, 4100 −800.00, 2950 −300.00 |
| YE53 | YE10, then YE50 | `year-end.close` 2026 with nothing changed | `YE2026-12/2` with exactly YE2026-12's lines; every balance equals that after YE10 |
| YE54 | YE13 (closed without an entry) | `year-end.reopen` 2026 | `year-end.reopened` (documentNo null, `pendingReversal` not set) and `period.reopened` December; no `year-end.reverse-closing` step, no entry |
| YE55 | Givens (2026 open) / YE60 / 2026 and 2027 both closed | `year-end.reopen` 2026 | `year-end.not-closed` (suggestion `year-end.close`); `year-end.year-hard-closed`; `year-end.later-year-closed` (args `next` 2027-01-01; suggestion `year-end.reopen` 2027-01-01). Without a reason: `kernel.reason-required` |

## 6. Hard close (increment B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE60 | YE10; a person with `setup.admin` signed in 2 minutes ago | `year-end.hard-close` 2026, reason *Annual report approved* | `year-end.hard-closed` {start, end, reason}; status `hard-closed`. Then `year-end.reopen` 2026 → `year-end.year-hard-closed`; `period.reopen` 2026-12-01 → `year-end.year-hard-closed` (validator) |
| YE61 | Givens (open) / YE10 with 2025 closed but not hard-closed / signed in 2 hours ago / an agent | `year-end.hard-close` 2026 | `year-end.not-closed`; `year-end.previous-year-not-hard-closed` (args `previous` 2025-01-01); `kernel.recent-sign-in-required`; `year-end.person-only` |
| YE62 | YE60; an error in 2026 found in March 2027 | `journal.post` 15 Mar 2027: 2950 +50.00 / 2100 −50.00 (a prior-period correction) | Posts in 2027; 2026 is unchanged |

## 7. Reports and key figures after the close (increment A with the test closing command; increment B end to end)

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE70 | YE10 | `IS` 1–31 Dec 2026 | Unchanged by the close: `INCOME:3000` period 500.00, YTD 1500.00; `EXPENSES` 0, 1100.00; `RESULT` 500.00, 400.00. The same before YE10 and after YE50 |
| YE71 | Before YE10 / after YE10 | `BS` to 31 Dec 2026 | Before: `EQUITY:2900` 2500.00, `EQUITY` 2500.00, `RESULT` 400.00, `LIAB_EQUITY` 3560.00. After: `EQUITY:2900` 2500.00, `EQUITY:2950` 400.00, `EQUITY` 2900.00, `RESULT` 0, `LIAB_EQUITY` 3560.00. Balanced both times; assets 3560.00 both times |
| YE72 | YE10 | `BS` to 30 Jun 2026 | As before the close (`RESULT` −100.00, no 2950 row): the closing entry is dated 31 Dec |
| YE73 | YE10; 5 Jan 2027 3000 −50.00 / 1000 +50.00 | `BS` to 31 Jan 2027; `IS` January 2027 | `EQUITY:2950` 400.00, `RESULT` 50.00 (2027 only), `PRIOR` column (31 Jan 2026) unaffected; `IS` `RESULT` 50.00 = `BS` `RESULT` |
| YE74 | YE10 | `TB` 1–31 Dec 2026; `TB` 1–31 Jan 2027 | December: `ACCOUNTS:3000` opening −1000.00, debit 1500.00, credit 500.00, net 1000.00, closing 0; `:4000` opening 300.00, credit 300.00, net −300.00, closing 0; `:4100` opening 800.00, credit 800.00, net −800.00, closing 0; `:2950` credit 400.00, net −400.00, closing −400.00; `ACCOUNTS` closing 0. January: openings 1000 2940.00, 1200 620.00, 2100 −300.00, 2410 −360.00, 2900 −2500.00, 2950 −400.00; no income or expense rows |
| YE75 | YE10 | A definition `TBPRE` = `TB` with every column `closingEntries: Exclude`, December 2026 | `:3000` closing −1500.00, `:4000` 300.00, `:4100` 800.00, no `:2950` row: the trial balance before closing |
| YE76 | YE10 | Explain `IS` (`INCOME`, `YTD`); explain `TB` (`ACCOUNTS:3000`, `DEBIT`) | The IS cell's query carries `closingEntries` Exclude and lists E2 and E7 only. The TB cell lists YE2026-12 line 0 (`closing` true); kernel explain of that line names the command `year-end.close` |
| YE77 | YE10 | G/L detail 3000, December 2026 | Lines E7 (−500.00, balance −1500.00) and YE2026-12 (+1500.00, balance 0, `closing` true) |
| YE78 | YE10, today 10 Jan 2027 | `account.list`; the account record 3000 | `balance` 3000 0.00 and 2950 −400.00: the account list is after closing |
| YE79 | YE10 committed at T | `BS` to 31 Dec 2026 known at T − 1 minute | The "before" figures of YE71 |
| YE80 | YE50 (closed, then reopened) | `TB` December 2026; `BS` to 31 Dec 2026 | `:3000` opening −1000.00, debit 1500.00, credit 2000.00, net −500.00, closing −1500.00 (closing entry and reversal both shown); `:2950` opening 0, debit 400.00, credit 400.00, net 0, closing 0 (listed: it has non-zero cells); `:4000` debit 300.00, credit 300.00, closing 300.00. `BS` as before the close |
| YE81 | YE10 | Home key figures (`GET /home/key-figures`) as of 31 Dec 2026, and as of 10 Jan 2027 | 31 Dec: `ProfitAndLoss.Month` (1–31 Dec) revenue 500.00, expenses 0.00, profit 500.00; `YearToDate` (1 Jan–31 Dec 2026) revenue 1500.00, expenses 1100.00, profit 400.00, as before the close (closing entries excluded); `BalanceSheet` assets 3560.00, liabilities 660.00, equity 2900.00, result 0.00, liabilities and equity 3560.00 (included). 10 Jan 2027: `YearToDateLastYear` (1 Jan–10 Jan 2026) unaffected; `BalanceSheet` equity 2900.00, result 0.00 |

## 8. The kernel and the reporting framework (increment A)

A test module registers `test.close` as a closing command and posts YE2026-12's lines with it. `test.post` posts
ordinary entries.

| # | Given | When | Then |
| --- | --- | --- | --- |
| YE84 | — | `test.close` with `Closing = true` | Committed; the stored entry (memory and PostgreSQL) has `closing` true; the kernel explain of the entry and of its lines says so |
| YE85 | — | `test.post` with an entry marked closing; `test.close` with a closing entry holding a line on ledger `IFRS` | `kernel.closing-entry-not-allowed` (rule `closing-command`, args `command` `test.post`); the same code with rule `closing-primary-ledger`. Nothing written |
| YE86 | YE84 | `JournalEntry.Reverse` of it, posted by a registered closing command | The reversal is closing too; a reversal posted by an unregistered command is refused as YE85 |
| YE87 | Givens' entries | A handler reads `LedgerBalances(2026-01-01, 2026-12-31, Include)` | Rows (account, slots, net) sorted: 1000 2940.00; 1200 620.00; 2100 −300.00; 2410 −360.00; 2900 −2500.00; 3000 (SALES) −1500.00; 4000 (ADMIN) 300.00; 4100 (ADMIN) 800.00. After YE84: 3000, 4000, 4100 are gone and 2950 −400.00 is there; with `Exclude` the rows are those before YE84; with `Only` they are YE2026-12's lines |
| YE88 | A plan whose step 1 `test.post`s 3000 −10.00 / 1000 +10.00 on 15 Dec and whose step 2 reads `LedgerBalances` for December | Simulate and execute | Step 2 sees 3000 at −510.00 (December): the overlay of step 1 is in the read |
| YE89 | A handler that read `LedgerBalances` for [1 Dec, 31 Dec 2026] (PostgreSQL) | Between its phases a posting dated 15 Dec commits; or one dated 2 Jan 2027 | The first makes the plan decide again; the second does not (the rows are unchanged). A posting dated 15 Dec started during phase 2 waits on the calendar lock and commits after the close |
| YE90 | YE87's read, committed | The step's audit record | A `LedgerBalanceRead` with `from` 2026-01-01, `to` 2026-12-31, mode `Include`, row count 8 and the SHA-256 of the canonical rows; the same values on replay |
| YE91 | YE84 | `JournalLineQuery` (explain, G/L detail, totals) with `closingEntries` `Include`, `Exclude`, `Only` | All lines; no closing lines; only closing lines. Amounts and totals agree with `LedgerBalances` in the same mode |
| YE92 | A definition saved before increment A (no `closingEntries`) | Run it | It reads as `Include`; the record's history is unchanged |
| YE93 | — | Define a report with a column `closingEntries: Exclude`; preview it | Saved and previewed; R20–R31 give the same results as before (no closing entries exist in their givens) |
| YE94 | YE84, plus 2025 closed by `test.close` | `RebuildProjectionsAsync` / `RebuildAccountBalancesAsync` (in memory: `Replay()`); replay the event log | Rows identical before and after, `closing` key included: 2026 December has for 3000 one row with `closing` false and one with `closing` true. Every balance with and without closing entries is identical |
| YE95 | A database at `CurrentVersion − 1` holding 30 months of books (BP32's) | Start the kernel (migration) | `journal_entry.closing` exists, false for every old entry, and no old row was updated (the migration adds a column with a constant default). `account_period_balance` has the `closing` key, false on every existing row, and the new unique key. Every balance and report equals the one before the migration |
| YE96 | BP15's ten years (2026–2035) on PostgreSQL, each year closed by `test.close` (ten closing entries) | `TB` December 2035 with `TBPRE`'s `Exclude` and with `Include`; `IS` 2035 YTD | Figures equal to a line-summing reference read (every line summed, filtered by the mode); each read touches at most 2 × 120 projection rows per key plus the lines of its partial months, and its buffers stay flat between the 24- and 96-month histories as in BP19 |

## 9. Web and MCP (increment B)

- **Fiscal year list** (grid `fiscal-year.list`, Finance section, *Fiscal years* / *Majandusaastad*; registered by the
  ledger, reading finance's fiscal years and the ledger's year-end state). One row per fiscal year, oldest first, with
  these columns:
  - `start` (*Start* / *Algus*) and `end` (*End* / *Lõpp*);
  - `status` (*Open* / *Avatud*, *Closed* / *Suletud*, *Hard-closed* / *Lõplikult suletud*);
  - `documentNo` (*Closing entry* / *Sulgemiskanne*), which links to the entry's explain;
  - `result` (*Result* / *Tulem*, money);
  - `closedAt` and `closedBy`, from the holding `year-end.closed` envelope (decision 22).

  The list can be filtered by status.
- **Fiscal year record** (`/records/fiscal-year/2026-01-01`): the fields above, the periods of the year (from
  `accounting-period.list`), the history (closes, reopens, the hard close, each with actor, time and reason) and the
  actions, shown by status and scope:
  - *Close year* / *Sulge majandusaasta* → `year-end.close` (`start` = `$self`). The form opens with its simulation
    panel. It shows either every open item with its next step (decision 11) or the closing entry in
    `JournalLinesTable` (account names), the result and the last month's warnings.
  - *Reopen year* / *Ava majandusaasta uuesti* → `year-end.reopen`, with a required reason.
  - *Hard close* / *Lukusta majandusaasta* → `year-end.hard-close`, with a required reason and step-up sign-in. The
    form states, in en and et, that the year can never be reopened.
- **Accounting periods**: a period of a closed year shows *Reopen* refused with `year-end.year-closed`'s text and next
  step (the generated action is still offered; the refusal explains it).
- **Ledger setup** form: the new field, with a `posting-account` picker limited to equity accounts and a hint: *Equity
  account that receives the year's result* / *Omakapitali konto, kuhu kantakse aasta tulem*.
- **Close workbench** (#117): its year-end section is the fiscal year list plus the simulation of `year-end.close`
  (decision 20). No new read is needed.
- **MCP and REST** are generated from the contracts: `year-end.close`, `year-end.reopen` and `year-end.hard-close`,
  each with simulate. `year-end.reverse-closing` is `[InternalCommand]`: it is in no tool list and no OpenAPI
  document, and calling it is refused `auth.internal-command`. Agents simulate and execute `year-end.close`. For the
  other two, the generated tools say "person only", and executing them as an agent gives `year-end.person-only`.
- **Explain** of a closing line shows *Closing entry* / *Sulgemiskanne* and the year.

### Labels

| Member | en | et |
| --- | --- | --- |
| `year-end.close` | Close fiscal year | Sulge majandusaasta |
| `year-end.reopen` | Reopen fiscal year | Ava majandusaasta uuesti |
| `year-end.hard-close` | Hard-close fiscal year | Lukusta majandusaasta |
| `year-end.closed` | Fiscal year closed | Majandusaasta suletud |
| `year-end.reopened` | Fiscal year reopened | Majandusaasta uuesti avatud |
| `year-end.closing-reversed` | Closing entry reversed | Sulgemiskanne tühistatud |
| `year-end.hard-closed` | Fiscal year hard-closed | Majandusaasta lõplikult suletud |
| `yearEndResultAccount` | Year-end result account | Aruandeaasta tulemuse konto |
| `closingEntries` | Closing entries | Sulgemiskanded |
| `Include` / `Exclude` / `Only` | Include / Exclude / Only | Arvesta / Jäta välja / Ainult |
| closing mark | Closing entry | Sulgemiskanne |
| `year-end.close-blocked` | The fiscal year {from:date}–{to:date} cannot be closed yet: {count} step(s) are not done. | Majandusaastat {from:date}–{to:date} ei saa veel sulgeda: {count} sammu on tegemata. |
| `year-end.periods-not-closed` | {count} period(s) of the fiscal year {from:date}–{to:date} are not closed, the first starting {first:date}. | Majandusaasta {from:date}–{to:date} {count} perioodi on sulgemata, esimene algab {first:date}. |
| `year-end.year-closed` | The fiscal year {from:date}–{to:date} is closed; its periods cannot be reopened. | Majandusaasta {from:date}–{to:date} on suletud; selle perioode ei saa uuesti avada. |
| `year-end.year-hard-closed` | The fiscal year {from:date}–{to:date} is hard-closed and can never be reopened. | Majandusaasta {from:date}–{to:date} on lõplikult suletud ja seda ei saa enam avada. |

The other errors' texts follow the same pattern; the implementer writes them with `[Text]` and `[NextStep]`.

## Invariants (property-tested)

Over random sequences of postings (income, expense and balance sheet accounts, DEPT on some lines, dated in 2025–2027),
`period.close` / `period.reopen` of their months, `year-end.close`, `year-end.reopen` and `year-end.hard-close` of
2025–2026, in memory and on PostgreSQL. B(a, d) is account a's balance at date d (closing entries included):

| # | Property |
| --- | --- |
| YE100 | **Closed means zero.** After every committed `year-end.close` of year Y, every income and expense account has net 0 over Y per global slots, closing entries included; the result account moved by exactly `−result`; `result` equals `IS` `RESULT` YTD at Y's end (closing entries excluded) |
| YE101 | **Every entry balances.** Each closing and reversal entry sums to zero (the kernel's rule; the test also checks it) |
| YE102 | **Reopen restores.** After every committed `year-end.reopen` of Y, for every account a and every date d, B(a, d) equals the balance computed from the same committed entries with Y's reversed closing entry and its reversal both left out |
| YE103 | **Close is idempotent over reopen.** For a close C1 of Y, a reopen R and a later close C2 of Y with no entry other than closing entries dated in Y committed between C1 and C2, C2's lines equal C1's (account, slots, amount, order; only the document number differs). With entries dated in Y committed between R and C2, C2's lines equal the lines a close over Y's entries at C2 gives, and B(a, d) at the end equals B(a, d) of the counterfactual sequence in which every `year-end.close` of Y is replaced by `period.close` of Y's last period, every `year-end.reopen` by `period.reopen` of it, and a single closing entry with C2's lines is added at the end |
| YE104 | **A closed year is frozen.** No committed entry other than a closing or reversal entry of the ledger's year-end commands has a posting date in a year that was closed or hard-closed when it committed; no period of such a year is reopened except by `year-end.reopen`'s own plan; `pendingReversal` is false after every commit |
| YE105 | **Simulate equals execute** for every `year-end.*` command, refusals included (the collected errors in the same order) |
| YE106 | **Replay is identical**, including the year-end state, closing marks, `account_period_balance` rows with their `closing` key, and balances in all three modes |
| YE107 | **Reports agree.** `BS` balances at every date. `BS` `RESULT` at D equals the sum of `IS` `RESULT` over the parts up to D of the years not closed by D, where a year counts as closed at D only when its closing entry is dated on or before D. `TB` closing per account equals `LedgerBalances` with `Include`. Every report and key figure with `Exclude` equals the same report on the counterfactual sequence of YE103 without the added closing entry |

## Known limits

- **Size of the closing entry.** It has one line per income and expense account × combination of global slot values
  with a non-zero net, plus one. A company with 300 P&L accounts and 40 departments may reach 12,000 lines in one
  entry, one plan and one commit. The kernel has no line limit today. If pilots hit a size problem, the follow-up is
  to split the entry by account range under the same document number.
- **Lines before the first fiscal year** (decision 2) are never closed. A migration posts its opening balances into
  balance sheet accounts, so this affects only a company that posted to P&L accounts before opening its first year.
- **Parallel ledgers.** A parallel ledger's income and expense lines stay unclosed: `LedgerBalances` reads the
  primary ledger only, and the closing entry has primary lines only. The `closing-primary-ledger` guard therefore
  cannot fire for `year-end.close` today; it protects other closing commands and the future per-ledger close.
- **The phase-2 stall** (decision 18): every posting of the company waits while a close's phase 2 runs.

## Not in this spec

- Dividends and profit appropriation: moving the result account into retained earnings or reserves after the owners
  decide. Today that is a general journal; a command may follow.
- Consolidation and minority interests.
- The annual report (#89: et-gaap XBRL). It reads `IS` (before closing) and `BS` (after closing) for a closed or
  hard-closed year.
- Fiscal years shorter or longer than 12 months: #541 (decision 21).
- Parallel ledgers (a closing entry per ledger), currency translation of foreign operations, deferred tax.
- Year-end blockers for write-downs (#445) and depreciation (fixed assets): each comes with its module, through
  `period.close-blockers`.
- Closing a year whose earlier periods are open, in one command (decision 10).
- An undo of the hard close (open question 1).

## Localization note (Estonia)

- The EE chart has 2900 *Eelmiste perioodide jaotamata kasum* (retained earnings) and 2990 *Aruandeaasta kasum* (result
  for the year). The EE pack sets `yearEndResultAccount` = 2990, so the closing entry follows Estonian practice: the
  result goes to 2990, profit and loss alike. After the owners approve the annual report and decide on the profit (by
  the filing deadline, 6 months after the year end), it moves from 2990 to 2900 or to dividends. That is profit
  appropriation, done today with a general journal.
- **Split result accounts.** Some charts keep profit and loss for the year on separate accounts. The core takes one
  account. A country that needs two would add a second setting, `yearEndLossAccount`: the result line goes to it when
  the result is negative. That is a small change to the ledger setup and the result line, and no country pack needs it
  today.
- The first financial year may be shorter or longer than 12 months under Estonian accounting law. That limit belongs
  with the separate fiscal-year-length issue (decision 21), as a Localization.EE validator, checked against the law
  text by whoever builds it.
- The hard close fits the annual report's approval: hard-close after the report is approved and filed.

## Errata to other specs

These are made in this PR:

- **`docs/specs/slice-4/reporting.md` decision 6** is amended. The balance sheet's `RESULT` row includes closing
  entries, so it is the result of the years not yet closed by the date, counting a year as closed only when its
  closing entry is dated on or before that date. It equals the income statement's YTD result when no earlier year is
  unclosed and no closing entry of the current year is dated on or before `to`. Closed results are in equity. The
  model gains the column field `closingEntries`, and the standard `IS` excludes closing entries (decision 7).
- **`docs/specs/slice-4/reporting.md` R91** gains the same condition: "when every entry is in the fiscal year and no
  closing entry is dated on or before `to`".
- **`docs/specs/home-key-figures.md`** (ADR 0030): profit and loss figures exclude closing entries, as the standard
  `IS`; balance sheet figures include them, as the standard `BS`, so `Result` is the result not yet closed (YE81).
- **`docs/specs/slice-4/period-close.md` "Not in this increment"**: year-end close is specified here.

## Review fixes (spec review of PR #540, 5 Dec 2026)

- **M1** Closing entries in storage: `journal_entry.closing`, the `closing` key of `account_period_balance`, the
  in-memory projection, the rebuild and the migration (decision 18; YE94–YE96).
- **M2** `LedgerBalances` is its own recorded-read kind, re-queried in phase 2 under the exclusive calendar lock, with
  the plan overlay (decision 18; YE88–YE90).
- **M3** `year-end.reverse-closing` is guarded by `pendingReversal` and kept off the surfaces by
  `[InternalCommand]`. The former `year-end.internal-only` code is gone: the state guard needs no actor rule
  (decision 13; YE30).
- **M4** Slot values are copied verbatim with set id 0, and the remap case is covered (decision 3; YE15a).
- **M5** Home key figures and the tax return reader (decision 19; YE81).
- **M6** Fiscal years of other lengths are moved out; the neighbouring years are found by date (decisions 12 and 21;
  YE33).
- **Minors**
  - YE80's rows corrected.
  - Reporting errata on decision 6 and R91.
  - Exact YE102 and YE103, with YE107's counterfactual.
  - Collected preconditions (decision 11; YE34).
  - `JournalLineQuery`, the `Only` mode in the model, and both validators in Ledger.
  - YE16's lines.
  - YE13 and YE22 consistent (decision 10).
  - The stored description in English, `closedAt` and `closedBy` from the envelope, and `Use` for the category.
  - Primary-ledger guard, the guard on opening a preceding year, and pre-first-year lines.
  - The concurrency round YE32.
  - Split result accounts and the closing-entry size note.
  - The hard close scope (decision 15).

## Errata found by the tests (increment A, test author, 5 Dec 2026)

- **YEE1** YE88: step 1's revenue line carries DEPT SALES (3000 −10.00 SALES / 1000 +10.00), so December's 3000
  is one key (3000, SALES) at −510.00 with E7's −500.00. Without the slot the read has two 3000 rows (−500.00 SALES and
  −10.00 with no slot), as YE87's sorting by account and slots requires.
- **YEE2** YE90: the `LedgerBalanceRead` audit value is JSON with `from`, `to` (ISO dates), `mode` (`include`,
  `exclude`, `only`, as every enum on the wire), `rows` (the row count) and `sha256` (lowercase hex). The canonical
  rows are one line per row in the read's order: `{account}\t{global1}\t{global2}\t{global3}\t{global4}\t{net}\n`,
  a missing slot as the empty string, the net in invariant culture without trailing zeros (`2940`, `-1500.5`), UTF-8.
  The read's stream is the company's period calendar (the lock it takes in phase 2).
- **YEE3** `PeriodBalance` (the projection row read by `ReadPeriodBalancesAsync`) gains `Closing`; the rows of one
  key and month are ordered `closing` false first. `JournalLineRow` and the reporting `CellLine` and `GlDetailLine`
  gain `Closing` too, so the closing lines of YE91 and YE77 are visible where they are listed.
- **YEE4** YE96: the bound "2 × 120 projection rows per key" is checked in memory by counting the rows the reporting
  reads take (BP20's way); the buffers on PostgreSQL are checked flat between 24 and 96 months (BP19's way).
- **YEE5** (coordinator ruling, 5 Dec 2026) A report column's `closingEntries` is the reporting enum
  `ClosingEntriesColumn` with `Include` (default) and `Exclude` only, labelled Include / Arvesta and Exclude / Jäta
  välja; `Only` stays a kernel read mode and is not offered on a column. The cell's query carries the kernel mode
  that matches it.
- **YEE6** (coordinator ruling, 5 Dec 2026) YE84: the explained entry (`ExplainedEntry`) also carries `Closing`, as
  its lines do. `PostedEntry`'s closing is `PostedEntry.Entry.Closing`.
- **YEE7** (code review of PR #543) YE84 on the wire: the REST and MCP outcomes carry the mark too.
  `ExplainedEntryOutcome` and `ExplainedLineOutcome` (explain) and `JournalEntryOutcome` (the simulate and execute
  result's journal entries) gain `closing` (boolean), so simulating, executing and explaining a closing entry shows
  `closing: true` on the entry and its lines, and `false` on an ordinary one.
- **YEE8** (code review of PR #543) Decision 19: manufacturing's `production.fixed-overhead-actual` excludes closing
  entries (see decision 19).
- **YEE9** (code review of PR #543) YE95: a database whose version is set back below migration 7 (the balance
  projection) and migrated again refills `account_period_balance` with the `closing` key, so closing lines keep their
  own rows and `Exclude` reads leave them out (the closed year's income statement is not 0). A normal upgrade still
  rewrites no row (YE95).
- **YEE10** (code review of PR #543) Errors: `kernel.closing-entry-not-allowed` has a next step in English and
  Estonian, like every other error (#272); the table's "none" means no suggested command, not no next-step text.

## Errata found by the tests (increment B, test author, 5 Dec 2026)

The names below are the test author's choices where the spec names a contract but not its C# member; the stubs are
listed in `tests/NewDay.Modules.Ledger.Tests/YearEnd/SIGNATURES-71B.md`.

- **YEE11** Names. Commands `CloseFiscalYear`, `ReopenFiscalYear`, `ReverseYearEndClosing`, `HardCloseFiscalYear`
  (field `start`, labelled *Fiscal year start* / *Majandusaasta algus*); events `YearClosed`, `YearReopened`,
  `YearClosingReversed`, `YearHardClosed`; state `YearEndState(Start, End, Status, Closes, DocumentNo,
  PendingReversal)` on `LedgerStreams.YearEnd(company, start)` (category `ledger.year-end`, key
  `{company}:{start yyyy-MM-dd}`), null before the year's first close; `enum YearEndStatus { Open, Closed, HardClosed
  }`, on the wire `open`, `closed`, `hard-closed`; codes in `YearEndErrors`. `year-end.reverse-closing` is labelled
  *Reverse closing entry* / *Tühista sulgemiskanne* (it is in no surface, but every command has labels).
- **YEE12** `FiscalYears.Containing(IReadContext reads, CompanyId company, DateOnly date)` returns the
  `FiscalYearState` whose `[start, end]` contains `date`, or null. The ledger finds the previous and next year with
  `start − 1` and `end + 1`, and "a year starting on `start`" means `Containing(start)?.Start == start`.
- **YEE13** YE52: the 20 Nov journal's 4000 line carries DEPT ADMIN (4000 +100.00 ADMIN / 1000 −100.00), so 4000 stays
  one key (4000, ADMIN) and closes at −400.00 as the scenario says. Without the slot the close has two 4000 lines
  (−300.00 ADMIN and −100.00 with no slot).
- **YEE14** Reasons. `year-end.reopen` and `year-end.hard-close` carry an optional `reason` member and
  `[RequiresReason(Member = "reason")]`, like other commands whose reason is part of the record: the form asks for it
  once. The events' `reason` is that member ("" when only the context gave a reason, see YEE26). YE50's "same reason" means the reactor's `period.reopen` step is audited
  with that reason as its provenance reason. Hard close also has `[RequiresRecentSignIn]` (the kernel's step-up rule
  gives `kernel.recent-sign-in-required`, YE61).
- **YEE15** `year-end.close-blocked`'s `blockers` arg is the failures' codes joined by `,` with no spaces, in the
  collected order (YE20, YE34); `count` is their number. Every date arg is ISO `yyyy-MM-dd`.
- **YEE16** A suggestion carries only the command name and a reason (`SuggestedCommand(Command, Reason)`); the
  table's "(`start` = previous)" etc. is carried by the error's args (`previous`, `next`, `first`, `period`, `year`).
  The tests check the command name and the args, not a suggested input.
- **YEE17** YE40 and YE42 run on the framework chart of the ledger tests: YE40's 2 Mar posting is a `journal.post`
  (the rule is the kernel's period check, so the sales module adds nothing), and YE42's GJ-5 is the chart's first
  journal (GJ-1). YE42 also asserts that a reversal dated 20 Dec 2026 is refused `period.closed` before it posts on
  1 Jan 2027.
- **YEE18** YE43 is tested at the seam: `PeriodCalendar.EntryDate(calendar, 20 Dec 2026, "cost.adjust")` is 1 Jan 2027
  after the close and 20 Dec before it. The worker's use of `EntryDate` is costing's COST21, already covered there.
- **YEE19** The fiscal year list's rows (`fiscal-year.list`): `start`, `end` (ISO dates), `status` (wire enum),
  `documentNo` (null when no closing entry holds), `result` (null while the year is open; 0.00 for a close without an
  entry), `closedAt` (UTC timestamp of the holding `year-end.closed` envelope's commit) and `closedBy` (that envelope's
  actor id, e.g. a person id); oldest first, one row per opened fiscal year, filter `status`. The record
  `/records/fiscal-year/{start}` has the same fields; a date that is no year's start is not found. Its actions prefill
  `start` with `$self` (the record id is the start date); a prefill from the `start` field is accepted as equal.
- **YEE20** The EE pack step that gives an existing company 2990 is one `ledger-setup.set` with only
  `yearEndResultAccount` 2990 (null keeps the unrealised accounts), kind `Modifying`, no `Requires`; proposed key
  `ledger-setup:year-end-result-account`. It needs EE pack version 19 (18 on main at 5a66a37). The tests find the step
  by what it creates, not by the key. **A new EE pack version is held for Villem's confirmation.**
- **YEE21** YE3 is checked where the ledger's pack setup is (the ledger tests' G43 and G44 with the Estonian pack):
  `LedgerSetupState` is `(3520, 4520, 2990)` after `countrypack.apply`; `LedgerSetupDefaults` gains
  `YearEndResultAccount` for the `ledger.pack-setup` slot.
- **YEE22** Section 9 "the generated tools say "person only"": the descriptions of `year_end_reopen` and
  `year_end_hard_close` contain the words "person only" (case-insensitive), and `year_end_close`'s does not. No
  generator mechanism exists for this today; the implementer chooses one (an attribute read by the generator, or the
  command's description text).
- **YEE23** The ledger setup field `yearEndResultAccount` is `[Reference("posting-account")]` with the hint of section
  9 as `[Hint]` en and et. Section 9's "limited to equity accounts" is not testable through the current reference
  metadata (it names an entity, not a filter); the handler's `ledger-setup.result-account-not-equity` is what enforces it.
- **YEE24** YE24 and YE23 run in the tax returns and inventory test projects on their own givens (TaxReturnTestData's
  November documents with TEST monthly; the costing givens on the Estonian pack, with the spec's W being the FIFO item
  F at SHOP), each with 2990 as the result account; YE34 in the inventory tests on the same givens.

### Open questions of the test author (increment B)

1. **YE33 `from` / `to`.** `year-end.later-year-closed` raised by the validator on `company.open-fiscal-year`: are
   its `from` and `to` the new year (2025) or the closed later year (2026)? The tests check field, rule, suggestion
   and `next` only. Recommendation: the new year (2025), as the field `start` is its start.
2. **YE2 with 1200.** 1200 is an asset and a control account: is the refusal only `ledger-setup.control-account`
   (as the scenario lists), or that plus `ledger-setup.result-account-not-equity`? The tests require the control
   account error and allow the other.
3. **A held step versus a chosen account.** When an admin applies pack 19 to a company that already set another
   `yearEndResultAccount` (e.g. 2900), does the modifying step overwrite it? Untested. Recommendation: no (the step
   only sets an empty value), matching "a pack never overrules a setup the company chose".
4. **Contracts.** The checked-in `contracts/` (OpenAPI, UI metadata, MCP tools) must be regenerated for the new
   `ledger-setup.set` field and the year-end commands, query and record; the contract and web tests read them.
5. **Navigation.** The fiscal year list is a grid in the Finance section; the spec gives no `navOrder` or scope for it.
   The navigation tests' table (RN60) needs a row for it once the implementer picks one.

## Errata of the implementation (increment B, 5 Dec 2026)

- **YEE25** The orchestrator's rulings on the test author's open questions (increment B):
  1. YE33 `later-year-closed`: args `from`/`to` name the NEW year being opened.
  2. YE2: account 1200 gives the control-account error only (first failing rule wins, as elsewhere).
  3. The EE pack step never overwrites a result account the company has already set (it applies only when the slot is
     empty/default).
  4. Fiscal year list nav: put it in Finance/Ledger nav next to the period list, next free navOrder, scope finance read
     as the period list uses; record the number in the erratum.

  As built: the period list (`accounting-period.list`) is in the Setup section with scope `setup.admin`; the contract
  test S9 places `fiscal-year.list` in the **Finance** section, so it is there at the next free `navOrder`, **60**
  (after `currency.list` at 50), with the period list's scope, **`setup.admin`**. The navigation table (RN60) needs
  the row `("fiscal-year.list", "finance", 60, "setup.admin")` and RN61's Finance list gains `fiscal-year.list`.
- **YEE26** Choices made in the implementation (increment B):
  - *Scopes.* `setup.admin` covers `year-end.close`, `year-end.reopen` and `year-end.hard-close` by exact name, not
    `year-end.*`: the wildcard would also give the internal `year-end.reverse-closing` a scope, which S9 forbids.
  - *Person only in the tools.* No generator mechanism existed, so the en and et `[Hint]` of `year-end.reopen` and
    `year-end.hard-close` start with "Person only." / "Ainult inimene."; the MCP description is built from the hint.
    No generator change.
  - *The follow-up's reason.* A sync reactor's follow-up that is itself `[RequiresReason]` (here `period.reopen` after
    `year-end.reopen`) is audited with the reason its triggering step was audited with (YE50): the context's
    provenance reason when it has one (it wins, PV46), else the triggering command's reason member. The kernel's plan
    runner sets that step's origin context; the policy engine keeps an origin context it finds when it records its own
    decision. Commands without a reason member are unchanged.
  - *The event's reason.* `year-end.reopened` and `year-end.hard-closed` carry the command's `reason` member, or ""
    when only the context gave a reason: handlers never see the provenance (design rule 7, the plan runner removes it
    before a handler runs), so they cannot fall back to it. The context's reason is in the audit record (YEE14).
  - *The last period.* `year-end.close` needs a period that ends on the year's last day, the closing entry's date;
    without one it fails with `period.not-open` (rule `last-period-postable`, arg `date`, suggests `period.open`), and
    the close and reopen reactors act only on that period. #541 relies on this.
  - *`closedBy`.* A recorded event carries no actor, so the close saves the actor id with its closing entry (the
    internal record `ledger.year-end-closing`, with the result); `closedAt` is the commit time of the last
    `year-end.closed` envelope. The value is the actor YEE19 names.
  - *The EE step.* Key `ledger-setup:year-end-result-account`, pack version 19. It is skipped (counts as existing)
    when the system has no ledger module (new slot `ledger.registered`), when the company has no ledger setup yet
    (the ledger's pack setup gives a new company 2990 from the `ledger.pack-setup` slot), when the setup already names
    a year-end result account (YEE25 ruling 3), or when `ledger-setup.set` would refuse 2990 (not equity, blocked, not
    directly postable or a control account; `LedgerSetupRules.CanBeYearEndResultAccount`), so the apply never fails on
    the step.

## Open questions (decided; Villem may change them)

1. **Hard close has no undo.** If an approved annual report has to be refiled with corrected books, the corrections
   go into the current year. If Villem wants a way out (an admin-only `year-end.undo-hard-close` with step-up and a
   reason), it is one command and a change to the validator.
2. **The trial balance is "after closing".** An accountant who wants the pre-closing trial balance of the last month
   defines a report with `Exclude` (YE75). A standard `TB-PRE` could ship if pilots ask.
3. **Agents may close the year** (decision 15). If Villem wants year-end close person-only, it is one attribute.
4. **Global slots only** (decision 3). For a company that reports on a non-global dimension, that dimension's P&L does
   not net to zero after closing. That is acceptable because no report reads non-global dimensions today.
5. **Hard close on `setup.admin`** (decision 15). If an owner-level scope is added later, hard close should move to it.
