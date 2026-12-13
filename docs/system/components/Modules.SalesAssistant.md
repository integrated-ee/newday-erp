# Sales assistant (`src/NewDay.Modules.SalesAssistant`)

> Who to contact today and why. Every morning a scheduled step reads the books (orders, invoices, credit memos,
> quotes, opportunities, interactions, open items) and records a stored list of follow-ups per salesperson: a quote
> to chase, an opportunity gone quiet, a customer past their usual ordering rhythm, a turnover drop, a lost product
> group, a key customer without a meeting, a seasonal reminder. Salespeople mark a row done (with the interaction
> that did it), snooze it or say it is not relevant; that feedback is kept by stated rules, so the list does not nag.
> Which signals a day gives and their scores is a decision rule (`follow-up.signals`) with a built-in provider; the
> facts in a signal are checked against the books, so a provider only chooses and scores. People use it through the
> Follow-ups page and the customer record, agents through MCP (`query follow-up.list`, `preview_follow_ups`). Depends on
> Finance, Sales, CRM, Orders and Payments, and on `NewDay.Host` for its one route; no other module knows about it.
> Country-neutral (in `CountryNeutralityTests.CoreAssemblies`). Increment A of #582; B to D are outlined in the spec.

**Specs:** [sales-assistant](../../specs/sales-assistant.md) (SA1-SA93, decisions 1-18).
**Reference:** [commands and events](../reference/sales-assistant.md) (generated).

## Concepts

- **Sales account**: a customer's salesperson (`ownerId`, a company member) and the key-customer flag.
- **Signal**: one reason to contact a target today: kind, target (customer, or a prospect contact for opportunities
  with no customer yet), subject (a quote, an opportunity, a product group code or a reminder `{code}:{year}`), owner,
  score 0-1000 and typed facts. Never free text: reasons are built from the facts at read time.
- **Key**: (target, kind, subject); its id is deterministic (`SalesAssistantStreams.KeyId`). At most one follow-up is
  open per key; each opening is an **episode** whose follow-up id is derived from the key id and the episode number.
- **Follow-up**: one episode of a key, with status open (possibly snoozed), completed, dismissed or resolved.
- **Mute**: feedback that keeps a key's signals out for a while: done within `doneCooldownDays`, dismissed within
  `dismissDays`, or dismissed three times in 365 days for the same target and kind.

## Streams and state

