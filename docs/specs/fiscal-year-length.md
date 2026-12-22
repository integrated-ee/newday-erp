# Fiscal years of 1 to 24 months: first, last and changed years (#541)

**Goal.** A company's fiscal year can be shorter or longer than twelve months: the first year after the company is
founded, a year shortened or lengthened when the company moves its year end, and the last year before it ends. Years
stay whole months and follow each other without gaps or overlaps. Changing a year never moves a period or a posted
entry. Year-end close, the annual report and every other reader find a year by its dates. The core allows 1 to 24
months; a localization narrows that by law (Estonia: 12 months, or at most 18 in the cases the law allows, RPS §13).

**Status.** Draft by the spec author, 22 Dec 2026, for #541. Reviewed by `code-reviewer` the same day: no blockers;
the five major and thirteen minor findings are fixed here as the orchestrator decided (marked *[review M1]* and so
on where a decision changed). Next: approval (`villem-approved`). Nothing in it is built yet.

**Issue.** #541, split out of #71 ("Needs a spec and an ADR on fiscal-year keys"). Builds on year-end close (#71,
`docs/specs/year-end-close.md` decision 21) and the annual report (#89, `docs/specs/annual-report.md` AR46). The length
limit is a replaceable rule in the sense of #549 and ADR 0041. The issue's list of consumers (the restatement date,
Estonian retention, tax returns, Reporting's prior year, year-end close) is covered by decisions 13 to 16.

**The law says 18 months, not 24.** The issue title says 1–24 months, and the brief for this spec called 24 months
the Estonian limit. The issue's own legal check expected 18 months, and the Accounting Act confirms it. RPS §13(1): a
financial year is 12 months. §13(2): at founding, at termination, at a change of the financial year or in another
case a law provides, it may be shorter or longer than 12 months, "kuid ei tohi ületada 18 kuud" (but not longer than
18 months). Every version of §13 checked says 18, including the two that take effect on 1 and 30 Jan 2027 (*Sources*
S1–S4). So in this spec 24 is the core's outer bound, a country-neutral cap, and Estonia's rule is 12 and 18
(decision 3).

**Design doc.** It says nothing about the length of a fiscal year. Related passages:
- *Architecture → Ledger and inventory*: a period is open, soft-closed or closed.
- *Documents, reporting, migration*: the balance projection's grain includes the fiscal month; the annual report is
  due within six months of the financial year end; migration item 1 is "Company, fiscal calendar, periods,
  currencies and number series".
- *Estonian compliance* and *Architecture → Policies, audit and explainability*: source documents are kept seven years
  from the end of the financial year (RPS §12).

Nothing here changes a design doc decision.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows
or a typed error (`code`, field). Amounts in EUR; journal amounts debit positive. Every command scenario is also
simulated: the simulation returns exactly what execute writes and writes nothing (K3).

## What exists today

- **Kernel periods** (`src/NewDay.Kernel.Abstractions/Periods.cs`; handlers in `src/NewDay.Kernel/KernelModule.cs`).
  Each company has one calendar (`period/{company}`) of non-overlapping periods. A period is open, soft-closed or
  closed. `period.open` is not on REST or MCP, so periods come from fiscal years. No command removes a period. Once a
  company has a period, the kernel refuses a posting outside every period (`period.not-open`, suggesting the catalog's
  period opener, `company.open-fiscal-year`).
- **Fiscal years** (`src/NewDay.Modules.Finance/Company.cs`, `CompanyHandlers.cs`, `FinanceStreams.cs`):
  - `company.create` takes `fiscalYearStart`, day 1 of a month (`Company.cs` line 45, `CompanyHandlers.cs` line 53).
    When the plan runs in the new company's own context, it also opens the first year (`CompanyHandlers.cs` line 76).
    In a tenant-wide plan, as Identity creates companies, it opens no year. In another company's context it is
    refused `company.context-mismatch` before any other check (`CompanyHandlers.cs` lines 16–24); the field checks
    after that are collected (lines 32–66).
  - `company.open-fiscal-year` takes only `start` (`Company.cs` lines 77–84). The year must start in the month of
    the company's `fiscalYearStart`. It may not overlap a kernel period, and it must adjoin the periods already open,
    before or after them (`CompanyHandlers.cs` lines 122–176).
  - `company.fiscal-year-opened` {`companyId`, `start`, `end`} goes to `finance.fiscal-year/{company}:{yyyy}`, keyed
    by the start's year (`FinanceStreams.cs` lines 73–74). The end is always twelve months on (`FiscalYears.End`,
    `Company.cs` line 207).
  - `PeriodReactor` follows the event with exactly twelve `period.open` steps (`CompanyHandlers.cs` lines 250–266).
  - `FiscalYears.Containing(reads, company, date)` (`Company.cs` lines 182–203) works out the start from the company's
    start month and reads that year's stream. Its comment says #541 changes only this lookup.
- **Year-end close** (`src/NewDay.Modules.Ledger/YearEndHandlers.cs`) finds a year and its neighbours by date through
  `FiscalYears.Containing` (lines 74, 290, 348, 447, 492). The closing entry `YE{end yyyy-MM}` is dated on the year's
  last day. The Ledger validator on `company.open-fiscal-year` assumes twelve months (`FiscalYears.End`, line 481).
  The fiscal year list scans the `finance.fiscal-year` category, and the record reads
  `finance.fiscal-year/{company}:{yyyy}` (`YearEndReads.cs` lines 97 and 113).
- **Annual report** (`src/NewDay.Modules.Reporting/AnnualReports/`):
  - The prior year is the year that contains the first day − 1 (`AnnualReportReads.cs` line 350,
    `AnnualReportPreparation.cs` line 81). An irregular prior year therefore works as soon as Finance has one (AR46).
  - The year itself is read by its start year (`AnnualReportReads.cs` line 349, `AnnualReportPreparation.cs` line 54,
    `AnnualReportHandlers.cs` line 134), and the list scans the category (`AnnualReportReads.cs` line 172).
  - The months of a year run to its end, whatever its length (`AnnualReportReads.cs` line 484).
  - Entered comparatives cover at most 18 months (`AnnualReportHandlers.cs` line 17).
- **Reports** (`src/NewDay.Modules.Reporting/`):
  - `YTD` starts on the first day of the year that contains `to`. The year is found by scanning the category
    (`ReportService.cs` lines 403–409).
  - The `PRIOR` column of `BS` is the same dates a year earlier (`ReportService.cs` line 597).
  - The home key figures find years the same way (`KeyFigures.cs` lines 328–336).
- **Retention** (`src/NewDay.Localization.EE/EstonianRetention.cs` lines 20–52) is seven years from the end of the
  fiscal year. It tries the streams of the date's year and of the two years before. When none contains the date, it
  falls back to a year that starts in the company's start month. An erasure stores the answer once, as
  `restrictedUntil` (`src/NewDay.Kernel/PersonalDataKernel.cs` lines 486–496). The daily run shreds the document key
  the day after that date (line 32).
- **Inventory** (`src/NewDay.Modules.Inventory/CostingMethodChange.cs` lines 221–239): a FIFO restatement is dated on
  the first day of a financial year. The check compares the date with the day and month of the company's
  `fiscalYearStart`.
- **Tax returns** (`src/NewDay.Modules.TaxReturns/TaxReturnStartHandlers.cs` lines 172–192) have their own tax
  periods. They use only the first year's start, for the first tax period on company create.
- **Demo data.** The demo seed (`src/NewDay.Server/DemoCompanySeed.cs` lines 206–250,
  `src/NewDay.Localization.EE/EstonianDemoCompany.cs`) opens 1 January years. It probes `company.fiscal-year-gap` and
  `company.fiscal-year-overlaps` to find the years to open. The demo data tool
  (`tools/NewDay.DemoData/Scenario/CompanyPlanner.cs` lines 311–315) builds new calendar-year companies the same way.
- **Person-only commands** such as `year-end.reopen` check the actor in their own handlers today. #813 replaces that
  with a kernel declaration, `[RequiresSignedInPerson]`, enforced in simulate and execute and when a schedule is saved.

## Sources

Read on 22 Dec 2026 from Riigi Teataja. Its pages need JavaScript, so the texts were read through the site's public
API; they are the same acts as the links.

| # | Source | What it says here |
| --- | --- | --- |
| S1 | *Raamatupidamise seadus* (Accounting Act), the version in force 20 Jul 2025 – 31 Dec 2026: https://www.riigiteataja.ee/akt/110072025003 | §13(1): a financial year is 12 months. §13(2): at founding, at termination, at a change of the financial year or in another case a law provides, it may be shorter or longer than 12 months, but not longer than 18. §13(3): the financial year is the calendar year unless the entity's articles of association or another document governing its activities say otherwise. §13(2) has had this wording since RT I, 07.01.2025, 1 (in force 17 Jan 2025) |
| S2 | The official English translation of S1: https://www.riigiteataja.ee/en/eli/510072025005 | The same: twelve months; shorter or longer in those cases, but not more than 18 months |
| S3 | The versions in force from 1 Jan 2027 (https://www.riigiteataja.ee/akt/111072026150) and from 30 Jan 2027 (https://www.riigiteataja.ee/akt/104122026011) | §13 unchanged: 12 months, at most 18 |
| S4 | Earlier versions: https://www.riigiteataja.ee/akt/105052022027 (in force 1 Feb 2023 – 16 Jan 2025) and https://www.riigiteataja.ee/akt/107012025012 (in force 1–19 Jul 2025) | At most 18 months. Before the 2025 amendment the case read "a change of the start date of the financial year" |
| S5 | RPS §12 in English, as the design doc cites it: https://www.riigiteataja.ee/en/eli/516062025001, the translation of the version in force 1–19 Jul 2025 | Source documents are kept seven years from the end of the financial year in which the transaction was recorded. §12(1) has read so since 1 Jan 2017, so S1 says the same |

## Increments

Six increments. Build A, B and C in that order. C also needs #813 (`[RequiresSignedInPerson]`, branch
`fix/813-person-only-commands`) merged first. D, E and F each need C and can follow in any order.

