# Company time zone: "today", schedules and dates use the company's zone (#225)

**Goal.** A company has an IANA time zone (e.g. `Europe/Tallinn`). Every "today" the system works out for a
company — the web app's date shortcut `t` and `$today` defaults, the read side's "as of today" (`ReadScope.Today`),
the default zone of a new schedule — is the date in the company's zone, never the server clock's zone and never the
browser's (the browser's only as a visible fallback while a company has no zone). Around midnight this decides the
posting date and the VAT date, so it is tested at 23:30 UTC.

**Status.** Draft by the #225 test author, 1 Dec 2026 (night 2). Agents build from it; Villem reviews afterwards.

**Issues.** #225 (raised by Villem, 10 Nov; interim choice in #221/#222: `t` uses `company.timeZone` when present,
otherwise the browser's zone). Note on #225 from #258: `ReadScope.Today` is set by the REST read endpoints from the
host's `TimeProvider` as the UTC date; set it from the company's zone there, nothing in finance changes.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events or a typed
error (`code`, field). Every command scenario is also simulated: the simulation returns what execute writes and
writes nothing (design rule 3).

## Model

- **The zone is data on the company** (`CompanyState.TimeZone`, `string?`, an IANA id). The core knows no zone of
  any country (design rule 8): the localization pack proposes the default through the finance slot
  `company.default-time-zone` (`CompanyTimeZones.CountryDefault`, request `CompanyTimeZoneDefaultRequest(Country)`,
  chained, initial `null`). The Estonian pack answers `Europe/Tallinn` for country `EE`; nothing else changes in the
  pack, so the Estonian pack content and its version stay as they are (open question 2).
- **Set at creation.** `company.create` takes an optional `timeZone`. A finance defaulter fills an omitted or blank
  zone from the slot for the company's country; when no pack answers, the company has no zone (`null`). The handler
  stays pure: the zone is in the command when it runs.
- **Changed with a versioned command.** `company.set-time-zone` (`SetCompanyTimeZone(CommandId, TimeZone,
  ExpectedVersion?)`) in the company's own context emits `company.time-zone-changed`
  (`CompanyTimeZoneChanged(CompanyId, TimeZone, PreviousTimeZone)`); the company's version goes up by one, so the
  change is in the company's History (`GET /history/finance.company/{companyId}`) with the field `timeZone` before
  and after.
- **Valid zone.** An IANA id the runtime's time zone database knows (`TimeZoneInfo.TryFindSystemTimeZoneById` with
  `HasIanaId`), the same rule the scheduler uses for `recurrence.timeZone`: `Europe/Tallinn`, `UTC`, `Etc/GMT-2`
  are valid; `Mars/Olympus`, a Windows id such as `FLE Standard Time`, an offset such as `+02:00` are not. Error
  `company.time-zone-invalid` on `timeZone`, rule `iana-time-zone`. The id is stored as given (open question 3).
- **One kernel-level answer.** `CompanyTime` in `NewDay.Kernel.Abstractions`:
  - `CompanyTime.Zone`: the chained slot `company.time-zone` (request `CompanyTimeZoneRequest(CompanyId)`, initial
    `null`). Finance answers it from the company's state, so kernel parts (the scheduler) and other modules learn the
    company's zone without depending on finance.
  - `CompanyTime.Today(DateTimeOffset now, string? timeZone)`: the calendar date of `now` in the zone; with no zone,
    a blank one or one the runtime does not know, the **UTC** date (`CompanyTime.FallbackTimeZone` = `UTC`).
  - `CompanyTime.IsTimeZone(string? id)`: the validity rule above.