| Stream | Kind | Holds |
|---|---|---|
| `sales-assistant.account-{company}:{customerId}` | record `SalesAccountState` (versioned) | owner, key flag |
| `sales-assistant.settings-{company}` | record `FollowUpSettings` (versioned) | the switches, thresholds, mute days, record source, seasonal reminders |
| `sales-assistant.run-{company}` | record `FollowUpRunState` | the last `asOf` recorded and its source, external ref |
| `sales-assistant.follow-up-{company}:{followUpId}` | events, projection `FollowUpState` | one episode: opened, refreshed, resolved, completed, snoozed, dismissed, reopened |
| `sales-assistant.key-{company}:{keyId}` | record `FollowUpKeyState` | the open episode, the newest episode, last done / dismissed dates |
| `sales-assistant.feedback-{company}:{targetId}:{kind}` | record `FollowUpFeedbackState` | dismissals of the last 365 days |
| `sales-assistant.open-{company}:{bucket}` | record `OpenFollowUpsState` (16 buckets by the key id's first hex digit) | the open follow-ups, so a record and the list read 16 records, not every follow-up |

Read model `sales-assistant.activity` (version 1, `ActivityRow`, keyed `{company}:base`, `{company}:order:{no}`,
`{company}:customer:{id}`, `{company}:contact:{id}`, `{company}:opportunity:{id}`): the base currency's precision
(from `finance.company-created`); per customer the latest 40 distinct order dates (with live counts) and invoice
dates, net turnover per quarter (invoices minus credit memos, reversals added back; each foreign line converted and
rounded half away from zero to the base currency's precision, decision 8) and per product posting group; per contact
and opportunity the last 40 calls, meetings or emails and when the opportunity was created. It folds
`finance.company-created`, `sales.order-created/changed/cancelled`, `sales.invoice-posted`, `sales.credit-memo-posted`,
`sales.credit-memo-reversed`, `crm.interaction-logged` and `crm.opportunity-created`. Gathering refuses with
`follow-up.activity-not-ready` while it has an error or another version.

## Commands

| Command | Who | Does | Main refusals |
|---|---|---|---|
| `sales-account.set` | person, `crm.manage` | sets a customer's salesperson and key flag; no save when unchanged | `customer.not-found`, `sales-account.owner-not-member` |
| `follow-up.set-settings` | person, `setup.admin`, `[RequiresReason]` | replaces the settings (version history); no save when unchanged | `follow-up.settings-invalid`, `kernel.reason-required` |
| `follow-up.record` | `crm.manage` or the scheduler | records the day's signals: refreshes open follow-ups whose owner, score or facts changed, opens new episodes (unless muted: warning `follow-up.muted-ignored` with the count), resolves the open ones the day no longer gives | `follow-up.disabled`, `follow-up.too-many-signals` (5000), `follow-up.source-required` / `-not-configured`, `follow-up.as-of-before-last` / `-in-future`, per signal `follow-up.target-invalid`, `-subject-invalid`, `-score-invalid`, `-owner-not-member`, `-facts-invalid`, `-duplicate-signal` (field `signals[i]...`) |
| `follow-up.complete` | owner (or `crm.manage`) | closes follow-ups of one target with a call, meeting or email of that target logged after they opened (usually in the same plan as `crm.log-interaction`) | `follow-up.not-open`, `-not-found`, `-not-yours`, `-different-targets`, `interaction.not-found`, `follow-up.interaction-kind-invalid`, `-interaction-not-of-target`, `-interaction-too-old` |
| `follow-up.snooze` | owner | hides open follow-ups until a later date (at most 365 days) | `follow-up.snooze-not-in-future`, `-snooze-too-long` |
| `follow-up.dismiss` | owner | closes one follow-up with a reason code; counts toward the three-dismissals mute | `follow-up.not-open`, `-not-yours` |
| `follow-up.reopen` | owner | reopens a completed, dismissed or snoozed follow-up and clears its key's mute | `follow-up.resolved-not-reopenable`, `-not-closed`, `-superseded` |

Only `follow-up.set-settings` is person-only (`follow-up.person-only` otherwise; an agent may simulate it); the
feedback commands and `sales-account.set` are checked by scope and, for feedback, by owner. Settings take at most
3650 days in every day count and a rhythm factor of at most 100 (`follow-up.settings-invalid`), so the date and score
arithmetic stays in range. `restore-record-version` is refused on the settings and the bookkeeping records (settings,
run, key, feedback, open sets: `follow-up.restore-not-allowed`; the settings are saved again instead) and on an
account version whose owner is no longer a member. Nothing posts to the
ledger. Every follow-up event is reversible by the next feedback command or record; there is no compensating posting.

## Read side

- **`follow-up.list`** (query, entity `follow-up`): the open, unsnoozed follow-ups, one row each with the target name,
  owner name, the reason in the reader's language, score, `rowScore` (the target's best score on that owner's list
  plus 10 per other row), the ids of the target's rows and, on an opportunity row, `opportunityId` (the page's Done
  logs the interaction on it too, SA62); ordered by row score, target, score, id. Filters `ownerId`
  (`$me`, `$unassigned` or a person), `targetId`, `kind`. A reader without `follow-up.manage-all` sees only their own
  rows whatever the filter. Empty while the feature is off. Refuses `follow-up.list-too-large` past 5000 open. Up to
  32 open follow-ups are read one by one, more in pages of the follow-up streams.
- **`follow-up.history`** (query, related list "Follow-ups" on the customer record): a target's follow-ups of any
  status, newest episode first, with how each closed. A row opens nothing (there is no follow-up record page).
- **`follow-up.preview`** (`POST /follow-ups/preview`, MCP read tool `preview_follow_ups`, operation
  `follow-up.preview` in scope `crm.write`): what
  `follow-up.record` would do for a day with the stored or unsaved settings: each signal marked open, refresh or
  unchanged, and the follow-ups that would resolve; filtered like the list; works while the feature is off.