| Increment | Projects | Scenarios | What it delivers |
| --- | --- | --- | --- |
| **A. The fiscal calendar** | Finance, Ledger, Reporting, Localization.EE; the ADR | FY1–FY7, invariant FY104 | The ADR on fiscal-year keys (decision 5). New fiscal-year events go to `finance.fiscal-year/{company}:{yyyy-MM-dd}`. The row `finance.fiscal-calendar/{company}` is built on the kernel's first start, proven on PostgreSQL (FY7). `FiscalYears.Containing`, `StartingOn` and `Calendar` read the row, and every reader is moved to the row (*Model*). `FinanceStreams.FiscalYear(CompanyId, int)` becomes `LegacyFiscalYear`. Behaviour does not change: every year is still twelve months |
| **B. Years of 1 to 24 months** | Finance, Ledger, Inventory, Localization.EE | FY10–FY24, FY57, invariants FY100, FY101, FY105 | The slot `finance.fiscal-year-length` (built in: 12 and 24). `end` on `company.open-fiscal-year` (first year only) and `firstFiscalYearEnd` on `company.create`, filled by a Finance defaulter when left out. The start-month rule applies only to a company's first year. The period reactor opens one period per month of the year. Three new errors. The Ledger validator uses the year's real end. `FiscalYears.Assumed`, and through it the restatement date and Estonian retention outside the opened years: B makes the first years of other lengths, so every reader that must follow them changes here |
| **C. Changing the end of a year** | Finance, Ledger, Reporting, Server (demo seed) | FY30–FY32, FY34–FY36, FY39–FY48, invariants FY102, FY106 | `company.change-fiscal-year-end` (a signed-in person only, #813; with a reason), `company.fiscal-year-end-changed` and `company.fiscal-year-withdrawn`. The re-cut of the years after the changed one (decision 9). The period reactor for end changes. The Ledger validator for closed years; the Reporting validator for filed years, through a row of filed years. The amended `year-end.year-closed` texts. The demo seed opens the following years from the calendar |
| **D. The fiscal year pages and closing changed years** | Ledger, web (tests) | FY33, FY37, FY38, FY71, invariant FY103 | `months` on the fiscal year list and record; the record action *Change year end*. Year-end close of shortened and lengthened years, and a close that races a change: tests only, because once A is in, year-end close finds years by date |
| **E. Estonia** | Localization.EE, Kernel (shredding) | FY50–FY56, FY58, FY59, invariant FY107 | The Estonian length rule (12 months regular, 18 at most, RPS §13). On its due day, shredding a document key asks the retention slot again (FY59) |
| **F. Other readers, web and MCP** | Inventory, Reporting and web (tests) | FY60–FY64, FY70, FY72, FY73 | Scenarios that pin the restatement date after a change, the annual report's irregular prior year from the books, `YTD`, `PRIOR` and the key figures. The web's real-contract test for the new fields and texts; the MCP refusal of an agent's change |

Each increment updates the system documentation of the components it changes (`docs/system/components/`
`Modules.Finance.md`, `Modules.Ledger.md`, `Modules.Reporting.md`, `Localization.EE.md`, `Modules.Inventory.md`) and
regenerates `docs/system/reference/` with `tools/system-docs.py generate`.

## Decisions

The spec author made these decisions under Villem's delegation (5 Nov), and the orchestrator settled decision 8 in
the spec review (22 Dec). The orchestrator logs them on #194 with this spec's PR. Nothing here spends money or touches
production.

1. **Whole months.** A fiscal year runs from the first day of a month to the last day of a month, one month or more.
   Kernel periods stay monthly, so every year has one period per month. *Why:* reports, the balance projection's
   fiscal month and every period rule work in months. A first year that starts on the founding day, mid-month, is
   follow-up #853. *Rejected:* any first and last day. Periods of part of a month would break every read that
   works by month.
2. **One length rule, asked through a slot.** `finance.fiscal-year-length` takes a company, its country and a year's
   first day. It answers two numbers: the regular length, which a year gets when no end is given, and the longest
   year allowed. The built-in answer is 12 and 24. Every command that fixes a year's length asks the slot. *Why:* the
   length is law and differs by country (design rule 8). A slot with a built-in default is the pattern for
   replaceable rules (ADR 0041).
3. **24 is the core's cap; 18 is Estonia's.** The built-in maximum is 24 months, and the slot's check refuses any
   refinement that raises it. Localization.EE answers 12 and 18 for EE companies (RPS §13, S1–S4). *Why:* the issue
   asks for 1–24 months, and the core is tested up to that bound. 24 covers any first year or changed year that ends
   within two years. *Rejected:* 24 as Estonia's rule, because the law says 18. *Rejected:* no cap in the core, because
   then a typing error in an end date could open 120 periods.
4. **The length rule is statutory, not a decision rule.** It is a chained slot with a built-in default that
   localizations refine. It is not declared a decision rule, so no company can bind its own provider (ADR 0041 item 4,
   rule-bindings decision 14). The company's own choice is where its years end, and that is data: the dates it gives
   `company.create`, `company.open-fiscal-year` and `company.change-fiscal-year-end`. An outside app can state the
   first year's end through the first two (ADR 0041 item 6). Only a signed-in person can change a year's end
   (decision 8).
5. **Fiscal years are keyed by their first day and found through one calendar row.** Two years can now start in the
   same calendar year, for example 1 Jan–31 Mar 2027 and 1 Apr 2027–31 Mar 2028, so `{company}:{yyyy}` no longer names
   one year. The design:
   - New events go to `finance.fiscal-year/{company}:{yyyy-MM-dd}`.
   - Events already written stay on their `{yyyy}` streams. The log is never rewritten.
   - Each company has one synchronous projection row, `finance.fiscal-calendar/{company}` (ADR 0018). It folds every
     fiscal-year event of the category, by the event's company and dates, into the ordered list of the company's
     years. It is built from the whole log on the kernel's first start.
   - Every reader uses the row. Nothing reads a year's own stream any more.

   *Rejected:*
   - Keep `{yyyy}` and allow one year per calendar year. A move to a September year end in Estonia needs a short year
     1 Jan–30 Sep 2027 followed by a year from 1 Oct 2027: two starts in 2027. The long alternative, 1 Jan 2027–30 Sep
     2028, is 21 months, over the limit.
   - A counter suffix such as `2027-2`. The keys mean nothing, and a lookup by date still needs an index.
   - Moving old events to new streams. The log is immutable.
   - Probing every possible start month. That puts up to 24 reads in each read set and causes false conflicts.

   Increment A writes the ADR under the next free number in `docs/adr` (0046 when this spec was written).
6. **Years follow each other without gaps and grow at either end.** A new year must start the day after the last year
   ends, or end the day before the first year starts. This is checked against the kernel's periods, as today. Only a
   company's first year must start in the month of its `fiscalYearStart`, as today. A later or earlier year only has
   to adjoin. *Why:* after a change of year end, the following years start in a new month.
7. **The first year's length is given as an end date.** `company.create` gains `firstFiscalYearEnd`, and
   `company.open-fiscal-year` gains `end`, which may differ from the regular end only for the company's first year
   (decision 8). Both are optional. When one is left out, a Finance defaulter fills in the regular end, so the
   validators, the handler and the simulation all see the same year. The first year opens only when the plan runs in
   the new company, so `firstFiscalYearEnd` in a tenant-wide plan is refused, not silently dropped.
8. **Agents open first years and regular years; only a signed-in person changes a year's end.** *[review M2; Q1 of
   the draft, decided by the orchestrator on 22 Dec, who logs it on #194]* RPS §13(2) allows a year other than 12
   months only at founding, at termination, at a change of the financial year or in another case a law provides. A
   year other than the calendar year must be set in the articles of association or another document governing the
   company's activities (§13(3)), so moving the year end usually means amending them. New Day checks the length, not
   the occasion:
   - The first year (the founding case) may have any allowed length, on `company.create` or on the company's first
     `company.open-fiscal-year`. Anyone who may open years may do that, agents included.
   - Every other year a command opens is regular.
   - Any other year of another length comes from `company.change-fiscal-year-end`. Only a person who is signed in
     now runs it (#813), with a reason that records the occasion, for example "articles amended on …".
   - Nothing is checked against the articles, the register or their dates.

   *Why:* agents and outside apps can still set up a new company and keep opening its years. Moving a year end is
   the owners' decision that the law ties to the articles, so a person makes it. *Rejected:* an `end` on any opened
   year, because an agent could then move the year end by opening an irregular year. *Rejected:* checking the
   occasion, because New Day cannot see the articles or the register.
9. **A change re-cuts the years after the changed one.** `company.change-fiscal-year-end` sets the year's new end.
   - The years after it become regular years, starting the day after the new end. There are as many as it takes to
     reach the end of the company's last year, so every period stays covered, or none when the new end is on or
     after that day.
   - A year that already matches is kept. The others are withdrawn.
   - A longer year gets periods for its new months.

   *Why:* every period stays in exactly one year, the change works on any open year, and changing back undoes it
   (decision 11). A following year is never longer than the regular length, so it always passes the length rule.
10. **Periods and entries never move.** A change adds open periods for months that have none, and nothing else. No
    period is removed, reopened, closed or redated, and no entry changes. A shortened year hands its later months,
    with their entries and period states, to the following year. *Why:* design rule 4 and the invariant that closed
    periods are immutable.
11. **Changing back is the compensating command.** There is no command that deletes a fiscal year. Running
    `company.change-fiscal-year-end` again with the old end undoes a change (FY42). Only the periods the first change
    opened stay, now inside a following year. A withdrawn year keeps its events.
12. **Only open years change.** The Ledger validator refuses a year that year-end close has closed or hard-closed.
    The Reporting validator refuses a year whose annual report filing is recorded, and a year with a later year so
    filed. Years close in order (year-end close decision 12), so every year after an open year is open too.
    Validators run before the handler, so even a change to the end a year already has is refused on such a year.
13. **Readers by date are unchanged.** Year-end close and the annual report already find years by date. The closing
    entry is still dated on the year's last day. No two current years end in the same month, but a `YE` number can
    still repeat or carry a suffix after a change (*Known limits*); journal document numbers are not unique in storage.
    Who changed a year's end, when and why is in the activity log (`activity.list`, filter `command`
    `company.change-fiscal-year-end`): one row per change, with the person and the reason. The fiscal year record's
    History shows only the year-end stream.
14. **Reports keep their definitions.**
    - `YTD` runs from the first day of the year that contains `to`.
    - The `PRIOR` column of `BS` stays the same dates a year earlier.
    - The home key figures keep their approved definition of last year: from the first day of the fiscal year that
      contains the day one year back (`docs/specs/home-key-figures.md`). After an irregular year the two spans can
      differ in length (FY64, *Known limits*).
    - The annual report compares fiscal years, each with its own dates.
15. **Tax returns do not follow fiscal years.** Each return has its own periods. As today, only the first year's start
    sets the first tax period on company create (FY58).
16. **The restatement date and retention find the year through the calendar.** A FIFO restatement is dated on the
    first day of the year that contains its date. Estonian retention runs seven years from the end of the year that
    contains the record's date. Outside the opened years both use `FiscalYears.Assumed`: regular years counted from the
    nearest opened year, or from `fiscalYearStart` when the company has no year. Both change in B, the first increment
    with years of other lengths.
17. **Simulate uses the same path.** The three commands simulate through the same handlers. The simulation shows the
    events and every `period.open` follow-up, so a person sees which years and periods a change makes before it
    commits (FY19, FY36).
18. **Shredding asks the retention slot again.** *[review M5]* An erasure stores its retention date once, but a later
    change of a year end can move it. On the due day, `person-data.shred-document-key` asks `person-data.retention`
    again for the subject's books, as the erasure did. It shreds only when that answer has passed too, and otherwise
    refuses `personal-data.not-due`, so the daily run tries again the next day (FY59). Shredding is never earlier than
    either date. When the new answer is earlier, the key is shredded on the stored date, a little later than needed.
    *Rejected:* recomputing every stored date on a change of year end, because that needs a scan of every erased
    subject of the company.

## Model

### The fiscal calendar (increment A)

```csharp
// Finance (public)
public sealed record FiscalCalendarState(IReadOnlyList<FiscalYearState> Years);   // current years, ordered by Start
FinanceStreams.FiscalCalendar(CompanyId company);              // finance.fiscal-calendar/{company:D}
FinanceStreams.FiscalYear(CompanyId company, DateOnly start);  // finance.fiscal-year/{company:D}:{yyyy-MM-dd}
FinanceStreams.LegacyFiscalYear(CompanyId company, int year);  // finance.fiscal-year/{company:D}:{yyyy}; renamed from FiscalYear
FiscalYears.Containing(IReadContext reads, CompanyId company, DateOnly date);   // FiscalYearState?, a value read of the row
FiscalYears.StartingOn(IReadContext reads, CompanyId company, DateOnly start);  // FiscalYearState?, a value read
FiscalYears.Calendar(IReadContext reads, CompanyId company);                    // FiscalCalendarState?, a version read
```

- **The row.** It is a synchronous projection over several event types (`SyncProjection<FiscalCalendarState>`,
  ADR 0018). It folds `company.fiscal-year-opened`, `company.fiscal-year-end-changed` and
  `company.fiscal-year-withdrawn` from any stream of `finance.fiscal-year`, keyed by the event's `companyId`:
  - opened inserts the year, or replaces a year with the same start;
  - end-changed sets the end of the year with that start;
  - withdrawn removes the year.

  The row is written in the commit transaction, folded by simulate and rebuilt by replay. On the kernel's first start
  with increment A it is built from the whole log, so the years written on `{yyyy}` streams are in it. On PostgreSQL
  that is the kernel's first-use build of a new synchronous category (ADR 0015 item 4, `PostgresKernel.cs` line 1230),
  proven by FY7.
- **The old key.** `FinanceStreams.FiscalYear(CompanyId, int)` is renamed `LegacyFiscalYear`. With a `DateOnly`
  overload beside it, a call such as `FiscalYear(company, start.Year)` would still compile and silently use the old
  key. After A no product code calls it; tests use it to write events as they were written before A.
- **Read kinds.** `Containing` and `StartingOn` are `Use` reads of the row that select one year, so a command that
  asked about one year does not conflict with a change to another. The commands that change the calendar read it with
  `Get`, so two of them on one company conflict.
- **Readers moved to the row in increment A:**
  - `FiscalYears.Containing` itself;
  - Ledger's `Year` helper, which becomes `FiscalYears.StartingOn`;
  - the fiscal year list and record (`YearEndReads.cs` lines 97 and 113);
  - the annual report (`AnnualReportReads.cs` lines 172 and 349, `AnnualReportPreparation.cs` line 54,
    `AnnualReportHandlers.cs` line 134);
  - `ReportService.cs` lines 403–409 and `KeyFigures.cs` lines 328–336;
  - `EstonianRetention.cs`, whose year loop becomes `FiscalYears.Containing` (its fallback changes in B).

  Only Finance's handlers write fiscal-year events. The per-year projection `FiscalYearState` (`FinanceModule.cs`
  line 70) stays so that old streams still load, but nothing reads it. Its fold learns the two new events. An end
  change or withdrawal on a stream without an opened event (a year opened on a `{yyyy}` stream, FY40) leaves that
  stream's state empty; the row is what counts.

