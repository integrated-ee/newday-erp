# Slice 2 — currencies, daily rates and the scheduler

**Goal.** A company works in foreign currencies with daily rates that arrive by themselves: a
kernel scheduler runs commands on a schedule as a named principal, exactly once per occurrence,
with a visible run history; the first schedule imports the ECB reference rates every working day.
Rates enter only through a command that records their source; weekends and holidays use the last
published rate by a calendar that is data. A screen lists currencies with their rates, and schedules
with their last runs.

**Status.** Draft by the test author, 6 Nov 2026, completed 10 Nov 2026; updated 10 Nov 2026 for the code
review of PR #226 (open questions 14–24). Agents build from it; Villem reviews afterwards.

**Issues:** #59 (currencies, exchange rates and the ECB import), #38 (scheduler). Built on Slice 1's
`currency.create`, `currency.set-exchange-rate` and `ExchangeRates.Lookup` (ADR 0007 item 7), which
stay as they are. Revaluation (#69) is not in this slice.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command (or the
scheduler's tick) · **Then** events, records or a typed error (`code`, field). Company base currency
EUR. Rates are base currency per one unit (0.92 EUR per USD), as in Slice 1. Times are UTC unless a
zone is named. 9 Nov 2026 is a Monday.

## 1. Schedules (kernel, #38)

A schedule is a versioned record `schedule/{company}:{code}`: a code, a name, one or more steps
(command contract name + arguments as a JSON object, without `commandId`), a recurrence (a 5-field
cron expression and an IANA time zone), enabled or paused, and the principal it runs as. It runs as
**the principal who last saved it** (create, update or resume; an agent's on-behalf-of person kept),
the way a job queue entry runs as the user who set it to ready; nobody can schedule work as someone
else. The commands are kernel built-ins (`schedule.create`, `schedule.update`, `schedule.pause`,
`schedule.resume`, scope `setup.admin`), offered on REST, MCP and the UI by the `SchedulerModule`.
`schedule.record-run` is kernel-internal: only the scheduler issues it, it is on no surface.

**Scopes travel with a schedule.** The saver's granted token scopes come with the context
(`CommandContext.Scopes`, filled by the gateway from the token, never from the payload) and are stored on
the schedule (`ScheduleState.Scopes`, sorted ordinally) by create, update and resume; pause keeps them. The
gateway refuses a save whose step needs a scope the caller's token was not granted
(`schedule.scope-not-granted`, field `steps[i].command`, rule naming the scope), and at every run each
step's scope is checked against the stored scopes (X27). A context without scopes (`Scopes` null: an
in-process caller with no token, such as a seed or a test) stores none, and its schedule has no scope
ceiling; the principal's roles still apply at every run.

**Arguments name every required member.** A step's arguments must give each member the command requires
(no default; 8.11) except `commandId` and the members its scheduled input fills (`currency.import-rates`:
the rate date, base currency, rates and quotation; declared with the command's module, so a schedule saved
inside the kernel, e.g. by a pack, is checked the same way). Missing members are refused at save
(`schedule.step-invalid`, field `steps[i].arguments`), not at 17:00 on a Friday.

| # | Given | When | Then |
| --- | --- | --- | --- |
| X1 | Company set up; person P whose token grants `setup.admin` | `schedule.create` code `ecb-rates`, name "ECB exchange rates", step `currency.import-rates` `{ "source": "ECB" }`, recurrence `0 17 * * 1-5` `Europe/Berlin` | Record `schedule/{company}:ecb-rates` version 1, enabled, runs as P with scopes `[setup.admin]`; simulate shows the same saved record and writes nothing |
| X2 | — | `schedule.create` with: an unknown command · a `schedule.*` command or `company.create` · arguments that do not read as the command (unknown member, wrong type) · arguments with `commandId` · no steps · cron `61 * * * *` · time zone `Mars/Base`, or a Windows id such as `W. Europe Standard Time` · code `ECB Rates` · a blank name | Refused, every problem together: `schedule.unknown-command` (`steps[0].command`) · `schedule.command-not-schedulable` (`steps[0].command`) · `schedule.invalid-arguments` (`steps[0].arguments…`) · `schedule.invalid-arguments` (`steps[0].arguments.commandId`) · `schedule.no-steps` (`steps`) · `schedule.invalid-recurrence` (`recurrence.cron`) · `schedule.invalid-time-zone` (`recurrence.timeZone`; IANA ids only, on every OS) · `schedule.code-invalid` (`code`) · `schedule.name-required` (`name`) |
| X3 | Schedule `ecb-rates` exists | `schedule.create` `ecb-rates` again | Refused `schedule.duplicate` (`code`) |
| X4 | X1 by P | `schedule.pause`; `schedule.pause` again; `schedule.resume` by person Q | Version 2 paused; the second pause saves nothing; version 3 enabled and runs as Q |
| X5 | X1 by P | `schedule.update` (new name, steps or recurrence) by an agent acting for P | New version with the change, running as the agent on behalf of P; unknown code → `schedule.not-found` (`code`), suggesting `schedule.create` |
| X6 | Schedule with versions 1–2 | `record.restore-version` `schedule/{company}:ecb-rates` 1 | Refused `schedule.restore-not-supported` (`record`), suggesting `schedule.update`: restoring would make it run as whoever saved the old version |
| X7 | admin@dev connected over MCP with only `setup.admin` granted | `schedule_create` with a step `customer.create` (scope `customer.write`) | Refused `schedule.scope-not-granted` (`steps[0].command`); nothing saved. Granted `setup.admin customer.write`, the same call saves the schedule with both scopes stored. `schedule.update` and `schedule.resume` store the new saver's scopes; `schedule.pause` keeps them |
| X8 | — | `schedule.create` or `.update` with step `customer.create {}` (or `toy.deposit` without `amount`) · `currency.import-rates {}` · `currency.import-rates { "source": "ECB" }` | Refused `schedule.step-invalid` (`steps[0].arguments`) · refused the same (the source is not filled by the input) · saved (the input fills the rest) |

## 2. Running schedules

The `ScheduleRunner` (in `NewDay.Kernel`, outside the deterministic core) is called on every tick by
the host's worker with the current time from an injected `TimeProvider`. It lists the enabled
schedules, works out which occurrences are due, and for each one submits a plan through the
normal `IKernel`, authorized for the schedule's principal by `ISchedulePrincipals` (the identity
service in the host, the same rules as a token: active membership, role in the company, an agent's
ceiling and owner), and within the scopes stored on the schedule. Ids are derived from tenant, company,
code and occurrence (`Schedules.PlanId`, `Schedules.StepId`, `Schedules.RecordId`), so a repeated or
concurrent tick is a duplicate and never a second run.