- **`sales-account.list`** (query, related list "Salesperson" on the customer record) and the record action "Set
  salesperson" (`sales-account.set` prefilled with the customer).
- **`follow-up.target-contact`** (lookup, filter `targetId`): the contacts whose interactions complete a follow-up
  of that target (the target's company contact and its people; for a customer, contacts linked to it as a party).
  The Follow-ups page fills the Done dialog's contact from it.
- How a read learns its reader (`FollowUpReader`): in the host, the HTTP caller (an agent's on-behalf-of person,
  the session's permits, `Accept-Language`). Anywhere else it fails closed: the read scope's reader with no permits,
  so only that person's own rows, and no rows without a reader (`FollowUpReadAccessHostTests` on the real host).
- Views: the page view `follow-up.list` (CRM section, nav order 5, app page `follow-ups`) and the form view
  `follow-up.settings` (the generated form of `follow-up.set-settings`, found through the palette).
- Home: the work item `follow-ups` (in Reporting's key figures) counts `follow-up.list` with `ownerId=$me`; when the
  list is refused as too large the item shows "100+" instead of failing the home figures.

## Extension points

- **Decision rule `follow-up.signals`** (`FollowUpSlots.Signals`, chained, read side): request
  `FollowUpSignalsRequest` (as-of date, settings, per customer the activity facts, quotes, opportunities, open
  feedback, prospects), result the signals. Built-in provider `FollowUpRules.BuiltIn`; every provider's result goes
  through `FollowUpRules.Check` (facts must equal the books', scores 0-1000, subjects of the right form), so a
  partner provider can only choose and score. A provider that fails the check makes the scheduled run `Refused`.
- **Scheduled input** `FollowUpRecordInput` (`IScheduledInput`, registered by the server): for an occurrence's date,
  gathers and asks the rule, and returns `follow-up.record` with source `built-in` and the provider as a source
  reference. It skips (with the reason) while disabled, while the record source is not `built-in`, while the
  activity read model is not ready, when one category it reads (customers, contacts, opportunities, quotes, open
  items, accounts, feedback, keys) holds more than 200 000 states (`follow-up.too-much-history`), and above 5000
  signals. Gathering reads the activity rows up to the order rows (which only the fold uses) and groups quotes, done
  follow-ups and dismissals by target once.

## Workers and integrations

None of its own: the daily run is a schedule of the kernel's scheduler whose step is `follow-up.record`, filled by
`FollowUpRecordInput`. Another source (a CRM outside) may record instead when `recordSource` names it.

## Invariants

- At most one open follow-up per key; the open sets list exactly the open follow-ups, each in its key's bucket; a
  key's `latestId` is its newest episode (SA90, `PropertyTests`).
- The preview for a day equals what the scheduled input records that day (SA91).
- Every score is 0-1000, the list is in its stated order, and a reader without `follow-up.manage-all` never sees
  another person's row (SA92). No follow-up event or record member holds free text (SA93).
- Recording the same day twice changes nothing; replay rebuilds the same state (scenario and PostgreSQL tests in
  `tests/NewDay.Modules.SalesAssistant.Tests`).

## Known limits and follow-ups

- Increments B (manager's view and morning digest), C (agent drafts) and D (mail and calendar) of #582.
- The settings form is the generated command form, reached from the palette; it is not a Setup navigation entry, and
  it has no "Preview with unsaved settings" button (the preview is the MCP tool and the route).
- Acting on others' follow-ups (#750, a security choice for Villem): the feedback commands let a caller act on
  another person's follow-up when the token carries `crm.manage` (decision 4). Token scopes are a ceiling for the whole
  tenant, so a sales manager in company A who is a plain salesperson in company B can do so in B too, while the reads
  check `follow-up.manage-all` per company. Unchanged until #750 is decided.
- History scaling (#751): `follow-up.history` reads every follow-up of the company (cap 200 000) and a key record per
  key on each customer view, and episodes only accumulate; a per-target index is the fix. The gathering's read of the
  keys' done dates and the many-open list read whole categories of the module too.