### The length rule (increment B)

```csharp
// Finance
[ContractName("finance.fiscal-year-length-request")]
public sealed record FiscalYearLengthRequest(CompanyId Company, string Country, DateOnly Start);
[ContractName("finance.fiscal-year-length-result")]
public sealed record FiscalYearLengthResult(int RegularMonths, int MaxMonths, string? Basis = null);
FinanceSlots.FiscalYearLength = ProviderSlot.Chained<FiscalYearLengthRequest, FiscalYearLengthResult>(
    "finance.fiscal-year-length", FiscalYearLengths.BuiltIn, FiscalYearLengths.Check);
// BuiltIn: new(12, 24). Check: 1 <= RegularMonths <= MaxMonths <= 24, else kernel.rule-result-invalid.
FiscalYears.Months(DateOnly start, DateOnly end);                            // whole months from start to end
FiscalYears.RegularEnd(IReadContext reads, CompanyId company, string country, DateOnly start);  // asks the slot
FiscalYears.Assumed(IReadContext reads, CompanyId company, DateOnly date);   // FiscalYearState?
```

- Finance declares the slot (`DeclareSlot`), not as a decision rule. The request carries the country, so a refinement
  needs no read, and `company.create` can ask before the company exists.
- The slot is asked with the year's own first day, by the end defaulter, `company.create` (for the first year),
  `company.open-fiscal-year`, `company.change-fiscal-year-end` (for the changed year and for each following year's
  regular length) and `FiscalYears.Assumed`. A year's **regular end** is its first day plus `RegularMonths` months,
  minus one day.
- Localization.EE (increment E) adds an unnamed refinement. For `Country` `EE` it answers 12, 18 and `Basis`
  `RPS § 13`; for any other country it passes the previous result on.
- `Basis` is display text. It is shown as the error's `basis` argument and decides nothing.
- `FiscalYears.Assumed` (increment B) answers, in this order:
  1. the opened year that contains `date`;
  2. a regular year counted forward from the last opened year or back from the first one;
  3. when the company has no year: the regular year counted from `fiscalYearStart` that contains `date` (today's
     fallback, for 12 months).

  *[review minor 11]* It asks the slot once, with the first day of the year it counts from: the day after the last
  opened year's end when it counts forward, the first opened year's start when it counts back, and `fiscalYearStart`
  when the company has no year. Every assumed year has that regular length, so counting back needs no answer it does
  not have yet. It answers null only for an unknown company.
- `FiscalYears.Assumed` lands in B, not later: B is the first increment with years of other lengths, so the two readers
  that guess years outside the calendar move to it in B (decision 16): the restatement date (FY23) and the fallback of
  Estonian retention (FY24, FY57).

### Commands

| Command | Fields | Actor | Emits |
| --- | --- | --- | --- |
| `company.create` (changed, B) | as today, plus `firstFiscalYearEnd` (date, optional) | as today | `company.created`. In the new company's own context also `company.fiscal-year-opened` {`fiscalYearStart`, `firstFiscalYearEnd`}. Reactor: one `period.open` per month |
| `company.open-fiscal-year` (changed, B) | `start`, plus `end` (date, optional; other than the regular end only for the company's first year) | a person or agent with `setup.admin`, as today | `company.fiscal-year-opened` {`start`, `end`}. Reactor: one `period.open` per month |
| `company.change-fiscal-year-end` (new, C) | `start`, `end`, `reason` | a person who is signed in now (`[RequiresSignedInPerson]`, #813), with `setup.admin` (`company.*`); a reason is required | `company.fiscal-year-end-changed`; when the years after it change, also `company.fiscal-year-withdrawn` and `company.fiscal-year-opened`. Reactor: `period.open` for each month without a period |

The records (*[review minor 10]*; `[Hint]`, `[Keywords]` and the et labels as in *Labels and texts*):

```csharp
public sealed record CreateCompany(/* as today */ ..., string? TimeZone = null,
    [Label("en", "First fiscal year end"), Label("et", "Esimese majandusaasta lõpp")] DateOnly? FirstFiscalYearEnd = null);

public sealed record OpenFiscalYear(Guid CommandId,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly Start,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? End = null) : Command(CommandId);

[ContractName("company.change-fiscal-year-end")]
[RequiresSignedInPerson(FinanceErrors.FiscalYearPersonOnly, "person-only")]   // "company.fiscal-year-person-only", #813
[RequiresReason(Member = nameof(Reason))]
[Label("en", "Change fiscal year end")]
[Label("et", "Muuda majandusaasta lõppu")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ChangeFiscalYearEnd(
    Guid CommandId,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly Start,
    [Label("en", "New end date"), Label("et", "Uus lõppkuupäev")] DateOnly End,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);
```

**The end defaulter** (B, *[review minor 1]*). Finance registers `ICommandDefaulter<CreateCompany>` and
`ICommandDefaulter<OpenFiscalYear>`, like the time zone defaulter (`CompanyHandlers.cs` line 224). When the end is left
out, it fills in the year's regular end, asking the slot with the year's first day and the company's country:
- on `company.create`, `firstFiscalYearEnd`, only when the plan runs in the new company's own context (the first year
  opens only then) and `fiscalYearStart` is day 1 of a month;
- on `company.open-fiscal-year`, `end`, only when the context has a company that exists and `start` is day 1 of a
  month.

Otherwise it changes nothing, and the handler refuses as below. Defaulters run before the validators and the handler
(`PlanRunner.cs` lines 1089–1133), so the validators, the handler, the simulation and the audit record all see the
year's real end.

**`company.create`** keeps today's order (`CompanyHandlers.cs` lines 10–80). First come the checks that stop at once:
a company id, then the context, then that the company does not exist yet. A create in another company's context is
refused `company.context-mismatch` (field `companyId`) alone, with or without `firstFiscalYearEnd`. *[review M3]* The
new checks are **collected together with today's field checks** (name, currency, decimals, country, `fiscalYearStart`,
time zone), so one refusal can list several:
- `firstFiscalYearEnd` is given in a tenant-wide plan (no company in the context, as Identity runs
  `company.create`), where no year opens → `company.context-required` (field `firstFiscalYearEnd`, rule
  `company-context`);
- when `fiscalYearStart` is valid and `firstFiscalYearEnd` is given:
  - it must be the last day of a month, no earlier than the end of the start's month; else
    `company.fiscal-year-end-invalid`;
  - the year must last at most `MaxMonths`; else `company.fiscal-year-too-long`.

**`company.open-fiscal-year`** checks in this order and refuses with the first failure alone:
1. there is a company in the context (`company.context-required`) and it exists (`company.not-found`), as today;
2. `start` is day 1 of a month; else `company.fiscal-year-start-invalid` (rule `fiscal-year-starts-on-first-day`);
3. when the company has no fiscal year, `start` is in the month of `fiscalYearStart`; else the same code (rule
   `fiscal-year-starts-on-company-start`), as today;
4. `end` passes the same checks as at create (`company.fiscal-year-end-invalid`);
5. *[review M2]* when the company already has a fiscal year, `end` is the regular end; else
   `company.fiscal-year-not-regular` (decision 8);
6. the year lasts at most `MaxMonths`; else `company.fiscal-year-too-long`;
7. as today: no day of the year is in a kernel period, else `company.fiscal-year-overlaps`; and when the company has
   periods, the year adjoins one of them, else `company.fiscal-year-gap`.

The Ledger validator stays as today but uses the year's real end, which the defaulter has filled in: when the year
containing `end + 1` is closed or hard-closed, the command is refused `year-end.later-year-closed`.

**`company.change-fiscal-year-end`** (*[review M1]*) runs in the kernel's order, and each stage refuses alone:
1. **The kernel's person check** (#813). The kernel runs it before the reason check and before every hook of the
   step, in simulate and execute alike. Unless the actor is a person with a sign-in time (`CommandContext.SignedInAt`,
   the token's `auth_time`), the step is refused `company.fiscal-year-person-only` (rule `person-only`, no field, no
   args). That refuses an agent, a plugin and a person's call that carries no sign-in time. As a follow-up of another
   command it is refused `kernel.person-only-in-follow-up`. A schedule never runs it: saving, updating or resuming a
   schedule with this step is refused `schedule.command-not-schedulable` (field `steps[i].command`, rule
   `signed-in-person`). The handler does not check the actor.
2. **The kernel's reason check** (`kernel.reason-required`, field `reason`): execute is refused; simulate goes on and
   returns the error as a warning (`PlanRunner.cs` lines 279–285 and 323–326).
