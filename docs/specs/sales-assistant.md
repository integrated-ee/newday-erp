# Sales assistant: who to contact today and why (#582)

**Goal.** A salesperson opens New Day and sees a short list of the customers to act on today. Each row says why, in
facts taken from the books ("last order 19 Nov, 24 days ago, usually every 9 days; quote SQ-12 sent 1 Dec, no contact
since"). Nobody typed anything for the list to exist. The salesperson marks a row done (logging the call or meeting),
snoozes it, or says a reason is not relevant, and the list learns from that by a stated rule, not by a model. The
sales manager sees every salesperson's list and the customers nobody owns.

**Status.** Draft by the orchestrator, 13 Dec 2026, from Villem's issue #582 (7 Dec 2026: "build this in New Day, and
describe the whole thing"). Reviewed by `code-reviewer` on 13 Dec (2 blockers, 12 majors) and again on the revision
(4 majors); all addressed in this version. The issue's open questions are answered in the decisions below; Villem may change any of them. Not yet
approved.

**Issues.** #582. This spec describes the whole feature. **Increment A** (sections 1 to 10) is specified to scenario
level and built now: signals from ERP data, settings, the stored list, feedback, the web list, the home count and the
MCP read. It needs no language model and no mailbox. Increments B (sales manager's view, morning digest), C (the agent)
and D (mail and calendar) are outlined in section 11; their scenarios are written when the issues they wait for are
done (#103, #104, #105, #106). Proposed: #582 is closed by increment A, and B, C and D get their own issues (question 6).

Notation as in `docs/specs/slice-1.md`: **Given** state or commands · **When** a command, a read or a scheduled run ·
**Then** records, events or a typed error (`code`, field). Every command scenario is also simulated: the simulation
returns the same events and errors and writes nothing (design rule 3). Every command carries a reason unless the
scenario says otherwise.

## Test data

Company **A**, base currency EUR, time zone Europe/Tallinn, the CRM, Orders and Payments modules installed. People:
salespersons **Anna** (`p-anna`) and **Mart** (`p-mart`) with `crm.write`; sales manager **Juhan** (`p-juhan`) with
`crm.write` and `crm.manage`; administrator **Eva** (`p-eva`) with `setup.admin` and `crm.manage`. Customers **Kask OÜ**
(K), **Tamm AS** (T), **Lepp OÜ** (L), **Saar OÜ** (S). Contacts: company contact *Kask* linked to K, person *Mari Kask*
in it; company contact *Tamm* linked to T; company contact *Uus Ehitus* linked to no customer (a prospect). Sales
accounts: K and T owned by Anna, S owned by Mart, L has none; no customer is key unless a scenario says so. The
evaluation date (`asOf`) is **13 Dec 2026** unless a scenario says otherwise. Settings are the built-in defaults with
`enabled = true`. "Days" are calendar days between two dates; "the 365 days up to `asOf`" means dates `d` with
`asOf − 365 < d ≤ asOf`, and the same form for any other window.

## Decisions

These answer the issue's open questions and the design choices the code needs. Each is logged on #194.

1. **A new module, `NewDay.Modules.SalesAssistant`** (module name `sales-assistant`), depending on Kernel.Abstractions,
   Finance, Sales, Crm, Orders and Payments. It reads their states and events and owns its own records and streams; no
   other module learns about it, Reporting included (decision 18). CRM stays a plain record of contacts,
   interactions, opportunities and quotes. Adding a module needs one line in the architecture test's list of core
   assemblies, an existing test file (`docs/process.md`, "Approved tests").
2. **Who owns a customer: a sales account record.** Customers have no owner today and the Sales module does not get
   one. The new module keeps one versioned record per customer, `sales-assistant.account/{company:D}:{customer:D}`
   (`SalesAccountState(OwnerId?, Key)`), set by `sales-account.set` (needs `crm.manage`: assigning customers is the
   sales manager's). The owner must be a company member (the person lookup). On the customer record it shows as a
   one-row related list "Salesperson" with the action "Set salesperson" (`ExtendRecord` adds related lists and
   actions, not fields). Quotes keep no owner of their own.
3. **Whose list a follow-up is on.** Opportunity signals: the opportunity's owner. Quote signals: the owner of the
   quote's opportunity, else the customer's sales account owner. Customer signals: the sales account owner. None of
   these: the follow-up is **unassigned**, and only someone with `crm.manage` sees it.
4. **Who sees whose list.** A salesperson sees their own follow-ups. The new scope `crm.manage` ("Sales manager:
   every salesperson's follow-ups and customers") covers `sales-account.*`, `follow-up.record` and the read-side
   operation `follow-up.manage-all`; a holder sees every follow-up and may act on any. Reads test
   `permits("follow-up.manage-all")`; command handlers test the command context's scopes for `crm.manage`, and an
   in-process caller without scopes is trusted, as everywhere else. Feedback on another person's follow-up without it
   is refused `follow-up.not-yours`; so is feedback on an unassigned one. The same rule applies to `follow-up.history` and, in increment D, to logged mail.
5. **Key customer = the flag, or the top N by turnover, or both.** `SalesAccountState.Key` is set by the sales manager.
   The setting `keyCustomerTopN` (default none) also makes the N customers with the highest net turnover in the last
   four complete calendar quarters before `asOf` key customers (ties: lower customer id first; only customers with a
   turnover above 0). Either makes a customer key. This is a company setting, not a decision rule: the scheduled input
   computes it across customers before it asks the rule about one target.
6. **Ordering rhythm comes from the customer's own history**, on orders or invoices. Setting `rhythmBasis`: `auto`
   (default: the customer's sales order dates when it has an order dated in the 365 days up to `asOf`, else its posted
   invoices' posting dates), `orders` or `invoices`. Cancelled orders and credit memos are not dates. The usual interval
   is the median of the intervals between the customer's last (up to) 13 distinct dates; an even count takes the mean
   of the middle two, rounded up to whole days. A rhythm needs at least `rhythmMinDates` dates (default 4) and a last
   date in the 365 days up to `asOf`: a customer silent for over a year is not a rhythm case (increment B lists lapsed
   customers). A newer customer gets no rhythm signal; the other signals still apply.
7. **"Now silent" means the days since the last date reach `max(rhythmMinDays, ceil(usual × rhythmFactor))`**,
   defaults 7 and 2.0. Usually every 9 days, the signal comes on day 18. One fixed "3 weeks" rule is not used.
8. **Turnover is measured per calendar quarter in the base currency**, net of tax: posted invoices minus credit memos
   (full, partial and standalone, by their own lines), by posting date; each line's base amount is its net `Amount ×
   ExchangeRate` rounded half away from zero to the base currency's precision, as the posting rounds revenue lines. "Falling" compares the last
   complete calendar quarter before `asOf` with the same quarter a year earlier: a drop of at least
   `turnoverDropPercent` (default 30) when the earlier quarter was above `turnoverMinPrevious` (default 0) and above 0.
   `dropPercent` = (earlier − now) / earlier × 100, rounded half away from zero to one decimal.
9. **When a quote was sent is the issued revision's quote date** (`QuoteDate`), a business date the quote already has,
   so migrated quotes keep their real dates. **When an opportunity was opened** has no business date: it is the commit
   time of `crm.opportunity-created`, stored in UTC by the read model and turned into a date in the company's time
   zone when evaluated. An imported opportunity therefore looks opened on its import day; `opportunity-idle` waits
   `opportunityIdleDays` from then (question 7).
10. **What counts as contact with a customer.** A call, meeting or email interaction (tasks do not count) on a contact
    of the customer, or on an opportunity whose contact is one. A contact of a customer is a contact linked to it
    (`contact.link-party`), or a person whose company contact is. The interaction's date is its `occurredAt` in the
    company's time zone. The read model keeps interactions by contact and by opportunity; the mapping to customers is
    made when evaluating, so later links and unlinks apply.
11. **Signals are a replaceable decision rule** (#549, ADR 0041). Slot **`follow-up.signals`**
    (`ProviderSlot.Chained<FollowUpSignalsRequest, FollowUpSignalsResult>`): the request is one target's facts as of
    `asOf` (model below), the result its signals. Built-in default: section 3 (`FollowUpRules.BuiltIn`). Check
    (`FollowUpRules.Check`): every signal's target is the request's target; kinds known; the subject present and of
    the request's quotes, opportunities, product groups or reminders as the kind requires; only the kind's facts
    members filled, each equal to the value the built-in rule derives from the request (dates, numbers, intervals,
    nets and percentages are facts, not opinions; only the score and the choice of signals are the provider's); owner null or one of the request's owner candidates; score 0 to
    1000. A company binds another provider with `rule-binding.set`. An outside app replaces the whole evaluation by
    submitting `follow-up.record` itself with `source` and `externalRef` (decision 12).
    **Fixed, not rules, and why:** the overdue and blocked suppressors run before the slot (a company tunes them by
    `overdueSuppressDays`; no provider can sell to a customer the company is collecting from); mutes from feedback are
    enforced again by the record command for every source (people's feedback binds every source); the list order is
    presentation (section 7); key customers by turnover are a setting (decision 5).
12. **The list is stored; one source records it.** A nightly schedule step `follow-up.record` (its scheduled input
    computes the signals for `asOf` = the occurrence date) opens, refreshes and resolves follow-ups. Stored follow-ups
    give feedback a stable target, give increment B a history of what happened to each suggestion, and make the list
    the same all day. The setting `recordSource` (default `built-in`) names the only source whose records the company
    accepts; a record with another source is refused, so two sources never fight over one list. `built-in` is the
    scheduled input, whatever provider the `follow-up.signals` slot is bound to: it always records with source
    `built-in` and names a bound provider in the command's provenance sources. To hand the list to an outside app, the
    administrator sets `recordSource` to the app's name; the built-in scheduled input then skips. A
    record covers the whole company: a follow-up that is open and not among its signals is resolved.
13. **Feedback rules, stated.** *Done* closes the follow-up and is linked to the interaction that was logged; the same
    signal for the same subject does not come back while `asOf` < the day it was done + `doneCooldownDays` (default
    14). *Snooze* hides it until a date; it stays open and still resolves when its reason goes away. *Not relevant*
    closes it with a reason code; the same signal for the same subject does not come back while `asOf` < the day +
    `dismissDays` (default 90); every *not relevant* of that kind for that target in the 365 days up to `asOf` halves
    the kind's score for the target, and with three or more the kind is muted for the target. `follow-up.reopen` undoes
    each of them (design rule 4), for the key's newest follow-up only.
14. **Overdue receivables suppress selling.** A customer with an open item whose remaining amount is above zero and
    whose due date is at least `overdueSuppressDays` (default 15) days before `asOf` gets no sales signals; its open
    follow-ups resolve. Collecting is #110's job. A blocked customer gets no signals either. An open complaint is a
    later suppressor, once complaints exist.
15. **Done is a plan of two steps, each module's own.** The salesperson's "Done" submits one plan: `crm.log-interaction`
    (CRM's command, CRM's stream, CRM's text classification), then `follow-up.complete` naming the interaction. The
    second step checks the interaction exists (an earlier step of the same plan counts), is a call, meeting or email,
    is with the follow-ups' target, and happened on or after the day each follow-up was opened (an old call does not
    complete a new follow-up). Simulating the plan shows both steps. No CRM text enters the sales assistant's
    streams.
16. **The stored facts hold no free text.** Follow-ups store ids, document numbers, codes, dates and amounts, and the
    dismissal reason is a code. Names, day counts and the reason sentence are built when the list is read, in the
    reader's language. String facts from an outside app (`quoteNo`, `productGroup`, `reminderCode`) must equal the
    books' values (decision 11's check, and the record command's), so outside text never enters the list as company
    text.
17. **The feature is off until the company turns it on** (`enabled`, default false). Off: the scheduled input stores
    nothing, `follow-up.record` is refused `follow-up.disabled`, and the list is empty. `follow-up.preview` works while
    off, so a company can try the settings before the pilot.
18. **Per-person home count without a new filter mechanism.** The home page's work list gets the item `follow-ups`:
    `follow-up.list` with `ownerId=$me`. `$me` is resolved by the query itself (its read scope's reader), so Reporting
    needs only the new row and never reads the sales assistant's settings: with the feature off the count is 0 and the
    web hides it (home-key-figures HK85).
19. **Dates from the clock are UTC dates.** `[ServerFilled, ClockDate] On` is the kernel's UTC date. Between midnight
    and 02:00 or 03:00 in Tallinn it is the day before, which can make a snooze or a dismissal one day earlier than the
    salesperson's calendar. Accepted for now; a company-zone clock date is a kernel change for another spec.

## Model

### Records and streams

| Name | Kind | Key | State |
| --- | --- | --- | --- |
| Sales account | versioned record | `sales-assistant.account/{company:D}:{customer:D}` | `SalesAccountState(string? OwnerId, bool Key)` |
| Settings | versioned record | `sales-assistant.settings/{company:D}` | `FollowUpSettings` (below) |
| Last run | versioned record | `sales-assistant.run/{company:D}` | `FollowUpRunState(DateOnly AsOf, string Source, string? ExternalRef)`; saved only when it changes |
| Follow-up | event-sourced | `sales-assistant.follow-up/{company}:{id}` | `FollowUpState` (below) |
| Key | versioned record | `sales-assistant.key/{company}:{keyId}` | `FollowUpKeyState(Guid? OpenId, Guid LatestId, int Episodes, DateOnly? LastDoneOn, DateOnly? LastDismissedOn)`; `LatestId` is the key's newest follow-up, and only it can be reopened |
| Feedback | versioned record | `sales-assistant.feedback/{company}:{targetId}:{kind}` | `FollowUpFeedbackState(IReadOnlyList<DismissalEntry> Dismissals)` with `DismissalEntry(Guid FollowUpId, Guid? SubjectId, string? SubjectKey, DateOnly DismissedOn)`; entries with `DismissedOn` ≤ the writing command's date − 365 (`asOf` for a record, `On` otherwise) are dropped on the next write |
| Open set | versioned record, 16 per company | `sales-assistant.open/{company}:{bucket}` | `OpenFollowUpsState(IReadOnlyList<OpenEntry> Open)` with `OpenEntry(Guid KeyId, Guid FollowUpId)`; `bucket` = the first hex digit of the key id's `D` form, so feedback on different rows rarely touches one record |

The key, feedback and open-set records are the module's own bookkeeping: they are written only by its commands, and
`record.restore-version` on them, on the settings and on the last-run record is refused `follow-up.restore-not-allowed`
(field `record`). Settings history is the change log; going back is `follow-up.set-settings` again.

**Target.** A follow-up is about a **customer**, or, for an opportunity whose contact is linked to no customer, about
that **contact** (the company contact when the opportunity's contact is a person in one): `FollowUpTarget(TargetKind
Kind, Guid Id)`, `TargetKind { Customer, Contact }`. A contact linked to several customers belongs to the first in its
party list.

**Key.** (target, kind, subject). `keyId = DerivedIds.For(tenant, "follow-up-key", company, target kind, target id,
kind, subject)`, with Guids in `D` form, the kind as its contract name and `""` for no subject. A `subjectKey` is a
product posting group code or `{reminder code}:{year}` and is checked for that form (no line breaks) before the id is
derived. At most one follow-up per key is open. A new follow-up's id is `DerivedIds.For(tenant, "follow-up",
company, keyId, episode)`, where episode is the key record's `Episodes` + 1, so the same signal recorded twice never
opens two follow-ups and a key that resolved and returns on the same day gets a new id.

**Kinds.** `FollowUpKind`, with subject, target and the facts members each fills (and no others):

| Kind | Subject | Target | Facts |
| --- | --- | --- | --- |
| `quote-follow-up` | quote id | customer | `QuoteId`, `QuoteNo`, `QuoteDate`, `ValidUntil`, `LastContactOn` |
| `quote-expiring` | quote id | customer | `QuoteId`, `QuoteNo`, `ValidUntil` |
| `opportunity-overdue` | opportunity id | customer or contact | `OpportunityId`, `ExpectedCloseDate` |
| `opportunity-idle` | opportunity id | customer or contact | `OpportunityId`, `CreatedOn`, `LastContactOn` |
| `order-rhythm` | none | customer | `LastOrderOn`, `UsualIntervalDays`, `Basis` (`orders`/`invoices`) |
| `turnover-drop` | none | customer | `QuarterStart`, `NetNow`, `NetYearBefore`, `DropPercent` |
| `product-group-lost` | product posting group code (`subjectKey`) | customer | `ProductGroup`, `LastInvoicedOn` |
| `key-customer-no-meeting` | none | customer | `LastContactOn` (the last meeting) |
| `seasonal` | `{reminder code}:{year}` (`subjectKey`) | customer | `ReminderCode`, `DueOn` |

`FollowUpFacts` is one record with these optional members; amounts are `decimal` in the base currency. Facts hold
dates, not day counts, so a follow-up is refreshed only when its owner, score or facts change; the score's lateness
term stops growing after 30 days, so an untouched follow-up is refreshed on at most 30 days.

`FollowUpSignal(FollowUpTarget Target, FollowUpKind Kind, Guid? SubjectId, string? SubjectKey, string? OwnerId, int
Score, FollowUpFacts Facts)`.

`FollowUpState(Guid FollowUpId, Guid KeyId, FollowUpTarget Target, FollowUpKind Kind, Guid? SubjectId, string?
SubjectKey, string? OwnerId, FollowUpStatus Status, DateOnly OpenedOn, DateOnly AsOf, int Score, FollowUpFacts Facts,
DateOnly? SnoozedUntil, DateOnly? ClosedOn, FollowUpCloseReason? CloseReason, DismissReason? DismissReason, Guid?
InteractionId, string Source)`; `FollowUpStatus { Open, Completed, Dismissed, Resolved }`, `FollowUpCloseReason { Done,
NotRelevant, ConditionGone }`, `DismissReason { NotInterested, Seasonal, WrongContact, NoLongerCustomer,
AlreadyHandled, Other }`. A snoozed follow-up is `Open` with `SnoozedUntil` set.

### The rule's request and result

`FollowUpSignalsRequest(CompanyId Company, DateOnly AsOf, FollowUpTarget Target, bool Key, string? AccountOwnerId,
FollowUpSettings Settings, TargetHistory History, IReadOnlyList<QuoteFact> Quotes, IReadOnlyList<OpportunityFact>
Opportunities, IReadOnlyList<FeedbackFact> Feedback) : IRuleRequest`, contract `follow-up.signals-request`:

- `TargetHistory(IReadOnlyList<DateOnly> OrderDates, IReadOnlyList<DateOnly> InvoiceDates, IReadOnlyList<QuarterNet>
  Quarters, IReadOnlyList<ProductGroupQuarter> ProductGroups, DateOnly? LastContactOn, DateOnly? LastMeetingOn)`:
  the last 13 distinct order and invoice dates up to `asOf`; the nets of the 8 complete quarters before `asOf`
  (`QuarterNet(DateOnly QuarterStart, decimal Net)`); per product posting group the nets of the 5 complete quarters
  before `asOf` and its last invoice date (`ProductGroupQuarter(string ProductGroup, DateOnly QuarterStart, decimal
  Net, DateOnly LastInvoicedOn)`).
- `QuoteFact(Guid QuoteId, string QuoteNo, DateOnly QuoteDate, DateOnly ValidUntil, string? OpportunityOwnerId,
  DateOnly? LastContactOn)`: the target's sent quotes, with the last contact on or after the quote date.
- `OpportunityFact(Guid OpportunityId, string OwnerId, DateOnly ExpectedCloseDate, DateOnly CreatedOn, DateOnly?
  LastContactOn)`: the target's open opportunities, the last contact on the opportunity or its contact.
- `FeedbackFact(FollowUpKind Kind, Guid? SubjectId, string? SubjectKey, FollowUpCloseReason Reason, DateOnly ClosedOn)`:
  the target's done and not-relevant closes in the 365 days up to `asOf`, not reopened.
- Owner candidates for the check: `AccountOwnerId` and the quotes' and opportunities' owners.

`FollowUpSignalsResult(IReadOnlyList<FollowUpSignal> Signals)`, contract `follow-up.signals-result`.

### Settings

`FollowUpSettings(bool Enabled, string RecordSource, RhythmBasis RhythmBasis, int RhythmMinDates, decimal
RhythmFactor, int RhythmMinDays, bool OrderRhythm, bool QuoteFollowUp, int QuoteFollowUpDays, bool QuoteExpiring, int
QuoteExpiringDays, bool OpportunityOverdue, bool OpportunityIdle, int OpportunityIdleDays, bool TurnoverDrop, int
TurnoverDropPercent, decimal TurnoverMinPrevious, bool ProductGroupLost, bool KeyCustomerNoMeeting, int
KeyCustomerMeetingDays, int? KeyCustomerTopN, int OverdueSuppressDays, int DoneCooldownDays, int DismissDays,
IReadOnlyList<SeasonalReminder> Seasonal)` and `SeasonalReminder(string Code, string Name, int Month, int Day, int
LeadDays, bool KeyCustomersOnly)`.

Built-in defaults (`FollowUpDefaults.Settings`, used while no record exists): `Enabled` false, `built-in`, `auto`, 4,
2.0, 7, all signals on, quote follow-up 7 days, expiring 3 days, opportunity idle 14 days, turnover drop 30 % above 0,
key customer meeting 60 days, top N none, overdue 15 days, done cooldown 14 days, dismiss 90 days, no seasonal
reminders.

### Commands

| Contract | Record | Who | Scope |
| --- | --- | --- | --- |
| `sales-account.set` | `SetSalesAccount(CommandId, CustomerId, OwnerId?, Key?, ClearOwner = false)` | anyone | `crm.manage` |
| `follow-up.set-settings` | `SetFollowUpSettings(CommandId, FollowUpSettings Settings)`, `[RequiresReason]`, `IPersonCommitRule` | a person | `setup.admin` |
| `follow-up.record` | `RecordFollowUps(CommandId, DateOnly AsOf, IReadOnlyList<FollowUpSignal> Signals, [RequiredInContract] string Source = "", string? ExternalRef = null, [ServerFilled, ClockDate] DateOnly? On = null)` | anyone | `crm.manage` |
| `follow-up.complete` | `CompleteFollowUps(CommandId, IReadOnlyList<Guid> FollowUpIds, Guid InteractionId, [ServerFilled, ClockDate] DateOnly? On = null)` | anyone | `crm.write` |
| `follow-up.snooze` | `SnoozeFollowUps(CommandId, IReadOnlyList<Guid> FollowUpIds, DateOnly Until, [ServerFilled, ClockDate] DateOnly? On = null)` | anyone | `crm.write` |
| `follow-up.dismiss` | `DismissFollowUp(CommandId, Guid FollowUpId, DismissReason Reason, [ServerFilled, ClockDate] DateOnly? On = null)` | anyone | `crm.write` |
| `follow-up.reopen` | `ReopenFollowUp(CommandId, Guid FollowUpId)` | anyone | `crm.write` |

`sales-account.set`: null keeps a value; `ClearOwner` removes the owner. `follow-up.set-settings` saves the whole
settings. The scheduled input of `follow-up.record` fills `asOf`, `signals` and `source` (always `built-in`; a bound
provider is named in the provenance sources). A record carries at most 5000 signals (`follow-up.too-many-signals`);
when the scheduled input finds more, it records nothing and returns that code (the run is `Skipped`), never a cut list.
`ExternalRef` is 1 to 200 of `A-Z a-z 0-9 . _ : -`, so it is a label, not free text.

### Events

`follow-up.opened(FollowUpId, KeyId, Target, Kind, SubjectId?, SubjectKey?, OwnerId?, OpenedOn, Score, Facts, Source)`,
`follow-up.refreshed(FollowUpId, AsOf, OwnerId?, Score, Facts)`, `follow-up.resolved(FollowUpId, ResolvedOn)`,
`follow-up.completed(FollowUpId, CompletedOn, InteractionId)`, `follow-up.snoozed(FollowUpId, Until)`,
`follow-up.dismissed(FollowUpId, DismissedOn, Reason)`, `follow-up.reopened(FollowUpId)`. A follow-up's `Source` is
the source that opened it; a refresh does not change it.

### Reads

- **`follow-up.list`** (query, agent-readable): one row per open follow-up not snoozed past the read's today:
  `FollowUpListRow(Id, TargetKind, TargetId, TargetName, OwnerId, OwnerName, Kind, Reason, Score, RowScore, AsOf,
  TargetFollowUpIds)`; `TargetFollowUpIds` are the ids of the target's rows on the same owner's list (open, not
  snoozed). `Reason` is built from the facts in the reader's language with day counts to the read's
  today (labels below). `RowScore` is the highest score among the target's rows on the same owner's list plus 10 for
  each other such row. Sorted by `RowScore` descending, then target id, then `Score` descending, then id; the grid is
  not sortable by names. Filters: `ownerId` (`$me` = the reader, `$unassigned` = no owner), `targetId`, `kind`.
  Without `follow-up.manage-all` the rows are the reader's own whatever the filter says. A read covers at most 5000
  open follow-ups (`follow-up.list-too-large` beyond, as other lists' caps).
- **`follow-up.history`**: the follow-ups of a target, any status, newest first (a related list on the customer
  record), filtered like the list.
- **`follow-up.preview`**: a module endpoint (`IModuleBuilder.Endpoint`, one contract, a generated MCP read tool as in
  `docs/specs/generated-module-routes.md`) with request `FollowUpPreviewRequest(DateOnly? AsOf, FollowUpSettings?
  Settings)`: `asOf` defaults to the read's today, settings to the stored ones (enabled or not). It returns the
  signals `follow-up.record` would be given for that day, each marked `open`, `refresh` or `unchanged`, and the open
  follow-ups it would resolve. Writes nothing. Filtered like the list.
- **`sales-account.list`** (query, filter `customerId`): owner, owner name, key; the related list "Salesperson" on the
  customer record, with the action "Set salesperson".
- Who may read: `follow-up.list`, `follow-up.history`, `follow-up.preview` and `sales-account.list` are readable with
  `crm.write` or `crm.manage`, each filtered as stated.

### The activity read model

`sales-assistant.activity` (`ReadModel`, version 1) keeps, keyed with the company: per sales order its date, customer
and whether it is cancelled (an order change may move both); per customer its posted invoice dates and its net per
calendar quarter and per product posting group and quarter (credit memos subtract in their own posting quarter); per
contact and per opportunity the date of the last call, meeting or email and of the last meeting (as UTC instants of
`occurredAt`); per opportunity the commit instant of its creation. Mapping contacts and opportunities to targets, and
instants to dates in the company's zone, happens when evaluating. The scheduled input and `follow-up.preview` read it
with the current states of quotes, opportunities, contacts, open items, sales accounts and the settings, after a
catch-up read, and only when its status (`ReadModelStatus`) has no fold error and its version is the definition's;
otherwise they answer `follow-up.activity-not-ready`.

## 1. Sales accounts

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA1 | L has no sales account | Juhan: `sales-account.set` L, owner Mart, key true | Record version 1: owner `p-mart`, key true |
| SA2 | SA1 | `sales-account.set` L, key false (owner null) / `clearOwner` true | Version 2: owner `p-mart`, key false / version 3: no owner, key false |
| SA3 | SA1 | The same values again | Accepted; nothing saved |
| SA4 | — | Owner `p-nobody` (not a member of A) / an unknown customer / Anna (no `crm.manage`) | `sales-account.owner-not-member` (`ownerId`) / `customer.not-found` (`customerId`) / `auth.missing-scope` |
| SA5 | SA2; Mart left company A after version 1 | `record.restore-version` of L's account to version 1 | `sales-account.owner-not-member` (`ownerId`): a restore is validated like a set. With Mart still a member: version 4 = version 1's content |
| SA6 | SA1 | Read the customer record L | Related list "Salesperson": Mart, key customer yes; action "Set salesperson" for holders of `crm.manage` |

## 2. Settings

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA7 | No settings record | Read the settings | The built-in defaults, `enabled` false |
| SA8 | — | Eva: `follow-up.set-settings` with the defaults and `enabled` true, reason "Start the pilot" | Version 1; the change log names Eva and the reason |
| SA9 | — | The same by an agent or a plugin / by Mart (no `setup.admin`) | `follow-up.person-only` (rule `person-required`) / `auth.missing-scope`; nothing saved |
| SA10 | — | `rhythmFactor` 0.9 / `rhythmMinDates` 2 / a negative day count / `turnoverDropPercent` 0 or 101 / `turnoverMinPrevious` −1 / `keyCustomerTopN` 0 / `recordSource` empty or with a space | `follow-up.settings-invalid` with the field (`settings.rhythmFactor` ...): factor at least 1.0, at least 3 dates, days 0 or more, percent 1 to 100, minimum 0 or more, top N 1 or more, source 1 to 64 of `a-z 0-9 . -` |
| SA11 | — | Two seasonal reminders with code `Q4`; code `q 4`; month 13; 31 April; 29 February; lead days 121; an empty name | `follow-up.settings-invalid` (`settings.seasonal[1].code` / `.code` (1 to 20 of `A-Z 0-9 -`) / `.month` / `.day` / `.day` (a day every year has) / `.leadDays` (0 to 120) / `.name`) |
| SA12 | Settings version 1 | `follow-up.set-settings` without a reason | `kernel.reason-required` (`provenance.reason`) |
| SA13 | Settings version 1 / a last-run record / a key, feedback or open-set record | `record.restore-version` of any of them | `follow-up.restore-not-allowed` (`record`) |

## 3. Signals (the built-in rule)

Each scenario evaluates the built-in rule for 13 Dec 2026; `follow-up.preview` and the scheduled input give the same
signals. The score is `(base + min(late, 30) + (key ? 20 : 0)) >> d`, where `d` is the target's not-relevant closes of
the kind in the window (0, 1 or 2; 3 or more mutes the kind).

| Kind | Base | Signal when (as of `asOf`) | `late` |
| --- | --- | --- | --- |
| `quote-follow-up` | 50 | Quote sent, `asOf` ≤ valid until, days since the later of the quote date and the last contact ≥ `quoteFollowUpDays` | those days − `quoteFollowUpDays` |
| `quote-expiring` | 60 | Quote sent, 0 ≤ valid until − `asOf` ≤ `quoteExpiringDays` | `quoteExpiringDays` − (valid until − `asOf`) |
| `opportunity-overdue` | 40 | Opportunity open, expected close date < `asOf` | `asOf` − expected close date |
| `opportunity-idle` | 30 | Opportunity open, days since the later of its creation and the last contact on it or its contact ≥ `opportunityIdleDays` | those days − `opportunityIdleDays` |
| `order-rhythm` | 45 | Decisions 6 and 7 | days since the last date − the threshold |
| `turnover-drop` | 35 | Decision 8 | floor(`dropPercent`) − `turnoverDropPercent` |
| `product-group-lost` | 25 | A product posting group invoiced (net above 0) in at least 3 of the 4 quarters before the last complete quarter and not in it | 0 |
| `key-customer-no-meeting` | 40 | Key customer, days since the last meeting ≥ `keyCustomerMeetingDays`, or no meeting on record | those days − the setting; 30 with no meeting |
| `seasonal` | 20 | The reminder's next day D on or after `asOf`; 0 ≤ D − `asOf` ≤ lead days; the customer key (when key customers only) or with a sales account owner | lead days − (D − `asOf`) |

A quote may have both quote kinds open at once; they are separate rows of the same target.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA14 | Quote SQ-12 to K, quote date 1 Dec 2026, issued, valid until 31 Dec; no contact with K since | Evaluate | `quote-follow-up`, subject SQ-12's id, owner Anna, facts `quoteId`, `quoteNo` SQ-12, `quoteDate` 1 Dec, `validUntil` 31 Dec, `lastContactOn` null; score 50 + 5 = 55 |
| SA15 | SA14, and a call with Mari Kask on 8 Dec | Evaluate on 13 Dec / 15 Dec | Nothing (5 days since the call) / the signal with `lastContactOn` 8 Dec, score 50 |
| SA16 | SQ-12 accepted, declined or expired / a draft / sent but valid until 12 Dec | Evaluate | No quote signals for it: a quote past its validity that nobody expired gives nothing |
| SA17 | Quote SQ-13 to K, quote date 10 Dec, issued, valid until 15 Dec | Evaluate | `quote-expiring`, facts `quoteId`, `quoteNo` SQ-13, `validUntil` 15 Dec; score 60 + 1 = 61. No `quote-follow-up` (3 days). On 16 Dec nothing |
| SA18 | Opportunity O1 "Warehouse fit-out" on contact *Kask*, owner Mart, created 10 Dec, expected close 1 Dec, open | Evaluate | `opportunity-overdue`, target K, owner Mart (the opportunity's, not K's account owner), facts `opportunityId`, `expectedCloseDate` 1 Dec; score 40 + 12 = 52 |
| SA19 | Opportunity O2 on prospect *Uus Ehitus*, owner Mart, created (committed) 20 Nov 10:00 UTC, expected close 31 Jan 2027, no interaction | Evaluate | `opportunity-idle`, target the contact *Uus Ehitus*, facts `opportunityId`, `createdOn` 20 Nov, `lastContactOn` null; score 30 + 9 = 39 |
| SA20 | SA19 and a meeting logged on O2 on 10 Dec | Evaluate | No `opportunity-idle` for O2 |
| SA21 | Sales orders of T dated 8, 17, 26 Oct, 4, 13 and 19 Nov 2026 | Evaluate on 13 Dec / 6 Dec | `order-rhythm`, facts `lastOrderOn` 19 Nov, `usualIntervalDays` 9 (median of 9, 9, 9, 9, 6), `basis` orders; threshold max(7, 18) = 18, 24 days; score 45 + 6 = 51 / nothing (17 days) |
| SA22 | L with three orders in the last year; T's orders as in SA21 but all a year earlier (last 19 Nov 2025) | Evaluate | No `order-rhythm` for either (fewer than 4 dates / last date outside the 365 days) and no error |
| SA23 | S with no sales orders and posted invoices on 3 Jun, 3 Jul, 2 Aug, 1 Sep and 1 Oct 2026; `rhythmBasis` auto | Evaluate | `order-rhythm` for S (owner Mart), `lastOrderOn` 1 Oct, `usualIntervalDays` 30, `basis` invoices; threshold 60, 73 days; score 45 + 13 = 58 |
| SA24 | SA21 with `rhythmBasis` invoices and T's invoices posted on the same days as its orders; plus a credit memo on 10 Dec | Evaluate | The same signal with `basis` invoices: orders and invoices are never mixed, and a credit memo is not a date |
| SA25 | K's net Q3 2025 10 000.00; Q3 2026: an invoice 7 000.00 and a credit memo 1 000.00 | Evaluate | `turnover-drop`, facts `quarterStart` 1 Jul 2026, `netNow` 6000.00, `netYearBefore` 10000.00, `dropPercent` 40.0; score 35 + 10 = 45 |
| SA26 | SA25 with Q3 2026 7 500.00 / `turnoverMinPrevious` 20 000 / Q3 2025 0.00 | Evaluate | No `turnover-drop` (25 % / not above the minimum / not above 0) |
| SA27 | K invoiced product posting group `SERVICE` in Q3 and Q4 2025 and Q1 2026 (last on 20 Mar 2026), `GOODS` in every quarter; in Q3 2026 only `GOODS` | Evaluate | `product-group-lost`, subject key `SERVICE`, facts `productGroup` SERVICE, `lastInvoicedOn` 20 Mar 2026; score 25 |
| SA28 | K made key by the sales manager; last meeting with Mari Kask 1 Sep 2026 | Evaluate | `key-customer-no-meeting`, facts `lastContactOn` 1 Sep; 103 days, `late` capped at 30; score 40 + 30 + 20 = 90 |
| SA29 | SA28 with no meeting ever / with a call (not a meeting) on 10 Dec | Evaluate | Score 90 with `lastContactOn` null / as SA28: only meetings count |
| SA30 | `keyCustomerTopN` 1; T has the highest net in the four quarters Q4 2025 to Q3 2026; T not flagged | Evaluate | T is key: its signals get +20 and `key-customer-no-meeting` applies to it |
| SA31 | Seasonal reminder `Q4` "Plan next year's meetings", 1 Jan, lead 21 days, key customers only; K key, T not | Evaluate on 10 Dec / 11 Dec / 13 Dec | Nothing / `seasonal` for K, subject key `Q4:2027`, facts `reminderCode` Q4, `dueOn` 1 Jan 2027, score 20 + 0 + 20 = 40 / the same with score 42; never for T |
| SA32 | The same reminder, not key customers only | Evaluate on 13 Dec | `seasonal` for K (key, 42), T and S (with an owner, 22 each); not for L (no sales account) |
| SA33 | A signal kind switched off in the settings | Evaluate | No signal of that kind, the others unchanged |
| SA34 | K blocked (`customer.update` blocked true) with SQ-12 as in SA14 | Evaluate | No signals for K |
| SA35 | SA14, and `follow-up.signals` bound to a plugin provider that returns a score of 1500 / a signal for T / a `quoteNo` "SQ-99" for SQ-12 | The scheduled run | The slot's check refuses the result (`kernel.rule-result-invalid`); the run is recorded `Refused` and nothing is stored |
| SA35a | SA14, and `follow-up.signals` bound to a plugin provider `acme-score` that returns SQ-12's signal with score 80 | The scheduled run | `follow-up.opened` for SQ-12 with score 80 and source `built-in`; the command's provenance sources name `acme-score`; `recordSource` stays `built-in` |

## 4. Suppressors and mutes

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA36 | SA14, and K's invoice SI-40 due 20 Nov with 100.00 remaining | Evaluate | No signals for K (23 days overdue ≥ 15) |
| SA37 | SA36 with SI-40 due 30 Nov / fully paid | Evaluate | K's signals as without it (13 days / nothing open) |
| SA38 | SA36, and O2 for the prospect | Evaluate | O2's signal is unaffected: only customers have receivables |
| SA39 | SA14 recorded on 13 Dec, then done on 14 Dec with a call on 14 Dec | Evaluate on 20 Dec / 21 Dec / 28 Dec | Nothing (6 days since the call) / nothing: the condition holds again (7 days) but the key is muted while `asOf` < 14 Dec + 14 / the signal, opened as a new follow-up with a new id (and, the same day, `quote-expiring` for SQ-12: 3 days left) |
| SA40 | SA21's rhythm for T dismissed on 13 Dec (`notInterested`) | Evaluate each day to 12 Mar 2027 / on 13 Mar 2027 | Nothing (muted while `asOf` < 13 Dec + 90) / the signal, score halved once |
| SA41 | SA21's orders and one more on 1 Nov 2027; rhythm follow-ups of T dismissed on 13 Dec 2026, 13 Mar 2027 and 11 Jun 2027 | Evaluate from 11 Jun to 12 Dec 2027 / on 13 Dec 2027 | Nothing (three dismissals in the window) / the signal: intervals 9, 9, 9, 9, 6, 347, usual 9, threshold 18, 42 days since 1 Nov, `late` 24; score (45 + 24) >> 2 = 17 (two dismissals left in the window) |
| SA42 | SA40, then `follow-up.reopen` of the dismissed follow-up | Evaluate on 14 Dec | The follow-up is open again with its old id; the dismissal no longer mutes or halves anything |

## 5. Recording the day's list

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA43 | SA14 and SA21 hold; no follow-ups | Juhan: `follow-up.record` for 13 Dec with the scheduled input's signals, source `built-in`, on 13 Dec | `follow-up.opened` for SQ-12 and for T's rhythm, both owner Anna, `openedOn` 13 Dec; their key and open-set records; last-run record `asOf` 13 Dec, source `built-in` |
| SA44 | SA43 | The same command (same id) again | A duplicate: nothing new |
| SA45 | SA43 | `follow-up.record` for 13 Dec again, new command id, same signals | Accepted; no events and no new record versions |
| SA46 | SA43 | `follow-up.record` for 14 Dec | `follow-up.refreshed` for SQ-12 (score 56) and T's rhythm (52); facts unchanged |
| SA47 | SA43; T placed an order on 14 Dec | `follow-up.record` for 14 Dec | `follow-up.resolved` (14 Dec) for T's rhythm; its key record's open id cleared |
| SA48 | SA43 | `follow-up.record` for 12 Dec / for 16 Dec on 14 Dec | `follow-up.as-of-before-last` (`asOf`) / `follow-up.as-of-in-future` (`asOf`; at most one day after `on`, for companies east of UTC); nothing stored |
| SA49 | — | Signals: two with the same key / `quote-follow-up` without a subject / an unknown customer / an unknown contact target / score −1 / an owner who is not a member / facts of another kind filled / `quoteNo` differing from the quote's / an unknown product posting group / a reminder code not in the settings / an empty source / an external ref over 200 characters or with a line break / 5001 signals | `follow-up.duplicate-signal` (`signals[1]`) / `follow-up.subject-invalid` (`signals[0].subjectId`) / `customer.not-found` (`signals[0].target.id`) / `contact.not-found` (same) / `follow-up.score-invalid` (`signals[0].score`) / `follow-up.owner-not-member` (`signals[0].ownerId`) / `follow-up.facts-invalid` (`signals[0].facts`) / the same / `follow-up.subject-invalid` (`signals[0].subjectKey`) / the same / `follow-up.source-required` (`source`) / `follow-up.external-ref-invalid` (`externalRef`) / `follow-up.too-many-signals` (`signals`) |
| SA50 | SA40 (T's rhythm muted); `recordSource` `acme-crm` | An outside app: `follow-up.record` with T's rhythm and SQ-12's follow-up, source `acme-crm`, external ref `run-77` | Accepted; the muted signal is ignored with the warning `follow-up.muted-ignored` (count 1, no names); SQ-12's opens with source `acme-crm`. The built-in scheduled input skips (`follow-up.outside-source`, run recorded `Skipped`) |
| SA51 | `recordSource` `built-in` | The same record with source `acme-crm` | `follow-up.source-not-configured` (`source`); nothing stored |
| SA52 | Settings `enabled` false | `follow-up.record` / the scheduled run | `follow-up.disabled` / the input returns nothing to run (`follow-up.disabled`), the run recorded `Skipped` |
| SA53 | SA43; Juhan moves T's sales account to Mart on 13 Dec | `follow-up.record` for 14 Dec | T's rhythm `follow-up.refreshed` with owner Mart: it moves to Mart's list |
| SA54 | SA43 with SQ-12 snoozed until 20 Dec | `follow-up.record` for 14 Dec / for 15 Dec after SQ-12 was accepted | Refreshed, still snoozed until 20 Dec / resolved: a snooze never keeps a follow-up whose reason is gone |
| SA55 | A schedule "Follow-ups", daily 05:00 Europe/Tallinn, one step `follow-up.record`, saved by Eva | The scheduler runs it for 13 Dec | The input fills `asOf` 13 Dec, the signals and source `built-in`; the run is recorded `Succeeded` |
| SA56 | SA55, and the activity read model has a fold error | The scheduler runs it | The input returns nothing to run (`follow-up.activity-not-ready`); the run is recorded `Skipped`; no follow-up is resolved |
| SA57 | SA47 (T's rhythm resolved on 14 Dec, episode 1); T's order is cancelled the same day | `follow-up.record` for 14 Dec again | A new follow-up for T's rhythm, episode 2, a new id |

## 6. Feedback

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA58 | SA43 | Anna submits one plan: `crm.log-interaction` I1 (call, contact Mari Kask, at 13 Dec 10:00, subject "Asked about SQ-12"), then `follow-up.complete` [SQ-12's follow-up] with interaction I1 | `crm.interaction-logged` (owner Anna) and `follow-up.completed` (13 Dec, I1); the key record's `lastDoneOn` 13 Dec. Simulated: both, nothing written |
| SA59 | K with SQ-12's and SQ-13's follow-ups on Anna's list | One plan: a meeting, then `follow-up.complete` with both ids | One interaction; both follow-ups completed with its id |
| SA60 | SQ-12's follow-up (K) and T's rhythm | `follow-up.complete` with both ids | `follow-up.different-targets` (`followUpIds`); nothing committed |
| SA61 | — | Complete with: a follow-up already completed, dismissed or resolved / an unknown id / an interaction that does not exist / a task / an interaction with contact *Tamm* for a K follow-up / a call with Mari Kask on 1 Dec for SQ-12's follow-up opened 13 Dec | `follow-up.not-open` (`followUpIds[0]`) / `follow-up.not-found` (same) / `interaction.not-found` (`interactionId`) / `follow-up.interaction-kind-invalid` (`interactionId`) / `follow-up.interaction-not-of-target` (`interactionId`) / `follow-up.interaction-too-old` (`interactionId`) |
| SA62 | O2's follow-up (prospect) | One plan: a call logged on opportunity O2 only, then complete | Completed: an interaction on the target's opportunity is with the target |
| SA63 | SA43 | Mart (no `crm.manage`) completes, snoozes, dismisses or reopens Anna's follow-up | `follow-up.not-yours` (`followUpIds[0]` / `followUpId`). Juhan may |
| SA64 | SA43 | Anna on 13 Dec: `follow-up.snooze` SQ-12's follow-up until 16 Dec | `follow-up.snoozed` until 16 Dec; open; off Anna's list on 13 to 15 Dec, back on 16 Dec |
| SA65 | — | Snooze until 13 Dec (on 13 Dec) / until 14 Dec 2027 | `follow-up.snooze-not-in-future` (`until`) / `follow-up.snooze-too-long` (`until`, at most 365 days after `on`) |
| SA66 | SA43 | Anna: `follow-up.dismiss` T's rhythm, reason `seasonal`, with the command's reason "Buys in spring" | `follow-up.dismissed` (13 Dec, `seasonal`); the feedback record gains the dismissal. The free-text reason stays in the command's provenance and audit, not in the follow-up |
| SA67 | SA66 | `follow-up.reopen` | `follow-up.reopened`; open, no snooze; the dismissal is removed from the feedback record and the key record's `lastDismissedOn` cleared |
| SA68 | SA58 | `follow-up.reopen` | Open again; `lastDoneOn` cleared; the call I1 stays in CRM (logging it was CRM's command; delete nothing) |
| SA69 | SA64 / an open follow-up not snoozed | `follow-up.reopen` | The snooze is cleared / `follow-up.not-closed` (`followUpId`) |
| SA70 | T's rhythm resolved on 14 Dec | `follow-up.reopen` | `follow-up.resolved-not-reopenable` (`followUpId`) |
| SA71 | SA66; Eva sets `dismissDays` 0; the next record opens a new rhythm follow-up for T (episode 2), which Anna dismisses too | `follow-up.reopen` of episode 1 | `follow-up.superseded` (`followUpId`): only the key's newest follow-up can be reopened, so an old episode never erases a newer one's feedback or becomes open beside it |

## 7. The list, the home count and the agent read

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA72 | SA43 plus SQ-13 (SA17) and O1 (SA18), all recorded 13 Dec | Anna reads `follow-up.list` | SQ-13 (61), SQ-12 (55), T's rhythm (51); K's rows have `RowScore` 61 + 10 = 71 and come first, then T's 51; O1 is not there (Mart's) |
| SA73 | SA72 | Mart reads the list / with filter `ownerId` `p-anna` | O1 only / still O1 only |
| SA74 | SA72, and L (no sales account) with a rhythm follow-up, owner null | Juhan reads the list / with `ownerId` `p-anna` / with `ownerId` `$unassigned` | Every row / Anna's / L's only. Anna and Mart never see L's row |
| SA75 | SA72, Anna's language Estonian, read on 13 Dec | Read the reasons | SQ-12: "Pakkumine SQ-12 saadetud 1. dets (12 päeva tagasi); sellest saati pole suheldud". T: "Viimane tellimus 19. nov (24 päeva tagasi), tavaliselt iga 9 päeva järel". In English: "Quote SQ-12 sent 1 Dec (12 days ago); no contact since" and "Last order 19 Nov (24 days ago), usually every 9 days" |
| SA76 | SA75 read on 14 Dec, before the next record | Read the reasons | "13 days ago" and "25 days ago": day counts are to the read's today |
| SA77 | SA72 | Anna opens the home page / Mart / with the feature off | The work list shows "Follow-ups" 3, linking to `follow-up.list` with `ownerId=$me` / 1 / count 0, hidden by the web |
| SA78 | SA72 | An agent acting for Anna calls the MCP `query` tool for `follow-up.list` | Anna's rows, as on the web; texts are company text (`AgentVisible(CompanyText)`); names are personal data as elsewhere |
| SA79 | SA72 | Juhan: `follow-up.preview` for 14 Dec with the stored settings / with an unsaved `quoteFollowUpDays` 14 | SQ-13 (`refresh`, 62), SQ-12 (`refresh`, 56), T's rhythm (`refresh`, 52), O1 (`refresh`, 53) / the same without SQ-12's, which is listed as "would resolve". Nothing stored |
| SA80 | SA72 | Mart: `follow-up.preview` | Only Mart's own signals, as for the list |
| SA81 | Settings `enabled` false | Eva: `follow-up.preview` with unsaved settings | The signals those settings would give |
| SA82 | Customer K | Anna / Mart opens K's record | Related list "Follow-ups" (`follow-up.history`) with K's follow-ups of any status, newest first / only Mart's own (O1) |

## 8. Web

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA83 | — | `GET /views` | A `page` view "Follow-ups" in the CRM section naming the app page `follow-ups` (`/crm/follow-ups`, an `APP_PAGES` entry and a hand-written page in `web/src`, as the shop floor page is). The page reads `follow-up.list` and shows it grouped by target, in the list's order; columns target, reason, salesperson (shown to `follow-up.manage-all`), as of; filters salesperson and kind. Generated grids get no new mechanism |
| SA84 | A row on the page | Its actions | "Done": a dialog on the page for the interaction (kind call, meeting or email; contact from the target's contacts; subject; time prefilled now) that simulates and then executes the plan of SA58 for the row's `targetFollowUpIds` through `PlanClient` (`web/src/api/plans.ts`). "Snooze" (a date, prefilled one week ahead) and "Not relevant" (a reason code and the command's reason, that row only) are single commands sent the same way. "Open customer" |
| SA85 | Settings | Navigation | "Sales assistant" settings form under Setup (`setup.admin`), with "Preview" running `follow-up.preview` with the unsaved settings |
| SA86 | The real stack (`aspire run`) with the demo company | As a salesperson: open the list, mark a row done, snooze another, dismiss a third | Each row leaves the list; the call shows on the customer's interactions; nothing reaches a customer |

## 9. Demo data

| # | Given | When | Then |
| --- | --- | --- | --- |
| SA87 | The demo generator, `crm@2` | Generate the projects company | Sales accounts for its customers with two salespersons, one key customer, the feature on and a daily schedule "Follow-ups". The generator starts no scheduler: on the last day it waits for the activity read model, reads `follow-up.preview` and submits `follow-up.record` with it, as `manufacturing@1` does with `planning.proposals`. The list then shows at least one quiet customer, one quote sent over a week ago, one overdue opportunity, and one customer whose signals an overdue invoice suppresses |

## 10. Invariants (property-tested)

| # | Property |
| --- | --- |
| SA88 | Evaluating the same state for the same `asOf` twice gives the same signals in the same order; recording them twice changes nothing after the first |
| SA89 | Replaying the events rebuilds the same follow-ups, list and activity read model |
| SA90 | At most one open follow-up per key, under any order of record, complete, snooze, dismiss and reopen commands; the open-set records list exactly the open follow-ups |
| SA91 | `follow-up.preview` for a day equals what `follow-up.record` through the scheduled input opens, refreshes and resolves for that day |
| SA92 | Every score is between 0 and 1000; the list is in the stated order; a reader without `follow-up.manage-all` never sees another person's row |
| SA93 | No follow-up event or record member holds free text; string members are document numbers, codes or source labels checked as in SA49 |

## Labels

Dates in the reasons are short dates in the reader's language ("1 Dec", et "1. dets"), with the year when it is not
the read's year ("19 Nov 2025"). Day counts use the language's singular for one ("1 day ago", et "1 päev tagasi").

| Item | en | et |
| --- | --- | --- |
| Module, section | Sales assistant | Müügiabi |
| `follow-up.list` | Follow-ups | Järelkontaktid |
| `sales-account.set` | Set salesperson | Määra müügiesindaja |
| Salesperson / Key customer | Salesperson / Key customer | Müügiesindaja / Võtmeklient |
| `follow-up.complete` / `snooze` / `dismiss` / `reopen` | Done / Snooze / Not relevant / Reopen | Tehtud / Lükka edasi / Pole asjakohane / Ava uuesti |
| `follow-up.set-settings` | Sales assistant settings | Müügiabi seaded |
| `DismissReason` | Not interested now / Seasonal / Wrong contact / No longer a customer / Already handled / Other | Praegu ei huvita / Hooajaline / Vale kontakt / Pole enam klient / Juba tehtud / Muu |
| `quote-follow-up` | Quote {quoteNo} sent {quoteDate} ({n} days ago); no contact since / last contact {lastContactOn} ({m} days ago) | Pakkumine {quoteNo} saadetud {quoteDate} ({n} päeva tagasi); sellest saati pole suheldud / viimati suheldud {lastContactOn} ({m} päeva tagasi) |
| `quote-expiring` | Quote {quoteNo} is valid until {validUntil} ({n} days left) | Pakkumine {quoteNo} kehtib kuni {validUntil} (jäänud {n} päeva) |
| `opportunity-overdue` | {opportunity}: expected to close {expectedCloseDate} ({n} days ago) | {opportunity}: pidi sulguma {expectedCloseDate} ({n} päeva tagasi) |
| `opportunity-idle` | {opportunity}: no contact since {lastContactOn or createdOn} ({n} days) | {opportunity}: pole suheldud alates {lastContactOn or createdOn} ({n} päeva) |
| `order-rhythm` | Last order {lastOrderOn} ({n} days ago), usually every {usualIntervalDays} days | Viimane tellimus {lastOrderOn} ({n} päeva tagasi), tavaliselt iga {usualIntervalDays} päeva järel |
| `order-rhythm`, invoices | Last invoice {lastOrderOn} ({n} days ago), usually every {usualIntervalDays} days | Viimane arve {lastOrderOn} ({n} päeva tagasi), tavaliselt iga {usualIntervalDays} päeva järel |
| `turnover-drop` | Turnover in the quarter from {quarterStart} fell {dropPercent} % on a year earlier ({netNow} vs {netYearBefore}) | Käive kvartalis alates {quarterStart} langes aastatagusega võrreldes {dropPercent} % ({netNow} vs {netYearBefore}) |
| `product-group-lost` | Stopped buying {product group name}; last invoiced {lastInvoicedOn} | Lõpetas {product group name} ostmise; viimati arveldatud {lastInvoicedOn} |
| `key-customer-no-meeting` | Key customer; last meeting {lastContactOn} ({n} days ago) / no meeting on record | Võtmeklient; viimane kohtumine {lastContactOn} ({n} päeva tagasi) / kohtumisi pole kirjas |
| `seasonal` | {reminder name}, by {dueOn} | {reminder name}, tähtaeg {dueOn} |

`{opportunity}` and `{product group name}` are read at read time; a reminder renamed or removed shows its code.

## 11. Later increments (outline; scenarios when their dependencies are done)

**B. The sales manager's view and the morning digest** (needs A and #93's email sending, which sends posted documents
only today). Reads over the stored follow-ups and CRM: key customers with no contact for 30 days; lapsed customers
(no order for over a year after a rhythm); open quotes by age and owner, which got a follow-up and which expired
untouched; per salesperson the follow-ups opened, done, snoozed, dismissed (by reason code) and resolved, and how many
targets placed an order or had a quote accepted within 30 days of a follow-up being done. As report definitions and
lists from the contracts; no external BI tool. The morning digest is an email per salesperson with today's rows, sent
by a schedule; B adds a digest message kind to the email module (a spec change to `slice-4/email.md`).

**C. The agent** (needs A, #103 BYO AI key, #104 proposals, #106 eval harness). It reads the day's rows, their facts
and the feedback codes (never free text), writes the reason in plain language, and prepares a next step: a draft
email in the salesperson's language, or a meeting proposal with free calendar times (with D). Every draft is a
proposal the salesperson approves, edits or rejects; the agent never sends, posts or changes master data; on this
agent the autonomy ladder stops at "approval required" for anything a customer sees. Ranking stays the deterministic
score of A. Customer data is not used to train a model. Without a key, A is the whole feature.

**D. Mail and calendar** (needs A, #105 structured extraction, #113's inbound pipeline, #93, #349 e-mail recipients
sealed). Each salesperson connects their own mailbox and calendar through a provider extension point (Microsoft 365
first, a local fake in tests and on a laptop; the core names no vendor). Mail and meetings with known contacts are
logged as `Email` and `Meeting` interactions by address and domain; mail with anyone else is ignored and not stored;
an unknown sender at a customer's domain gives a contact proposal, not a contact. Extraction returns fields only (who,
when, direction, the referenced quote or order number, a promised follow-up date, topics from a fixed list); the
message text never reaches the step that decides. Only the extracted fields and a link back to the message are kept,
not the body. A quote sent from the salesperson's mailbox is recognised and marked on the quote. Approved drafts go
out from the salesperson's own mailbox by default. Access is read-only until the person approves a send; each person
can disconnect. An injection eval covers mail and meeting text written to steer the agent. Meeting summaries come from
the provider where it has them; otherwise none (question 8).

## Changes to other specs

- **`docs/specs/home-key-figures.md`** (work waiting): a new item `follow-ups`, `follow-up.list` with `ownerId=$me`,
  when the sales assistant module is installed; `$me` is the query's own filter value (decision 18).
- **`docs/system/components/Web.md`**: the follow-ups page (SA83, SA84).
- **`docs/specs/slice-2/crm.md`**: none. CRM gains no field; the new module reads it.
- **`docs/specs/demo-data.md`**: `crm@2` (SA87).
- **Scope catalog**: new scope `crm.manage` = `sales-account.*`, `follow-up.record`, `follow-up.manage-all`; `crm.write`
  gains `follow-up.complete`, `follow-up.snooze`, `follow-up.dismiss`, `follow-up.reopen`; `setup.admin` gains
  `follow-up.set-settings`. The dev permission set "Bookkeeping" gains `crm.manage`.

## Not in this spec

Increments B, C and D beyond their outline; phone system integration; lead generation and campaigns; a complaints
register and its suppressor; payment reminders (#110); sending anything to a customer; an owner on quotes; chat
channels; learning weights from feedback by a model; a company-zone clock date (decision 19).

## Questions for Villem

Decided above so the work can go on; each can be changed.

1. Rhythm from orders when the customer has one in the last year, else from invoices (decision 6).
2. Key customer = the flag, or the top N by turnover, or both (decision 5).
3. A salesperson sees only their own list; the sales manager (`crm.manage`) sees all and assigns customers (decisions
   2 and 4).
4. "Not relevant" takes a reason code, mutes the same subject for 90 days and halves the kind's score for the customer;
   three within a year mute the kind (decision 13).
5. The feature is off until a company turns it on (decision 17).
6. #582 is closed by increment A; B, C and D become their own issues with this spec as their source.
7. An opportunity's age counts from when it was entered in New Day, so imported opportunities look new (decision 9).
   Alternative: add an opened date to `crm.create-opportunity`.
8. Where meeting summaries come from when the mail or calendar provider has none: proposed "nowhere" (the salesperson
   adds notes if they want).