- **Read side.** The REST read endpoints set `ReadScope.Today = CompanyTime.Today(clock.GetUtcNow(), company's
  zone)` per read, from the host's `TimeProvider`; the zone is read at that read (a change applies to the next read).
  Tenant-level reads (no company) use UTC. Handlers never read a clock: a command that needs a date has it in its
  payload (the UI, agents and the scheduler fill it from the company's today).
- **Metadata.** `GET /companies` lists `timeZone` per company (`null` when the company has none), and the
  `company.list` query row has it too. The web app's session company carries it.
- **Web.** Every "today" in a form — the shortcuts `t`, `+n`, `-n`, a designed view's `$today` default and a record
  action's `$today` prefill — is
  `todayInTimeZone(company.timeZone)`. A company without a zone falls back to the browser's zone, and a form with a
  date field then shows a note (`role="note"`), message `form.timeZoneFallback`:
  en "Today is your browser's date ({zone}) because the company has no time zone. Set it with Set company time
  zone.", et "Täna on sinu brauseri kuupäev ({zone}), sest ettevõttel pole ajavööndit. Määra see käsuga Määra
  ettevõtte ajavöönd." `{zone}` is the browser's IANA zone.
- **Schedules.** `recurrence.timeZone` becomes optional. On `schedule.create` and `schedule.update` a kernel
  defaulter fills an omitted or blank zone with the company's (`CompanyTime.Zone`); the schedule stores the zone it
  got, so a later change of the company's zone does not move existing schedules (open question 7). With no company
  zone the save is refused as before: `schedule.invalid-time-zone` on `recurrence.timeZone`.

## 1. Setting the zone at creation

| # | Given | When | Then |
| --- | --- | --- | --- |
| Z1 | — | `company.create` country `XX`, `timeZone` `Europe/Helsinki` | `company.created` with `timeZone` `Europe/Helsinki`; company version 1 with that zone |
| Z2 | A pack answers the default slot for the country (Estonian pack: `EE` → `Europe/Tallinn`) | `company.create` country `EE`, no `timeZone` (omitted, `""` or blanks) | `company.created` with `timeZone` `Europe/Tallinn`; the simulation shows the same; also when identity creates the company at tenant level |
| Z3 | Same | `company.create` country `EE`, `timeZone` `Europe/Riga` | `timeZone` `Europe/Riga`: the pack only proposes |
| Z4 | No pack answers for `XX` | `company.create` country `XX`, no `timeZone` | Accepted; `timeZone` `null` (the company works with the fallback) |
| Z5 | — | `company.create` with `timeZone` `Mars/Olympus` / `FLE Standard Time` / `+02:00` | `company.time-zone-invalid` (`timeZone`, rule `iana-time-zone`); no company |
| Z6 | The Estonian demo company plan | Run it | The demo company has `Europe/Tallinn` |

## 2. Changing the zone

| # | Given | When | Then |
| --- | --- | --- | --- |
| Z7 | Company version 1, `Europe/Tallinn` | `company.set-time-zone` `Europe/Helsinki` | `company.time-zone-changed` (`companyId`, `timeZone` `Europe/Helsinki`, `previousTimeZone` `Europe/Tallinn`); version 2 |
| Z8 | Company version 1 without a zone | `company.set-time-zone` `Europe/Tallinn` | `company.time-zone-changed` with `previousTimeZone` `null`; version 2 |
| Z9 | Company with `Europe/Tallinn` | `company.set-time-zone` `Europe/Tallinn` | Accepted, no events, version unchanged (a change of nothing saves nothing) |
| Z10 | Company | `timeZone` `Mars/Olympus` / `""` | `company.time-zone-invalid` (`timeZone`) / `company.time-zone-required` (`timeZone`); nothing changes |
| Z11 | Company version 2 | `expectedVersion` 1 / 2 | `company.version-conflict` (`expectedVersion`, rule `version-current`) / accepted |
| Z12 | No company in the context / the context's company not created | `company.set-time-zone` | `company.context-required` / `company.not-found` |
| Z13 | Z7 done over REST | `GET /history/finance.company/{companyId}` | Two changes: version 0→1 by `company.create`, 1→2 by `company.set-time-zone` with event `company.time-zone-changed` and field `timeZone` `Europe/Tallinn` → `Europe/Helsinki` |
| Z14 | Z7 committed | The same command (same id) again | A duplicate: one `company.time-zone-changed` in the log, version 2 |

## 3. Metadata

| # | Given | When | Then |
| --- | --- | --- | --- |
| Z15 | The Estonian demo company; a second company created before #225 (no zone) | `GET /companies` | Demo: `timeZone` `Europe/Tallinn`; the other: `timeZone` `null` |
| Z16 | Z15 after `company.set-time-zone` `Europe/Helsinki` on the demo | `GET /companies` | Demo: `Europe/Helsinki` |

## 4. Today on the server

| # | Given | When | Then |
| --- | --- | --- | --- |
| Z17 | — | `CompanyTime.Today` at 2026-11-09 23:30 UTC | `Europe/Tallinn` 2026-11-10; `UTC` 2026-11-09; `America/Los_Angeles` 2026-11-09; `null`, `""`, `Mars/Olympus` 2026-11-09 (UTC); summer time, the year end and 29 Feb follow the zone's offset |
| Z18 | Estonian demo company (`Europe/Tallinn`); an invoice of 434.00 posted on 2026-11-10; the host clock at 2026-11-09 23:30 UTC | `GET /records/account/1200` (balance as of today) | 434.00: it is already 10 Nov in Tallinn (the UTC date would give 0.00) |
| Z19 | The same company without a zone (created before #225) | Same read at the same instant | 0.00: the fallback is the UTC date, 9 Nov |
| Z20 | Z18, then `company.set-time-zone` `America/New_York` | Same read at the same instant | 0.00: the read uses the zone at the time of the read |
| Z26 | Z18 with an installed `company.time-zone` provider that throws | Same read | 200 with 0.00: the read falls back to the UTC date and logs a warning naming the time zone; a read never fails because of the zone. `GET /companies` still lists `Europe/Tallinn` |

## 5. Schedules

| # | Given | When | Then |
| --- | --- | --- | --- |
| Z21 | Company with `Europe/Tallinn` | `schedule.create` with no `recurrence.timeZone` (omitted or `""`) | The schedule's recurrence has `Europe/Tallinn` |
| Z22 | Same | `schedule.create` with `Europe/Berlin` | `Europe/Berlin` |
| Z23 | Company without a zone | `schedule.create` with no zone | `schedule.invalid-time-zone` (`recurrence.timeZone`) |
| Z24 | A `Europe/Berlin` schedule in a `Europe/Tallinn` company | `schedule.update` with no zone (omitted or blank) / with `UTC` | Stays `Europe/Berlin` (the schedule's own zone; the company's only when the schedule has none) / `UTC` |
| Z25 | A schedule made under Z21; then `company.set-time-zone` `Europe/Helsinki` | — | The schedule keeps `Europe/Tallinn` |

## 6. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| W1 | Session company `Europe/Tallinn`; now 2026-11-09 23:30 UTC; the browser in `America/Los_Angeles` (8 Nov evening) | Type `t` in Posting date and leave the field | 2026-11-10 is shown and sent |
| W2 | Session company `Europe/Tallinn`; now 2026-11-09 21:30 UTC (23:30 in Tallinn); browser in `Pacific/Auckland` (10 Nov) | `t` | 2026-11-09 |
| W3 | W1 | Open the designed invoice form (`postingDate: $today`) | Posting date 2026-11-10 |
| W4 | Session company without `timeZone`; browser `America/Los_Angeles`; W1's instant | Open the invoice form; type `t` | 2026-11-09 (the browser's date) and a note naming `America/Los_Angeles`; in Estonian the et text |
| W5 | Session company with a zone; or a form without a date field | Open the form | No such note |
| W6 | W1 | Open Credit on a posted invoice (record action prefilling `postingDate: $today`) | Posting date 2026-11-10 |
| W7 | Session company zone `Mars/Olympus` (one the browser's Intl does not know); W4's instant and browser | `t`; a `$today` default | The browser's date, and the W4 note naming the browser's zone (never a silent fallback) |
| W8 | Session company `Europe/Tallinn`; 23:30 UTC on 9 Nov | `company.set-time-zone` `America/New_York` commits; open the invoice form again (no reload) | The app fetched the companies again; `$today` and `t` give 2026-11-09. A refused change keeps 2026-11-10 |

## 7. Company dates in files and documents (#316)

Two places turned an instant into a date in UTC although the date belongs to the company: the e-invoice file's
date (`EInvoiceSerializeContext.FileDate`, from the send request's `CommittedAt`) and the template engine's `date`
filter on a timestamp (`render.time`). Both now use `CompanyTime.Today(instant, company's zone)`, so a company without
a zone keeps the UTC date. The instant does not change (still the request's commit time, still the render time);
only the calendar it is read in does. The zone is a snapshot of the moment the date was made (coordinator, after
review): `e-invoice.send` reads the company in its plan and records the zone on `e-invoice.send-requested`
(`TimeZone`), and the render worker records the zone it rendered in on `documents.document-rendered` (`TimeZone`, via
`documents.record-rendering`); both record `UTC` when the company has none, so null only means "recorded before
#316". Handlers stay pure (the company is state in the plan). The template engine gets the zone in
`RenderSettings.TimeZone` (`string?`, null = UTC); dates that are already dates (`DateOnly`: document, posting, VAT,
due date) print as they are in every zone, and a template may not use a timestamp of the data contract other than
`render.time` (Z42).

| # | Given | When | Then |
| --- | --- | --- | --- |
| Z30 | Demo company (`Europe/Tallinn`) with e-invoicing set up; SI-1 posted | `e-invoice.send` commits at 2026-11-09 22:30 UTC (00:30 on 10 Nov in Tallinn); the outbound worker sends | The file's date is 2026-11-10 (the UTC date would be 9 Nov); also on PostgreSQL with auto-send; a retry after a crash sends the same bytes (N25) |
| Z31 | The same company without a zone (created before #225) | Same | 2026-11-09: the UTC fallback |
| Z32 | Company created with `America/Los_Angeles` / a Tallinn company that moves to `America/Los_Angeles` after the request | `e-invoice.send` commits at 2026-11-10 05:30 UTC (21:30 on 9 Nov in Los Angeles); the worker sends | 2026-11-09, also west of UTC / 2026-11-10: the zone the company had at the request |
| Z33 | Z30's request | The worker sends at 2026-11-11 08:00 UTC (a late delivery) | Still 2026-11-10: the date of the request's commit in the zone, never the worker's clock |
| Z34 | A template printing `{{ render.time \| date }}`; render time 2026-11-09 22:30 UTC | Render with zone `Europe/Tallinn` / none, `""` or `Mars/Olympus` / `America/Los_Angeles` at 2026-11-10 05:30 UTC | en `10 Nov 2026`, et `10.11.2026` / `9 Nov 2026` (UTC) / `9 Nov 2026`; summer time follows the zone (2026-06-30 21:30 UTC in Tallinn is `1 Jul 2026`) |
| Z35 | V1's model (document date 5 Nov, due date 19 Nov) | Render `document.document_date` and `document.due_date` with `date` in `Europe/Tallinn`, `America/Los_Angeles`, `Pacific/Kiritimati` (UTC+14), `Etc/GMT+12` (UTC-12) | `5 Nov 2026` and `19 Nov 2026` in every zone: a date is never shifted by a zone |
| Z36 | Demo company with its own activated template printing `render.time \| date` and the document date; SI-1 (5 Nov) posted at 2026-11-09 22:30 UTC | The render worker renders SI-1 | The HTML sent to the PDF renderer shows `10.11.2026` (printed) and `05.11.2026` (dated); for a company without a zone `09.11.2026` and `05.11.2026` |
| Z37 | Company in `America/New_York`; SI-1 (5 Nov) posted at 2026-11-05 14:00 UTC and never rendered | Preview with the company template (no render time given) | Printed `05.11.2026`: the fallback render time is not shifted to 4 Nov by the zone |
| Z38 | Demo company; SI-1 | Preview with render time 2026-11-09 22:30 UTC | Printed `10.11.2026` |
| Z39 | Z18 | Read; `company.set-time-zone` `America/New_York`; read; `company.set-time-zone` `Europe/Tallinn`; read (same instant) | 434.00, 0.00, 434.00: a per-request zone cache (keyed by company and the company record's version) never serves a stale zone |
| Z40 | Demo company / created in `America/Los_Angeles` / without a zone | `e-invoice.send` (executed and simulated) | `e-invoice.send-requested` with `timeZone` `Europe/Tallinn` / `America/Los_Angeles` / `UTC`; the simulation shows the same event and writes nothing. Z30's first delivery crashes after the channel took the message, then `company.set-time-zone` `America/Los_Angeles`: the retry sends identical bytes (2026-11-10). A request recorded before #316 (no `timeZone`) gets the UTC date, as it was serialized then |
| Z41 | Demo company; SI-1 rendered by the worker at 2026-11-09 22:30 UTC with Z36's template | Read the version; then `company.set-time-zone` `America/Los_Angeles` and preview SI-1 (no render time) | `documents.document-rendered` has `timeZone` `Europe/Tallinn` (`UTC` for a company without one); the preview of the stored version still prints `10.11.2026` (the recorded zone; Los Angeles would print `09.11.2026`). A never-rendered document's preview uses the company's current zone |
| Z42 | A document model with a `DateTimeOffset` member (directly, nested or in a list) | Check a template that uses it (`{{ document.issued_at \| date }}`, `{{ document.issued_at }}`, `{{ document.line.at }}`, in a loop) | `template.timestamp-not-allowed` (field `body`, rule the path); `render.time` and `DateOnly` fields are allowed. The shipped models (sales invoice, credit memo) have no timestamp but `render.time` |

**Audit of the other places that turn an instant into a date** (`.UtcDateTime`, `DateOnly.FromDateTime(`,
`ToString("yyyy-MM-dd")` in `src/`, 2 Dec):

| Place | Decision |
| --- | --- |
| `EInvoiceWorkers` (`FileDate` from `CommittedAt.UtcDateTime`) | The zone recorded on the request (Z30–Z33, Z40) |
| `TemplateEngine` `date` filter on `DateTimeOffset` | Company zone through `RenderSettings.TimeZone` (Z34–Z38), recorded per version (Z41); `DateOnly` values and `DateTime` stay as they are (Z35); no other timestamps in a contract (Z42) |
| `DocumentRenderWorker` preview fallback render time (document date at midnight UTC) | Must still print the document's date in the company's zone (Z37) |
| `ReadEndpoints` read-side today | Company zone since #225 (Z18–Z20, Z26); cache Z39 |
| `ReadScope.Today` default (`TimeProvider.System`, UTC date) | UTC is right: only a default for callers that do not set it; the REST endpoints always set it |
| `Recurrences` occurrence date | The schedule's own zone (Z21–Z25) |
| `Schedules` occurrence key (`yyyy-MM-dd'T'HH:mm'Z'`) | UTC is right: an instant in a stable id, not a date |
| Identity (`EntraSignIn`, `IdentityDirectory`, `IdentityRecordProjection`, `IdentityStartup`, `InvitationLinkEndpoint`, `FakeEntraServer`) | UTC is right: tenant-level, no company ("Not in this slice") |
| `DemoCompanySeed` year from the UTC clock | UTC is right: it runs before the company (and its zone) exists; only a seed on New Year's Eve could pick the other year |
| `CrmReads` `Iso(...)` | UTC is right: an ISO instant with `Z`, not a date; the browser shows it in its zone |
| E-invoice status window, inbound poll throttling, kernel commit times, schedule runner | Instants, not dates: no change |
| `ToString("yyyy-MM-dd")` on `DateOnly` (keys, tax returns, bank files, explainers, formats) | Already dates: no change |

## Invariants (property-tested)

- Simulate equals execute and writes nothing; a refused command changes nothing; replay rebuilds identical state;
  a retry of a committed command (same id) is a duplicate — over random sequences of `company.set-time-zone` with
  valid, invalid, blank and repeated zones and stale or current expected versions.
- The company's version is 1 plus the number of `company.time-zone-changed` events, and its zone is the last
  event's `timeZone` (or the created zone when there is none).
- `CompanyTime.Today(now, zone)` equals the date of `TimeZoneInfo.ConvertTime(now, zone)` for every valid zone and
  instant, and the UTC date for every invalid or missing zone; it never depends on the machine's local zone.
- A template's `{{ render.time | date }}` prints `CompanyTime.Today(render time, zone)` for every instant and zone
  (valid, missing or unknown), and a `DateOnly` field prints the same date in every zone (section 7).
- On PostgreSQL: concurrent `company.set-time-zone` with the same `expectedVersion` commit once; the others are
  refused with `company.version-conflict`. A company stored without a zone loads with `timeZone` `null` after a
  restart.

## Not in this slice

The daily digest and reports that say "today" (they do not exist yet; they take `CompanyTime.Today` when they come);
identity's invitation dates (tenant-level, no company: UTC); clearing a company's zone (set another one instead);
moving existing schedules when the company's zone changes; a zone picker widget (the field is text with the IANA id;
a lookup of zones is a UI follow-up); showing times of day in the company's zone (history timestamps stay in the
browser's zone; a template printing `render.time` without the `date` filter prints the instant as before). The
e-invoice file date and document template dates are now in section 7 (#316).

## Open questions (decided)

1. **A dedicated `company.set-time-zone`, not `company.update`.** The company has no update command yet; a narrow
   command keeps the change explicit in History and needs no decisions about the other company fields. A later
   `company.update` may take the zone too; it would emit the same event.
2. **The default is a defaulter over a provider slot, not pack content.** "The pack proposes the default" is
   implemented as the finance slot `company.default-time-zone`, answered by `Localization.EE` for `EE`. The setup
   pack's steps do not change, so the Estonian pack version does not move (no version 12 needed) and existing
   companies are not changed by re-applying the pack. Applying a pack to an existing company never sets its zone.
3. **Validation follows the scheduler's rule** (IANA id known to the runtime, `HasIanaId`); the id is stored as
   given, not normalized (ids are case-sensitive on Linux; tests use canonical ids only).
4. **Fallback for a company without a zone:** the server uses the **UTC** date (deterministic and the same on every
   host; never the server's local zone); the web app uses the browser's zone with a visible note. Existing companies
   keep working; an administrator sets the zone with `company.set-time-zone`.
5. **Blank at creation means "not given"** (the default applies); blank in `company.set-time-zone` is
   `company.time-zone-required`.
6. **Setting the same zone again saves nothing** (accepted, no event), like the other update commands.
7. **A schedule keeps its zone.** The defaulter copies the company's zone into the schedule when it is saved; the
   schedule record shows it, and a person changes it explicitly. Moving schedules silently with the company's zone
   would shift when money-moving commands run. On `schedule.update` a recurrence without a zone keeps the zone the
   schedule already has; the company's zone fills it only when the schedule has none (coordinator, after review).
8. **`CompanyTime` lives in `Kernel.Abstractions`** with the `company.time-zone` slot that finance answers, so the
   scheduler (kernel) and the read endpoints (contracts) do not depend on finance.
9. **Where the web note shows:** on forms that have a date field (where the fallback matters), not in the top bar.
10. **Changing the zone changes no stored date.** Posted documents keep their dates; only later "today" values move.
11. **How the read endpoints learn the zone** (implementer, 1 Dec). The REST read endpoints ask the kernel slot
    `CompanyTime.Zone` over committed state (`ReadSideProviders.ProvideAsync` in the kernel: the providers run on a
    view that loads each stream they read from `IStateStore` and runs them again, so they stay synchronous and pure),
    not finance's company list. Contracts keeps no dependency on finance, and a read costs one state read of the
    company, not a scan of the tenant's companies.
12. **The schedule defaulter is a kernel built-in** (implementer, 1 Dec): it is registered with the schedule handlers
    in the kernel's own module, so it applies in every catalog, with or without `SchedulerModule` installed.
13. **Read-side today never fails a read** (coordinator, after review): when the `company.time-zone` provider chain
    throws, the read uses the UTC fallback and logs a warning (Z26).
14. **The web app refreshes the zone** (coordinator, after review): after `company.set-time-zone` commits, the app
    fetches the companies again, so `t` and `$today` use the new zone without a reload (W8). A company zone the browser
    does not know falls back to the browser's date with the note shown (W7).
15. **Which zone the e-invoice file date uses** (test author, then coordinator after the #316 review, 2 Dec). The
    instant is the send request's commit time and the zone is the one the company had at the request: `e-invoice.send`
    reads the company in its plan and records it on `e-invoice.send-requested` (a snapshot, like the party snapshots of
    #262), `UTC` when the company has none. The worker serializes with the recorded zone, so a crash, a zone change and
    a retry still send identical bytes (Z40). A request recorded before #316 has no zone and keeps the UTC date it was
    serialized with then. (The first choice, the company's zone when the worker serializes, was reversed.)
16. **How the template engine learns the zone** (#316 test author, 2 Dec): `RenderSettings.TimeZone` (`string?`, last
    positional parameter, default null = UTC), filled by the render worker and the preview from the company's zone.
    The engine stays pure (no reads); `render.time` itself is still the instant, only the `date` filter reads it in
    the zone. `DateOnly` values (handed to Liquid as midnight UTC) are never converted.
17. **The read-side zone cache** (#316, from the #317 review): optional; if added it is per request and keyed by
    company and the company record's version, so Z20 and Z39 hold.
18. **How the engine tells a timestamp from a date, and the preview's fallback** (#316 implementer, 2 Dec). Liquid
    sees `DateOnly` values and timestamps as the same date-time type, so the engine hands `render.time` to Liquid as the
    same instant in the company's offset (UTC without a zone), and the `date` filter prints a value's date in its own
    offset: dates (midnight `+00:00`) never move, and `{{ render.time }}` without the filter still prints the instant in
    UTC. The preview's fallback render time for a never-rendered document is the start of its document date in the
    company's zone (the first valid time after a gap at midnight), not midnight UTC (Z37). No read-side zone cache was
    added (open question 17): a read costs one state read of the company, and Z39 holds without one.
    **Amended by the coordinator after the #316 review:** a rendered version records the zone it was rendered in
    (`DocumentRendered.TimeZone`, passed on `documents.record-rendering`; `UTC` without a company zone), and a preview of
    a rendered version renders with the recorded zone and render time, so a later zone change does not change what a
    stored version prints (Z41); only a never-rendered document's preview uses the company's current zone. A preview
    given an explicit render time is a render that did not happen (implementer, 2 Dec): it uses the company's current
    zone (Z38), whether or not a version exists; a re-render ("render again") also uses the current zone and records it. The
    `HtmlSha256` claim ("the same posted document and template version give the same value") now reads: the same posted
    document, template version, render time and time zone give the same value. A template may use no timestamp of the
    data contract except `render.time` (`template.timestamp-not-allowed`, Z42): a model timestamp would print its UTC
    date again, because the engine knows the zone of `render.time` only.