3. **Two validators**, before the handler (*[review minor 1]*). Each returns nothing when the context has no company
   or no current year starts on `start`; the handler then refuses. Otherwise:
   - Ledger: a closed year is refused `year-end.year-closed`, a hard-closed one `year-end.year-hard-closed` (field
     `start`);
   - Reporting (*[review minor 5]*): when an annual report filing is recorded for the year or a later year, it is
     refused `annual-report.year-filed` (field `start`). It reads one row per company,
     `annual-report.filed-years/{company}`: a synchronous projection (ADR 0018) of `annual-report.filed-by-hand`, keyed
     by the event's company, holding the start and definition of every year with a recorded filing. Like the calendar
     row, it is built from the log on the kernel's first start with increment C. The validator's read is a `Use` read
     that selects the earliest filed year on or after `start`, so another company's filing never conflicts with it.

   Validators run before the handler, so a change to the end the year already has is refused too on a closed,
   hard-closed or filed year (FY35).
4. **The handler**, in this order:
   1. there is a company in the context; else `company.context-required`;
   2. a current year starts on `start`; else `company.fiscal-year-not-found`;
   3. `end` is the last day of a month, no earlier than the end of the year's first month; else
      `company.fiscal-year-end-invalid`;
   4. when `end` equals the year's end, the command decides nothing: it succeeds with no events;
   5. the year lasts at most `MaxMonths`; else `company.fiscal-year-too-long`.

**The re-cut.** Let Y be the year being changed, E its new end and L the end of the company's last year.
- The target years after Y: none when E ≥ L. Otherwise regular years from E + 1, one after another, until one ends on
  or after L. Each lasts the length rule's `RegularMonths` for its own first day.
- The events, each on `finance.fiscal-year/{company}:{its start}`:
  1. `company.fiscal-year-end-changed` for Y;
  2. `company.fiscal-year-withdrawn` for each current year after Y that is not also a target year (same start and
     end), oldest first;
  3. `company.fiscal-year-opened` for each target year that is not already a current year, oldest first.

**The period reactor.** It issues one `period.open` for each month that no period covers, oldest first, with today's
derived command id per month (`FiscalYears.OpenPeriodCommandId`). The months it looks at depend on the event:
- `company.fiscal-year-opened` (B): every month of the year. For `company.create` and `company.open-fiscal-year` that
  is every month, because the year overlaps no period;
- `company.fiscal-year-end-changed` (C): the months from `previousEnd + 1` to `end`, none when the year got shorter.

The events of one change cover months that do not overlap, so no month is opened twice. A withdrawn year opens nothing
and closes nothing. FP22's interleaving of `vat.post-settlement-reversal` is unchanged.

### Events

| Event | Fields | Stream |
| --- | --- | --- |
| `company.fiscal-year-opened` (shape unchanged) | `companyId`, `start`, `end` | `finance.fiscal-year/{company}:{start yyyy-MM-dd}` from increment A; `{yyyy}` before |
| `company.fiscal-year-end-changed` (C) | `companyId`, `start`, `previousEnd`, `end`, `reason` | the same |
| `company.fiscal-year-withdrawn` (C) | `companyId`, `start`, `end` | the same |

The reason is company text, as `year-end.reopen`'s is. It is kept on the event and on the audit record, and it is
shown to agents as untrusted text (`[AgentVisible(TrustReasons.CompanyText)]`). It never feeds a decision (design
rule 7). Nothing asks for personal data.

### Errors

Every error has en and et texts and a next step (`[Text]`, `[NextStep]`); see *Labels and texts*.

