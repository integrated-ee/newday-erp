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
(no default, not nullable) except `commandId` and the members its scheduled input fills (`currency.import-rates`:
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
system actor `scheduler`. When several occurrences are due at once, the latest runs and **all the earlier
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
| X63 | X62 | Open `ecb-rates` | Steps, recurrence, enabled, runs as, last run and errors; related list of runs (`schedule.run-list`, newest first); actions Pause (when enabled) and Resume (when paused) |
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