**Kernel-derived ids are reserved.** Every id the kernel or a module derives (schedule plans, steps and
records, pack steps, seed plans) is a UUID version 8 (RFC 9562) and includes the tenant where it names
tenant data. The gateway (REST `/commands`, `/plans`, MCP tools) refuses a client-supplied `commandId` or
`planId` of version 8 with `kernel.reserved-id` (field `commandId`, `planId` or the step's `commandId`), so
no client can claim an occurrence's plan id ahead of the scheduler and block it.

A due occurrence is one after the later of: the last recorded occurrence (for a Missed record, its
`Through`), and the commit time of the version that last enabled the schedule or changed its recurrence. A
**successful** occurrence is one plan: the steps followed by `schedule.record-run` (Succeeded), so the work
and its run record commit together or not at all. A **refused** occurrence (authorization, scope, input or
the command's own typed errors) commits only `schedule.record-run` (Refused, with the errors), as the
system actor `scheduler`. *Amended by §8 (#741):* each error is stored as its code, field, rule, args and the suggested
command's name, without the message or the suggestion's reason (8.1 decision 1). When several occurrences are due at once, the latest runs and **all the earlier
ones are one Missed record**: `Occurrence` the first skipped, `Through` the last skipped, `Count` how many
(1 and `Through` = `Occurrence` for a single one; Succeeded and Refused records have `Count` 1 and no
`Through`). Records are in order and never overlap (`schedule.occurrence-already-recorded`). A Succeeded
record of a paused schedule is refused (`schedule.paused`), so a run that started before a pause aborts
cleanly: nothing of it commits and nothing is recorded. An input, the principal check or the kernel that
**throws** (rather than refusing with a typed error) leaves the occurrence due: nothing is recorded and the
next tick tries again; the worker logs it and keeps ticking.

| # | Given | When | Then |
| --- | --- | --- | --- |
| X10 | X1 committed Mon 9 Nov 10:00 (Berlin 11:00); target is a toy deposit | Tick at 15:59 | Nothing runs |
| X11 | X10 | Tick at 16:00:30 (17:00:30 Berlin) | One plan, id `Schedules.PlanId(tenant, company, "ecb-rates", 16:00)`: the deposit, then `schedule.record-run` Succeeded with that plan id; audited as P with provenance source `schedule` `ecb-rates@2026-11-09T16:00Z`; `schedule-run/{company}:ecb-rates` shows last occurrence 16:00, Succeeded |
| X12 | X11 | Tick again at 16:01, and the same occurrence's plan submitted again (in-process) | Nothing new; the resubmitted plan is a duplicate; one deposit, one run record. Plan, step and record ids are UUID version 8 and differ by tenant, company, code and occurrence |
| X13 | X1 committed Mon 10:00; the worker is down until Wed 11 Nov 17:00 | Tick | One Missed record: occurrence Mon 16:00, through Tue 16:00, count 2 (not run); Wed 16:00 runs; a second tick changes nothing |
| X14 | X10; the step's command is refused at run time (e.g. `toy.deposit` to an unknown account) | Tick at 16:00:30 | Only `schedule.record-run` Refused with the command's typed error commits; the next tick does not retry it |
| X15 | X10; `ISchedulePrincipals` refuses P (`auth.not-permitted`) | Tick | The step is not executed; run Refused with `auth.not-permitted` |
| X16 | X10; paused Mon 12:00, resumed Thu 12 Nov 12:00 | Ticks Mon–Thu | No runs or records for Mon–Wed; Thu 16:00 runs |
| X17 | X10 with last run Mon 16:00; recurrence changed Tue 12:00 to `0 9 * * 1-5` | Tick Tue 12:00:30 | Tue 08:00Z (09:00 Berlin) is before the change: not run, not recorded; Wed 08:00Z runs |
| X18 | Recurrence `0 17 * * 1-5` `Europe/Berlin` | Occurrences 6–9 Nov | Fri 6 Nov 16:00Z, Mon 9 Nov 16:00Z; none on the weekend |
| X19 | Recurrence `30 3 * * *` `Europe/Tallinn` | Occurrences 24–26 Oct and 28–30 Mar 2026 | 25 Oct once, at 00:30Z (the first 03:30, summer time); 29 Mar at 01:00Z (03:30 does not exist; runs when the clock jumps to 04:00) |
| X20 | A schedule with two steps, the second refused | Tick | Neither step commits; one run record, Refused, with the second step's error |
| X21 | A step whose command has an `IScheduledInput` (e.g. `currency.import-rates`) | Tick | The input prepares the command outside the core (I/O allowed) from the decoded arguments and the occurrence; the prepared command runs; its provenance sources are added to the plan's; an input error becomes a Refused run with that typed error |
| X22 | Two runners on two PostgreSQL kernels over one database, same clock | Both tick concurrently, 20 times, across 3 occurrences; then both stop and a new kernel and runner start (a restart) and tick | Each occurrence's work commits once and is recorded once; the restarted runner repeats nothing and runs the next occurrence once (Testcontainers) |
| X23 | The server (`NewDayHost`) on PostgreSQL with identity | Host starts | A hosted `ScheduleWorker` ticks the `ScheduleRunner`; `ISchedulePrincipals` is `IdentitySchedulePrincipals`: admin@dev may run `currency.import-rates` in the demo company (context: that person, no on-behalf-of); accountant@dev is refused `auth.not-permitted` (no `setup.admin` role); the MCP agent acting for the accountant may run `customer.create` (context: the agent, on behalf of the accountant). `schedule.create`, `.update`, `.pause`, `.resume` and `currency.import-rates` need scope `setup.admin`. End to end: a due schedule of admin@dev (scopes `setup.admin`) setting the USD rate is run by the hosted worker on its own tick: the rate is set and the run recorded Succeeded |
| X24 | A per-minute schedule (`* * * * *` UTC); the worker is down for 7 days | One tick | Exactly two records: one Missed (count 10 079, first and last skipped minute) and the latest minute Succeeded; one deposit |
| X25 | X10; the schedule is paused while its 16:00 occurrence is being prepared | Tick at 16:00:30 | The plan is refused `schedule.paused`; no deposit, no run record, no exception; after a resume on Tue 12:00 the Tue 16:00 occurrence runs |
| X26 | X10; the input, the principal check or the kernel throws at 16:00:30 | Tick at 16:00:30, then at 16:05 | Nothing recorded at 16:00:30 (not Missed, not Refused); at 16:05 the Mon 16:00 occurrence runs Succeeded. In the host, a tick that throws is logged and the worker keeps ticking; the host does not stop |
| X27 | admin@dev's schedule with a step `currency.set-exchange-rate` (scope `setup.admin`), saved with stored scopes `[customer.write]` | The worker ticks | Run Refused `schedule.scope-not-granted` (`steps[0].command`); the rate is not set |
| X28 | X10 | A client sends, over REST or MCP, a command or plan whose id is the 16:00 occurrence's plan id (or any UUID version 8) | Refused `kernel.reserved-id` (`commandId` / `planId`); nothing reaches the kernel; at 16:00:30 the occurrence still runs Succeeded |

## 3. Importing rates (#59)

`currency.import-rates` sets the rates of one publication: a source code, the rate date, the
publication's base currency, the quotation (`UnitsPerBase` as the ECB publishes: 1 EUR = 1.1590 USD;
or `BasePerUnit`), and the rates. Only currencies the company has created are set; others are
ignored. `UnitsPerBase` is converted to base per unit, `1 / rate` rounded half away from zero to 10
decimals. Each currency whose rate or source on that date differs gets a new version
(`currency.exchange-rate-set` with the source); history is the currency's event stream, nothing is
edited. `currency.set-exchange-rate` stays the manual way (source empty).

| # | Given | When | Then |
| --- | --- | --- | --- |
| X30 | EUR company; USD (v1) and GBP (v1) created | `currency.import-rates` ECB, 5 Nov 2026, base EUR, UnitsPerBase: USD 1.1590, GBP 0.8750, JPY 176.12 | USD v2 0.8628127696 and GBP v2 1.1428571429 from 5 Nov, source ECB; JPY ignored |
| X31 | X30 | The same import again | No events (re-importing a day changes nothing) |
| X32 | X30 | Import of 5 Nov again with USD 1.1600 | USD v3 0.8620689655 from 5 Nov (a correction is a new version; v2 stays in history); GBP unchanged |
| X33 | Manual USD 0.92 from 5 Nov | Import of 5 Nov with USD 1.1590 | USD 0.8628127696 from 5 Nov, source ECB (an import replaces the day's rate) |
| X34 | X30 | Import BasePerUnit USD 0.9200 | USD 0.92 from that date |
| X35 | Company base EUR | Import with base USD | Refused `currency.import-base-mismatch` (`baseCurrency`) |
| X36 | — | Import with: rate 0 · USD twice · no rates · source `ecb rates` · currency `usd` · a BasePerUnit rate with 11 decimals | Refused: `currency.rate-invalid` (`rates[1].rate`) · `currency.import-duplicate` (`rates[1].currency`) · `currency.import-empty` (`rates`) · `currency.source-invalid` (`source`) · `currency.code-invalid` (`rates[0].currency`) · `currency.rate-invalid` (`rates[0].rate`) |
| X37 | USD invoice posted with posting date 5 Nov at the 5 Nov rate | Import of 6 Nov rates; then a correction of 5 Nov | The invoice's value read of the USD rate still holds after the 6 Nov import (no rerun, issue #59 "no mass retries"); it no longer holds after the 5 Nov correction |

## 4. Which rate a date uses

The lookup stays "the last rate valid on or before the date", and reports the date and source of the
row it used. A rate source can have a **publication calendar** (publishing weekdays and closing
days, as data) through the country-neutral provider slot `finance.exchange-rate-calendar`; the EU
pack fills it for `ECB` with the TARGET closing days (1 Jan, Good Friday, Easter Monday, 1 May,
25 and 26 Dec). For a row from a source with a calendar, the lookup refuses
`currency.rate-outdated` when the source published on a day after the row's date and before the
requested date and that rate is missing. The requested date itself may lack its rate: it is published
in the afternoon. Rows without a source (manual) have no calendar.

| # | Given | When | Then |
| --- | --- | --- | --- |
| X40 | ECB USD rates Thu 5 and Fri 6 Nov | Lookup Sat 7 Nov and Sun 8 Nov | Friday's rate, valid from 6 Nov, source ECB |
| X41 | ECB USD rate Thu 25 Mar 2027, none until Tue 30 Mar | Lookup Good Friday 26 Mar, Easter Monday 29 Mar, Tue 30 Mar | Thursday's rate each time |
| X42 | ECB USD rates up to Tue 10 Nov | Lookup Wed 11 Nov (before 16:00 CET) | Tuesday's rate |
| X43 | ECB USD rates up to Mon 9 Nov; Tue 10 Nov missing | Lookup Wed 11 Nov | Refused `currency.rate-outdated` (the currency field), suggesting `currency.set-exchange-rate` |
| X44 | Manual USD 0.92 from 1 Oct | Lookup 11 Nov | 0.92 (Slice 1 behaviour) |
| X45 | — | TARGET closing days of 2026 and 2027 | 2026: 1 Jan, 3 Apr, 6 Apr, 1 May, 25 Dec, 26 Dec. 2027: 1 Jan, 26 Mar, 29 Mar, 1 May, 25 Dec, 26 Dec |
| X46 | Estonian company, ECB USD rate Fri 6 Nov 0.8628127696 | `sales.post-invoice` 100.00 USD at 24%, posting date Sat 7 Nov | Posts at Friday's rate: revenue 86.28, VAT 20.71, receivable 106.99 |
| X47 | ECB USD rates up to Mon 9 Nov only | `sales.post-invoice` in USD dated Wed 11 Nov | Refused `currency.rate-outdated` (`currency`) |

## 5. Rate sources and the ECB import

Fetching is I/O and never runs in a handler. `IExchangeRateSource` (Finance, country-neutral) returns
the latest publication on or before a date; `ExchangeRateImportInput` is the `IScheduledInput` of
`currency.import-rates`: it fetches from the source the arguments name and fills in the rate date,
base, quotation and rates, adding a provenance source `exchange-rates` `{source}:{date}` with the
content hash. `EcbExchangeRateSource` (Localization.EU) reads the ECB XML feed (daily, or the 90-day
feed for an older date) with DTDs prohibited and returns fields only.

**Imports backfill.** A scheduled import fills in every publication after the source's latest stored row,
up to the occurrence's date, from the 90-day feed where the daily one is not enough, in the one plan of
the occurrence (one `currency.import-rates` per publication, oldest first). A failed Tuesday is filled on
Wednesday, and working days that were Missed while the worker was down are filled by the next run.
Re-running changes nothing (X31). The EU pack's schedule runs hourly from 17:00 to 22:00 Berlin on
weekdays (`0 17-22 * * 1-5`), so the later runs are free retries.

**No silent fake rates.** Without `ExchangeRates:Ecb:Url` the server uses the fixed local rates only in
Development or with `ExchangeRates:UseFixed=true`; they answer the schedule's source `ECB`, but the rates
are recorded with source `fixed` (and the provenance names `fixed`), never `ECB`. In any other
environment startup fails with a configuration error naming both settings.

| # | Given | When | Then |
| --- | --- | --- | --- |
| X50 | The ECB daily XML of 5 Nov 2026 | Parse | One publication: 5 Nov, base EUR, UnitsPerBase, USD 1.1590, JPY 176.12, GBP 0.8750, in document order |
| X51 | The ECB 90-day XML | Parse; pick the latest on or before Sun 8 Nov | 6 Nov |
| X52 | XML with a DOCTYPE · a rate `abc` or `-1` · a currency `usd` · no `time` | Parse | Refused with `EcbFeedException` (nothing imported) |
| X53 | Fixed source (USD 1.1600) | Fetch on Sat 7 Nov | Publication dated Fri 6 Nov (publishes Mon–Fri) |
| X54 | A rates schedule; a fixed test source under the schedule's source code `XRATE` | Tick Fri 6 Nov 16:00:30 | Run Succeeded; USD gets the 6 Nov rate from source XRATE; the audit's provenance names `exchange-rates` `XRATE:2026-11-06` with a `sha256:` hash |
| X55 | Arguments name source `XYZ` (none registered) · the source throws | Tick | Run Refused `currency.source-unknown` (`steps[0].arguments.source`) · `currency.source-unavailable` |
| X56 | EUR company | `countrypack.apply` `EU` | Creates schedule `ecb-rates` (`currency.import-rates` `{ "source": "ECB" }`, `0 17-22 * * 1-5` `Europe/Berlin`), running as the person who applied it; a company in another base currency skips it |
| X57 | Server configuration | URL set (any environment) · no URL in Development · no URL, `ExchangeRates:UseFixed=true` in Staging · no URL in Staging or Production | `EcbExchangeRateSource` reading that URL · fixed rates: the `ecb-rates` schedule runs and USD gets its rate with source `fixed`, never `ECB` · the same · startup fails with a configuration error naming `ExchangeRates:Ecb:Url` and `ExchangeRates:UseFixed` |
| X58 | `EcbExchangeRateSource` over a local fake HTTP handler (never the real ECB in tests): daily feed of Fri 6 Nov | Fetch Sun 8 Nov · fetch Wed 4 Nov · the feed answers 503 · the feed is not a rates document | Daily publication of 6 Nov (one request) · the 90-day feed is read too and gives 4 Nov · the fetch throws, and the scheduled import is Refused `currency.source-unavailable` · the same |
| X59 | `ecb-rates` from the EU pack; ECB USD and GBP rates stored up to Mon 9 Nov | The feed answers 503 on Tue 10 Nov 17:00 Berlin; on Wed 11 Nov 17:00 the daily feed has Wed and the 90-day feed Wed, Tue and Mon · the same tick again · the worker down Tue–Wed, then a tick on Thu 12 Nov 17:00 | Tue Refused `currency.source-unavailable`; Wed Succeeded and both Tue's and Wed's rates are stored with source ECB · nothing changes · Tue's, Wed's and Thu's rates stored by the one Thu run |
| X66 | A dev database whose demo company was seeded before the EU pack existed | Server start | The seed runs `EstonianDemoCompany.EuPackPlan` (one `countrypack.apply` `EU`, plan id fixed per company, separate from the seed plan), as admin@dev with scope `setup.admin`, so the `ecb-rates` schedule exists once and identity lets it run. Again on a later start → duplicate; a company that already has the EU pack → `countrypack.already-applied`, taken as up to date |

## 6. Screens

Views as data, existing widgets (grid, record view, history, actions), en and et labels.

| # | Given | When | Then |
| --- | --- | --- | --- |
| X60 | USD and GBP with rates | Open "Currencies" (`currency.list` grid) | Rows: code, name, decimals, latest rate, its date and source |
| X61 | X60 | Open USD (`/records/currency/USD`) | Its fields, every rate newest first with source, History, action "Set exchange rate" prefilled with the currency |
| X62 | `ecb-rates` with runs | Open "Schedules" (`schedule.list` grid) | Rows: name, commands, recurrence and zone, enabled, runs as, last run, last outcome |
| X63 | X62 | Open `ecb-rates` | Steps, recurrence, enabled, runs as, last run and errors; related list of runs (`schedule.run-list`, newest first); actions Pause (when enabled) and Resume (when paused). *Amended by §8 (#741):* the errors are also given as stored errors (`lastStoredErrors`, and `storedErrors` on each run); the error text members are for persons only (8.1 decision 3) |
| X64 | Web app on the mock | Sidebar → Currencies, Schedules | The two lists from the views; USD opens with its rates; the ECB schedule shows its last run Succeeded |
| X65 | A schedule with more than 5000 run records | `schedule.run-list` for it | The first page holds the newest runs, newest first |

The mock serves the `currency` and `schedule` record types and the `currency.list`, `schedule.list` and
`schedule.run-list` queries exactly as the server generates them (`contracts/ui-metadata.json`), with
seed data: USD and GBP with ECB rates, and the `ecb-rates` schedule with a Succeeded run.

## 7. Invariants (property-tested)

| # | Invariant | How it is tested |
| --- | --- | --- |
| X70 | Each occurrence runs and is recorded exactly once, whatever the ticks (late, repeated, concurrent) and runner restarts | Random tick sequences, with a fresh runner on some ticks; expanding each Missed record over its occurrences, every occurrence since enabling is accounted for once, in order, and each Missed record's `Count` matches its range; at most one Missed record and one run per schedule per tick; work committed = recorded successes; replay rebuilds the same state (X22 on PostgreSQL, also after a downtime gap) |
| X71 | Rates enter only through a command | Random sequences of `currency.import-rates` and `currency.set-exchange-rate`: every `currency.exchange-rate-set` event belongs to one of those two commands' audit records, and a currency's rate table is exactly the last rate set per date |
| X72 | Replay equals state | The same sequences replay to identical currency and schedule state |
| X73 | Simulate equals commit | Every scenario runs simulate and execute and compares them; the property sequences too |
| X74 | Idempotent retries | Re-importing any publication already imported emits nothing (a backfilling run too); resubmitting a command id or an occurrence's plan id in-process is a duplicate with no new events, and from a client is refused `kernel.reserved-id` |

## Not in this slice

Revaluation of open foreign-currency items (#69). A separate VAT rate when the tax point date
differs from the posting date (Estonian compliance tab, open item "VAT exchange rate"): invoices keep
using the posting date's rate for every line, and record the rate, not yet the rate date. Company
holiday calendars for schedules (cron weekdays only). Relative arguments ("last closed month") and
"run now". Policy decisions on scheduled runs (no policy engine yet; the audit's policy list stays
empty). Next run time on the list. Cross rates for companies whose base is not the source's base.
A manual rate that an import must not overwrite.

## Open questions (decided here; review welcome)

1. **Who a schedule runs as.** The principal who last saved it (create, update, resume), not a free
   `runAs` field: a free field would let an admin schedule work as a more powerful principal. It is
   the job queue rule Business Central users know. The generic `record.restore-version` is refused for
   schedules for the same reason. *Security choice, flagged for Villem.*
2. **Recurrence format.** 5-field cron plus an IANA time zone, computed with Cronos (MIT,
   HangfireIO/Cronos), which handles DST the way cron does (X19). Working days = weekdays in the cron;
   holidays are a later company calendar.
3. **Missed occurrences.** When several are due at once, the latest runs and the earlier ones are
   recorded `Missed`: after downtime an hourly job must not run 50 times, and every occurrence is still
   accounted for once. *Changed by 16:* the earlier ones are one record, not one each.
4. **Where a run's success is recorded.** In the same plan as the work, so a crash can never leave work
   without a record or a record without work; a refusal is recorded alone by the system actor.
5. **Arguments.** A JSON object per step, decoded into the command type when the schedule is saved
   (strict: unknown members refused), and again at run time; `commandId` is the scheduler's. *Extended by
   19:* missing required members are refused too.
6. **I/O for scheduled commands.** `IScheduledInput` prepares a command's I/O-derived fields outside the
   core before the plan is submitted, the way the UI looks up the Business Register before it fills a
   draft. The alternative, an event plus an async reactor, needs a background event subscriber the host
   does not run yet.
7. **Calendar as data through a provider slot.** The TARGET closing days are a rule table in
   Localization.EU (fixed dates and Easter offsets), offered through the chained slot
   `finance.exchange-rate-calendar`; the core never names ECB or TARGET (architecture test).
8. ~~**The fixed local source uses code ECB.**~~ *Reversed by 21:* fixed rates are recorded as `fixed`
   and are used only in Development or when asked for.
9. **ECB at 17:00 Europe/Berlin** on weekdays: the ECB publishes around 16:00 CET. A run on a TARGET
   holiday re-imports the last publication, which changes nothing. *Extended by 17:* hourly 17:00–22:00.
10. **Imports replace a day's manual rate.** The ECB rate is the legal VAT rate (KMS §29(13)); a
    protected manual override is later work.
11. **Where the worker and the principal check live.** In `NewDay.Host` (`ScheduleWorker`,
    `IdentitySchedulePrincipals`), beside the token rules they reuse; the runner itself stays in
    `NewDay.Kernel` and knows no identity store. The tick interval is the implementer's choice (a
    minute is enough for daily jobs); correctness never depends on it (X70).
12. **Timestamps on the screens are text.** The UI metadata has no timestamp field type yet, so
    "Last run" and "Occurrence" are ISO text; a timestamp type is a separate web change.
13. **The ECB source is tested only against a local fake.** `EcbExchangeRateSource` takes its feed URLs
    and an `HttpClient`, so tests hand it a fake handler and assert it never asks any other host.

### Decided after the code review of PR #226 (orchestrator, 10 Nov 2026)

14. **Scopes travel with a schedule** (X7, X27). Running as the saver only with the saver's roles let a token
    with `setup.admin` alone schedule `customer.create`, work its scopes never allowed: a schedule would
    widen a token. So the saver's granted scopes are stored with it (create, update, resume) and the gateway
    refuses a step outside them at save; every run checks each step's scope again against the stored ones,
    which also covers schedules a pack creates inside the kernel. *Security choice, flagged for Villem.*
15. **Kernel-derived ids are reserved** (X12, X28). The occurrence's plan id is predictable; a client that sent
    a command under it first would block the occurrence for good (`kernel.command-id-reused`). Derived ids
    are UUID version 8 and include the tenant, and the gateway refuses version 8 ids from clients
    (`kernel.reserved-id`); clients generate version 4 or 7.
16. **A downtime gap is one record** (X13, X24). One Missed record per skipped occurrence made a per-minute
    schedule after a week down write 10 079 records in one tick. One record with `Count` and `Through` still
    accounts for every occurrence (X70) at a constant cost.
17. **Rates are backfilled** (X59). One failed day left a hole the TARGET calendar then refused as
    `currency.rate-outdated` until someone set the rate by hand. The import fills every publication after the
    source's latest stored row from the 90-day feed in the occurrence's one plan (idempotent), and the
    schedule's extra hourly runs until 22:00 are free retries.
18. **Pausing stops a started run** (X25). A run prepared before a pause and committed after it would run
    work the person meant to stop; the Succeeded record checks the schedule is enabled
    (`schedule.paused`), so the whole plan aborts and nothing is recorded.
19. **Saving checks required arguments** (X8). `customer.create {}` decoded fine and failed every night;
    members the command requires are now checked at save, except those its scheduled input fills.
20. **Time zones are IANA only** (X2). On Windows .NET also accepts Windows ids ("W. Europe Standard
    Time"), which Linux servers do not know: a schedule saved on one would fail on the other. The existing
    code `schedule.invalid-time-zone` is used (the review note called it `schedule.time-zone-invalid`).
21. **No silent fake rates** (X57). The fixed source under the code ECB made fake rates look like ECB rates
    wherever the URL was forgotten, e.g. on dev Azure. Fixed rates now need Development or
    `ExchangeRates:UseFixed=true` and are recorded as `fixed`; anywhere else a missing URL stops startup.
22. **The run list shows the newest runs** (X65) even with more than 5000 runs: a per-minute schedule has
    that after four days, and its newest runs are the ones a person opens the list for.
23. **Worker resilience** (X26, X23). An exception (not a typed refusal) from an input, the principal check or
    the kernel says nothing about the occurrence, so it stays due and the next tick retries it; the worker
    logs and keeps ticking, since a background service that throws stops the host.
24. **The dev stack gets rates** (X66). The demo company is seeded with the Estonian pack only, so dev had no
    `ecb-rates` schedule. A separate plan with its own fixed id applies the EU pack once, also to existing dev
    databases, the way purchases' `CurrentPackPlan` brings the Estonian pack up to date.

### Decided after the test author's questions (orchestrator, 10 Nov 2026)

25. **Who the dev seed applies the EU pack as.** As admin@dev with scope `setup.admin` (the seed's own actor has
    no membership, so identity would refuse every run of a schedule it saved). `countrypack.already-applied` is
    taken as up to date. Covered by the plan tests (X66) and review; no test reaches the seed itself.
26. **How a scheduled input's filled members reach the kernel.** The module that owns the command declares them
    when the catalog is built (`IModuleBuilder.ScheduledInput<TCommand>(members)`); the `IScheduledInput` instance
    stays in the host. Saving stays pure, and a pack saving a schedule inside the kernel is checked the same way. At
    start the worker logs an error for each declared input the host did not register.
27. **Backfill.** With currencies but no stored row from the source yet, the first run imports the whole 90-day
    feed; without currencies, only the latest publication. The backfilled older publications fill only dates a
    currency has no rate for at all (`currency.import-rates` `fillMissingOnly`), so they never overwrite a rate set
    by hand on an older date; the latest publication keeps the X33 rule and replaces a manual rate of its date.
28. **Schedules without stored scopes.** A host that checks scopes (the server's worker, with the scope catalog)
    refuses every run of a schedule without stored scopes (`schedule.scope-not-granted`, telling the user to save
    it again); only dev data saved before 14 has such schedules. Pack-created schedules store the applying
    principal's scopes, and a schedule saved by a scheduled run gets the scopes of the schedule that ran it.
    In-process callers without a host scope check (tests) have no ceiling.

## 8. Refused occurrences: stored as codes, shown in the queue (#741, #740)

**Status.** Draft by the orchestrator's spec agent, 14 Dec 2026, for Villem's approval (`villem-approved`). It changes
approved text of this spec, listed in 8.7. **Issues.** #741 (refused runs store error codes, not messages) and #740 (a
refused occurrence shows as a queue item). Both were found while specifying #304 (PR #747, contracts spec §9).

**Problem.**
- `schedule.run-recorded`, and the audit record of the `schedule.record-run` that wrote it, store each error of a
  refused occurrence whole: message and suggestion reason included. A message can name a customer or vendor who is a
  natural person: a contract's invoice step refuses with *Customer Mari Maasikas is blocked: no new invoices.* That
  text then sits in an immutable event, outside the reach of the person's erasure (personal-data decision 3 seals only
  `[PersonalData]` members).
- When an occurrence is refused, the only sign is a `Refused` row in the schedule's run list. Nobody is told. This holds
  for every schedule: the ECB import, contract billing, cost adjustment, planning, the sales assistant's daily record
  (#582).

Design rules: the only writes are `schedule.record-run` and the existing schedule commands (rule 1); folds and list
entries are pure (rule 2); `schedule.record-run` simulates as it commits (rule 3); no stored event or audit record is
changed (rule 4); the shapes below are C# records and the contracts are generated from them (rule 5); agents get no
stored message (rule 7); nothing here knows a country (rule 8).

### 8.1 Decisions

1. **A stored error is code, field, rule, args and the suggested command's name.**
   - **The shared shape.** A new record `StoredError(Code, Field, Rule, Args, SuggestedCommand)` in
     Kernel.Abstractions. `StoredError.Of(TypedError)` keeps the code, field, rule, args and `suggestion.command`, and
     drops the message and the suggestion's reason. It has the members, order and JSON names of #747's `BillingError`
     (contracts spec §9 decision 3), so that type can become this one (8.6).
   - **The schedule's records.** The errors of `schedule.record-run` and `schedule.run-recorded` become
     `ScheduleRunError`: the five members of a stored error, plus two members that only records stored before this
     change have (decision 2). From now on the scheduler stores every error as `ScheduleRunError.Of(error)`:
     - the errors of a Refused occurrence, in order;
     - the reason of a Skipped one (planning MRP79b);
     - the `approval.rejected` error of a rejected approval, with its arg `reason` (policy-engine decision 14).
   - **A guard.** Only the scheduler issues `schedule.record-run`. Its handler still refuses an error that carries a
     message or a suggestion, with a new code `schedule.error-not-stored-as-code` (field `errors[i]`, rule
     `errors-stored-as-codes`), so a later change cannot store messages again by mistake. Texts: "A run record may hold
     only error codes, not messages." / "Käivituse kirjes tohib olla ainult veakoode, mitte teateid."
   - **Equality.** `StoredError` and `ScheduleRunError` have content equality as `TypedError` has: every member equal,
     the args compared by content. X89 and X91 compare with it.
   - **Personal data.** The five members are `[NotPersonalData("codes, fields, rules, typed args and command names
     only")]`. Args hold the values a code's catalogue text names (explain-palette decision 5): codes, dates, numbers,
     contract and scope names, record ids. They never hold a name: warnings follow the same rule (personal-data
     decision 3). There is no guard for it, because a refused plan stores nothing, so the kernel has no sealed texts to
     compare against. X89 tests the rule on the shipped path. **Known limit:** an arg can be a principal's id, which may
     be an e-mail address. That is identity data (personal-data increment 3), like the schedule's own `runAs`.
   - **Why not seal the message instead.** A message belongs to no single subject, and a seal needs one. The
     catalogue's text, filled from the args, says the same thing, in the reader's language.
2. **Old records stay as they are, and are read as they are.**
   - **Nothing is rewritten.** Events are immutable (design rule 4). No migration rewrites them, and no upcaster
     changes them when they are read. The change is additive: `ScheduleRunError` also has the members `message` and
     `suggestion`, so an error stored before this change reads into it unchanged, message included. The same holds for
     the audit records and the `command_log` rows of `schedule.record-run`, the stored run states and the run rows.
     Replay gives the same states and rows.
   - **No rebuild at deploy.** Deploying this change runs no `RebuildProjectionsAsync`; stored states and rows stay as
     written. An operator may run it later: it gives the same states, and run rows of old records then gain
     `storedErrors` (derived as below) while keeping their text.
   - **How old records are read.** An error with a `message` or a `suggestion` is an old one. Its stored error is
     `ScheduleRunError.Stored`: the code, field, rule, args, and the suggested command's name (`suggestedCommand`, or
     the old `suggestion.command`). Its message is kept only as a fallback text (decision 3). The design doc's upcasters
     (architecture tab, "Rules for every hook") are not needed here, because no member changes its meaning and both
     shapes read into the one type.
   - **Derived copies.** Rows and states folded from old records keep the text they hold today. The old message stays
     where it already is and goes nowhere new: the queue never shows it (decision 6), and agents never get it
     (decision 3).
3. **The read side shows text from the catalogue.**
   - **The text of an error.** It is the catalogue's text of the code, filled from the args (`messages` in the UI
     metadata, explain-palette decisions 5 and 6). Screens show it in the reader's language; the queue shows English.
     When the code has no text, the stored message is shown (old records only), and otherwise the code. This is the
     web's existing rule (explain-palette E18).
   - **Record and run list.** `ScheduleView` gains `lastStoredErrors`, and `ScheduleRunRow` gains `storedErrors`.
     - The existing text members `lastErrors` and `errors` stay. For new records they read `{code} ({field})`, or
       `{code}` alone when the field is null, joined with `; `. Old rows keep what they hold
       (`{code} ({field}): {message}`).
     - The text members become `[UntrustedText]`, and so do `ScheduleRunError.Message` and `.Suggestion`. An old
       message may name a party, or quote outside text (for example the `{why}` of `currency.source-unavailable` is a
       remote server's answer). The flag that would hide such a message (`TypedError.QuotesOutside`) is never stored.
       So redacted readers (agents and every MCP caller, ADR 0042) get only the stored errors, wherever an old record
       is read: the record and run list, the run stream's history (`get_history`), and the audit record of
       `schedule.record-run` in the activity log and in explain.
     - **A widening of `[UntrustedText]`.** Until now it marked text from outside the company. Here it also covers the
       system's own legacy text that may name a party: the safest class for a text no reader should copy into a
       decision. (The coordinator logs this on #194.)
     - `lastStoredErrors` is read from the run state (`LastErrors`, each `.Stored`), so it is there for old records
       too. Rows written before this change have no `storedErrors` until the projections are rebuilt
       (`RebuildProjectionsAsync`); a redacted reader sees no errors on those rows until then.
   - **The web.** It shows `lastStoredErrors` in the generic record view, as it shows the steps. Showing each error as
     its catalogue text and next step comes with #748's error rendering (8.6).
4. **Other stored refusal messages are follow-ups.** Every event, command and state with a message-like member was
   checked (grep for `Message`, `Errors`, `Problems`, `Reason` in event records):

   | Stored text | Holds | In this increment |
   | --- | --- | --- |
   | `schedule.run-recorded`, the audit record and `command_log` row of `schedule.record-run`, `ScheduleRunState.LastErrors`, the `schedule.run-row` rows | Typed errors with message and suggestion reason | **Yes** |
   | `inbox.hand-on-refused` (inbox-hand-on IN63), `countrypack.additions-refused`, `contract.billing-refused` (#747) | Codes, fields and rules (and args) only | Nothing to do |
   | Warnings on audit records | Guarded by `personal-data.in-warning` | Nothing to do |
   | `period.closed` `warnings` | Typed errors with messages built by modules, e.g. a received e-invoice's number and date | Follow-up A (#755) |
   | `documents.document-render-failed` and `documents.record-render-failure` `message` | A render error's text | Follow-up A (#755) |
   | `email.failed` and `email.record-failure`, `e-invoice.send-failed` `message` | A remote server's answer (`[UntrustedText]`); it may quote the recipient's address | Follow-up B (#756) |
   | `e-invoice.received`, `.duplicate-received`, `.auto-send-refused` `problems` | Parser messages that quote the file | Follow-up B (#756) |
   | `vat.filing-result-recorded` `problems` | The tax authority's texts | Follow-up B (#756) |

   - **Why only the scheduler now.** The other texts are owned by other modules. The outside texts (follow-up B) cannot
     be rebuilt from a catalogue, so they need another remedy: seal them under the party when one is known, or keep
     only codes. Follow-up A is the same change as this one, in other modules. Neither is needed for #740.
5. **One queue item per schedule whose latest occurrence was refused.**
   - **Open.** A schedule's item is open when all of these hold:
     - its latest recorded occurrence (the run state's last) is Refused;
     - the first stored error of that occurrence is not `approval.rejected`. A person made that decision, and the
       approval was its own queue item;
     - the schedule is enabled;
     - the schedule was not saved since the refusal was recorded. To know this, the record-run handler stamps the
       version of the schedule record it read on the event (`scheduleVersion`). The read is recorded, so a save that
       races with the record conflicts and is decided again. The item is open while the schedule's current version
       equals the stamp. Old records have no stamp: their item is open while the schedule is enabled.
   - **Closed.** The item closes, with no other command, when:
     - a later occurrence is Succeeded or Skipped;
     - the latest occurrence awaits approval (the approval is the queue item then);
     - the schedule is paused, updated or resumed: each of these saves a new version.
   - **Why a save closes it.** The person acted on the schedule. The next occurrence tells whether that worked, and a
     refusal then opens a new item. Without this rule, a resumed schedule would show a refusal from before its pause.
   - **Missed records.** A Missed record is written in the tick before the latest occurrence runs, so it is the latest
     only when that run threw (X26). Until the next tick the item is then not shown.
   - **No `schedule.delete`.** There is no such command: a schedule is stopped by pausing it. A delete added later
     closes the item as a pause does.
   - **Known limits.**
     - An automated save also closes the item: a pack update that re-saves the schedule, or a scheduled step that
       runs `schedule.update`. The next occurrence opens it again if the problem remains.
     - Refusals recorded before this change have no stamp, so on deploy every schedule whose latest occurrence was
       refused shows an item while it is enabled, even if it was saved since. The next occurrence settles it.
6. **The item.**
   - **Id:** `schedule:{code}`.
   - **Title:** `Schedule {name} did not run: {text}`.
     - `{name}` is the schedule's current name, which is company text.
     - `{text}` is the English catalogue text of the first stored error, filled from its args (dates in ISO form), or
       the code when the code has no text.
     - The title never uses a stored message, not even for an old record.
     - Titles are English, as email's and contract billing's items are (email decision 6).
   - **Command:** the first stored error's suggested command, else `schedule.update`.
   - **Actor:** (`system`, "Scheduler").
   - **No assignee:** the queue response has no such member (`QueueItemResponse`). The schedule's record names who it
     runs as.
   - **Created at:** the run state's `RefusedSince`, the first refused occurrence (UTC) of the open streak; for a
     state stored before this change (no `RefusedSince`), its `LastOccurrence`. The fold of `RefusedSince`, in record
     order:
     - a Refused record whose first error is not `approval.rejected` keeps `RefusedSince` when the state's last outcome
       was Refused (or Missed after one) and its stamp equals `LastScheduleVersion`; otherwise it starts a new streak
       at its occurrence;
     - a Refused record with `approval.rejected` neither starts nor continues a streak: it clears `RefusedSince`;
     - Missed keeps it;
     - Succeeded, Skipped and AwaitingApproval clear it;
     - a late-resolved record (an approval resolved after a later occurrence was recorded, which today's fold applies
       only to `Recorded` and `Awaiting`) changes neither `RefusedSince` nor `LastScheduleVersion`.
     - This differs from #747, which uses the commit time. The fold is pure and sees no commit time, and a record
       commits within a tick of its occurrence.
   - **Status:** `waiting`.
7. **Who sees it: every reader of the company's queue.**
   - **Same as every other item.** Approvals, notices, email items and contract billing items work this way too.
   - **Why not only the schedule's principal or `setup.admin`.**
     - The queue has no per-person view yet: `ReadScope` names no caller.
     - The fix is often outside the schedule: `customer.update` for a blocked customer, `currency.set-exchange-rate` for
       a missing rate.
     - The principal may have left the company.
   - **What it reveals.** The item shows only the schedule's name and a catalogue text. Routing items to the principal
     or to an admin is open question 1.
8. **Where it is built.**
   - **Kernel.**
     - `ScheduleRunState` is the fold of `schedule.run-recorded`. It gains `LastScheduleVersion` and `RefusedSince`.
     - The `SchedulerModule` registers the list index `schedule.open-refusals` over the run states. It lists a state
       once while its latest outcome is Refused and its first stored error is not `approval.rejected`: partition the
       company, sort key `RefusedSince` (else the last occurrence).
     - The index is written in the commit transaction, built from the stored states at the first start (ADR 0015) and
       rebuilt with them, so schedules that are already refused show at once.
   - **The schedule's side is read, not folded.** Whether the schedule is enabled, and its version, are read from the
     schedule record when the queue is read. Schedule saves are record versions, which the asynchronous event log does
     not carry; that is why #747 had to add `contract.billing-refusal-cleared`. A list index plus one record read per
     listed schedule needs no new event.
   - **The source.** `ScheduleQueueSource : IQueueSource` in NewDay.Contracts.
     - It pages the index for the scope's company (at most 5000 entries, as the schedule list).
     - It reads each listed schedule's record and keeps the open ones (decision 5): enabled, and the record row's
       `StateRow.Version` equal to the run state's `LastScheduleVersion` (the stamp the handler took with
       `GetWithVersion`), or no stamp.
     - It titles them with `ErrorTexts` (decision 9). It only reads.
     - `NewDayHost` registers it, next to the `ScheduleWorker` (the host's scheduling setup).
   - **No lag.** A refusal shows in the queue as soon as it commits; there is no read-model projector to wait for.
9. **One catalogue text filler.** `ErrorTexts` gives a code's English text filled from args. It becomes a public
   class of NewDay.Contracts, built with `ErrorTexts.For(ModuleCatalog catalog)` from the same code assemblies the
   contract generator passes to `MessageCatalog.Build` for the UI metadata's `messages`, so the queue and the screens
   read one catalogue.
   - `{name}` and `{name:kind}` take the arg's raw invariant value, whatever the kind: a date as `yyyy-MM-dd`, a
     number or amount with a dot, a command or scope as its contract name.
   - An optional part `[…]` is shown only when it has all its args; a missing arg fills as empty text.
   - A code without a text gives the code itself.
   - #747 has an internal copy in the contracts module; replacing it is #757 (8.6).
10. **Module items and schedule items describe different refusals.**
    - **No refusal has two items.** A module that refuses one record but lets the occurrence succeed (contract billing,
      #747) raises its own item, and the occurrence is Succeeded: no schedule item. A schedule item exists only when the
      occurrence as a whole was Refused, and then the module recorded nothing for it (#747 C58, C63, C66, C67).
    - **Both can be open at once, about different things.** For example: a contract's open refusal from an earlier run,
      and today's whole run refused because the period is closed. Neither wins: they say different things and close on
      different events. Nothing suppresses the schedule item, and no module can hide it.
    - **The rule for modules:** refuse the occurrence only for what stops the whole run (#747 decision 1.6 does this).
11. **Agents.**
    - **The queue.** MCP `get_queue` shows the item, equal to REST's for the same caller (mcp-parity MP16).
    - **What an agent sees of a refusal is built from codes and args only:**
      - the item's title (catalogue text, args and the schedule's name, which is company text) and its command;
      - on the schedule's record and its runs, the stored errors.
    - **Never a message.** No agent gets a stored message, old or new (decision 3).
    - **Known limit:** an arg can carry free or outside text, and `StoredError` keeps no outside-text marker. Two
      shipped examples: the number of a received e-invoice in `e-invoice.not-posted` (arg `number`), and the free-text
      arg `problem` of `kernel.rule-result-invalid`, which a rule provider's answer fills. The first is not a
      scheduled refusal; the second can be, when a scheduled step's rule provider answers badly, and then the queue
      title carries its text to an agent. If that matters, `StoredError` gains a marker (8.6).
12. **An archived company.**
    - **Reads do not change** (company-archive CA27): an item that is open when the company is archived stays in its
      queue.
    - **Nothing runs.** No occurrence runs or is recorded while the company is archived (CA33, CA37a), so no item opens
      or closes. The item's command is refused `company.archived`.
    - **After unarchiving,** the next occurrence decides.
13. **Erasure, honestly.**
    - **New records name nobody.** Records stored after this change hold no message, so there is nothing in them for
      an erasure to reach.
    - **Old records keep their messages.** They are in five places: the event, the audit record of its
      `schedule.record-run`, that command's `command_log` row (the stored command, kept for idempotency), the run row
      and the run state.
      - They are not `[PersonalData]`. An erasure does not make them beyond use, and an export does not list them.
      - They are in backups.
      - People who can read the schedule's runs see them on REST and on the web; agents do not (decision 3).
    - **This increment does not remove them,** because that would mean rewriting immutable events (design rule 4).
    - **Classification.** `ScheduleRunError.Message` and `.Suggestion` are classified `[UnattributedPersonalData]`
      and `[UntrustedText]` (decision 3). The personal-data spec's Known limits gain this case (8.7).
    - **The rest is open question 2.**

### 8.2 Signatures

These are for the test author. The names are binding, and members are listed in order.

- `StoredError(string Code, string? Field, string? Rule, IReadOnlyDictionary<string, string>? Args, string?
  SuggestedCommand)` in `NewDay.Kernel` (Kernel.Abstractions), with `static StoredError Of(TypedError error)`. Args are
  sorted ordinally, as on `TypedError`. Labels "Error" / "Viga". Its members are labelled:
  - Code: "Code" / "Kood";
  - Field: "Field" / "Väli";
  - Rule: "Rule" / "Reegel";
  - Args: "Arguments" / "Argumendid";
  - SuggestedCommand: "Suggested command" / "Soovitatud käsk".
- `ScheduleRunError(string Code, string? Field = null, string? Rule = null, IReadOnlyDictionary<string, string>? Args =
  null, string? SuggestedCommand = null, string? Message = null, SuggestedCommand? Suggestion = null)`.
  - `static ScheduleRunError Of(TypedError error)` fills the first five members.
  - `StoredError Stored` gives `SuggestedCommand ?? Suggestion?.Command` as the suggested command.
  - `Message` and `Suggestion` are set only in records stored before this change. They are left out of the JSON while
    null. Each is classified `[UnattributedPersonalData("the message of an occurrence refused before #741: it may
    name a party")]` and `[UntrustedText("stored before #741; may name a party or quote a remote answer")]`.
  - Every member except `Code` is optional, so both shapes read.
  - `StoredError` and `ScheduleRunError` have content equality (decision 1).
- Error code `schedule.error-not-stored-as-code` (`ScheduleErrorCodes.ErrorNotStoredAsCode`), rule
  `errors-stored-as-codes`.
- `RecordScheduleRun(Guid CommandId, string Code, DateTimeOffset Occurrence, ScheduleRunOutcome Outcome, Guid? PlanId,
  IReadOnlyList<ScheduleRunError> Errors, int Count = 1, DateTimeOffset? Through = null)`.
- `ScheduleRunRecorded(string Code, DateTimeOffset Occurrence, ScheduleRunOutcome Outcome, Guid? PlanId,
  IReadOnlyList<ScheduleRunError> Errors, int Count = 1, DateTimeOffset? Through = null, long? ScheduleVersion = null)`.
  `ScheduleVersion` is the version of the schedule record the handler read; it is left out of the JSON while null.
- `ScheduleRunState(string Code, DateTimeOffset LastOccurrence, ScheduleRunOutcome LastOutcome, Guid? LastPlanId,
  IReadOnlyList<ScheduleRunError> LastErrors, long Recorded, IReadOnlyList<AwaitingRun>? Awaiting = null, long?
  LastScheduleVersion = null, DateTimeOffset? RefusedSince = null)`.
- `ScheduleView` gains a last member, `IReadOnlyList<StoredError>? LastStoredErrors` ("Last errors" / "Viimased vead").
  `LastErrors` is relabelled "Last error text" / "Viimaste vigade tekst" and becomes `[UntrustedText]`.
- `ScheduleRunRow` gains a last member, `IReadOnlyList<StoredError>? StoredErrors` ("Errors" / "Vead", not a column).
  `Errors` is relabelled "Error text" / "Vigade tekst" and becomes `[UntrustedText]`.
- `ScheduleReadNames.OpenRefusals` = `schedule.open-refusals`, the list index.
- `ScheduleQueueSource(ErrorTexts texts) : IQueueSource` (NewDay.Contracts), registered by `NewDayHost`.
- `public sealed class ErrorTexts` (NewDay.Contracts): `static ErrorTexts For(ModuleCatalog catalog)` and `string
  Fill(string code, IReadOnlyDictionary<string, string>? args)` (decision 9).
- `ScheduleRunReport.Errors` stays `IReadOnlyList<TypedError>`: the runner returns it in memory and never stores it.

**Givens of 8.3–8.4.** As in §1–2, plus:
- Person **P** saves every schedule, with the scopes its steps need.
- **`ecb-rates`**, named "ECB exchange rates", is X59's schedule (`currency.import-rates` `{"source":"ECB"}`, `0 17-22 *
  * 1-5` `Europe/Berlin`). The feed is a local fake (X58), and "the 503" means the feed answers 503 at an occurrence.
- **`bill-ct-m`**, named "Bill CT-M", runs `contract.run-billing` `{"contractCode":"CT-M"}` daily at `0 6 * * *`
  `Europe/Tallinn` (04:00Z in November).
  - CT-M is a contract for private customer **M** "Mari Maasikas", a natural person as in personal-data PD46. It is
    monthly in advance from 1 Nov, 1 × 10.00.
  - M was blocked after CT-M was saved.
  - Its run is refused at the invoice step with `customer.blocked` (`customerId`, rule `customer-not-blocked`, no
    args). The suggestion is `customer.update`, because P is a person. The step's message is *Customer Mari Maasikas is
    blocked: no new invoices.*
- Tue 10 Nov 2026 16:00Z is an `ecb-rates` occurrence (17:00 Berlin).

### 8.3 What is stored and read

| # | Given | When | Then |
| --- | --- | --- | --- |
| X75 | `ecb-rates`, version 1 | The 503 on Tue 10 Nov; tick at 16:00:30 | `schedule.record-run` Refused commits as `scheduler`, with errors [{`currency.source-unavailable`, `steps[0].arguments.source`, `source-available`, no args, no suggested command}] and no `message` or `suggestion` member. `schedule.run-recorded` has the same errors and `scheduleVersion` 1. Neither the event nor the audit record holds the input's message text. The run row: outcome `refused`, `errors` text `currency.source-unavailable (steps[0].arguments.source)`, `storedErrors` as the event's. Simulating the same `schedule.record-run` returns the same event and writes nothing |
| X76 | `ecb-rates` | In process, `schedule.record-run` Refused for Wed 16:00Z whose error has a `message`, or a `suggestion` | Refused `schedule.error-not-stored-as-code` (`errors[0]`, rule `errors-stored-as-codes`); nothing written. The same record with `ScheduleRunError.Of` errors is accepted |
| X77 | A schedule whose input skips (MRP79b); one awaiting approval that is rejected `suspicious` (policy-engine decision 14); X75's schedule after the feed recovers | Their ticks | Skipped: one stored error `planning.nothing-to-save` (`scope`), no message. Rejected: Refused with one stored error `approval.rejected`, args {`reason` `suspicious`}, no message. Succeeded and Missed: no errors. Every record has `scheduleVersion` |
| X78 | `bill-ct-m`'s run stream ends with a `schedule.run-recorded` stored before this change: Refused Wed 11 Nov 04:00Z, errors [{`customer.blocked`, message *Customer Mari Maasikas is blocked: no new invoices.*, `customerId`, `customer-not-blocked`, suggestion {`customer.update`, "Unblock the customer if new invoices are allowed again."}}], no `scheduleVersion`; its audit record, `command_log` row, run state and run row as the old kernel wrote them (PostgreSQL, the old rows inserted as stored) | (a) Start the kernel, with no rebuild (as a deploy); read the event, `schedule` `bill-ct-m` and `schedule.run-list` as P on REST. (b) Then `RebuildProjectionsAsync` and read again | (a) The event, `audit_record` and `command_log` rows are byte for byte unchanged, and the event reads with that message and suggestion. `lastStoredErrors` [{`customer.blocked`, `customerId`, `customer-not-blocked`, no args, `customer.update`}], read from the state. `lastErrors` reads as before: `customer.blocked (customerId): Customer Mari Maasikas is blocked: no new invoices.` The old run row has no `storedErrors`. (b) The rebuilt run state equals the stored one; the rebuilt run row keeps its `errors` text and gains `storedErrors` equal to `lastStoredErrors`. Old error with code `toy.retired-code`, which no installed module declares: its stored error keeps the code, and P on the web sees the stored message (E18) |
| X79 | X75 and X78 (a) and (b) | As P over MCP and as an agent acting for P: `get_record` `schedule` `ecb-rates` and `bill-ct-m`; `query` `schedule.run-list`; `get_history` of `bill-ct-m`'s run stream (`schedule-run`); `query` `activity.list` and `explain` of the old `schedule.record-run` audit record | `lastErrors`, each row's `errors`, and each error's `message` and `suggestion` in the history and the audit record's command are null and listed in `redacted`. `lastStoredErrors` is given for both schedules; `storedErrors` on X75's row and on the old row after the rebuild (b), none on the old row before it (a). Codes, fields, rules, args and command names are given. No answer contains "Mari Maasikas", the suggestion's reason or the input's message |
| X80 | X78; M's balance is zero and nothing was ever posted for M (CT-M was never billed) | `person-data.erase` M by a person with `identity.admin` and a recent sign-in; then read as in X78; the next `bill-ct-m` occurrence | The erasure is accepted, and M's keys are shredded. The old event, the audit record of its `schedule.record-run`, that command's `command_log` row, the run row and the run state still hold *Mari Maasikas* in plaintext. P on REST still reads it in `lastErrors` and the run's `errors` text. `person-data.export` of M, run before the erasure, listed none of these. The next occurrence is Refused, and its stored errors hold none of M's sealed texts (compared as in X89) |

### 8.4 The queue item

| # | Given | When | Then |
| --- | --- | --- | --- |
| X81 | X75 | `GET /queue` as P; MCP `get_queue` as P and as an agent acting for P | One item, `schedule:ecb-rates`: title exactly *Schedule ECB exchange rates did not run: The exchange rate source could not be read. Try again later.*, command `schedule.update` (the error suggests nothing), actor (`system`, "Scheduler"), created at 2026-11-10T16:00Z, status `waiting`. The three answers are equal. Before X75 the queue had no `schedule:` item |
| X82 | X81 | (a) The next occurrence, Tue 17:00Z (18:00 Berlin), meets the 503 too; (b) the feed answers again, and the next occurrence is Succeeded (X59) | (a) Still one item, created at 2026-11-10T16:00Z (the streak's first refusal). (b) The item is gone; nobody acted |
| X83 | `ecb-rates` | (a) Skipped occurrence; (b) Refused, then a Skipped occurrence; (c) an occurrence awaiting approval as the latest; (d) that approval is rejected and recorded Refused (`approval.rejected`) as the latest; (e) Missed then Refused in one tick (the worker was down) | (a) No item. (b) The item is gone after the Skipped one. (c) No `schedule:` item; the approval is its own item. (d) No item. (e) One item, created at the Refused occurrence |
| X84 | X81 (version 1) | Wed 10:00 `schedule.pause`; `schedule.pause` again; Thu 10:00 `schedule.resume` by P; the 503 at the Thu 12 Nov 16:00Z occurrence. Separately, from X81: `schedule.update` (new name "ECB rates") and no pause | After the pause the item is gone. The second pause saves nothing. After the resume (version 3) there is still no item until Thu's refusal, which opens a new one created at 2026-11-12T16:00Z. After the update (version 2) the item is gone, and the next refusal opens one titled *Schedule ECB rates did not run: …* |
| X85 | X81; `bill-ct-m` refused at Wed 11 Nov 04:00Z; company B has a refused schedule too | `GET /queue` as P in A; then M is unblocked and Thu's `bill-ct-m` occurrence is Succeeded | Two items, newest first: `schedule:bill-ct-m` (*Schedule Bill CT-M did not run: The customer is blocked.*, command `customer.update`, created at 2026-11-11T04:00Z), then `schedule:ecb-rates`. B's item is not listed. After Thu only `schedule:ecb-rates` is left |
| X86 | X78 (an old record, no stamp); `bill-ct-m` enabled | `GET /queue` as P and MCP `get_queue` as an agent; then `schedule.update` `bill-ct-m`; also the variant whose old error is `toy.retired-code` | One item `schedule:bill-ct-m`, title *Schedule Bill CT-M did not run: The customer is blocked.* (from the catalogue, never the stored message), command `customer.update`, created at 2026-11-11T04:00Z. After the update it is still there (an unstamped record cannot tell a later save from an earlier one; decisions 5 and 8), and a pause closes it; the next occurrence decides otherwise (amended 14 Dec 2026, #740) The variant's title is *Schedule Bill CT-M did not run: toy.retired-code*, with command `customer.update` from its old suggestion |
| X87 | X85 (two items) in company A | `company.archive` A; ticks Thu and Fri; read the queue; run the item's `customer.update`; `company.unarchive` A on Sat; M unblocked; Sun's `bill-ct-m` occurrence | While archived, the queue is unchanged (both items), nothing is recorded (CA33), and `customer.update` is refused `company.archived`. After the unarchive Sun's occurrence is Succeeded and `schedule:bill-ct-m` is gone. `schedule:ecb-rates` stays until its next occurrence decides |
| X88 | A test skipped until #747 merges, naming #747: its givens (contracts §9) and the daily `contract-billing` schedule (arguments `{}`, named "Contract billing") | (a) C50; (b) C58 with 12 contracts; (c) C50, then C67's closed November for the 2 Nov run; (d) C58's variant with 9 contracts, run 1 Nov (9 contract items); then 3 more contracts CT-E10…CT-E12 for E, due from 2 Nov, so the 2 Nov run checks 12, all refused: systemic (contracts decision 1.6) | (a) Only `contract-billing:CT-8`; the occurrence is Succeeded; no `schedule:` item. (b) Only `schedule:contract-billing`: title *Schedule Contract billing did not run: The customer is blocked.*, command `customer.update`; no contract item. (c) Both, `contract-billing:CT-8` and `schedule:contract-billing` (the `period.closed` text filled from its args, command the error's suggestion). Neither hides the other. (d) The 9 contract items stay open and `schedule:contract-billing` opens too: ten items about the same cause (E blocked), as decision 10 allows. After E is unblocked, the next occurrence bills all 12: it is Succeeded, so `schedule:contract-billing` closes, and the 9 contract items close as in C69 |

### 8.5 Invariants (property-tested)

| # | Invariant | How it is tested |
| --- | --- | --- |
| X89 | Nothing the scheduler stores from now on holds a message, a suggestion reason or a person's text | `PdModule` (personal-data) persons; random refused occurrences whose errors carry messages and reasons naming them, plus Skipped and rejected ones. No new `schedule.run-recorded`, `schedule.record-run` audit record, run state, run row or index entry contains a message, a reason, or any of the persons' sealed texts. Each record's errors equal `ScheduleRunError.Of` of the refusal's errors, in order (content equality, decision 1) |
| X90 | A schedule has exactly one queue item while its refusal is open (decision 5), and none otherwise | Random sequences of occurrences (every outcome), approvals approved and rejected, pauses, resumes and updates. After each step the queue has a `schedule:{code}` item exactly for the open ones. Its created-at is the streak's first refused occurrence, and its command is the first error's suggestion or `schedule.update` |
| X91 | Old records are read as they are | Old-shape rows (events, audit records and `command_log` rows, with messages and suggestions) mixed with new ones. The bytes of those rows never change. Replay rebuilds identical states and index entries; rebuilt run rows equal the stored ones except that old rows gain `storedErrors`. `Stored` of an old error equals `StoredError.Of` of the typed error it was written from (content equality, decision 1) |
| X92 | Simulate equals commit; the queue writes nothing | `schedule.record-run` simulated and executed in every scenario gives the same events. Reading the queue changes no stream, row or index |

### 8.6 Follow-ups

- **#757: #747's types.** After #747 merges, `BillingError` and `ContractBillingErrorView` become `StoredError`, and
  #747's internal `ErrorTexts` becomes the shared one (decision 9). The JSON names are the same, so stored
  `contract.billing-refused` events read unchanged. #747 is not changed by this increment.
- **#755: follow-up A.** Store codes only for module-built messages: `period.closed` warnings, and document render
  failures (decision 4).
- **#756: follow-up B.** A remedy for stored outside texts: e-mail and e-invoice failures, e-invoice problems, and VAT
  filing problems (decision 4).
- **#748's rendering.** The web shows each stored error as its catalogue text and next step, on the schedule record
  and the run list too.
- **An outside-text marker.** `StoredError` gains one if a scheduled refusal ever carries outside text in an arg
  (decision 11).
- **Per-person queues.** An assignee or routing for queue items (open question 1).

### 8.7 Changes to approved text

Each needs `villem-approved` with this section.

- **This spec.**
  - §2: the amendment note on how a refused occurrence's errors are stored.
  - X63: the amendment note on stored errors and the text members.
  - No scenario's outcome changes. X14, X15, X20, X21, X27, X55, X58 and X59 name codes and fields, which are still
    stored.
- **Approved tests.** These change with the implementation. Each change is type-only: a `new TypedError(…)` passed
  to `RecordScheduleRun`, or a stored error read as `TypedError`, becomes `ScheduleRunError.Of(…)` or
  `ScheduleRunError`. No asserted outcome changes.
  - `tests/NewDay.Kernel.Tests/Scheduling/ScheduleReviewTests.cs`, `X65_the_unfiltered_run_list_…` (lines 120–123).
  - `tests/NewDay.Kernel.Tests/Scheduling/SchedulerSurfaceTests.cs`, `X65_with_more_than_5000_runs_…` (139–144).
  - `tests/NewDay.Kernel.Tests/Scheduling/CompanyArchiveScheduleTests.cs`, `RecordRun` (CA37a, line 134).
  - `tests/NewDay.Kernel.Tests/Scheduling/InternalCommandScheduleTests.cs`, `AssertInternalRule` (96, 101).
  - `tests/NewDay.Host.Tests/Identity/SchemaFourUpgradeTests.cs` (line 60).
  - `tests/NewDay.Kernel.Tests/Scheduling/SchedulingKit.cs`, `Runs()`.
  Tests that read codes, fields and args of stored runs keep passing.
- **The redaction architecture test (AR3, `tests/NewDay.Architecture.Tests/ReadTrustTests.cs` lines 270–302).** Once
  `ScheduleRunError.Message` and `.Suggestion` are stored `[UntrustedText]` members of Kernel.Abstractions, AR3
  requires every read member of that assembly named `Message` or `Suggestion` that a read root reaches to carry a
  member-level class: `[UntrustedText]` or `[AgentVisible]` with a reason. For example `TypedError.Suggestion` (and
  `TypedError.Message`, which has one already) wherever a read root reaches it. The implementation classifies them; no
  test changes for this.
- **Other specs, with the implementation.**
  - planning.md, "Changes to other specs", Kernel scheduler: "the reason in the run's `Errors` list" becomes a stored
    error.
  - personal-data.md, Known limits: messages of occurrences refused before this change stay in plaintext in five
    places (the event, the audit record, the `command_log` row, the run row and the run state), beyond erasure and
    export (decision 13).
- **Other documents, with the implementation.**
  - `docs/system/components/Kernel.Abstractions.md`: `StoredError`, `ScheduleRunError`, the new error code.
  - `Kernel.md`: the record-run guard, the stamp, the `RefusedSince` fold and the list index.
  - `Contracts.md`: `ScheduleQueueSource` and `ErrorTexts`.
  - `Host.md`: `NewDayHost` registers `ScheduleQueueSource`.
  - The generated reference.

### 8.8 Open questions for Villem (choices made)

1. **Who sees the item.** Every reader of the company's queue (decision 7). The alternative is to route it to the
   schedule's principal or to `setup.admin`, once the queue has per-person views. Recommendation: keep it
   company-wide now.
2. **Old messages stay** (decision 13). They are immutable, readable by people, hidden from agents, and beyond the
   reach of erasure. The only way to remove them is an operator-run, logged redaction outside the command path, which
   breaks "events are immutable". Recommendation: accept, and list it as a known limit.
3. **A save closes the item** (decision 5). The issue named only a later success and a pause. Recommendation: also
   an update or a resume, so a person who changed the schedule is not shown the old refusal.
4. **No item for a rejected approval** (decision 5). A person made the decision. Recommendation: keep.

### 8.9 Clarifications made in the implementation (14 Dec 2026)

- **Streak and stamp (decision 6).** Every record stamps `LastScheduleVersion`, except a late-resolved one. A Refused record continues the streak only when its stamp equals the stamp of the streak's first refusal; otherwise it starts a new streak (`RefusedSince` = its occurrence). Missed keeps the streak at that stamp; under another stamp (the schedule was saved since) it ends it, as the next refusal would start a new one anyway.
- **Old records open no streak (decisions 2 and 6).** A record stored before #740 has no stamp, so it neither starts nor continues a streak and the fold keeps `RefusedSince` null: replay and `RebuildProjectionsAsync` then give the state the old kernel stored (X78 (b)), and its item is created at `LastOccurrence` (decision 6's fallback).
- **The index (decision 8).** `schedule.open-refusals` is partitioned by `ListKeys.Company(company)`.
- **`storedErrors` is not a column.** `ScheduleRunRow.StoredErrors` carries `[Hidden]`; run rows have no record view of their own, so it only keeps the field off list columns.
- **X79.** It covers `get_history` and `activity.list`; "explain of the old `schedule.record-run` audit record" is dropped, since MCP explain targets cannot reach audit records. For `activity.list` it suffices that no message or reason text appears.
- **Registration (decision 8).** `NewDayHost` registers `ScheduleQueueSource` only on hosts with a database, next to the `ScheduleWorker`, and only when the module catalogue holds the list index `schedule.open-refusals` (SchedulerModule is installed); elsewhere `GET /queue` and `get_queue` answer without schedule items. The source also gives no items when a read's services hold a catalogue without that index.
- **After deploy (decision 6).** When a new refusal follows a refusal stored before #740 (no stamp), the new record starts the streak, so the schedule's item stays listed but its created-at moves forward once, from the old record's occurrence to the new one.
- **Title without errors (decision 7).** A Refused record with no errors gives the title `Schedule {name} did not run.` and the command `schedule.update`.
- **Reads (decision 8).** For up to 8 listed schedules the source reads each schedule record; for more it reads the company's schedules once (at most 5000) and joins them in memory.

### 8.10 Erratum, 23 Dec 2026 (#958)

To a person without the right to the commands about access and personal data ([identity](identity.md), I61), the history of runs
stored before #741 shows an error about these (code `identity.*` or `personal-data.*`) as its stored error (decision 1), and the
run list and the schedule's `lastErrors` leave out a text that holds one. Every other error, and every run stored since, reads as
decisions 2, 3 and 13 say, and no stored byte changes.

### 8.11 Erratum, 23 Dec 2026 (#1042)

**A schedule's step is read as strictly as a command over REST and MCP** (§1), when the schedule is saved and when the step is
due.

- **A member the command requires is given**, also one that may be null: it is then given as null. The refusal is the one of X8
  (`schedule.step-invalid`). A member that the step's scheduled input fills may still be missing.
- **What the scheduled input fills may still be given**, also a member only the server fills, such as `refused` of
  `contract.run-billing` ([contracts](../slice-4/contracts.md) C60). The input writes over it at every occurrence, and what the
  step says of a member only the server fills is never sent. Where no such input is there at a run, its members are like any
  other: the occurrence is refused with the name of the member that is missing, or that only the server fills.
- **Everything else that is not the command's JSON** is refused `schedule.invalid-arguments`, with the member as field. The rule
  is the one REST and MCP give for a member only the server fills (`server-filled`) and for a number with more decimals than its
  member takes (`scale`), and `arguments-read-as-command` otherwise, as before. For a name in another casing the refusal gives
  the name it must have, unless that is there too or only the server fills it.
- **A step saved before this erratum is held to the same.** One that does not read so is refused when it is due, like any refused
  occurrence (§8.4), until the schedule is saved with arguments that do. A run stores no message (8.1), so the args of both
  errors name the command and the member, or the members it misses, and the work queue's item says which schedule did not run and
  what to correct in it. A member the command does not have is named by the field alone.

| # | Given | When | Then |
| --- | --- | --- | --- |
| X93 | A command with an amount, an enum, lines and a member the server fills, and one with a required member that may be null; arguments that REST and MCP refuse as their input, and arguments that they take | `schedule.create` and `schedule.update`, simulated and executed · a tick over a schedule that holds such arguments already, and then the work queue | Refused as above and nothing saved · the run is recorded Refused with the same error, and the command does not run; the queue's item names the schedule, the command and the member. Arguments that REST and MCP take are saved, and the step runs as the command they would read. What the step's scheduled input fills is saved too, and the command runs with what the input wrote; without the input the run is refused with the member's name |