| Code | Command | Field | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- | --- |
| `company.fiscal-year-end-invalid` (B) | create, open, change | `firstFiscalYearEnd` / `end` | `fiscal-year-ends-on-month-end` or `fiscal-year-at-least-one-month` | `start`, `end` | none |
| `company.fiscal-year-too-long` (B) | create, open, change | `firstFiscalYearEnd` / `end` | `fiscal-year-length` | `start`, `end`, `months`, `max`, `basis` (when the rule gives one) | none |
| `company.fiscal-year-start-invalid` | create, open | `fiscalYearStart` / `start` | `fiscal-year-starts-on-first-day`; `fiscal-year-starts-on-company-start` (first year only) | as today | none |
| `company.fiscal-year-not-regular` (B) | open | `end` | `later-years-regular` | `start`, `end`, `regularEnd` | `company.open-fiscal-year` (`start`, no `end`) |
| `company.fiscal-year-overlaps`, `company.fiscal-year-gap` | open | `start` | as today | as today | as today |
| `company.context-required` | create (with `firstFiscalYearEnd`, in a tenant-wide plan), open, change | `firstFiscalYearEnd` / none | `company-context` | — | none |
| `company.context-mismatch` | create (in another company's context, as today) | `companyId` | `company-context` | as today | as today |
| `company.fiscal-year-not-found` (C) | change | `start` | `fiscal-year-exists` | `start` | none |
| `company.fiscal-year-person-only` (C) | change: the kernel's refusal under `[RequiresSignedInPerson]` (#813) | none | `person-only` | none | none |
| `kernel.person-only-in-follow-up` (#813) | change, as a follow-up of another command | as #813 | `person-only-not-follow-up` | none | none |
| `schedule.command-not-schedulable` (#813) | `schedule.create`, `schedule.update`, `schedule.resume` with a change step | `steps[i].command` | `signed-in-person` | as #813 | as #813 |
| `kernel.reason-required` | change: refused in execute, a warning in simulate | `reason` | as today | — | — |
| `year-end.year-closed` (C, Ledger validator) | change | `start` | `year-open` | `year`, `from`, `to` | `year-end.reopen` (`start` = year) |
| `year-end.year-hard-closed` (C, Ledger validator) | change | `start` | `year-not-hard-closed` | `from`, `to` | none |
| `annual-report.year-filed` (C, Reporting validator) | change | `start` | `year-not-filed` | `year` (the filed year's start), `definition` | none |
| `kernel.rule-result-invalid` | create, open, change | — | as today | as today | — |

### Reads, web and MCP

- **The row** `finance.fiscal-calendar/{company}` is a kernel row, not an API resource.
- **Fiscal year list** (`fiscal-year.list`, Ledger): one row per current year from the row, oldest first (from A). A
  withdrawn year is not listed. In D a new column `months` (*Months* / *Kuud*) comes after `end`, and the view becomes
  version 2.
- **Fiscal year record** (`/records/fiscal-year/{start}`):
  - a start that is not the start of a current year is not found (from A);
  - in D it shows `months` and, as today, the periods of the year by date;
  - in D it offers the action *Change year end* / *Muuda aasta lõppu* → `company.change-fiscal-year-end` (`start` =
    `$self`) when the status is open, next to *Close year*;
  - its History shows the events of the year-end stream, as today (`YearEndReads.cs` lines 59–70), so not the changes
    of the year's end.
- **Who changed a year's end, when and why** (*[review minor 4]*): the company's activity log (`activity.list`,
  `docs/specs/provenance-and-activity-log.md` section 5), filtered on `command` `company.change-fiscal-year-end`. Each
  change is one row with the person and the reason.
- **Forms** are generated: `firstFiscalYearEnd` on *Create company*, `end` on *Open fiscal year*, and the change form
  with a required reason. Each opens with its simulation panel, which lists the events and the `period.open` steps.
- **REST and MCP** are generated from the contracts, with simulate. Under #813 the generated MCP tool and OpenAPI
  descriptions of `company.change-fiscal-year-end` end with the person-only sentence, and `ui-metadata.json` marks it
  `"personOnly": true`. The command's own hint does not say it, so the sentence is not written twice. An agent's
  simulate and execute are both refused `company.fiscal-year-person-only` (FY73).
- **`list_annual_reports`** and the year picker of the annual report page list the current years from the row.

### Shredding after a change of year end (increment E)

*[review M5]* `person-data.shred-document-key` (Kernel, internal) keeps its contract, its error and its event. Its
handler also asks `person-data.retention` again, the same way the erasure did: `RestrictedUntil` over the subject's
`PersonalDataLedger` (`PersonalDataKernel.cs` lines 486–496), with the command's `on`. It shreds only when `on` is after
both the stored `restrictedUntil` and that answer; otherwise it refuses `personal-data.not-due` (field `subjectId`, rule
`retention-ended`), as it does today before the stored date. The maintenance still selects subjects by the stored date
(`PostgresKernel.PersonalData.cs` line 175, `InMemoryKernel.cs` line 228) and counts a refused step as not shredded, so
it tries again the next day. The provider reads the fiscal calendar, so a change of year end that commits at the same
time reruns the step. The Kernel learns nothing about fiscal years: it only asks the slot again (decision 18).

## Givens

- **Core** (every section but 5): a catalog without Localization.EE. The company is **Demo Ltd**, country `XX`, EUR.
  Unless stated otherwise it is created alone through the gateway, so in its own context, and its first year opens.
  A company **created at tenant level** is created by a tenant-wide plan, with no company in the context, as Identity
  creates companies (`CompanyTests.cs` lines 96–109); it has no fiscal year (*[review M3]*). Accounts: 1000 Bank
  (asset), 2950 Retained earnings (equity), 3000 Revenue (income), 4000 Purchases (expense). Ledger setup:
  `yearEndResultAccount` 2950. **Ann** is a person with `setup.admin` and `ledger.post`, signed in: her calls carry
  a sign-in time (#813). **Agent A** is an agent with the same scopes.
- **G-CHANGE** (sections 3, 4, 6 and 7): Demo Ltd with `fiscalYearStart` 2026-01-01 and fiscal years 2026 and 2027
  (calendar years, opened after increment A), with these entries:

  | Entry | Date | Lines |
  | --- | --- | --- |
  | J1 | 2026-06-10 | 1000 +500.00, 3000 −500.00 |
  | J2 | 2027-02-10 | 1000 +1200.00, 3000 −1200.00 |
  | J3 | 2027-05-20 | 1000 +800.00, 3000 −800.00 |
  | J4 | 2027-08-15 | 4000 +300.00, 1000 −300.00 |

  2026 is year-end closed (`YE2026-12` on 2026-12-31: 3000 +500.00, 2950 −500.00; result 500.00), so all its periods
  are closed. January to March 2027 are closed; April to December 2027 are open.
- **Estonia** (section 5, FY24): the catalog with Localization.EE. The company is **Demo OÜ**, country `EE`, EUR,
  registration `12345678`, with the EE pack applied.

## 1. The fiscal calendar (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY1 | Demo Ltd as written before increment A: `company.fiscal-year-opened` {2025-01-01, 2025-12-31} on `finance.fiscal-year/{company}:2025` and {2026-01-01, 2026-12-31} on `…:2026`, with their 24 periods | The kernel with increment A starts (the first-use build) | The row `finance.fiscal-calendar/{company}` is [2025-01-01–2025-12-31, 2026-01-01–2026-12-31]. `FiscalYears.Containing`: 2025-12-31 → 2025; 2026-01-01 → 2026; 2024-12-31 and 2027-01-01 → null. `FiscalYears.StartingOn`: 2026-01-01 → 2026; 2026-02-01 → null |
| FY2 | FY1 | Ann `company.open-fiscal-year` start 2027-01-01 | `company.fiscal-year-opened` {2027-01-01, 2027-12-31} on `finance.fiscal-year/{company}:2027-01-01`, not `…:2027`. Twelve `period.open` follow-ups, January to December 2027, as today. The row is [2025, 2026, 2027] |
| FY3 | FY2 | The readers | Years written before increment A and after it are found the same way. The fiscal year list shows 2025, 2026 and 2027, oldest first. The records `fiscal-year/2025-01-01` and `fiscal-year/2027-01-01` are found; `fiscal-year/2027-02-01` is not. `year-end.close` 2026-01-01 finds 2025 as its previous year. `IS` without `from` and with `to` 2027-03-31 runs from 2027-01-01. The annual report finds 2026 by its start and its prior year 2025 by date. For an EE company with the same history, the retention slot (`person-data.retention`) answers 2034-12-31 for a record dated 2027-03-01 |
| FY4 | — | Demo Ltd and Demo Two Ltd are each created alone with `fiscalYearStart` 2026-01-01; then Ann opens 2027 in Demo Ltd | Each first year is on `finance.fiscal-year/{its company}:2026-01-01`, and each company has its own row [2026]. Opening 2027 in Demo Ltd leaves Demo Two Ltd's row unchanged |
| FY5 | FY1 | Two `company.open-fiscal-year` 2027-01-01 with different command ids at the same time | One commits. The other conflicts and, run again, is refused `company.fiscal-year-overlaps` |
| FY6 | FY2 | Replay the event log; `RebuildProjectionsAsync` | The row is identical (FY104) |
| FY7 | *[review minor 6]* PostgreSQL (Testcontainers): a database whose log holds FY1's events on the `{yyyy}` streams, written by a catalog without the row, so the database has never folded `finance.fiscal-calendar` | The kernel with increment A starts on it; it starts again; then FY2's command | The first start folds the row from the log (the first-use build, ADR 0015 item 4): it is FY1's row. The second start folds nothing again. FY2's year then commits on that database with FY2's events, and the row is [2025, 2026, 2027] |

## 2. Years of 1 to 24 months (increment B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY10 | — | `company.create` Demo Ltd, `fiscalYearStart` 2025-07-01, `firstFiscalYearEnd` 2026-12-31 | `company.created` (`fiscalYearStart` 2025-07-01) and `company.fiscal-year-opened` {2025-07-01, 2026-12-31}. Follow-ups: 18 × `period.open`, from 2025-07-01–2025-07-31 to 2026-12-01–2026-12-31, month by month. The row is [2025-07-01–2026-12-31]. The fiscal year list shows the year 2025-07-01–2026-12-31, status open |
| FY11 | — | The same without `firstFiscalYearEnd` | {2025-07-01, 2026-06-30} with 12 periods: today's behaviour. The command as stored on the audit record has `firstFiscalYearEnd` 2026-06-30, filled in by the end defaulter |
| FY12 | — | `firstFiscalYearEnd` 2025-07-31; 2027-06-30; 2027-07-31 | A one-month year with one period; a 24-month year with 24 periods; refused `company.fiscal-year-too-long` (field `firstFiscalYearEnd`, args start 2025-07-01, end 2027-07-31, months 25, max 24, no `basis`). After the refusal nothing is written, not even the company |
| FY13 | — | `firstFiscalYearEnd` 2026-12-30; 2025-06-30; `fiscalYearStart` 2025-07-15 with `firstFiscalYearEnd` 2026-12-31 | `company.fiscal-year-end-invalid` (field `firstFiscalYearEnd`, rule `fiscal-year-ends-on-month-end`, args start, end); the same code with rule `fiscal-year-at-least-one-month`; `company.fiscal-year-start-invalid` (field `fiscalYearStart`) alone, because the end is checked only when the start is valid |
| FY14 | — | *[review M3]* Each of: `company.create` Demo Ltd (`fiscalYearStart` 2026-01-01, `firstFiscalYearEnd` 2026-06-30) in a tenant-wide plan; the same with an empty `name` too; the same without `firstFiscalYearEnd`; the first command in another company's context | `company.context-required` (field `firstFiscalYearEnd`, rule `company-context`), and nothing is written; that error and `company.name-required` (field `name`) together, because the new checks are collected with today's; the company is created with no fiscal year, as today (the defaulter fills in nothing at tenant level); `company.context-mismatch` (field `companyId`) alone, as today |
| FY15 | FY10 | *[review M2]* Each of, from the same Given: `company.open-fiscal-year` start 2027-01-01; with `end` 2027-12-31; with `end` 2028-03-31; with `end` 2029-01-31 | 2027-01-01–2027-12-31 with 12 periods (before #541 this was refused `company.fiscal-year-start-invalid`, rule `fiscal-year-starts-on-company-start`, because January is not July); the same year, because the given end is the regular end; `company.fiscal-year-not-regular` (field `end`, args start 2027-01-01, end 2028-03-31, regularEnd 2027-12-31; suggestion `company.open-fiscal-year` start 2027-01-01): only the first year may have its own end; the same code for 2029-01-31, which is checked before the length |
| FY16 | FY10 | Each of, from the same Given: `company.open-fiscal-year` start 2024-07-01; start 2024-01-01 with `end` 2025-06-30; start 2024-01-01 alone; start 2025-01-01 with `end` 2025-12-31 | 2024-07-01–2025-06-30 with 12 periods, before the first year; `company.fiscal-year-not-regular` (args start 2024-01-01, end 2025-06-30, regularEnd 2024-12-31): a year before the first one is regular too; `company.fiscal-year-gap` (the regular end 2024-12-31 leaves 2025-01-01–2025-06-30 without a year); `company.fiscal-year-overlaps` |
| FY17 | FY10 | Each of, from the same Given: start 2027-02-01; start 2026-12-01; start 2027-01-15; start 2027-01-01 with `end` 2027-06-30 | `company.fiscal-year-gap`; `company.fiscal-year-overlaps`; `company.fiscal-year-start-invalid` (rule `fiscal-year-starts-on-first-day`); `company.fiscal-year-not-regular` (args start 2027-01-01, end 2027-06-30, regularEnd 2027-12-31) |
| FY18 | Demo Ltd created at tenant level, `fiscalYearStart` 2026-01-01, no year | Agent A, in Demo Ltd's context: `company.open-fiscal-year` start 2026-04-01; then start 2026-01-01 with `end` 2026-03-31 | `company.fiscal-year-start-invalid` (rule `fiscal-year-starts-on-company-start`), as today; a 3-month first year with 3 periods: an agent may open a company's first year with any allowed length (decision 8) |
| FY19 | — | Simulate FY10 | The same events and 18 follow-ups; nothing is written. Executing right after commits exactly that |
| FY20 | FY10 with the core chart and ledger setup. K1, 2025-09-15: 1000 +1000.00, 3000 −1000.00. K2, 2026-11-10: 4000 +250.00, 1000 −250.00. Periods July 2025 to November 2026 closed | `year-end.close` start 2025-07-01 | `year-end.closed` {start 2025-07-01, end 2026-12-31, documentNo `YE2026-12`, resultAccount 2950, result 750.00, accounts 2, close 1}. The closing entry is dated 2026-12-31: 3000 +1000.00, 4000 −250.00, 2950 −750.00. Then `period.closed` for December 2026 |
| FY21 | FY20 | `company.open-fiscal-year` start 2024-07-01, before the closed year | `year-end.later-year-closed` (field `start`, args next 2025-07-01). The Ledger validator finds the year after the new one from the new year's own end (2025-06-30 + 1), which the end defaulter filled in |
| FY22 | FY18's 3-month first year (2026-01-01–2026-03-31) | *[review M2]* Each of, from the same Given, by Agent A: `company.open-fiscal-year` start 2026-04-01 with `end` 2026-12-31; with `end` 2027-03-31; with no `end` | `company.fiscal-year-not-regular` (field `end`, rule `later-years-regular`, args start 2026-04-01, end 2026-12-31, regularEnd 2027-03-31); 2026-04-01–2027-03-31 with 12 periods; the same year. To end its years on 31 December from here on, a signed-in person changes the end of 2026-04-01's year to 2026-12-31 (as FY30), with a reason |
| FY23 | *[review minor 2]* `docs/specs/manufacturing.md` MF68 before the change, in a company whose first fiscal year is 2025-07-01–2026-12-31 (created as FY10, `fiscalYearStart` 2025-07-01), with 2027 opened | Each of, from the same Given: MF68's change dated 2027-01-01; dated 2027-07-01 | Commits as MF68: 2027-01-01 is the first day of the year 2027-01-01–2027-12-31; `item.restatement-date-invalid` (field `postingDate`, args date 2027-07-01, yearStart 2028-01-01). Before B the check compared the date with 1 July, the day and month of `fiscalYearStart`: it refused 2027-01-01 and accepted 2027-07-01 |
| FY24 | *[review minor 2]* Estonia: Demo OÜ created with `fiscalYearStart` 2025-07-01 and `firstFiscalYearEnd` 2026-12-31 (18 months), with 2027 opened | The retention slot (`person-data.retention`) for records dated 2026-03-10; 2028-02-01; 2025-01-15 | 2033-12-31 (the year 2025-07-01–2026-12-31); 2035-12-31 (the regular year 2028-01-01–2028-12-31 after the last opened year; the fallback before B, from the start month July, gave 2035-06-30, six months too early); 2032-06-30 (the regular year 2024-07-01–2025-06-30 before the first) |

## 3. Changing the end of a year (increment C)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY30 | G-CHANGE | Ann `company.change-fiscal-year-end` start 2027-01-01, end 2027-03-31, reason *Articles amended: the financial year runs from 1 April to 31 March* | Events in this order: `company.fiscal-year-end-changed` {start 2027-01-01, previousEnd 2027-12-31, end 2027-03-31, reason}; `company.fiscal-year-opened` {2027-04-01, 2028-03-31}. Follow-ups: `period.open` for January, February and March 2028 (April to December 2027 already have periods). The row is [2026-01-01–2026-12-31, 2027-01-01–2027-03-31, 2027-04-01–2028-03-31]. January to March 2027 stay closed. J1–J4 and every balance are unchanged; J3 and J4 are now in the year 2027-04-01–2028-03-31. The list shows 2027-01-01–2027-03-31 and 2027-04-01–2028-03-31, both open |
| FY31 | G-CHANGE | Ann change start 2027-01-01, end 2028-03-31 | `company.fiscal-year-end-changed` {2027-01-01, previousEnd 2027-12-31, end 2028-03-31}. Follow-ups: `period.open` for January to March 2028. The row is [2026, 2027-01-01–2028-03-31], a 15-month year. Then `company.open-fiscal-year` 2028-04-01 opens 2028-04-01–2029-03-31 |
| FY32 | G-CHANGE | Ann change 2027's end to 2028-12-31; to 2029-01-31 | 24 months, with follow-ups for January to December 2028; `company.fiscal-year-too-long` (field `end`, args start 2027-01-01, end 2029-01-31, months 25, max 24) |
| FY34 | G-CHANGE | Each of, from the same Given, executed: Agent A runs FY30's command; Agent A runs it without a reason; Ann runs it without a reason; start 2027-02-01; end 2027-03-30; end 2026-12-31; start 2026-01-01 with end 2026-06-30; the same after `year-end.hard-close` 2026; FY30's command in a plan that runs tenant-wide | `company.fiscal-year-person-only` (rule `person-only`, no field, no args); the same, because the kernel's person check comes before the reason check (*[review M1]*); `kernel.reason-required` (field `reason`); `company.fiscal-year-not-found` (field `start`, args start 2027-02-01); `company.fiscal-year-end-invalid` (rule `fiscal-year-ends-on-month-end`); the same code with rule `fiscal-year-at-least-one-month`; `year-end.year-closed` (field `start`, args year 2026-01-01, from 2026-01-01, to 2026-12-31; suggestion `year-end.reopen` start 2026-01-01); `year-end.year-hard-closed`; `company.context-required` (the validators find no company and return nothing). Nothing is written. *[review M4]* Simulated, every case gives the same refusal but Ann's without a reason: that simulation succeeds with FY30's events and follow-ups and the warning `kernel.reason-required` (field `reason`); only execute refuses it |
| FY35 | G-CHANGE | *[review minor 1]* Ann change start 2027-01-01, end 2027-12-31, with a reason: on G-CHANGE; after 2027 is year-end closed (April to November 2027 closed, then `year-end.close` 2027-01-01); on FY45's Given | Nothing happens on G-CHANGE: the end does not change, so the command decides nothing (no events, no follow-ups, no error). After the close: `year-end.year-closed` (args year 2027-01-01, from 2027-01-01, to 2027-12-31). On FY45's Given: `annual-report.year-filed` (args year 2027-01-01, definition `T-AR`). The validators run before the handler, so even a change to the same end is refused on a closed or filed year |
| FY36 | G-CHANGE | Simulate FY30 | Exactly FY30's events and three follow-ups. The row and the periods are unchanged. Executing right after commits exactly that |
| FY39 | FY30, FY31 and FY32, each from G-CHANGE | Compare periods and the journal before and after | Every period that existed keeps its dates and status. The journal and `TB` over 2027 are unchanged. The only difference is the new periods, all open (FY102) |
| FY40 | FY1 with the core chart | Ann change start 2026-01-01, end 2026-06-30 | `company.fiscal-year-end-changed` on `finance.fiscal-year/{company}:2026-01-01`, although the year was opened on `…:2026`. Then `company.fiscal-year-opened` {2026-07-01, 2027-06-30} on `…:2026-07-01`, with follow-ups for January to June 2027. The row is [2025, 2026-01-01–2026-06-30, 2026-07-01–2027-06-30] |
| FY41 | G-CHANGE, plus 2028 opened (2028-01-01–2028-12-31) | Ann change start 2027-01-01, end 2027-03-31 | Events in this order: `company.fiscal-year-end-changed` {2027-01-01, 2027-12-31 → 2027-03-31}; `company.fiscal-year-withdrawn` {2028-01-01, 2028-12-31}; `company.fiscal-year-opened` {2027-04-01, 2028-03-31}; `company.fiscal-year-opened` {2028-04-01, 2029-03-31}. Follow-ups: `period.open` for January to March 2029. The row is [2026, 2027-01-01–2027-03-31, 2027-04-01–2028-03-31, 2028-04-01–2029-03-31] |
| FY42 | FY30 | Ann change start 2027-01-01, end 2027-12-31, reason *Entered by mistake* | `company.fiscal-year-end-changed` {2027-01-01, previousEnd 2027-03-31, end 2027-12-31}; `company.fiscal-year-withdrawn` {2027-04-01, 2028-03-31}; `company.fiscal-year-opened` {2028-01-01, 2028-12-31}. Follow-ups: `period.open` for April to December 2028. The row is [2026, 2027, 2028]: 2027 is as it was before FY30, and 2028 holds January to March 2028, the periods FY30 opened |
| FY43 | FY30, then Ann change start 2027-04-01, end 2027-12-31. The row is [2026, 2027-01-01–2027-03-31, 2027-04-01–2027-12-31, 2028-01-01–2028-12-31] | Ann change start 2027-01-01, end 2027-12-31 | `company.fiscal-year-end-changed` {2027-01-01, 2027-03-31 → 2027-12-31}; `company.fiscal-year-withdrawn` {2027-04-01, 2027-12-31}. Nothing for 2028: the re-cut would open it exactly as it is. No follow-ups. The row is [2026, 2027, 2028] |
| FY44 | FY41 | Read the withdrawn year | The record `fiscal-year/2028-01-01` is not found. The fiscal year list shows the four current years. `finance.fiscal-year/{company}:2028-01-01` keeps both its events (opened, then withdrawn) |
| FY45 | G-CHANGE with `T-AR` (the annual report spec's test definition) and a filing recorded for 2027 (`annual-report.record-filing` `T-AR`, fiscalYearStart 2027-01-01, `on` 2028-02-01) | Ann runs FY30's change; then, after Ann's `year-end.reopen` 2026 (with a reason), Ann change start 2026-01-01, end 2026-06-30 | `annual-report.year-filed` (field `start`, args year 2027-01-01, definition `T-AR`). Nothing is written. For 2026: the same code with args year 2027-01-01, because a later year is filed. The validator reads the row `annual-report.filed-years/{company}`, which holds 2027-01-01 `T-AR` |
| FY46 | G-CHANGE | *[review M1]* Ann `schedule.create` with one step, FY30's command with its reason; the same through `schedule.update` of an existing schedule | `schedule.command-not-schedulable` (field `steps[0].command`, rule `signed-in-person`), both times. Nothing is saved, so no schedule can ever run the change |
| FY47 | G-CHANGE | *[review M1]* Ann runs FY30's command, with its reason, in a call that carries no sign-in time (`SignedInAt` is null: a token without `auth_time`); simulated, then executed | Both are refused `company.fiscal-year-person-only` (rule `person-only`). Nothing is written. The same call with a sign-in time, however long ago, commits FY30's events |
| FY48 | *[review minor 3]* The demo seed's company (`DemoCompanySeed.cs`) with calendar years up to 2027, in which Ann changed the end of 2027 to 2027-03-31 as in FY30, so 2027-04-01–2028-03-31 follows; the kernel's date is 2028-05-10 | The server starts, so the demo seed runs | The seed reads the calendar and opens the following years one by one, each from the day after the last year ends and with no `end`, until one contains the kernel's date: it opens 2028-04-01–2029-03-31, with periods April 2028 to March 2029. It no longer probes 1 January years: those would overlap (2028-01-01) or leave a gap, so the seed opened nothing and postings after 2028-03-31 were refused `period.not-open`. For a company with calendar years it opens the same years as before |

## 4. Closing changed years (increment D)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY33 | G-CHANGE, with April and May 2027 also closed | Ann change start 2027-01-01, end 2027-06-30, reason *Liquidation decided; the last financial year ends on 30 June 2027*; then `year-end.close` 2027-01-01 | `company.fiscal-year-end-changed` {2027-01-01, 2027-12-31 → 2027-06-30}; `company.fiscal-year-opened` {2027-07-01, 2028-06-30}, with `period.open` follow-ups for January to June 2028. The close: `year-end.closed` {start 2027-01-01, end 2027-06-30, documentNo `YE2027-06`, resultAccount 2950, result 2000.00, accounts 1, close 1}; the closing entry is dated 2027-06-30: 3000 +2000.00, 2950 −2000.00; then `period.closed` for June 2027. J4 (2027-08-15) is in the following year, which stays open |
| FY37 | FY30 | Ann `period.reopen` March 2027 (with a reason), then `year-end.close` 2027-01-01. Later, with April 2027 to February 2028 closed, `year-end.close` 2027-04-01 | `YE2027-03` dated 2027-03-31: 3000 +1200.00, 2950 −1200.00 (result 1200.00). Then `YE2028-03` dated 2028-03-31: 3000 +800.00, 4000 −300.00, 2950 −500.00 (result 500.00). Without the reopen, the first close is refused `year-end.close-blocked` then `year-end.last-period-closed` (args period 2027-03-01), as YE21 |
| FY38 | G-CHANGE, with 2027 ready to close (January to November closed) | FY30's change and `year-end.close` 2027-01-01 at the same time | They conflict. If the close commits first, the change runs again and is refused `year-end.year-closed`. If the change commits first, the close runs again against the year 2027-01-01–2027-03-31, whose last period is closed: `year-end.close-blocked` then `year-end.last-period-closed` (args period 2027-03-01) |

## 5. Estonia (increment E; FY57 in B)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY50 | Estonia | `company.create` Demo OÜ, `fiscalYearStart` 2025-07-01, `firstFiscalYearEnd` 2026-12-31 | An 18-month first year with 18 periods (RPS §13(2)) |
| FY51 | Estonia | The same with `firstFiscalYearEnd` 2027-01-31 | `company.fiscal-year-too-long` (field `firstFiscalYearEnd`, args start 2025-07-01, end 2027-01-31, months 19, max 18, basis `RPS § 13`) |
| FY52 | Demo OÜ with fiscal years 2026 and 2027 (calendar years) | Each of, from the same Given: Ann change 2027's end to 2028-06-30; to 2028-07-31; to 2027-06-30 | 18 months, with follow-ups for January to June 2028; `company.fiscal-year-too-long` (months 19, max 18, basis `RPS § 13`); a 6-month year followed by `company.fiscal-year-opened` {2027-07-01, 2028-06-30}, with follow-ups `period.open` for January to June 2028 (*[review minor 12]*) |
| FY53 | Demo OÜ with 2026 | `company.open-fiscal-year` 2027-01-01 with no end | 2027-01-01–2027-12-31: the regular length is 12 |
| FY54 | The Estonia catalog, with Demo Ltd (`XX`) | `company.create` with a 24-month first year | Opens. The Estonian rule answers only for companies whose country is EE |
| FY55 | Demo OÜ with 2026, 2027 and 2028 (calendar years) | Ann change 2027's end to 2027-09-30 | `company.fiscal-year-end-changed` {2027-01-01, 2027-12-31 → 2027-09-30}; `company.fiscal-year-withdrawn` {2028-01-01, 2028-12-31}; `company.fiscal-year-opened` {2027-10-01, 2028-09-30} and {2028-10-01, 2029-09-30}. Follow-ups: `period.open` for January to September 2029. Every year is within 18 months: this is the move to a September year end that decision 5 needs two starts in 2027 for |
| FY56 | Demo OÜ with years 2026, 2027-01-01–2027-03-31 and 2027-04-01–2028-03-31 (FY30's change) | The retention slot (`person-data.retention`) for records dated 2026-11-30; 2027-02-10; 2027-05-20; 2028-06-01; 2025-03-01 | 2033-12-31; 2034-03-31; 2035-03-31; 2036-03-31 (the regular year 2028-04-01–2029-03-31 after the last opened year; the fallback before B, from the company's start month, gave 2035-12-31); 2032-12-31 (the regular year 2025-01-01–2025-12-31 before the first) |
| FY57 | Demo OÜ created at tenant level with `fiscalYearStart` 2026-04-01, so with no year (increment B) | The retention slot for a record dated 2026-02-01 | 2033-03-31: the year 2025-04-01–2026-03-31, from the company's fiscal year start, as today |
| FY58 | FY50 | The first tax period (`vat.first-period-set` on company create) | Each return's first period is the same as without `firstFiscalYearEnd`: the tax period that contains 2025-07-01, or the return's own first period when that is later. Tax periods do not follow the fiscal year |
| FY59 | *[review M5]* Demo OÜ with fiscal years 2026 and 2027 (calendar years). P, a natural person with no open balance, is named in a journal entry dated 2027-05-20, the latest entry that names P. P is erased on 2027-06-15: `person-data.erased` with `restrictedUntil` 2034-12-31 (the year 2027 ends 2027-12-31). Then Ann makes FY30's change: 2027 ends 2027-03-31 and 2027-04-01–2028-03-31 follows | The kernel's daily maintenance on 2035-01-01; then on 2035-04-01 | On 2035-01-01 nothing is shredded: the stored date has passed, so the maintenance runs `person-data.shred-document-key` for P, but the retention slot now answers 2035-03-31 (the year 2027-04-01–2028-03-31 contains 2027-05-20), so the step is refused `personal-data.not-due` (field `subjectId`, rule `retention-ended`), and `person-data.export` with `includeRestricted` still returns P's restricted data. The same each day until 2035-03-31. On 2035-04-01 the key is shredded: `person-data.document-key-shredded`, as PD27 |

## 6. Other readers (increment F)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY60 | The annual report spec's Givens, but Demo's first fiscal year is 2025-07-01–2026-12-31 (as FY10), and it is closed (`YE2026-12`). Besides E1–E5 and E7 there is E0′, 2025-09-30: 1000 +100.00, 3100 −100.00. Fiscal year 2027 follows | `get_annual_report` `T-AR` 2027-01-01, `on` 2028-03-15 | Prior source `books`, prior year 2025-07-01–2026-12-31: `CASH` 3040.00, `RECEIVABLES` 620.00, `ASSETS` 3660.00, `PAYABLES` 660.00, `CAPITAL` 2500.00, `RETAINED` 0.00, `RESULT` 500.00, `EQUITY` 3000.00, `LIAB_EQ` 3660.00; `REVENUE` 1500.00, `OTHER_INCOME` 100.00, `MATERIALS` −300.00, `STAFF` −800.00, `PROFIT` 500.00. The file has contexts `PY` 2025-07-01–2026-12-31 and `PY_END` 2026-12-31. No entered comparatives are needed (AR46) |
| FY61 | FY30 with `T-AR` | `get_annual_report` `T-AR` 2027-04-01; then 2027-01-01 | The prior year is 2027-01-01–2027-03-31, the short year, from the books; then the prior year is 2026-01-01–2026-12-31 |
| FY62 | `docs/specs/manufacturing.md` MF68 before the change, with fiscal years 2026 and 2027 opened; then Ann changes 2027's end to 2027-03-31 (as FY30), so 2027-04-01–2028-03-31 follows | Each of, from the same Given (*[review minor 12]*): MF68's change (GLUE to `fifo`, `openingValue` `fifo`, `restatementAccount` 2900, its reason) dated 2027-04-01; dated 2028-01-01; dated 2027-01-01; dated 2026-12-15 | Commits: 2027-04-01 is the first day of the year 2027-04-01–2028-03-31; `item.restatement-date-invalid` (field `postingDate`, args date 2028-01-01, yearStart 2028-04-01); commits: the first day of the short year; refused as MF69 (args date 2026-12-15, yearStart 2027-01-01). MF69 is unchanged |
| FY63 | FY31 (the year 2027-01-01–2028-03-31) | `IS` without `from`, `to` 2028-02-29; `BS` `to` 2028-02-29 | `IS` runs from 2027-01-01, the first day of the year containing `to`, so it holds J2, J3 and J4: rows `INCOME` 2000.00, `EXPENSES` 300.00, `RESULT` 1700.00. `BS`'s `PRIOR` column is the balance at 2027-02-28, the same dates a year earlier: 1000 Bank 1700.00 |
| FY64 | FY30 plus 2028-04-01–2029-03-31 opened; separately, FY31 plus the same year opened | Home key figures, `asOf` 2028-05-15 | After FY30: `YearToDate` 2028-04-01–2028-05-15; `MonthLastYear` 2027-05-01–2027-05-15; `YearToDateLastYear` 2027-04-01–2027-05-15 (revenue 0.00: J3 is on 2027-05-20). After FY31: `YearToDateLastYear` 2027-01-01–2027-05-15 (revenue 1200.00), because the year containing 2027-05-15 began in January. The two spans differ, as home-key-figures defines them (*Known limits*) |

## 7. Web and MCP (FY71 in increment D, the rest in F)

| # | Given | When | Then |
| --- | --- | --- | --- |
| FY70 | The generated contracts (`contracts/ui-metadata.json`, read as the browser reads `GET /contracts`) | Read the commands | `company.create` has `firstFiscalYearEnd` (*First fiscal year end* / *Esimese majandusaasta lõpp*, a date, optional). `company.open-fiscal-year` has `end` (*End date* / *Lõppkuupäev*, a date, optional). `company.change-fiscal-year-end` (*Change fiscal year end* / *Muuda majandusaasta lõppu*) has `start`, `end` and a required `reason`, and `"personOnly": true` (#813). Its hint is the one in *Labels and texts*, without *Person only.*; its MCP tool and OpenAPI descriptions end with #813's person-only sentence, once |
| FY71 | The same | Read `fiscal-year.list` and the `fiscal-year` record | Columns `start`, `end`, `months` (*Months* / *Kuud*), `status` and then today's columns. The record offers *Change year end* / *Muuda aasta lõppu* (`company.change-fiscal-year-end`, `start` = `$self`) when the status is open, and not when it is closed or hard-closed |
| FY72 | The same | Read the error texts | Each new error, and the amended `year-end.year-closed`, has the en and et texts and next steps of *Labels and texts* |
| FY73 | G-CHANGE | Agent A simulates and executes FY30's change (with its reason) over MCP | Both are refused `company.fiscal-year-person-only`, by the kernel before any hook (#813) |

### Labels and texts

| Member | en | et |
| --- | --- | --- |
| `company.change-fiscal-year-end` | Change fiscal year end | Muuda majandusaasta lõppu |
| its hint (*[review M1]*: no "Person only."; #813 adds its sentence to the generated descriptions) | Moves the last day of a fiscal year to the end of another month. The months after a shortened year go to the following years; a longer year gets periods for its new months. Existing periods and entries do not change. | Viib majandusaasta viimase päeva teise kuu lõppu. Lühendatud aasta järel jäävad kuud järgmistele aastatele; pikendatud aastale avatakse uute kuude perioodid. Olemasolevad perioodid ja kanded ei muutu. |
| `company.fiscal-year-end-changed` | Fiscal year end changed | Majandusaasta lõpp muudetud |
| `company.fiscal-year-withdrawn` | Fiscal year withdrawn | Majandusaasta eemaldatud |
| `firstFiscalYearEnd` | First fiscal year end | Esimese majandusaasta lõpp |
| its hint | Last day of the first fiscal year; leave empty for a regular year. | Esimese majandusaasta viimane päev; tavalise aasta puhul jäta tühjaks. |
| `end` (open) | End date | Lõppkuupäev |
| its hint | Last day of the fiscal year. Only a company's first fiscal year can have its own end date; leave empty for a regular year. | Majandusaasta viimane päev. Oma lõppkuupäev saab olla ainult ettevõtte esimesel majandusaastal; tavalise aasta puhul jäta tühjaks. |
| `start`, `end`, `reason` (change) | Fiscal year start, New end date, Reason | Majandusaasta algus, Uus lõppkuupäev, Põhjus |
| `months` | Months | Kuud |
| record action | Change year end | Muuda aasta lõppu |
| `company.fiscal-year-end-invalid` | A fiscal year ends on the last day of a month, no earlier than the end of its first month. | Majandusaasta lõpeb kuu viimasel päeval ega saa lõppeda enne oma esimese kuu lõppu. |
| its next step | Choose the last day of a month. | Vali kuu viimane päev. |
| `company.fiscal-year-too-long` | A fiscal year may last at most {max} months; {start:date}–{end:date} would last {months}. | Majandusaasta võib kesta kuni {max} kuud; {start:date}–{end:date} kestaks {months} kuud. |
| its next step | Choose an earlier end date[ ({basis})]. | Vali varasem lõppkuupäev[ ({basis})]. |
| `company.fiscal-year-not-found` | No fiscal year starts on {start:date}. | Ükski majandusaasta ei alga {start:date}. |
| its next step | Give the first day of an open fiscal year. | Sisesta avatud majandusaasta esimene päev. |
| `company.fiscal-year-not-regular` | Only a company's first fiscal year can have its own end date. The year starting {start:date} ends on {regularEnd:date}. | Oma lõppkuupäev saab olla ainult ettevõtte esimesel majandusaastal. {start:date} algav aasta lõpeb {regularEnd:date}. |
| its next step | Open the year without an end date. A person who is signed in can then change where it ends. | Ava aasta ilma lõppkuupäevata. Selle lõppu saab seejärel muuta sisse loginud inimene. |
| `company.fiscal-year-person-only` (no arguments: the kernel's refusal carries none, #813) | Only a person who is signed in can change where a fiscal year ends. | Majandusaasta lõppu saab muuta ainult sisse loginud inimene. |
| its next step | Ask a person with setup rights to change it. | Palu seda muuta seadistusõigustega inimesel. |
| `annual-report.year-filed` | The annual report of the fiscal year starting {year:date} has been filed, so its dates cannot change. | {year:date} algava majandusaasta aruanne on esitatud, seega selle kuupäevi ei saa muuta. |
| its next step | Keep the year's dates and post corrections in the current fiscal year. | Jäta aasta kuupäevad samaks ja kirjenda parandused jooksvasse majandusaastasse. |
| `year-end.year-closed` (amended in C, since the change command uses it too; today it says the periods cannot be reopened) | The fiscal year {from:date}–{to:date} is closed. | Majandusaasta {from:date}–{to:date} on suletud. |
| its next step (amended; today "Reopen the fiscal year starting {year:date} instead.") | Reopen the fiscal year starting {year:date} first. | Ava kõigepealt uuesti majandusaasta, mis algab {year:date}. |

## Invariants (property-tested)

The generator builds calendars only through the fiscal-year commands, because `period.open` is not on REST or MCP.

| # | Invariant |
| --- | --- |
| FY100 | Over random sequences of `company.create` (first years of random length 1–30 months), `company.open-fiscal-year` (at either end, with no end or a random end), `company.change-fiscal-year-end` (random year, random end, random actor: a signed-in person, a person's call without a sign-in time, an agent) and random year-end closes, after every command: the row's years are sorted and contiguous (each starts the day after the previous one ends), never overlap, start on the first day of a month, end on the last day of a month, and last from 1 month to the maximum (24 in the core, 18 for EE). Every year that `company.open-fiscal-year` opened while the company already had a year is regular; only a signed-in person's change gives a later year another length (decision 8). A refused command changes nothing |
| FY101 | Every kernel period lies inside exactly one current fiscal year, and every month of every current year has exactly one period |
| FY102 | No fiscal-year command changes, removes or redates an existing period, changes its status or touches a journal entry. It only adds open periods |
| FY103 | Closed and hard-closed years form a prefix of the calendar. Every closing entry that is not reversed belongs to a current year and is dated on that year's last day. A change never succeeds on a closed or hard-closed year |
| FY104 | Replaying the event log, the first-use build and `RebuildProjectionsAsync` all give an identical row. The row equals the fold of the fiscal-year events in commit order, whatever stream key (`yyyy` or `yyyy-MM-dd`) they were written to |
| FY105 | Simulate equals execute: the same events, follow-ups and row, and simulate writes nothing |
| FY106 | Changing a year's end and then back, when both are allowed, gives the year its old end and leaves every earlier year as it was. The years after it are regular years from its end + 1, until every period is in a year |
| FY107 | (E) Over random erasures, random changes of year end before and after them, and the maintenance run on random later days: a document key is never shredded on a day that is not after both the subject's stored `restrictedUntil` and the retention slot's answer on that day, and it is shredded by the first run after both |

## Reversals

- Fiscal years are settings with a history, not postings. No command deletes a year or a period (decision 11).
- `company.change-fiscal-year-end` is its own compensating command: changing back restores the year (FY42). The
  periods a change opened stay, inside a following year, like any period opened today. When they reach past the old
  last year, that following year is a whole new regular year (FY42, *Known limits*).
- A withdrawn year keeps its events on its stream (opened, then withdrawn); only the row drops it (FY44).
- The end of a year opened with the wrong end is corrected by a signed-in person with a change. Its start cannot
  change (*Known limits*).
- The year-end close of a changed year is reversed with `year-end.reopen`, as today. A closed year cannot change until
  it is reopened (FY34).

## Simulate

All three commands simulate through the same defaulter, kernel checks, validators, handlers and reactors (decision
17). The simulation returns the events, every `period.open` follow-up and, when a settlement reversal is pending,
FP22's `vat.post-settlement-reversal` follow-up. A person therefore sees the years and periods a change makes before
committing it (FY19, FY36). Refusals are the same in both, the kernel's person check included (FY34, FY47, FY73). The
one difference is the kernel's rule for a missing reason: simulate returns it as a warning, execute refuses (FY34).
The change form opens with the simulation panel. Shredding (E) stays internal: only the kernel's maintenance runs it,
as today.

## Replaceable rules (ADR 0041)

| Rule | Slot | Request / result | Built-in | Check | Outside app |
| --- | --- | --- | --- | --- | --- |
| How long a fiscal year may be (statutory) | `finance.fiscal-year-length`, chained, declared by Finance; not a decision rule, so not bindable | `FiscalYearLengthRequest(Company, Country, Start)` / `FiscalYearLengthResult(RegularMonths, MaxMonths, Basis)` | 12 regular, at most 24 | 1 ≤ regular ≤ max ≤ 24, else `kernel.rule-result-invalid` | Nothing replaces the rule, because it is law. The company's own choice is where its years end, and it states that as dates. *[review minor 9]* An outside app can give the first year's end on `company.create` or the first `company.open-fiscal-year`, and opens regular years after it. It cannot send `company.change-fiscal-year-end`: only a person who is signed in can (decision 8, #813) |
| The years that follow a change | none | — | regular years from the new end + 1 | — | Not a decision rule: it only keeps every period inside a year. A company that wants other year ends asks a signed-in person to make further changes |
| When a document key may be shredded (E) | `person-data.retention`, as today | as today | as today | as today | Unchanged; shredding now asks it again on the due day (decision 18) |

The length rule encodes law, so under ADR 0041 item 4 and rule-bindings decision 14 it is not a decision rule.
Localization.EE refines it with an unnamed refinement that gates itself on the request's country, as the tax slots'
localization steps do.

## Country-neutral core

The core knows months, a regular length and a maximum, and nothing about any country, law or authority. The built-in
24 is the core's outer bound, not a law. Estonia's 12 and 18 (RPS §13) and the basis text `RPS § 13` live in
Localization.EE, gated on the request's country. Estonian retention stays in Localization.EE; the Kernel's shredding
only asks the retention slot again (E). The architecture test that forbids country codes in core code covers the
Finance, Ledger, Reporting, Inventory and Kernel changes.

## Privacy and trust

- Nothing new asks for personal data.
- The reason on `company.change-fiscal-year-end` is company text. It is kept on the event and the audit record, shown
  to agents as untrusted text (`[AgentVisible(TrustReasons.CompanyText)]`), and never decides anything (design rule 7).
- No document text reaches these commands. The dates come from a person or an outside app's command, and both pass
  the same checks.
- Only a person who is signed in changes a year's end (#813). An agent, a plugin, a schedule, a follow-up and a
  person's call without a sign-in time are refused, in simulate too (FY34, FY46, FY47, FY73). Agents still open
  first years of any allowed length and regular years after them (decision 8).
- A document key is never shredded before the retention slot's current answer has passed, whatever changes of year
  end came after the erasure (decision 18, FY59, FY107).

## Known limits

- **Whole months only.** A first year that starts on the founding day, mid-month, is not supported (#853).
- **The length rule does not know the occasion.** It checks months, not whether the year is a first, changed or last
  one, and nothing is checked against the articles or the register (decision 8).
- **Years opened before the first one are regular.** A company whose real first year was irregular and lies before
  the first year it opened in New Day cannot add that year in front. It starts its books in New Day from that first
  year, or leaves the earlier years out.
- **The first day of a year never changes.** An earliest year opened too early keeps its extra first months. A year
  is withdrawn only by changing the end of an earlier year.
- **A change re-cuts every later year into regular years.** A company that wants other lengths there asks a
  signed-in person to change them one by one; each change re-cuts only the years after its own year.
- **Periods a change opened are never removed, and undoing an extension can open a whole year** (*[review minor 7]*).
  FY30 opened January to March 2028 for the year 2027-04-01–2028-03-31. Changing 2027 back to 31 December (FY42)
  leaves those three periods in a new regular year 2028-01-01–2028-12-31, so the undo also opens April to December
  2028. Before FY30 the company had no 2028; after the undo it has the whole year, open and empty but for those
  months.
- **Last year's spans in the home key figures** keep their approved definition. After an irregular year the two spans
  differ in length (FY64).
- **The `PRIOR` column of `BS`** is the same dates a year earlier, not the prior fiscal year (FY63).
- **Stored retention dates.** An erasure stores its retention date (`person-data.erased`, `restrictedUntil`), and a
  later change of the year end does not rewrite it. From increment E shredding asks the slot again on that date and
  waits for the later of the two (FY59). When the new answer is earlier, the key is shredded on the stored date.
- **`YE` numbers after a change** (*[review minor 4]*). The year-end state is kept per start
  (`ledger.year-end/{company}:{start}`), so its count of closes carries across a change of end
  (`YearEndHandlers.cs` line 184). A year that was closed, reopened, changed and closed again gets
  `YE{new end yyyy-MM}/2`. Its reversed first closing entry keeps `YE{old end yyyy-MM}`, and so does the reversed
  closing entry of a withdrawn year; a later current year that ends in that month closes under the same number. No two
  current years end in the same month, so current closings stay apart, but year-end close decision 16's "unique per
  company" no longer holds for reversed entries. Journal document numbers are not unique in storage, so nothing fails.
- **Traces of withdrawn years stay.** A withdrawn year's year-end stream (if it was closed and reopened) and its
  entered comparatives stay, unreachable.
- **Entered comparatives** of the annual report keep their 18-month bound (`AnnualReportHandlers.MaxPriorMonths`), a
  core constant, until #852.

## Not in this spec

- A first year from the founding day, and years that start or end mid-month (#853).
- 52–53-week fiscal years and years that end on a weekday.
- Ending the company. A shortened last year is a year like any other; its following year stays empty. The company
  archive (ADR 0043) is separate.
- Changing a closed year without reopening it first.
- Evidence of the change, such as the amended articles or the register entry: the reason text only.
- Making the annual report's bound on entered comparatives follow the length rule (#852). That changes AR45 for
  companies without a localization.
- A different definition of last year in the home key figures.
- Parallel fiscal calendars, for example a separate tax year.

## Approved behaviour that changes (test notes)

- From increment A, Finance's own tests (`tests/NewDay.Modules.Finance.Tests/CompanyTests.cs`) name the stream of a
  year that a command opens as `FinanceStreams.FiscalYear(Company, first day)` instead of `(Company, yyyy)`. For
  example, "keyed by its start year" becomes "keyed by its first day".
- *[review minor 6]* `Creating_a_company_at_tenant_level_records_only_the_company` (`CompanyTests.cs` line 106)
  asserts that `FinanceStreams.FiscalYear(Company, 2026)` has no state. After A nothing writes a `{yyyy}` stream, so
  that assertion would pass whatever the command did. It asserts instead that the company's calendar row has no year
  and that no stream of the `finance.fiscal-year` category was written.
- From increment B, `company.create` and `company.open-fiscal-year` reach the audit record with the end the defaulter
  filled in (FY11). Tests that compare the stored command with the command sent add the end.
- From increment C, `year-end.year-closed` has the amended texts (*Labels and texts*), and the demo seed opens the
  following years from the calendar (FY48); its tests for calendar years are unchanged.
- From increment E, `docs/specs/slice-4/personal-data.md` PD27 passes unchanged: with no change of year end, the slot
  gives the stored date again.
- A mid-month `start` on `company.open-fiscal-year` now has rule `fiscal-year-starts-on-first-day`; its code and field
  are unchanged.
- A later or earlier year no longer has to start in the company's start month (FY15). The first year still does.
- `docs/specs/reactor-follow-up-policy.md`: the reactor table's "12 × `period.open`" becomes one `period.open` per
  month of the year. FP22's year has 12 months, so FP22 itself is unchanged.
- After increment A, every existing scenario of year-end close, the annual report, reports, key figures, retention and
  the restatement passes unchanged (FY3).

## Errata to other specs

These edits to other specs go in with the increment shown. Each needs `villem-approved`, like this spec.

- **`docs/specs/year-end-close.md`**:
  - (C) decision 21 is settled by this spec;
  - (C) decision 16's last sentence reads: "No two current fiscal years end in the same month, so the closing entries
    of current years never share a number. A reversed closing entry of a year whose end later changed, or that was
    withdrawn, keeps its number, which a later year ending in that month can also get (fiscal-year-length, *Known
    limits*)";
  - (C) the `year-end.year-closed` text and next step become generic (*Labels and texts*), because the change
    command uses them too;
  - (E) the *Localization note*'s third bullet is replaced by decision 3 here: 18 months under RPS §13, as a slot
    refinement, not a validator.
- **`docs/specs/annual-report.md` AR46** (F): its parenthetical is FY60.
- **`docs/specs/reactor-follow-up-policy.md`** (B, C): the reactor table row, as in the test notes above. C adds a
  row for `company.change-fiscal-year-end` (`period.open` for the months that have no period).
- **`docs/specs/home-key-figures.md`** and **`docs/specs/manufacturing.md`** (decision 77, MF69): no change of
  wording. FY64, FY23 and FY62 show how they behave with irregular years.
- **`docs/specs/slice-4/personal-data.md`** (E): the erasure rule's sentence on the maintenance ("runs the internal
  `person-data.shred-document-key` on the day after `restrictedUntil`") adds: "which asks `person-data.retention`
  again and shreds only when that answer has passed too; otherwise it is refused `personal-data.not-due` and the
  maintenance tries again the next day (fiscal-year-length FY59)".

## Questions for Villem

None. The draft's two questions are settled:
- **Q1** (how much of RPS §13 New Day checks) is decision 8: the orchestrator decided it in the spec review on
  22 Dec 2026 and logs it on #194.
- **Q2** (a first year that starts on the founding day, mid-month) is follow-up #853, with the question for the
  e-Business Register and a recommendation.
